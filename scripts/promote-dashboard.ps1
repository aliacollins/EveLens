<#
.SYNOPSIS
    Interactive promotion dashboard with local HTTP server.

.DESCRIPTION
    Launches a local web server (localhost:5050) serving an interactive
    dashboard. The browser sends commands via fetch(), the server executes
    them (build, test, git, changelog), and returns results in real-time.

.PARAMETER Channel
    Target channel: alpha, beta, or stable.

.PARAMETER Port
    Local server port (default: 5050).

.EXAMPLE
    .\scripts\promote-dashboard.ps1 alpha
    .\scripts\promote-dashboard.ps1 beta -Port 8080
#>

[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [ValidateSet("alpha", "beta", "stable")]
    [string]$Channel = "alpha",

    [int]$Port = 5050
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$RepoUrl = "https://github.com/aliacollins/evelens"

Set-Location -LiteralPath $RepoRoot
. (Join-Path $PSScriptRoot 'release-checks.ps1')
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$dashboardId = [guid]::NewGuid().ToString('N')
$script:dashboardBuild = $null

# ── Gather static info ──
$currentBranch = git branch --show-current
$lastCommit = git log --oneline -1
$versionLine = Select-String -Path "SharedAssemblyInfo.cs" -Pattern 'AssemblyInformationalVersion\("([^"]+)"\)'
$currentVersion = if ($versionLine.Matches.Groups.Count -gt 1) { $versionLine.Matches.Groups[1].Value } else { "unknown" }

$sourceBranch = switch ($Channel) { "alpha" { $currentBranch } "beta" { "alpha" } "stable" { "beta" } }
$targetBranch = switch ($Channel) { "alpha" { "alpha" } "beta" { "beta" } "stable" { "main" } }

# ── Read HTML template ──
$html = Get-Content "$RepoRoot/scripts/templates/promote-dashboard.html" -Raw

# Inject static config into HTML
$configJson = @{
    channel = $Channel
    sourceBranch = $sourceBranch
    targetBranch = $targetBranch
    currentVersion = $currentVersion
    currentBranch = $currentBranch
    lastCommit = $lastCommit
    repoUrl = $RepoUrl
    port = $Port
    session = $dashboardId
    prUrl = "$RepoUrl/compare/$targetBranch...$sourceBranch"
} | ConvertTo-Json -Compress

$html = $html.Replace('__CONFIG__', $configJson.Replace('<', '\u003c').Replace('>', '\u003e').Replace('&', '\u0026'))

# ── API Handlers ──
function Handle-Api($path) {
    switch ($path) {
        "/api/status" {
            $uncommitted = Invoke-CheckedGit status --short
            $hasUncommitted = ($uncommitted | Where-Object { $_ -ne "" } | Measure-Object).Count -gt 0
            return @{ pass = (-not $hasUncommitted); detail = if ($hasUncommitted) { ($uncommitted | Select-Object -First 5) -join "; " } else { "Working tree clean" } } | ConvertTo-Json
        }

        "/api/build" {
            $script:dashboardBuild = $null
            $commit = Assert-SourceCommit
            $script:ReleaseDotNet = Get-ReleaseSdk
            $env:DOTNET_ROOT = Split-Path -Parent $script:ReleaseDotNet
            $env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
            Invoke-LockedRestore EveLens.sln | Out-Host
            Invoke-DependencyAudit
            Invoke-ReleaseDotNet build EveLens.sln -c Debug --no-restore --verbosity quiet | Out-Host
            $script:dashboardBuild = Assert-SourceCommit $commit
            return @{ pass = $true; detail = 'Build and dependency audit passed' } | ConvertTo-Json
        }
        "/api/tests" {
            if (!$script:dashboardBuild) { throw 'A successful build is required first.' }
            $null = Assert-SourceCommit $script:dashboardBuild
            $results = New-VerificationDirectory
            try {
                $count = Invoke-FullTestRun $results
                $null = Assert-SourceCommit $script:dashboardBuild
                return @{ pass = $true; detail = "$count tests passed"; count = $count } | ConvertTo-Json
            } finally {
                Remove-VerificationDirectory $results
            }
        }
        "/api/changelog" {
            $content = Get-Content "CHANGELOG.md" -Raw
            $m = [regex]::Match($content, '(?s)## \[Unreleased\]\s*\n(.*?)(?=\n## \[)')
            $unreleased = if ($m.Success) { $m.Groups[1].Value.Trim() } else { "" }
            return @{ content = $unreleased; hasEntries = ($unreleased.Length -gt 10) } | ConvertTo-Json -Depth 2
        }
        "/api/dangerous" {
            $files = @()
            $changed = Invoke-CheckedGit diff "refs/heads/$targetBranch...refs/heads/$sourceBranch" --name-only --
            foreach ($f in $changed) {
                if ($f -match "ESIKey\.cs") { $files += @{ file = "ESIKey.cs"; level = "BLOCK"; reason = "Never modify deserialization" } }
                if ($f -match "EveLensClient\.cs") { $files += @{ file = "EveLensClient.cs"; level = "WARN"; reason = "Frozen god object" } }
            }
            return @{ pass = ($files.Count -eq 0); files = $files } | ConvertTo-Json -Depth 3
        }
        "/api/diff" {
            $stat = Invoke-CheckedGit diff "refs/heads/$targetBranch...refs/heads/$sourceBranch" --stat --
            return @{ files = [Math]::Max(0, @($stat).Count - 1); summary = if ($stat) { @($stat)[-1] } else { "No changes" } } | ConvertTo-Json
        }
        default {
            return '{"error": "Unknown endpoint"}'
        }
    }
}

# ── HTTP Server ──
$listener = New-Object System.Net.HttpListener
$listener.Prefixes.Add("http://localhost:${Port}/")
$listener.Start()

Write-Host ""
Write-Host "============================================" -ForegroundColor Cyan
Write-Host "  EveLens Promotion Dashboard" -ForegroundColor Cyan
Write-Host "  http://localhost:${Port}" -ForegroundColor White
Write-Host "  Channel: $Channel ($sourceBranch -> $targetBranch)" -ForegroundColor Gray
Write-Host "  Press Ctrl+C to stop" -ForegroundColor Gray
Write-Host "============================================" -ForegroundColor Cyan
Write-Host ""

Start-Process "http://localhost:${Port}"

try {
    while ($listener.IsListening) {
        $context = $listener.GetContext()
        $request = $context.Request
        $response = $context.Response

        $path = $request.Url.LocalPath

        $response.Headers.Add("X-Frame-Options", "DENY")
        $response.Headers.Add("Cache-Control", "no-store")
        if ($request.UserHostName -ne "localhost:${Port}") {
            $response.StatusCode = 403
        }
        elseif ($path -eq "/" -or $path -eq "/index.html") {
            # Serve dashboard HTML
            $buffer = [System.Text.Encoding]::UTF8.GetBytes($html)
            $response.ContentType = "text/html; charset=utf-8"
            $response.ContentLength64 = $buffer.Length
            $response.OutputStream.Write($buffer, 0, $buffer.Length)
        }
        elseif ($path.StartsWith("/api/")) {
            # API endpoint
            Write-Host "  API: $path" -ForegroundColor DarkGray
            if ($request.HttpMethod -ne 'POST' -or $request.Headers['Origin'] -cne "http://localhost:${Port}" -or
                $request.Headers['X-EveLens-Session'] -cne $dashboardId) {
                $response.StatusCode = 403
                $response.Close()
                continue
            }
            try {
                $result = Handle-Api $path
            } catch {
                $result = @{ pass = $false; detail = $_.Exception.Message } | ConvertTo-Json
            }
            $buffer = [System.Text.Encoding]::UTF8.GetBytes($result)
            $response.ContentType = "application/json; charset=utf-8"
            $response.ContentLength64 = $buffer.Length
            $response.OutputStream.Write($buffer, 0, $buffer.Length)
        }
        else {
            $response.StatusCode = 404
            $buffer = [System.Text.Encoding]::UTF8.GetBytes("Not found")
            $response.ContentLength64 = $buffer.Length
            $response.OutputStream.Write($buffer, 0, $buffer.Length)
        }

        $response.Close()
    }
}
finally {
    $listener.Stop()
    Write-Host "Server stopped." -ForegroundColor Yellow
}
