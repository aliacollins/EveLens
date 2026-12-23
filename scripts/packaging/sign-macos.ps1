# Sign, verify the required runtime settings, notarize and staple from Windows.
# A private signing service supplies temporary files. No keys belong in Git.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AppBundle,
    [switch]$Dmg
)
$ErrorActionPreference = 'Stop'
$signing = $env:EVELENS_SIGNING_HOME
if (!$signing) { $signing = Join-Path ([IO.Path]::GetPathRoot($PSScriptRoot)) 'evelens-secrets' }
$vault = Join-Path $signing 'vault.ps1'
$tool = Join-Path $signing 'tools/apple-codesign-0.29.0-x86_64-pc-windows-msvc/rcodesign.exe'
if ((Get-FileHash -LiteralPath $tool -Algorithm SHA256).Hash -ne '4763d9e8a66a01a5cff91ad77071ec8a7032f2ebd103ba78fccddab397bb5dea') {
    throw 'The macOS signer does not match the reviewed version of rcodesign.'
}
$target = (Get-Item -LiteralPath $AppBundle -ErrorAction Stop).FullName

function Get-TemporarySigningFile([string]$Name) {
    $lines = & powershell.exe -NoProfile -NonInteractive -File $vault unprotect $Name
    if ($LASTEXITCODE -ne 0 -or !$lines) { throw 'Could not obtain signing material.' }
    $file = Get-Item -LiteralPath (@($lines)[-1]) -ErrorAction Stop
    if ($file.PSIsContainer -or $file.LinkType) { throw 'Expected a temporary signing file.' }
    return $file.FullName
}

$pem = $null
$apiKey = $null
try {
    $options = @()
    if (!$Dmg) {
        $main = Join-Path $target 'Contents\MacOS\EveLens'
        $updater = Join-Path $target 'Contents\MacOS\UpdateMac'
        if (!(Test-Path -LiteralPath $main -PathType Leaf) -or !(Test-Path -LiteralPath $updater -PathType Leaf)) {
            throw 'Both the app and updater must be staged before signing.'
        }
        $entitlements = Join-Path $PSScriptRoot 'macos-entitlements.plist'
        # The Windows implementation matches these bundle-relative paths literally.
        $options = @('--code-signature-flags','runtime',
                     '--entitlements-xml-file',"Contents\MacOS\EveLens:$entitlements",
                     '--code-signature-flags','Contents\MacOS\UpdateMac:runtime')
    }
    $pem = Get-TemporarySigningFile 'apple-developer-id-app.pem'
    & $tool sign --pem-file $pem @options $target
    if ($LASTEXITCODE -ne 0) { throw 'macOS signing failed.' }
    if (!$Dmg) {
        foreach ($binary in @($main, $updater)) {
            $details = & $tool print-signature-info $binary | Out-String
            if ($LASTEXITCODE -ne 0 -or $details -notmatch 'CodeSignatureFlags\([^)]*RUNTIME') {
                throw 'The signed application and updater require hardened runtime.'
            }
            if ($binary -eq $main -and $details -notmatch 'slot: Entitlements \(5\)') {
                throw 'Missing .NET JIT entitlements.'
            }
        }
    }
    $apiKey = Get-TemporarySigningFile 'appstore-connect-api-key.json'
    & $tool notary-submit --api-key-file $apiKey --max-wait-seconds 5400 --staple $target
    if ($LASTEXITCODE -ne 0) { throw 'Apple notarization or stapling failed.' }
}
finally {
    foreach ($file in @($pem, $apiKey)) {
        if ($file -and (Test-Path -LiteralPath $file -PathType Leaf)) {
            Remove-Item -LiteralPath $file -Force -ErrorAction Stop
        }
    }
}
