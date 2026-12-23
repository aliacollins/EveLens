# Shared gates for promotion, local verification and signable builds.
# This file is only loaded from a trusted maintainer checkout.
$script:EveLensRoot = Split-Path -Parent $PSScriptRoot
$script:AppProject = 'src/EveLens.Avalonia/EveLens.Avalonia.csproj'
$script:TestProject = 'tests/EveLens.Tests/EveLens.Tests.csproj'
$script:ReleaseRepo = 'aliacollins/EveLens'
$script:Toolchain = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'packaging/toolchain.json') -Raw | ConvertFrom-Json

function Invoke-CheckedGit {
    $output = & git @args
    if ($LASTEXITCODE -ne 0) { throw "git $($args[0]) failed ($LASTEXITCODE)." }
    return $output
}

function Invoke-CheckedGh {
    $output = & gh @args
    if ($LASTEXITCODE -ne 0) { throw "GitHub CLI $($args[0]) failed ($LASTEXITCODE)." }
    return $output
}

function Assert-EveLensOrigin {
    foreach ($url in @((Invoke-CheckedGit remote get-url origin)) + @(Invoke-CheckedGit remote get-url --push --all origin)) {
        if ($url -notmatch '\A(?:https://github\.com/|git@github\.com:|ssh://git@github\.com/)aliacollins/evelens(?:\.git)?\z') {
            throw 'The origin URL must point to aliacollins/EveLens on github.com.'
        }
    }
}

function Assert-ChannelVersion([string]$Channel, [string]$Version) {
    if ($Channel -cnotin @('alpha','beta','stable') -or
        $Version -cnotmatch '\A(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-(alpha|beta)\.([1-9][0-9]*))?\z') {
        throw 'Expected a release version such as 1.5.6, 1.5.6-alpha.1 or 1.5.6-beta.1.'
    }
    $suffix = if ($Matches[4]) { $Matches[4] } else { 'stable' }
    if ($Channel -cne $suffix) { throw "Version $Version does not belong to $Channel." }
    foreach ($i in 1,2,3,5) {
        if ([long]$Matches[$i] -gt 65534) { throw 'Assembly version component out of range.' }
    }
}

function Assert-SourceCommit([string]$Expected) {
    $actual = Invoke-CheckedGit rev-parse --verify HEAD
    if ($actual -cnotmatch '^[0-9a-f]{40}$' -or ($Expected -and $actual -cne $Expected)) {
        throw 'The checked-out commit changed.'
    }
    if (@(Invoke-CheckedGit status --porcelain --untracked-files=no).Count) {
        throw 'The tracked files must match HEAD.'
    }
    $stray = @(Invoke-CheckedGit ls-files --others --exclude-standard -- src tests/EveLens.Tests scripts installer .github)
    if ($stray.Count) { throw "Untracked input $($stray[0])." }
    $paths = @(Invoke-CheckedGit ls-files --stage)
    if (!$paths.Count -or @($paths | Where-Object { $_ -cnotmatch '^100(644|755) [a-f0-9]{40} 0\t' }).Count) {
        throw 'A nonempty Git checkout without symlinks, submodules or conflicts is required.'
    }
    if (Test-Path -LiteralPath 'esi-credentials.json') {
        throw 'Use a checkout without local ESI credentials.'
    }
    foreach ($file in Get-ChildItem -LiteralPath . -Force -File) {
        if ($file.Name -like 'Directory.*' -or $file.Extension -in '.rsp','.props','.targets') {
            Invoke-CheckedGit ls-files --error-unmatch -- $file.Name | Out-Null
        }
    }
    return $actual
}

function Get-ReleaseSdk {
    $wanted = $script:Toolchain.sdk
    $candidates = @()
    if ($env:LOCALAPPDATA) {
        $candidates += Join-Path $env:LOCALAPPDATA "EveLensBuild/dotnet/$wanted/dotnet.exe"
    }
    $candidates += (Get-Command dotnet -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
    foreach ($exe in $candidates) {
        if (!$exe -or !(Test-Path -LiteralPath $exe -PathType Leaf)) { continue }
        if ($env:OS -eq 'Windows_NT') {
            $signature = Get-AuthenticodeSignature -LiteralPath $exe
            if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Microsoft Corporation*') {
                throw 'The .NET host is missing a valid Microsoft signature.'
            }
        }
        $sdk = & $exe --version
        if ($LASTEXITCODE -eq 0 -and $sdk -ceq $wanted) { return $exe }
    }
    throw "Release verification requires the reviewed .NET SDK $wanted. See scripts/README.md."
}

function Invoke-ReleaseDotNet {
    & $script:ReleaseDotNet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args[0]) failed ($LASTEXITCODE)." }
}

function Assert-PackageAudit([string]$Json, [string[]]$Projects) {
    if (!$Json -or $Json -match '"vulnerabilities"\s*:') { throw 'Missing or unsafe NuGet vulnerability report.' }
    $report = ConvertFrom-Json -InputObject $Json -ErrorAction Stop
    if ($report.version -ne 1 -or @($report.sources).Count -ne 1 -or
        @($report.sources)[0] -cne 'https://api.nuget.org/v3/index.json' -or
        $report.parameters -notmatch '--include-transitive' -or $report.parameters -notmatch '--vulnerable' -or
        $report.problems -or !$Projects.Count) { throw 'NuGet did not audit the requested sources and dependencies.' }
    $seen = @()
    foreach ($project in $report.projects) {
        if (!$project.path -or !$project.frameworks) { throw 'Incomplete package audit.' }
        foreach ($target in $project.frameworks) {
            if (!$target.framework -or $null -eq $target.topLevelPackages -or
                $target.topLevelPackages.Count -or $target.transitivePackages.Count) {
                throw "NuGet reported a problem in $($project.path)."
            }
        }
        $seen += [IO.Path]::GetFullPath($project.path)
    }
    $wanted = @($Projects | ForEach-Object { [IO.Path]::GetFullPath((Join-Path $PWD $_)) })
    if ($seen.Count -ne $wanted.Count -or (Compare-Object $wanted $seen)) { throw 'Package audit missed projects.' }
}

function Assert-FullTestRun([string]$ResultPath) {
    if (!(Test-Path -LiteralPath $ResultPath -PathType Leaf)) { throw 'Missing test results.' }
    $xml = New-Object System.Xml.XmlDocument
    $xml.XmlResolver = $null
    $xml.Load($ResultPath)
    $summary = $xml.TestRun.ResultSummary
    $count = $summary.Counters
    $results = @($xml.TestRun.Results.UnitTestResult)
    $required = @(
        'RepositoryContentGuardTests.Tracked_file_list_is_read_inside_a_git_checkout',
        'RepositoryContentGuardTests.Every_referenced_package_is_on_the_package_list',
        'RepositoryContentGuardTests.Every_tracked_build_file_is_on_the_build_file_list',
        'RepositoryContentGuardTests.Every_tracked_script_is_on_the_script_list',
        'ReleaseSafetyTests.Release_dependency_locks_cover_the_application_and_tests'
    )
    # 2,526 established cases plus six release checks. Also verify the actual result rows.
    if ($summary.outcome -ne 'Completed' -or [int]$count.total -lt 2532 -or
        $results.Count -ne [int]$count.total -or [int]$count.executed -ne $results.Count -or
        [int]$count.passed -ne $results.Count -or [int]$count.failed -ne 0 -or
        [int]$count.notExecuted -ne 0 -or [int]$count.error -ne 0 -or [int]$count.aborted -ne 0) {
        throw 'The complete test suite must run with no failures or skipped tests.'
    }
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($r in $results) {
        if (!$r.testName -or !$r.executionId -or $r.outcome -cne 'Passed' -or !$ids.Add($r.executionId)) {
            throw 'Unexpected test result or duplicate execution ID.'
        }
        [void]$names.Add($r.testName)
    }
    foreach ($name in $required) {
        if (!$names.Contains("EveLens.Tests.Architecture.$name")) { throw "Missing required test $name." }
    }
    return $results.Count
}

function Invoke-FullTestRun([string]$Results) {
    $file = Join-Path $Results 'release.trx'
    if (Test-Path -LiteralPath $file) { throw 'The test results directory must be fresh.' }
    Invoke-ReleaseDotNet test $script:TestProject --no-restore --configuration Release --disable-build-servers --verbosity quiet `
        --blame-hang-timeout 5m --blame-hang-dump-type none --logger 'trx;LogFileName=release.trx' --results-directory $Results | Out-Host
    $count = Assert-FullTestRun $file
    Write-Host "Verified $count individual test results."
    return $count
}

function Invoke-LockedRestore([string]$Target, [string[]]$PublishOptions = @()) {
    Invoke-ReleaseDotNet restore $Target --configfile nuget.config --locked-mode --force --disable-build-servers `
        --no-http-cache '-p:NuGetAudit=true' '-p:NuGetAuditMode=all' '-p:NuGetAuditLevel=low' `
        '-warnaserror:NU1603,NU1605,NU1701,NU1900,NU1901,NU1902,NU1903,NU1904,NU1905,NU3018,NU3028' @PublishOptions
}

function Invoke-DependencyAudit {
    $projects = @(Get-Content -LiteralPath 'EveLens.sln' | ForEach-Object {
        if ($_ -match '^Project\(.*?, "([^"]+\.csproj)",') { $Matches[1].Replace('\','/') }
    })
    $report = Invoke-ReleaseDotNet list EveLens.sln package --vulnerable --include-transitive --no-restore --format json | Out-String
    Assert-PackageAudit $report $projects
    Write-Host "NuGet audit passed for $($projects.Count) projects."
}

function Assert-RuntimeInputs([string]$PackageCache) {
    # Framework packs are SDK downloads. They are absent from 'dotnet list package'.
    $version = $script:Toolchain.runtime
    $packs = $script:Toolchain.runtimePacks
    foreach ($name in $packs.PSObject.Properties.Name) {
        if ($name -cnotmatch '^microsoft\.[a-z0-9.]+\.(win-x64|linux-x64|osx-arm64)$') { throw 'Unexpected runtime ID.' }
        $archive = Join-Path $PackageCache "$name/$version/$name.$version.nupkg"
        if (!(Test-Path -LiteralPath $archive)) {
            # A host pack can be supplied directly by the verified SDK.
            if ($name -like 'microsoft.netcore.app.host.*') {
                $rid = $name.Substring('microsoft.netcore.app.host.'.Length)
                $sdkPack = Join-Path (Split-Path -Parent $script:ReleaseDotNet) "packs/Microsoft.NETCore.App.Host.$rid/$version"
                if (Test-Path -LiteralPath $sdkPack -PathType Container) { continue }
            }
            throw "Missing framework pack $name $version."
        }
        $expected = [BitConverter]::ToString([Convert]::FromBase64String($packs.$name)).Replace('-', '')
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -cne $expected) {
            throw "Digest mismatch for $name $version."
        }
    }
}

function Assert-NuGetCatalog([string]$Id, [string]$Version, [string]$Sha512) {
    if ($Id -cnotmatch '\A[a-z0-9.-]+\z' -or $Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') {
        throw 'Invalid NuGet package identity.'
    }
    $leaf = Invoke-RestMethod -Uri "https://api.nuget.org/v3/registration5-gz-semver2/$Id/$Version.json" -TimeoutSec 45
    if ($leaf.catalogEntry -cnotmatch '\Ahttps://api\.nuget\.org/v3/catalog0/data/[0-9.]+/[a-z0-9.-]+\.json\z') {
        throw "NuGet catalog unavailable for $Id."
    }
    $data = Invoke-RestMethod -Uri $leaf.catalogEntry -TimeoutSec 45
    if ($data.id -ine $Id -or $data.version -cne $Version -or $data.listed -ne $true -or
        $data.packageHashAlgorithm -ne 'SHA512' -or !$data.packageHash -or
        ($Sha512 -and $data.packageHash -cne $Sha512) -or $data.vulnerabilities -or $data.deprecation) {
        throw "NuGet reported a vulnerable, deprecated or unexpected $Id $Version."
    }
}

function Assert-PublishedRuntime([string]$Rid, [string]$Directory, [string]$Manifest) {
    $deps = Get-Content -LiteralPath $Manifest -Raw | ConvertFrom-Json
    $version = $script:Toolchain.runtime
    $libraries = @($deps.libraries.PSObject.Properties.Name)
    $runtime = "runtimepack.Microsoft.NETCore.App.Runtime.$Rid/$version"
    if ($deps.runtimeTarget.name -cne ".NETCoreApp,Version=v10.0/$Rid" -or $runtime -cnotin $libraries -or
        @($libraries -like 'runtimepack.Microsoft.NETCore.App.Runtime.*').Count -ne 1) {
        throw "The $Rid publish must include .NET $version."
    }
    foreach ($item in @('YamlDotNet/18.1.2','Microsoft.Bcl.Cryptography/10.0.16','System.Security.Cryptography.Pkcs/10.0.16')) {
        if ($item -cnotin $libraries) { throw "Missing patched dependency $item for $Rid." }
    }
    $entryPoint = if ($Rid -eq 'win-x64') { 'EveLens.exe' } else { 'EveLens' }
    if (!(Test-Path -LiteralPath (Join-Path $Directory $entryPoint) -PathType Leaf)) { throw "Missing $Rid app host." }
    foreach ($entry in Get-ChildItem -LiteralPath $Directory -Recurse -Force) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $entry.Name -match '^(esi-credentials.*\.json|settings\.json|\.env(\..*)?|\.git|NuGet\.Config|Avalonia\.BuildServices.*)$' -or
            $entry.Extension -in '.pfx','.snk','.p12','.key','.pem','.ps1','.sh','.cmd','.bat','.vbs','.py','.targets','.props') {
            throw "Unexpected file in $Rid output ($($entry.Name))."
        }
    }
}

function Invoke-PlatformPublish([string]$Rid, [string]$Version, [string]$OutputRoot) {
    if ($Rid -cnotin 'linux-x64','win-x64','osx-arm64') { throw 'Unexpected publish platform.' }
    $output = Join-Path $OutputRoot $Rid
    if (Test-Path -LiteralPath $output) { throw "Refusing to reuse $output." }
    # Use the MSBuild property so NuGet retains all three locked RuntimeIdentifiers.
    $options = @("-p:RuntimeIdentifier=$Rid", '-p:SelfContained=true', "-p:Version=$Version")
    Invoke-LockedRestore $script:AppProject $options
    Assert-RuntimeInputs $env:NUGET_PACKAGES
    Invoke-ReleaseDotNet publish $script:AppProject -c Release --no-restore --disable-build-servers -o $output @options
    $manifest = Join-Path $output 'EveLens.deps.json'
    if ($Rid -eq 'osx-arm64') {
        # The final .app embeds the manifest. Read the same file before bundling.
        $manifest = "src/EveLens.Avalonia/bin/Release/net10.0/$Rid/EveLens.deps.json"
    }
    Assert-PublishedRuntime $Rid $output $manifest
    Write-Host "Verified bundled runtime and packages for $Rid."
}

function New-VerificationDirectory {
    $path = Join-Path ([IO.Path]::GetTempPath()) ('EveLens-verify-' + [guid]::NewGuid().ToString('N'))
    return (New-Item -Path $path -ItemType Directory -ErrorAction Stop).FullName
}

function Remove-VerificationDirectory([string]$Directory) {
    $folder = Get-Item -LiteralPath $Directory -Force
    $parent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\','/')
    if (!$folder.PSIsContainer -or $folder.Parent.FullName -ne $parent -or
        $folder.Name -cnotmatch '\AEveLens-verify-[a-f0-9]{32}\z' -or
        ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Refusing to remove a path outside the temporary verification directory.'
    }
    Remove-Item -LiteralPath $folder.FullName -Recurse -Force -ErrorAction Stop
}

function Set-BuildEnvironmentVariable($Key, $Value) {
    # In newer PowerShell versions, passing $null to a .NET string parameter
    # can leave an empty environment variable. MSBuild treats that as an override.
    if ($null -eq $Value) {
        Remove-Item -LiteralPath "Env:$Key" -ErrorAction SilentlyContinue
    } else {
        [Environment]::SetEnvironmentVariable($Key, $Value, 'Process')
    }
}

function Invoke-VerifiedCandidate {
    param(
        [Parameter(Mandatory)][string]$Commit,
        [Parameter(Mandatory)][string]$Workspace,
        [switch]$Publish,
        [string]$Version
    )
    $source = (Get-Location).Path
    $null = Assert-SourceCommit $Commit
    $checkout = Join-Path $Workspace 'source'
    $output = Join-Path $checkout 'publish'
    $cache = Join-Path $Workspace 'packages'
    $results = Join-Path $Workspace 'results'
    $null = New-Item -ItemType Directory -Path $cache,$results
    # No user bin/obj, ignored scripts, private config, build caches, or previous packages.
    Invoke-CheckedGit clone --quiet --no-tags --no-local --depth 1 -- $source $checkout | Out-Null
    $environment = @{}
    $localValues = @{
        DOTNET_CLI_TELEMETRY_OPTOUT='1'; AVALONIA_TELEMETRY_OPTOUT='1'
        DOTNET_NOLOGO='1'; DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true'
        DOTNET_CLI_HOME=(Join-Path $Workspace 'home'); NUGET_PACKAGES=$cache
        NUGET_HTTP_CACHE_PATH=(Join-Path $Workspace 'http')
        DOTNET_GENERATE_ASPNET_CERTIFICATE='false'; MSBUILDDISABLENODEREUSE='1'
        DOTNET_STARTUP_HOOKS=$null; MSBuildSDKsPath=$null; MSBuildExtensionsPath=$null
        VSTEST_TESTCASEFILTER=$null; VSTEST_TESTADAPTER_PATH=$null
        NUGET_PLUGIN_PATHS=$null; GITHUB_TOKEN=$null; GH_TOKEN=$null
        DOTNET_ROOT=$null; DOTNET_ROOT_X64=$null; PATH=$env:PATH
    }
    Push-Location -LiteralPath $checkout
    try {
        foreach ($key in $localValues.Keys) {
            $environment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
            Set-BuildEnvironmentVariable $key $localValues[$key]
        }
        $null = Assert-SourceCommit $Commit
        $script:ReleaseDotNet = Get-ReleaseSdk
        $env:DOTNET_ROOT = Split-Path -Parent $script:ReleaseDotNet
        $env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
        $env:PATH = $env:DOTNET_ROOT + [IO.Path]::PathSeparator + $env:PATH
        Write-Host "Testing $Commit with SDK $($script:Toolchain.sdk)."
        Invoke-LockedRestore 'EveLens.sln'
        Invoke-DependencyAudit
        Assert-RuntimeInputs $cache
        foreach ($pack in $script:Toolchain.runtimePacks.PSObject.Properties) {
            Assert-NuGetCatalog $pack.Name $script:Toolchain.runtime $pack.Value
        }
        Invoke-ReleaseDotNet build EveLens.sln --configuration Debug --no-restore --disable-build-servers --verbosity quiet
        $count = Invoke-FullTestRun $results
        & (Join-Path $PSScriptRoot 'test-release.ps1')
        $null = Assert-SourceCommit $Commit
        if ($Publish) {
            foreach ($rid in 'win-x64','linux-x64','osx-arm64') {
                Invoke-PlatformPublish $rid $Version $output
            }
            $null = Assert-SourceCommit $Commit
        }
        Write-Host "All checks passed for $Commit ($count tests)."
    }
    finally {
        Pop-Location
        foreach ($key in $environment.Keys) {
            Set-BuildEnvironmentVariable $key $environment[$key]
        }
    }
    $null = Assert-SourceCommit $Commit
}

function Get-EveLensVersion {
    $text = Get-Content -LiteralPath 'SharedAssemblyInfo.cs' -Raw
    if ($text -notmatch 'AssemblyInformationalVersion\("([^"]+)"\)') { throw 'The release version is missing.' }
    return $Matches[1]
}

function Assert-UploadAllowed([string]$Channel, [string]$Version, [string]$Branch, [bool]$UnsignedMac) {
    Assert-ChannelVersion $Channel $Version
    if ($UnsignedMac -or $Channel -eq 'alpha') { throw 'Unsigned builds and alpha builds are local only.' }
    $required = if ($Channel -eq 'stable') { 'main' } else { 'beta' }
    if ($Branch -cne $required) { throw "Publish $Channel only from $required." }
}

function Assert-ChannelTip([string]$Branch, [string]$Commit) {
    $tip = Invoke-CheckedGh api --hostname github.com "repos/$script:ReleaseRepo/git/ref/heads/$Branch" --jq '.object.sha'
    if ($tip -cne $Commit) { throw "The $Branch branch has moved. Rebuild the reviewed commit." }
}

function Assert-TagAvailable([string]$Tag) {
    $json = Invoke-CheckedGh api --hostname github.com "repos/$script:ReleaseRepo/git/matching-refs/tags/$Tag" | Out-String
    if ($json.TrimStart() -notlike '[[]*') { throw 'Unable to verify release tags.' }
    $found = @($json | ConvertFrom-Json | ForEach-Object { $_ } | Where-Object { $_.ref -ceq "refs/tags/$Tag" })
    if ($found.Count) { throw "Tag $Tag exists. Use a new version." }
}

function Get-VerifiedPackager([string]$Workspace) {
    $version = $script:Toolchain.vpkVersion
    $file = "vpk.$version.nupkg"
    $package = Join-Path $Workspace $file
    $cached = Join-Path $env:USERPROFILE ".dotnet/tools/.store/vpk/$version/vpk/$version/$file"
    Assert-NuGetCatalog 'vpk' $version
    if (Test-Path -LiteralPath $cached -PathType Leaf) {
        Copy-Item -LiteralPath $cached -Destination $package
    } else {
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/vpk/$version/$file" -OutFile $package -TimeoutSec 300
    }
    if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne $script:Toolchain.vpkSha256) {
        throw 'Velopack digest mismatch. Refusing to run the packager.'
    }
    Invoke-ReleaseDotNet nuget verify --all $package | Out-Host
    $dir = Join-Path $Workspace 'vpk'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory($package, $dir)
    return $dir
}

function Get-ReleaseAssets([string]$Root, [string]$Channel, [string]$Version) {
    $names = @(
        "win/assets.$Channel.json", "win/EveLens-$Version-$Channel-full.nupkg",
        "win/EveLens-$Channel-Setup.exe", "win/RELEASES-$Channel", "win/releases.$Channel.json",
        "EveLens-$Channel-linux-x86_64.AppImage", "EveLens-$Channel-osx-arm64.dmg",
        "EveLens-$Version-$Channel-osx-full.nupkg", "releases.$Channel-osx.json"
    )
    foreach ($name in $names) {
        $file = Get-Item -LiteralPath (Join-Path $Root $name) -ErrorAction Stop
        if ($file.PSIsContainer -or !$file.Length -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Invalid release artifact $name."
        }
        $file
    }
}

function Assert-UpdateFeed([IO.FileInfo]$Feed, [IO.FileInfo]$Package, [string]$Version) {
    $doc = Get-Content -Raw -LiteralPath $Feed.FullName | ConvertFrom-Json
    $assets = @($doc.Assets)
    if ($assets.Count -ne 1 -or $assets[0].FileName -cne $Package.Name -or
        $assets[0].PackageId -cne 'EveLens' -or $assets[0].Type -cne 'Full' -or
        $assets[0].Version -cne $Version -or $assets[0].Size -ne $Package.Length -or
        $assets[0].SHA256 -cne (Get-FileHash -LiteralPath $Package.FullName -Algorithm SHA256).Hash) {
        throw "Invalid update feed $($Feed.Name)."
    }
}

function Assert-UploadedAssets($Draft, [string]$Tag, [string]$Commit, [hashtable]$Digests) {
    if ($Draft.isDraft -ne $true -or $Draft.tagName -cne $Tag -or $Draft.targetCommitish -cne $Commit -or
        !$Digests.Count -or @($Draft.assets).Count -ne $Digests.Count) { throw 'Draft release does not match the build.' }
    foreach ($name in $Digests.Keys) {
        $item = @($Draft.assets | Where-Object { $_.name -ceq $name })
        if ($item.Count -ne 1 -or $item[0].digest -cne "sha256:$($Digests[$name])") {
            throw "Draft digest mismatch for $name."
        }
    }
}
