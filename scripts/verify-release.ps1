# Non-signing check for a committed maintainer build. No upload or promotion.
[CmdletBinding()]
param([switch]$Publish)
$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    git diff --quiet HEAD -- scripts
    if ($LASTEXITCODE -ne 0) { throw 'Commit the release scripts before verification.' }
    . (Join-Path $PSScriptRoot 'release-checks.ps1')
    $head = Assert-SourceCommit
    $workspace = New-VerificationDirectory
    try {
        Invoke-VerifiedCandidate -Commit $head -Workspace $workspace -Publish:$Publish -Version (Get-EveLensVersion)
    } finally {
        Remove-VerificationDirectory $workspace
    }
} finally {
    Pop-Location
}
