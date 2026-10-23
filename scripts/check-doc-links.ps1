# check-doc-links.ps1
# Verifies Markdown hygiene for documents that are (or are about to be) committed:
#   1. every relative [text](target) link resolves to a file in this repository;
#   2. every #fragment resolves to a heading anchor or an explicit HTML id/name;
#   3. fenced code blocks are balanced;
#   4. each document has exactly one H1 and heading levels never skip a level.
#
# Anchors follow GitHub's slug rules: heading text is lowercased, inline Markdown
# is stripped, characters other than letters / digits / spaces / '-' / '_' are
# removed, and spaces become '-'. Duplicate headings get '-1', '-2', … suffixes.
# `{#id}` (Pandoc / kramdown) is NOT a GitHub anchor and is therefore reported.
#
# Files = tracked Markdown + untracked Markdown that would be committed
# (`git ls-files --cached --others --exclude-standard`), so a new doc is checked
# before `git add`. In CI a clean checkout makes the two sets identical.
#
# Usage:
#   pwsh -NoProfile -File scripts/check-doc-links.ps1
#
# Exit codes:
#   0  all links, anchors, and code fences are valid
#   1  broken link / broken anchor / unbalanced fence / not a git working tree

[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
# This script lives in <repo>/scripts/, so one level up is the repo root.
$repoRoot = Resolve-Path (Join-Path $scriptDir '..')

# git emits UTF-8; without this, pwsh decodes native output with the console
# codepage (e.g., GB2312) and non-ASCII tracked paths become mojibake that then
# fails Test-Path even though the file exists.
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

function ConvertTo-GitHubAnchor([string]$text) {
    # [label](url) -> label (also handles images: ![alt](src) -> alt)
    $t = [regex]::Replace($text, '!?\[([^\]]*)\]\([^)]*\)', '$1')
    $t = $t -replace '`', ''
    $t = [regex]::Replace($t, '<[^>]+>', '')
    $t = $t -replace '[*_~]', ''
    $t = $t.ToLowerInvariant()
    $t = [regex]::Replace($t, '[^\p{L}\p{Nd}\-_ ]', '')
    return $t.Replace(' ', '-')
}

Push-Location $repoRoot
try {
    # core.quotepath=off keeps non-ASCII file names (docs/使用指南.md) readable.
    $files = @(git -c core.quotepath=off ls-files --cached --others --exclude-standard -- '*.md')
    if ($LASTEXITCODE -ne 0) { throw "git ls-files failed (exit $LASTEXITCODE); run inside a git working tree." }
}
finally { Pop-Location }

# --- pass 1: per-file headings and explicit anchors --------------------------
$anchors = @{}          # relative path -> HashSet[string] (lowercase)
$unbalanced = [System.Collections.Generic.List[string]]::new()
$structure = [System.Collections.Generic.List[string]]::new()

foreach ($file in $files) {
    $fullPath = Join-Path $repoRoot $file
    $set = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    $anchors[$file] = $set

    $seen = @{}
    $h1Count = 0
    $prevLevel = 0
    $inFence = $false
    foreach ($line in (Get-Content -LiteralPath $fullPath)) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }

        if ($line -match '^(#{1,6})\s+(.*)$') {
            $level = $matches[1].Length
            if ($level -eq 1) { $h1Count++ }
            if ($prevLevel -gt 0 -and $level -gt $prevLevel + 1) {
                $structure.Add("$file -> H$prevLevel 后直接出现 H$level（标题跳级）")
            }
            $prevLevel = $level

            $base = ConvertTo-GitHubAnchor $matches[2]
            if ($seen.ContainsKey($base)) {
                $n = $seen[$base]
                [void]$set.Add("$base-$n")
                $seen[$base] = $n + 1
            }
            else {
                $seen[$base] = 1
            }
            [void]$set.Add($base)
        }

        foreach ($m in [regex]::Matches($line, '\b(?:id|name)\s*=\s*["'']([^"'']+)["'']')) {
            [void]$set.Add($m.Groups[1].Value.ToLowerInvariant())
        }
    }

    if ($inFence) { $unbalanced.Add($file) }
    if ($h1Count -ne 1) { $structure.Add("$file -> 必须且只能有一个 H1（当前 $h1Count 个）") }
}

# --- pass 2: link + anchor validation ---------------------------------------
$brokenLinks = [System.Collections.Generic.List[string]]::new()
$brokenAnchors = [System.Collections.Generic.List[string]]::new()
$linkCount = 0
$anchorCount = 0

foreach ($file in $files) {
    $fullPath = Join-Path $repoRoot $file
    $dir = Split-Path -Parent $fullPath
    $inFence = $false

    foreach ($line in (Get-Content -LiteralPath $fullPath)) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }

        foreach ($m in [regex]::Matches($line, '!?\[[^\]]*\]\(([^)\s]+)\)')) {
            $target = $m.Groups[1].Value
            if ($target -match '^(https?:|mailto:|ftp:|tel:)' -or $target -eq '') { continue }

            $parts = $target.Split('#', 2)
            $pathPart = $parts[0]
            $fragment = if ($parts.Count -gt 1) { $parts[1] } else { '' }

            # Resolve the file the link points at (the current file for pure anchors).
            $targetFile = $file
            if ($pathPart -ne '') {
                $linkCount++
                $pathPart = [System.Uri]::UnescapeDataString($pathPart)
                $candidate = if ($pathPart.StartsWith('/')) {
                    Join-Path $repoRoot $pathPart.TrimStart('/')
                }
                else {
                    Join-Path $dir $pathPart
                }
                if (-not (Test-Path -LiteralPath $candidate)) {
                    $brokenLinks.Add("$file -> $target")
                    continue
                }
                $targetFile = [System.IO.Path]::GetRelativePath($repoRoot, $candidate).Replace('\', '/')
            }
            elseif ($fragment -eq '') {
                continue # [text]() with neither path nor anchor
            }

            if ($fragment -eq '') { continue }
            $anchorCount++

            $expected = $fragment
            try { $expected = [System.Uri]::UnescapeDataString($fragment) } catch { }
            $expected = $expected.ToLowerInvariant()

            if (-not $targetFile.EndsWith('.md', [System.StringComparison]::OrdinalIgnoreCase)) {
                continue # fragments on non-Markdown files are not ours to validate
            }
            if (-not $anchors.ContainsKey($targetFile) -or -not $anchors[$targetFile].Contains($expected)) {
                $brokenAnchors.Add("$file -> $target")
            }
        }
    }
}

$failed = ($brokenLinks.Count + $brokenAnchors.Count + $unbalanced.Count + $structure.Count) -gt 0

if ($brokenLinks.Count -gt 0) {
    Write-Host 'Broken relative links (fix the target or the link):' -ForegroundColor Red
    $brokenLinks | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($brokenAnchors.Count -gt 0) {
    Write-Host 'Broken anchors (no matching heading or HTML id/name):' -ForegroundColor Red
    $brokenAnchors | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($unbalanced.Count -gt 0) {
    Write-Host 'Unbalanced fenced code blocks (missing closing fence):' -ForegroundColor Red
    $unbalanced | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($structure.Count -gt 0) {
    Write-Host 'Document structure problems:' -ForegroundColor Red
    $structure | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}

if ($failed) {
    Write-Host ''
    Write-Host 'Docs check failed. Tips: heading anchors follow GitHub slugs — lowercased,' -ForegroundColor Yellow
    Write-Host "punctuation/emoji removed, spaces -> '-'; '{#id}' is not supported by GitHub." -ForegroundColor Yellow
    exit 1
}

Write-Host "docs OK: $linkCount relative link(s) + $anchorCount anchor(s) across $($files.Count) Markdown file(s)" -ForegroundColor Green
exit 0
