<#
.SYNOPSIS
    Verify, package, sign and release a promoted EveLens commit.
.DESCRIPTION
    Public builds must match the exact channel tip and version. Alpha stays local.
    DryRun still runs the build, tests and packaging. Use verify-release.ps1 for
    checks that require neither signing credentials nor publication privileges.
#>
[CmdletBinding()]
param(
    [string]$Version,
    [ValidateSet('alpha','beta','stable')][string]$Channel,
    [switch]$DryRun,
    [switch]$UnsignedMac
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$workspace = $null

function Invoke-PackagingScript([string]$File, [string[]]$Arguments) {
    & wsl.exe --cd $checkout --exec /bin/bash --noprofile --norc "./scripts/$File" @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Packaging failed in $File." }
}

function Invoke-MacPackage([string[]]$Arguments) {
    & py.exe -3.12 -I -S (Join-Path $PSScriptRoot 'packaging/velopack-macos.py') @Arguments
    if ($LASTEXITCODE -ne 0) { throw 'macOS update packaging failed.' }
}

function Get-ReleaseNotes([string]$ReleaseVersion) {
    $text = Get-Content -LiteralPath 'CHANGELOG.md' -Encoding UTF8 -Raw
    foreach ($name in @($ReleaseVersion, 'Unreleased')) {
        $header = [regex]::Escape($name)
        $section = [regex]::Match($text, "(?ms)^## \[$header\][^\n]*\n(.*?)(?=^## \[|\z)")
        if ($section.Success -and $section.Groups[1].Value.Trim()) { return $section.Groups[1].Value.Trim() }
    }
    throw 'The changelog has no notes for this release.'
}

function Invoke-WindowsPackage([string]$Packager) {
    $thumbprint = '790D3430F3154FC6ACE68E0F5701D165BFFD3BC9'
    $cert = Get-Item -LiteralPath "Cert:\CurrentUser\My\$thumbprint"
    if (!$cert.HasPrivateKey -or $cert.NotAfter -lt (Get-Date)) { throw 'Connect a valid Windows signing certificate.' }
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin\*\x64\signtool.exe'
    $signTool = Get-ChildItem -Path $kits -File | Sort-Object FullName -Descending | Select-Object -First 1
    if (!$signTool) { throw 'Windows SDK signing tool missing.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $signTool.FullName
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike '*Microsoft Corporation*') {
        throw 'The Windows SDK signing tool must be signed by Microsoft.'
    }
    $fs = New-Object -ComObject Scripting.FileSystemObject
    $shortPath = $fs.GetFile($signTool.FullName).ShortPath
    if ($shortPath -match '\s') { throw 'SignTool needs an unambiguous short path for Velopack.' }
    $template = "$shortPath sign /sha1 $thumbprint /fd SHA256 /tr http://time.certum.pl /td SHA256 {{file}}"
    $tool = Join-Path $Packager 'tools/net10.0/any/vpk.dll'
    Invoke-ReleaseDotNet $tool pack -u EveLens -v $Version -p (Join-Path $checkout 'publish/win-x64') `
        -e EveLens.exe --channel $Channel --shortcuts Desktop --signParallel 1 --signTemplate $template `
        -o (Join-Path $out 'win')
    $setup = Join-Path $out "win/EveLens-$Channel-Setup.exe"
    $signed = Get-AuthenticodeSignature -LiteralPath $setup
    if ($signed.Status -ne 'Valid' -or $signed.SignerCertificate.Thumbprint -ne $thumbprint -or !$signed.TimeStamperCertificate) {
        throw 'Installer signature or timestamp verification failed.'
    }
}

Push-Location -LiteralPath $root
try {
    git diff --quiet HEAD -- scripts
    if ($LASTEXITCODE -ne 0) { throw 'Commit the release scripts before using them.' }
    . (Join-Path $PSScriptRoot 'release-checks.ps1')
    $head = Assert-SourceCommit
    $branch = Invoke-CheckedGit branch --show-current
    if (!$Channel) {
        $Channel = switch ($branch) { 'main' { 'stable' } 'beta' { 'beta' } default { 'alpha' } }
    }
    $Channel = $Channel.ToLowerInvariant()
    $committedVersion = Get-EveLensVersion
    if (!$Version) { $Version = $committedVersion }
    Assert-ChannelVersion $Channel $Version
    if ($Version -cne $committedVersion) { throw 'Stamp the version through promote.ps1 before building the release.' }
    $upload = !$DryRun -and $Channel -ne 'alpha'
    $tag = "v$Version"
    if ($upload) {
        Assert-UploadAllowed $Channel $Version $branch $UnsignedMac.IsPresent
        Assert-EveLensOrigin
        Assert-ChannelTip $branch $head
        Assert-TagAvailable $tag
        $notes = Get-ReleaseNotes $Version
    }

    $workspace = New-VerificationDirectory
    $checkout = Join-Path $workspace 'source'
    $out = Join-Path $checkout 'releases'
    Invoke-VerifiedCandidate -Commit $head -Workspace $workspace -Publish -Version $Version

    # No packer, signing key or release action before all tests and all three builds pass.
    $null = New-Item -Path $out -ItemType Directory
    $packager = Get-VerifiedPackager $workspace
    Invoke-PackagingScript 'make-appimage.sh' @($Channel)
    Invoke-PackagingScript 'make-macapp.sh' @($Channel, $Version)
    $bundle = Join-Path $checkout 'publish/macapp/EveLens.app'
    $signer = Join-Path $PSScriptRoot 'packaging/sign-macos.ps1'
    $macChannel = "$Channel-osx"
    Invoke-MacPackage @('inject', $bundle, $Version, $macChannel, (Join-Path $packager 'vendor/UpdateMac'))
    if (!$UnsignedMac) { & $signer -AppBundle $bundle }
    Invoke-MacPackage @('pack', $bundle, $Version, $macChannel, $out)
    Invoke-PackagingScript 'make-dmg.sh' @($Channel, $Version)
    if (!$UnsignedMac) { & $signer -AppBundle (Join-Path $out "EveLens-$Channel-osx-arm64.dmg") -Dmg }
    Invoke-WindowsPackage $packager

    # The upload contains exactly the files produced in this build.
    $assets = @(Get-ReleaseAssets $out $Channel $Version)
    foreach ($suffix in @($Channel,$macChannel)) {
        $feed = $assets | Where-Object Name -CEQ "releases.$suffix.json"
        $package = $assets | Where-Object Name -CEQ "EveLens-$Version-$suffix-full.nupkg"
        Assert-UpdateFeed $feed $package $Version
    }
    $build = [ordered]@{
        commit = $head
        version = $Version
        channel = $Channel
        sdk = $script:Toolchain.sdk
        runtime = $script:Toolchain.runtime
        tests = Assert-FullTestRun (Join-Path $workspace 'results/release.trx')
        macSigned = !$UnsignedMac
    }
    $utf8 = [Text.UTF8Encoding]::new($false)
    $info = Join-Path $out 'build-info.json'
    [IO.File]::WriteAllText($info, ($build | ConvertTo-Json), $utf8)
    $assets += Get-Item -LiteralPath $info
    $hashes = @{}
    $lines = foreach ($asset in $assets) {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $asset.FullName).Hash.ToLowerInvariant()
        $hashes.Add($asset.Name,$hash)
        "$hash  $($asset.Name)"
    }
    $sums = Join-Path $out 'SHA256SUMS.txt'
    [IO.File]::WriteAllText($sums, (($lines -join "`n") + "`n"), $utf8)
    $assets += Get-Item -LiteralPath $sums
    $hashes.Add('SHA256SUMS.txt',(Get-FileHash -LiteralPath $sums -Algorithm SHA256).Hash.ToLowerInvariant())

    $null = Assert-SourceCommit $head
    # Preserve the documented local output paths. Upload only from the fresh staging tree.
    $local = Join-Path $root 'releases'
    foreach ($dest in @($local, (Join-Path $local 'win'))) {
        if (!(Test-Path -LiteralPath $dest)) { $null = New-Item -ItemType Directory -Path $dest }
        if ((Get-Item -LiteralPath $dest -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw 'Refusing to copy artifacts into a linked directory.'
        }
    }
    foreach ($asset in $assets) {
        $dest = Join-Path $local $asset.FullName.Substring($out.Length + 1)
        if ((Test-Path -LiteralPath $dest) -and ((Get-Item -LiteralPath $dest -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Refusing to replace a linked file.'
        }
        Copy-Item -LiteralPath $asset.FullName -Destination $dest -Force
    }
    if (!$upload) {
        Write-Host "Local build for $tag is ready in $local. No upload."
        return
    }

    Assert-ChannelTip $branch $head
    Assert-TagAvailable $tag
    $notesFile = Join-Path $workspace 'notes.md'
    [IO.File]::WriteAllText($notesFile, $notes, $utf8)
    $create = @('release','create',$tag,'--draft','--repo',$script:ReleaseRepo,'--target',$head,
        '--title',"EveLens $Version",'--notes-file',$notesFile)
    if ($Channel -eq 'beta') { $create += '--prerelease' }
    $create += $assets.FullName
    Invoke-CheckedGh @create | Out-Host
    $draft = Invoke-CheckedGh release view $tag --repo $script:ReleaseRepo --json 'tagName,targetCommitish,isDraft,assets' | ConvertFrom-Json
    Assert-UploadedAssets $draft $tag $head $hashes
    Assert-ChannelTip $branch $head
    Assert-TagAvailable $tag
    Invoke-CheckedGh release edit $tag --repo $script:ReleaseRepo --draft=false | Out-Host
    Write-Host "Published $tag from $head."
} finally {
    Pop-Location
    if ($workspace) { Remove-VerificationDirectory $workspace }
}
