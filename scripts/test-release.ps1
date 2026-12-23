# Offline tests of the rejection paths. Never sign, contact GitHub or push.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'release-checks.ps1')

function Assert-Refused([string]$Case, [scriptblock]$Action, [string]$Expected) {
    try {
        & $Action | Out-Null
    } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw "$Case failed unexpectedly. $_" }
        return
    }
    throw "Safety test failed. $Case was accepted."
}

$testRoot = New-VerificationDirectory
try {
    # The PowerShell wrapper expands unquoted comma lists before gh sees them.
    # Check the real call sites without creating a PR or a draft in this test.
    foreach ($scriptName in 'promote.ps1','release.ps1') {
        $parseErrors = $null
        $ast = [Management.Automation.Language.Parser]::ParseFile(
            (Join-Path $PSScriptRoot $scriptName), [ref]$null, [ref]$parseErrors)
        if ($parseErrors) { throw "Invalid PowerShell in $scriptName." }
        $calls = $ast.FindAll({
            param($node)
            $node -is [Management.Automation.Language.CommandAst] -and
                $node.GetCommandName() -eq 'Invoke-CheckedGh' -and $node.CommandElements.Extent.Text -contains '--json'
        }, $true)
        if (!$calls.Count) { throw "Missing GitHub metadata verification in $scriptName." }
        foreach ($call in $calls) {
            $index = [array]::IndexOf($call.CommandElements.Extent.Text, '--json')
            if ($call.CommandElements[$index + 1] -isnot [Management.Automation.Language.StringConstantExpressionAst]) {
                throw "Pass --json fields as one quoted argument in $scriptName."
            }
        }
    }

    $flag = 'EVELENS_TEST_' + [guid]::NewGuid().ToString('N')
    Set-BuildEnvironmentVariable $flag 'fixture'
    Set-BuildEnvironmentVariable $flag $null
    if (Test-Path -LiteralPath "Env:$flag") { throw 'MSBuild would see an empty override.' }

    Assert-UploadAllowed 'stable' '1.5.6' 'main' $false
    Assert-UploadAllowed 'beta' '1.5.6-beta.2' 'beta' $false
    Assert-Refused 'alpha upload' { Assert-UploadAllowed alpha '1.5.6-alpha.1' alpha $false } 'local only'
    Assert-Refused 'unsigned public build' { Assert-UploadAllowed stable '1.5.6' main $true } 'local only'
    Assert-Refused 'wrong channel' { Assert-UploadAllowed stable '1.5.6-beta.2' main $false } 'does not belong'
    Assert-Refused 'wrong source' { Assert-UploadAllowed beta '1.5.6-beta.1' main $false } 'only from'
    Assert-Refused 'invalid version' { Assert-ChannelVersion stable '../bad' } 'release version'

    $project = 'src/EveLens.Common/EveLens.Common.csproj'
    $report = @{
        version = 1; sources = @('https://api.nuget.org/v3/index.json')
        parameters = '--vulnerable --include-transitive'
        projects = @(@{path=(Join-Path $PWD $project); frameworks=@(@{framework='net10.0';topLevelPackages=@()})})
    }
    $clean = $report | ConvertTo-Json -Depth 8
    Assert-PackageAudit $clean @($project)
    Assert-Refused 'empty package report' { Assert-PackageAudit '' @($project) } 'Missing'
    Assert-Refused 'incomplete audit' { Assert-PackageAudit $clean @($project, 'missing.csproj') } 'missed projects'
    $report.projects[0].frameworks[0].transitivePackages = @(@{id='sample'; vulnerabilities=@(@{severity='High'})})
    Assert-Refused 'transitive advisory' { Assert-PackageAudit ($report | ConvertTo-Json -Depth 9) @($project) } 'unsafe'
    Assert-Refused 'unavailable audit source' { Assert-PackageAudit ($clean.Replace('nuget.org','example.invalid')) @($project) } 'sources'

    $trx = Join-Path $testRoot 'test.trx'
    Assert-Refused 'missing TRX' { Assert-FullTestRun $trx } 'Missing test results'
    foreach ($counters in @('total="0" passed="0"', 'total="1" executed="1" passed="1"',
        'total="2532" executed="2531" passed="2531" notExecuted="1"',
        'total="2532" executed="2532" passed="2532"')) {
        [IO.File]::WriteAllText($trx, '<TestRun><Results/><ResultSummary outcome="Completed"><Counters ' + $counters + '/></ResultSummary></TestRun>')
        Assert-Refused 'unverified result rows' { Assert-FullTestRun $trx } 'complete test suite'
    }

    $commit = 'a' * 40
    $digest = 'b' * 64
    $draft = @{isDraft=$true; tagName='v1.5.6'; targetCommitish=$commit; assets=@(@{name='app';digest="sha256:$digest"})}
    Assert-UploadedAssets $draft 'v1.5.6' $commit @{app=$digest}
    Assert-Refused 'different commit' { Assert-UploadedAssets $draft 'v1.5.6' ('c'*40) @{app=$digest} } 'does not match'
    Assert-Refused 'replaced artifact' { Assert-UploadedAssets $draft 'v1.5.6' $commit @{app=('d'*64)} } 'digest mismatch'
    $draft.assets += @{name='extra';digest="sha256:$digest"}
    Assert-Refused 'unexpected artifact' { Assert-UploadedAssets $draft 'v1.5.6' $commit @{app=$digest} } 'does not match'

    $package = New-Item -ItemType File -Path (Join-Path $testRoot 'sample.nupkg') -Value 'fixture'
    $meta = @{Assets=@(@{FileName=$package.Name;PackageId='EveLens';Type='Full';Version='1.5.6';
        SHA256=(Get-FileHash -LiteralPath $package.FullName).Hash;Size=$package.Length})}
    $feed = New-Item -ItemType File -Path (Join-Path $testRoot 'feed.json') -Value ($meta | ConvertTo-Json -Depth 5)
    Assert-UpdateFeed $feed $package '1.5.6'
    Assert-Refused 'stale feed' { Assert-UpdateFeed $feed $package '1.5.7' } 'Invalid update feed'
    [IO.File]::WriteAllText($package.FullName, 'changed')
    Assert-Refused 'changed update package' { Assert-UpdateFeed $feed $package '1.5.6' } 'Invalid update feed'
    Assert-Refused 'missing platform' { Get-ReleaseAssets $testRoot stable '1.5.6' } 'path|exist|find'

    $manifest = Join-Path $testRoot 'EveLens.deps.json'
    $mock = @{
        runtimeTarget = @{name='.NETCoreApp,Version=v10.0/linux-x64'}
        libraries = @{
            'runtimepack.Microsoft.NETCore.App.Runtime.linux-x64/10.0.16'=@{}
            'YamlDotNet/18.1.2'=@{}
            'Microsoft.Bcl.Cryptography/10.0.16'=@{}
            'System.Security.Cryptography.Pkcs/10.0.16'=@{}
        }
    } | ConvertTo-Json -Depth 5
    [void](New-Item -ItemType File -Path (Join-Path $testRoot 'EveLens') -Value 'fixture')
    [IO.File]::WriteAllText($manifest, $mock)
    Assert-PublishedRuntime linux-x64 $testRoot $manifest
    [IO.File]::WriteAllText($manifest, $mock.Replace('linux-x64/10.0.16','linux-x64/10.0.11'))
    Assert-Refused 'stale runtime' { Assert-PublishedRuntime linux-x64 $testRoot $manifest } 'must include'
    [IO.File]::WriteAllText($manifest, $mock)
    [void](New-Item -ItemType File -Path (Join-Path $testRoot 'esi-credentials.json'))
    Assert-Refused 'private file in publish output' { Assert-PublishedRuntime linux-x64 $testRoot $manifest } 'Unexpected file'
    Write-Host 'Release policy checks passed.'
} finally {
    Remove-VerificationDirectory $testRoot
}
