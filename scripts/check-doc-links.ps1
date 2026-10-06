# check-doc-links.ps1
# Verifies that relative links in tracked Markdown documents resolve to files
# in this repository. Catches the doc-rot class of failures: documents moving
# between docs/ and docs/archive/, renamed scripts, deleted sources.
#
# For every [text](target) link outside fenced code blocks:
#   - absolute targets (http/https/mailto) and empty targets are skipped;
#   - the #fragment is stripped (anchors are NOT validated — GitHub's CJK /
#     emoji heading-slug rules are out of scope for this gate);
#   - the remaining path must exist, resolved relative to the linking file.
#
# Usage:
#   pwsh -NoProfile -File scripts/check-doc-links.ps1
#
# Exit codes:
#   0  all relative links resolve
#   1  broken link found / not inside a git repository

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
# This script lives in <repo>/scripts/, so one level up is the repo root.
$repoRoot = Resolve-Path (Join-Path $scriptDir '..')

# git emits UTF-8; without this, pwsh decodes native output with the console
# codepage (e.g. GB2312) and non-ASCII tracked paths become mojibake that then
# fails Test-Path even though the file exists.
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

Push-Location $repoRoot
try {
    # core.quotepath=off keeps non-ASCII file names (docs/使用指南.md) readable.
    $files = @(git -c core.quotepath=off ls-files -- '*.md')
    if ($LASTEXITCODE -ne 0) { throw "git ls-files failed (exit $LASTEXITCODE); run inside a git working tree." }
}
finally { Pop-Location }

$broken = [System.Collections.Generic.List[string]]::new()
$checked = 0

foreach ($file in $files) {
    $fullPath = Join-Path $repoRoot $file
    $dir = Split-Path -Parent $fullPath
    $inFence = $false
    foreach ($line in (Get-Content -LiteralPath $fullPath)) {
        if ($line -match '^\s*```') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }

        foreach ($m in [regex]::Matches($line, '\[[^\]]*\]\(([^)\s]+)\)')) {
            $target = $m.Groups[1].Value
            if ($target -match '^(https?:|mailto:)' -or $target -eq '') { continue }

            $path = $target -replace '#.*$', ''
            if ($path -eq '') { continue } # same-page anchor

            $checked++
            $candidate = Join-Path $dir $path
            if (-not (Test-Path -LiteralPath $candidate)) {
                $broken.Add("$file -> $target")
            }
        }
    }
}

if ($broken.Count -gt 0) {
    Write-Host 'Broken relative links found (fix the target or the link):' -ForegroundColor Red
    $broken | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
    exit 1
}
Write-Host "doc links OK: $checked relative link(s) across $($files.Count) tracked .md file(s) resolve" -ForegroundColor Green
exit 0
