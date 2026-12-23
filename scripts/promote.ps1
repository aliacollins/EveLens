<#
.SYNOPSIS
    EveLens Promotion System - Standardized workflow for pushing code through branches.

.DESCRIPTION
    This script handles all branch promotions with automatic versioning,
    README updates and changelog management. Publishing is a separate command.

.PARAMETER Channel
    Target channel: alpha, beta, or stable

.PARAMETER Message
    Summary of changes (required for alpha/beta, optional for stable)

.PARAMETER DryRun
    Show what would happen without making changes

.EXAMPLE
    .\promote.ps1 alpha -Message "Added installer support"
    .\promote.ps1 beta -Message "Ready for beta testing"
    .\promote.ps1 stable -Message "Production release"
#>

param(
    [Parameter(Mandatory=$true, Position=0)]
    [ValidateSet("alpha", "beta", "stable")]
    [string]$Channel,

    [Parameter(Mandatory=$false)]
    [string]$Message,

    # Explicit version override. The computed next-version depends on reading the
    # target branch's SharedAssemblyInfo, and a failed/stale read has twice stamped
    # a colliding version (2026-06-03, 2026-08-26). When the right answer is known,
    # say it outright: promote.ps1 beta -Version 1.5.0-beta.3
    [Parameter(Mandatory=$false)]
    [string]$Version,

    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$RepoRoot = Split-Path -Parent $ScriptDir
$Channel = $Channel.ToLowerInvariant()
git -C $RepoRoot diff --quiet HEAD -- scripts
if ($LASTEXITCODE -ne 0) { throw 'Commit the promotion scripts before using them.' }
. (Join-Path $PSScriptRoot 'release-checks.ps1')

# Colors for output
function Write-Step { param($msg) Write-Host "`n>> $msg" -ForegroundColor Cyan }
function Write-Success { param($msg) Write-Host "   OK: $msg" -ForegroundColor Green }
function Write-Info { param($msg) Write-Host "   $msg" -ForegroundColor Gray }

# ============================================================================
# VERSION MANAGEMENT
# ============================================================================

function Get-CurrentVersion {
    $sharedAssemblyInfo = Join-Path $RepoRoot "SharedAssemblyInfo.cs"
    $content = Get-Content -LiteralPath $sharedAssemblyInfo -Encoding UTF8 -Raw

    if ($content -match 'AssemblyInformationalVersion\("([^"]+)"\)') {
        return $matches[1]
    }
    throw "Could not find AssemblyInformationalVersion in SharedAssemblyInfo.cs"
}

function Parse-Version {
    param([string]$Version)

    # Parse versions like "5.2.0", "5.2.0-alpha.1", "5.2.0-beta.2"
    if ($Version -match '^(\d+)\.(\d+)\.(\d+)(?:-(alpha|beta)\.(\d+))?$') {
        return @{
            Major = [int]$matches[1]
            Minor = [int]$matches[2]
            Patch = [int]$matches[3]
            Channel = if ($matches[4]) { $matches[4] } else { "stable" }
            Build = if ($matches[5]) { [int]$matches[5] } else { 0 }
        }
    }
    throw "Invalid version format: $Version"
}

function Get-BranchVersion([string]$Branch) {
    $lines = Invoke-CheckedGit show "refs/remotes/origin/${Branch}:SharedAssemblyInfo.cs"
    if (($lines -join "`n") -notmatch 'AssemblyInformationalVersion\("([^"]+)"\)') {
        throw "Could not read the current version of $Branch."
    }
    return $Matches[1]
}

function Get-NextVersion {
    param(
        [string]$CurrentVersion,
        [string]$TargetChannel
    )

    $v = Parse-Version $CurrentVersion

    # Check target branch's current version to handle re-promotions correctly
    $targetBranch = if ($TargetChannel -eq "stable") { "main" } else { $TargetChannel }
    $targetVersion = Get-BranchVersion $targetBranch
    $targetBuild = 0

    if ($targetVersion) {
        $tv = Parse-Version $targetVersion
        # Only inherit the target branch's build counter when it belongs to the
        # SAME version line. A new major/minor/patch starts its own count at 1 —
        # otherwise the first 1.5.0 alpha after 1.4.0-alpha.6 would be alpha.7.
        if ($tv.Channel -eq $TargetChannel -and
            $tv.Major -eq $v.Major -and
            $tv.Minor -eq $v.Minor -and
            $tv.Patch -eq $v.Patch) {
            $targetBuild = $tv.Build
        }
    }

    switch ($TargetChannel) {
        "alpha" {
            if ($v.Channel -eq "alpha") {
                # Increment alpha build: alpha.1 -> alpha.2
                # Use max of current+1 or target+1 to handle re-promotions
                $nextBuild = [Math]::Max($v.Build + 1, $targetBuild + 1)
                return "$($v.Major).$($v.Minor).$($v.Patch)-alpha.$nextBuild"
            } else {
                # Start new alpha: 5.2.0 -> 5.2.1-alpha.1 or 5.2.0-beta.1 -> 5.2.0-alpha.1
                $nextBuild = [Math]::Max(1, $targetBuild + 1)
                if ($v.Channel -eq "stable") {
                    return "$($v.Major).$($v.Minor).$($v.Patch + 1)-alpha.$nextBuild"
                }
                return "$($v.Major).$($v.Minor).$($v.Patch)-alpha.$nextBuild"
            }
        }
        "beta" {
            # Always use target branch build + 1, or 1 if no beta exists
            $nextBuild = [Math]::Max(1, $targetBuild + 1)
            return "$($v.Major).$($v.Minor).$($v.Patch)-beta.$nextBuild"
        }
        "stable" {
            # Drop pre-release tag: 5.2.0-alpha.N or 5.2.0-beta.N -> 5.2.0
            return "$($v.Major).$($v.Minor).$($v.Patch)"
        }
    }
}

function Get-AssemblyVersion {
    param([string]$Version, [string]$Channel)

    $v = Parse-Version $Version

    # Stable uses revision 0, pre-release uses build number
    $revision = if ($Channel -eq "stable") { 0 } else { $v.Build }

    return "$($v.Major).$($v.Minor).$($v.Patch).$revision"
}

function Update-SharedAssemblyInfo {
    param([string]$Version, [string]$Channel)

    $file = Join-Path $RepoRoot "SharedAssemblyInfo.cs"
    $assemblyVersion = Get-AssemblyVersion $Version $Channel

    $content = Get-Content -LiteralPath $file -Encoding UTF8 -Raw
    $content = $content -replace 'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(`"$assemblyVersion`")"
    $content = $content -replace 'AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(`"$assemblyVersion`")"
    $content = $content -replace 'AssemblyInformationalVersion\("[^"]+"\)', "AssemblyInformationalVersion(`"$Version`")"

    if (-not $DryRun) {
        [IO.File]::WriteAllText($file, $content, [Text.UTF8Encoding]::new($false))
    }
    Write-Success "SharedAssemblyInfo.cs -> $Version ($assemblyVersion)"
}

# ============================================================================
# CHANGELOG MANAGEMENT
# ============================================================================

function Update-Changelog {
    param(
        [string]$Version,
        [string]$Message,
        [string]$Channel
    )

    $file = Join-Path $RepoRoot "CHANGELOG.md"
    $date = Get-Date -Format "yyyy-MM-dd"

    if (-not (Test-Path $file)) {
        # Create new changelog
        $content = @"
# Changelog

All notable changes to EveLens will be documented in this file.

## [Unreleased]

## [$Version] - $date
- $Message

"@
    } else {
        $content = Get-Content -LiteralPath $file -Encoding UTF8 -Raw

        if ($Channel -eq "stable") {
            # Move Unreleased to versioned section
            $unreleasedMatch = [regex]::Match($content, '## \[Unreleased\]\r?\n([\s\S]*?)(?=\r?\n## \[|$)')
            $unreleasedContent = if ($unreleasedMatch.Success) { $unreleasedMatch.Groups[1].Value.Trim() } else { "- $Message" }

            if ([string]::IsNullOrWhiteSpace($unreleasedContent)) {
                $unreleasedContent = "- $Message"
            }

            $newSection = "## [Unreleased]`n`n## [$Version] - $date`n$unreleasedContent"
            $content = $content -replace '## \[Unreleased\][\s\S]*?(?=\r?\n## \[|$)', $newSection
        } else {
            # Alpha/beta: leave the changelog alone. The changelog is human-curated
            # (Keep a Changelog categories); the promote -Message belongs in the
            # commit only. Injecting it here put raw one-liners at the top of every
            # release's notes (shipped that way in 1.5.0-beta.1 -- never again).
        }
    }

    if (-not $DryRun) {
        [IO.File]::WriteAllText($file, $content, [Text.UTF8Encoding]::new($false))
    }
    Write-Success "CHANGELOG.md updated"
}

# ============================================================================
# PATCH XML MANAGEMENT
# ============================================================================

function Update-PatchXml {
    param(
        [string]$Version,
        [string]$Channel,
        [string]$Message
    )

    $fileName = switch ($Channel) {
        "stable" { "evelens-patch.xml" }
        "beta" { "evelens-patch-beta.xml" }
        "alpha" { "evelens-patch-alpha.xml" }
    }

    $file = Join-Path (Join-Path $RepoRoot "updates") $fileName
    $date = Get-Date -Format "yyyy-MM-dd"
    $assemblyVersion = Get-AssemblyVersion $Version $Channel

    $tagName = if ($Channel -eq "stable") { "v$Version" } else { $Channel }
    $installerName = "EveLens-install-$($Version -replace '-.*','').exe"

    $maxReleases = 10

    if (Test-Path $file) {
        # Load existing XML and prepend the new release, keeping up to $maxReleases
        [xml]$xml = Get-Content -LiteralPath $file -Encoding UTF8 -Raw
        $releases = $xml.SelectSingleNode("//releases")

        $newRelease = $xml.CreateElement("release")

        $dateEl = $xml.CreateElement("date"); $dateEl.InnerText = $date
        $versionEl = $xml.CreateElement("version"); $versionEl.InnerText = $assemblyVersion
        $urlEl = $xml.CreateElement("url"); $urlEl.InnerText = "https://github.com/aliacollins/evelens/releases/tag/$tagName"
        $patchUrlEl = $xml.CreateElement("autopatchurl"); $patchUrlEl.InnerText = "https://github.com/aliacollins/evelens/releases/download/$tagName/$installerName"
        $patchArgsEl = $xml.CreateElement("autopatchargs"); $patchArgsEl.InnerText = "/SILENT"
        $messageEl = $xml.CreateElement("message")
        $cdata = $xml.CreateCDataSection("EveLens $Version`n`n$Message")
        $messageEl.AppendChild($cdata) | Out-Null

        $newRelease.AppendChild($dateEl) | Out-Null
        $newRelease.AppendChild($versionEl) | Out-Null
        $newRelease.AppendChild($urlEl) | Out-Null
        $newRelease.AppendChild($patchUrlEl) | Out-Null
        $newRelease.AppendChild($patchArgsEl) | Out-Null
        $newRelease.AppendChild($messageEl) | Out-Null

        # Prepend new release as first child
        if ($releases.HasChildNodes) {
            $releases.InsertBefore($newRelease, $releases.FirstChild) | Out-Null
        } else {
            $releases.AppendChild($newRelease) | Out-Null
        }

        # Trim to keep at most $maxReleases
        $releaseNodes = $releases.SelectNodes("release")
        while ($releaseNodes.Count -gt $maxReleases) {
            $releases.RemoveChild($releaseNodes[$releaseNodes.Count - 1]) | Out-Null
            $releaseNodes = $releases.SelectNodes("release")
        }

        if (-not $DryRun) {
            $xml.Save($file)
        }
    } else {
        # No existing file — create from scratch
        $content = @"
<?xml version="1.0" encoding="utf-8"?>
<!--
  $($Channel.ToUpper()) Update Channel
  This file is checked by EveLens $($Channel.ToUpper()) builds for updates.
-->
<evelens>
  <releases>
    <release>
      <date>$date</date>
      <version>$assemblyVersion</version>
      <url>https://github.com/aliacollins/evelens/releases/tag/$tagName</url>
      <autopatchurl>https://github.com/aliacollins/evelens/releases/download/$tagName/$installerName</autopatchurl>
      <autopatchargs>/SILENT</autopatchargs>
      <message><![CDATA[EveLens $Version

$Message]]></message>
    </release>
  </releases>
  <datafiles>
  </datafiles>
</evelens>
"@

        if (-not $DryRun) {
            [IO.File]::WriteAllText($file, $content, [Text.UTF8Encoding]::new($false))
        }
    }
    Write-Success "$fileName updated"
}

# ============================================================================
# README MANAGEMENT
# ============================================================================

function Update-ReadmeVersion {
    param(
        [string]$Version,
        [string]$Channel,
        [string]$TestCount = ""
    )

    $file = Join-Path $RepoRoot "README.md"
    $content = Get-Content -LiteralPath $file -Encoding UTF8 -Raw

    # Update version badge
    $badgeColor = switch ($Channel) {
        "stable" { "green" }
        "beta" { "yellow" }
        "alpha" { "red" }
    }
    $badgeText = $Channel.ToUpper()

    # Update the alpha/beta/STABLE badge if present
    $content = $content -replace '\[!\[(ALPHA|BETA|STABLE)\]\([^\)]+\)\]\(\)', "[![$badgeText](https://img.shields.io/badge/branch-$badgeText-$badgeColor.svg)]()"

    # Update "Current Version:" line (bold text format: **Current Version: X.Y.Z**)
    $content = $content -replace '\*\*Current Version: [^\*]+\*\*', "**Current Version: $Version**"

    # Update Quick Start AppImage filename version
    $content = $content -replace 'EveLens-[0-9]+\.[0-9]+\.[0-9]+(-[a-z]+\.[0-9]+)?-linux-x64\.AppImage', "EveLens-$Version-linux-x64.AppImage"

    # Update test count if provided (matches "N,NNN tests passing" or "N tests passing")
    if ($TestCount) {
        $content = $content -replace '[0-9,]+ tests passing', "$TestCount tests passing"
    }

    # Update version in "Current experimental features" section
    $content = $content -replace 'experimental features \(v[^\)]+\)', "experimental features (v$Version)"

    # Update installer download link based on channel
    $installerUrl = switch ($Channel) {
        "alpha"  { "https://github.com/aliacollins/evelens/releases/tag/alpha" }
        "beta"   { "https://github.com/aliacollins/evelens/releases/tag/beta" }
        "stable" { "https://github.com/aliacollins/evelens/releases/latest" }
    }
    $content = $content -replace '\[EveLens Installer\]\(https://github\.com/aliacollins/evelens/releases/[^)]+\)', "[EveLens Installer]($installerUrl)"

    # Update "you are here" marker in Update Channels table
    # First, remove existing marker and bold from all channel names
    $content = $content -replace '\s*\(you are here\)', ''
    $content = $content -replace '\| \*\*(Stable)\*\* \|', '| Stable |'
    $content = $content -replace '\| \*\*(Beta)\*\* \|', '| Beta |'
    $content = $content -replace '\| \*\*(Alpha)\*\* \|', '| Alpha |'

    # Bold the active channel and add "you are here" marker
    $activeChannel = switch ($Channel) {
        "alpha"  { "Alpha" }
        "beta"   { "Beta" }
        "stable" { "Stable" }
    }
    $replacement = "| **$activeChannel** | `$1(you are here) |"
    $content = $content -replace "\| $activeChannel \| ([^|]+?)\s*\|", $replacement

    if (-not $DryRun) {
        [IO.File]::WriteAllText($file, $content, [Text.UTF8Encoding]::new($false))
    }
    Write-Success "README.md version updated"
}

# ============================================================================
# PROMOTION
# ============================================================================

function Invoke-Promote {
    $source = (Invoke-CheckedGit branch --show-current)
    if (!$source) { throw 'Switch to the branch you intend to promote.' }
    $sourceTip = Assert-SourceCommit
    Assert-EveLensOrigin
    $target = if ($Channel -eq 'stable') { 'main' } else { $Channel }
    if ($Channel -eq 'beta' -and $source -cnotin 'alpha','beta') { throw 'Promote to beta from alpha or beta.' }
    if ($Channel -eq 'stable' -and $source -cnotin 'beta','main') { throw 'Promote to stable from beta or main.' }
    if (!$Message) {
        if ($Channel -ne 'stable') { throw 'Provide a message for alpha or beta.' }
        $Message = 'Production release'
    }

    # A failed fetch must never select a stale branch or an identically named tag.
    Invoke-CheckedGit fetch --no-tags origin "refs/heads/${target}:refs/remotes/origin/${target}"
    $base = Invoke-CheckedGit rev-parse --verify "refs/remotes/origin/$target"
    Assert-ChannelTip $target $base
    if ($source -cin 'alpha','beta','main') { Assert-ChannelTip $source $sourceTip }
    $next = if ($Version) { $Version } else { Get-NextVersion (Get-CurrentVersion) $Channel }
    Assert-ChannelVersion $Channel $next
    if ($Channel -ne 'alpha') { Assert-TagAvailable "v$next" }

    # The old alpha-only README sections belonged to retired release scripts.
    # The live release notes come from the tracked changelog.
    if (!(Select-String -LiteralPath 'README.md' -Pattern "^## What's New in \d+\.\d+\.\d+" -Quiet) -or
        !(Select-String -LiteralPath 'CHANGELOG.md' -Pattern '^## \[Unreleased\]' -Quiet)) {
        throw 'Missing release documentation in README.md or CHANGELOG.md.'
    }
    Write-Step "$source at $sourceTip -> $target at $base ($next)"
    $topic = "promote/$Channel-$(Get-Date -Format yyyyMMdd-HHmmss)-$($sourceTip.Substring(0,8))"
    $title = if ($Channel -eq 'stable') { "Release v$next" } else { "$Channel ${next}: $Message" }
    $workspace = New-VerificationDirectory
    try {
        if ($DryRun) {
            Invoke-VerifiedCandidate -Commit $sourceTip -Workspace $workspace
            Write-Info "Preview only. The actual promotion will test the final merge and version stamp again."
            return
        }
        # Never reset an existing branch. Conflicts must be resolved and reviewed on
        # the source branch, not by a blanket source-wins merge.
        Invoke-CheckedGit switch --no-track -c $topic $base
        try {
            if ($base -ne $sourceTip) {
                try {
                    Invoke-CheckedGit merge --no-ff -m "Merge $source into $target" $sourceTip
                } catch {
                    if (Test-Path -LiteralPath (Invoke-CheckedGit rev-parse --git-path MERGE_HEAD)) {
                        Invoke-CheckedGit merge --abort
                    }
                    throw
                }
            }
            Invoke-CheckedGit merge-base --is-ancestor $sourceTip HEAD
            Update-SharedAssemblyInfo $next $Channel
            Update-Changelog $next $Message $Channel
            Update-PatchXml $next $Channel $Message
            Update-ReadmeVersion $next $Channel
            Invoke-CheckedGit add -u -- SharedAssemblyInfo.cs CHANGELOG.md README.md updates
            Invoke-CheckedGit commit -m $title
            $tested = Assert-SourceCommit
            Invoke-VerifiedCandidate -Commit $tested -Workspace $workspace
            if ((Get-EveLensVersion) -cne $next) { throw 'Version stamp mismatch.' }
        } finally {
            # Preserve any failed edits for inspection. Do not discard a user's changes.
            if (!(Invoke-CheckedGit status --porcelain --untracked-files=no)) {
                Invoke-CheckedGit switch $source
            } else {
                Write-Warning "Changes were left on $topic. Nothing was pushed."
            }
        }

        $null = Assert-SourceCommit $sourceTip
        Assert-ChannelTip $target $base
        if ($source -cnotin 'main','alpha','beta') {
            Invoke-CheckedGit push origin "${sourceTip}:refs/heads/$source"
        }
        Invoke-CheckedGit push origin "${tested}:refs/heads/$topic"
        $url = Invoke-CheckedGh pr create --repo $script:ReleaseRepo --base $target --head $topic --title $title --body "Tested commit $tested. $Message"
        $pr = Invoke-CheckedGh pr view $url --repo $script:ReleaseRepo --json 'baseRefOid,headRefOid,baseRefName,isCrossRepository' | ConvertFrom-Json
        if ($pr.isCrossRepository -ne $false -or $pr.headRefOid -cne $tested -or
            $pr.baseRefOid -cne $base -or $pr.baseRefName -cne $target) { throw "PR changed. Review $url." }
        Invoke-CheckedGh pr merge $url --repo $script:ReleaseRepo --merge --match-head-commit $tested
        Invoke-CheckedGit fetch --no-tags origin "refs/heads/${target}:refs/remotes/origin/${target}"
        $result = Invoke-CheckedGit rev-parse --verify "refs/remotes/origin/$target"
        Invoke-CheckedGit merge-base --is-ancestor $tested $result
        if ((Invoke-CheckedGit rev-parse "$result^{tree}") -cne (Invoke-CheckedGit rev-parse "$tested^{tree}")) {
            throw 'The merged tree differs from the tested tree. Stop before publishing.'
        }
        if ($source -ceq $target) { Invoke-CheckedGit merge --ff-only $result }
        # Delete only this temporary branch, and only if it still names the tested commit.
        Invoke-CheckedGit update-ref -d "refs/heads/$topic" $tested
        if (Invoke-CheckedGit ls-remote --heads origin "refs/heads/$topic") {
            Invoke-CheckedGit push "--force-with-lease=refs/heads/${topic}:$tested" origin ":refs/heads/$topic"
        }
        Write-Success "Promoted $next to $target. Run scripts/release.ps1 from the updated channel branch to package it."
    } finally {
        Remove-VerificationDirectory $workspace
    }
}

Push-Location -LiteralPath $RepoRoot
try { Invoke-Promote } finally { Pop-Location }
