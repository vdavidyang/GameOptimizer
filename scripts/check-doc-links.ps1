# check-doc-links.ps1
# Verifies Markdown hygiene for documents that are (or are about to be) committed:
#   1. every relative [text](target) link resolves to a file in this repository;
#   2. every #fragment resolves to a heading anchor or an explicit HTML id/name;
#   3. fenced code blocks are balanced;
#   4. each document has exactly one H1 and heading levels never skip a level;
#   5. Markdown tables are well formed: every row has the same cell count as the
#      header, and no blank line splits one table into two. (Prose / ASCII art
#      lines that merely start with '|' are ignored unless the next line is a
#      `--- | ---` separator.)
#   6. the three live user-facing docs (README.md, docs/使用指南.md,
#      docs/troubleshooting.md) contain none of the known-stale feature-count
#      phrases (e.g. "四个开关", "三张系统状态卡") — those documents describe
#      the current UI and carry no historical sections, so any hit is drift.
#      The list stays deliberately narrow: only phrases that are stale in every
#      possible context (a bare "三条订阅" is NOT one — it legitimately appears
#      when a sentence counts a subset, e.g. the status page's three
#      subscription cards). Historical documents (dev-spec decision rows, task
#      archives, changelog, historical snapshots) are deliberately NOT scanned: dated
#      records may legitimately use the counts of their time.
#   7. docs/dev-spec.md's current test table matches GameOptimizer.slnx's test
#      projects (each exactly once), and both totals equal the per-suite sum.
#   8. CHANGELOG.md has one [Unreleased] section with unique subsection headings.
#   9. live-document stamp freshness (NON-fatal hint): a document carrying a
#      "最后核对 / 更新于" date stamp older than the file's last git commit gets
#      a hint — content moved after the last verification.
#  10. fenced code blocks in current documents may not reference a
#      scripts/<path> that does not exist in the repository — the gate used to
#      validate links only, and AGENTS.md's scripts listing drifted from the
#      actual directory. Bare listing names without a scripts/ prefix are out of
#      scope because they do not identify a single machine-checkable path.
#  11. open-risk registry IDs are unique: every numeric first-column row in
#      docs/development/open-risks.md (main + accepted tables) is a risk ID.
#      The 2026-12-02 audit found the INS-05 accepted entry reusing "57" —
#      the ID SET-05's atomic-write risk already owned — so the evidence
#      file's #risk-57 anchor silently resolved to the wrong entry.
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
#   0  all links, anchors, code fences, headings, tables, current document facts,
#      and CHANGELOG / open-risk checks are valid
#   1  broken link / broken anchor / unbalanced fence / structure or table problem
#      / stale count phrase in a live user-facing doc / dev-spec total drift /
#      duplicate open-risk ID / not a git working tree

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

function Get-TableCellCount([string]$line) {
    $t = $line.Trim()
    $t = $t -replace '^\|', ''
    $t = $t -replace '\|$', ''
    $count = 1
    for ($i = 0; $i -lt $t.Length; $i++) {
        if ($t[$i] -eq '|' -and ($i -eq 0 -or $t[$i - 1] -ne '\')) { $count++ }
    }
    return $count
}

Push-Location $repoRoot
try {
    # core.quotepath=off keeps non-ASCII file names (docs/使用指南.md) readable.
    # Filter to files present in the working tree: `ls-files --cached` also lists
    # paths deleted but not yet staged, which are not documents to check.
    $files = @(git -c core.quotepath=off ls-files --cached --others --exclude-standard -- '*.md' |
        Where-Object { Test-Path -LiteralPath (Join-Path $repoRoot $_) })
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

# --- pass 3: Markdown table shape -------------------------------------------
$tableProblems = [System.Collections.Generic.List[string]]::new()
$tableCount = 0

foreach ($file in $files) {
    $fullPath = Join-Path $repoRoot $file
    $lines = @(Get-Content -LiteralPath $fullPath)

    # Mark fenced code lines first so tables inside examples are never inspected.
    $isCode = [bool[]]::new($lines.Count)
    $inFence = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\s*(```|~~~)') {
            $isCode[$i] = $true
            $inFence = -not $inFence
            continue
        }
        $isCode[$i] = $inFence
    }

    # A single blank line between two table rows silently splits one table in two,
    # unless the following block starts its own header (row + `--- | ---` separator).
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($isCode[$i] -or $lines[$i] -notmatch '^\s*\|') { continue }
        if ($i + 2 -ge $lines.Count -or $lines[$i + 1].Trim() -ne '' -or
            $isCode[$i + 2] -or $lines[$i + 2] -notmatch '^\s*\|') { continue }

        $nextStartsTable = ($i + 3 -lt $lines.Count -and -not $isCode[$i + 3] -and
            $lines[$i + 3] -match '^\s*\|(\s*:?-{3,}:?\s*\|)+\s*$')
        if (-not $nextStartsTable) {
            $tableProblems.Add("$file -> 第 $($i + 2) 行：表格被空行截断（前后两段会各自成表）")
        }
    }

    # Contiguous rows whose next line is a separator form a real table; validate widths.
    $i = 0
    while ($i -lt $lines.Count) {
        if ($isCode[$i] -or $lines[$i] -notmatch '^\s*\|') { $i++; continue }

        $start = $i
        while ($i -lt $lines.Count -and -not $isCode[$i] -and $lines[$i] -match '^\s*\|') { $i++ }
        $end = $i - 1

        if ($end - $start -lt 1 -or $lines[$start + 1] -notmatch '^\s*\|(\s*:?-{3,}:?\s*\|)+\s*$') {
            # A header row followed directly by data rows is a malformed table:
            # without a separator Markdown renders the block as plain paragraphs.
            # Require a block start (blank / heading before it), at least two rows,
            # and identical cell counts so prose / ASCII art is not misreported.
            if ($end - $start -ge 1 -and
                $lines[$start].Trim() -match '^\|.*\|$' -and
                $lines[$start + 1].Trim() -match '^\|.*\|$' -and
                (Get-TableCellCount $lines[$start]) -ge 2 -and
                (Get-TableCellCount $lines[$start]) -eq (Get-TableCellCount $lines[$start + 1]) -and
                ($start -eq 0 -or $lines[$start - 1].Trim() -eq '' -or $lines[$start - 1] -match '^#{1,6}\s')) {
                $tableProblems.Add("$file -> 第 $($start + 1) 行：疑似表格缺少分隔行（表头后直接是数据行，Markdown 不会渲染为表格）")
            }
            continue # not a table (single '|' line or ASCII art without a separator)
        }

        $tableCount++
        $headerCells = Get-TableCellCount $lines[$start]
        for ($j = $start; $j -le $end; $j++) {
            $cells = Get-TableCellCount $lines[$j]
            if ($cells -ne $headerCells) {
                $tableProblems.Add("$file -> 第 $($j + 1) 行：表格列数 $cells 与表头 $headerCells 不一致")
            }
        }
    }
}

# --- pass 4: stale feature-count / retired-behavior phrases in user docs ------
$staleCountFiles = @('README.md', 'docs/使用指南.md', 'docs/troubleshooting.md')
$staleCountPatterns = @('四个开关', '三张系统状态卡', '三张状态卡', '两条订阅 + 游戏电源计划',
    '第四开关', '第五开关', '拓扑只用于呈现', 'Windows 节能默认值', '待 SYS-01 评审')
$staleCounts = [System.Collections.Generic.List[string]]::new()
foreach ($file in $staleCountFiles) {
    if ($files -notcontains $file) { continue }
    $fullPath = Join-Path $repoRoot $file
    $inFence = $false
    $lineNo = 0
    foreach ($line in (Get-Content -LiteralPath $fullPath)) {
        $lineNo++
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        foreach ($p in $staleCountPatterns) {
            if ($line.Contains($p)) {
                $staleCounts.Add("$file -> 第 $lineNo 行：出现易漂移短语「$p」（该文档只描述当前形态，请对照代码核对最新行为 / 计数）")
            }
        }
    }
}

# --- pass 5: current dev-spec facts vs machine sources -----------------------
$baselineMismatches = [System.Collections.Generic.List[string]]::new()
$devSpecRel = 'docs/dev-spec.md'
if ($files -contains $devSpecRel) {
    # Ignore bold markers so formatting cannot silently disable the check.
    $devSpec = (Get-Content -LiteralPath (Join-Path $repoRoot $devSpecRel) -Raw).Replace('**', '')
    $testSection = [regex]::Match($devSpec, '(?ms)^## 当前测试基线\r?\n(.*?)(?=^#{1,3} |\z)').Groups[1].Value
    [xml]$solution = Get-Content -LiteralPath (Join-Path $repoRoot 'GameOptimizer.slnx') -Raw
    $expectedSuites = @($solution.SelectNodes('//Project') | Where-Object { $_.Path -like 'tests/*.csproj' } |
        ForEach-Object { [System.IO.Path]::GetFileNameWithoutExtension($_.Path) })
    $suiteRows = @([regex]::Matches($testSection, '(?m)^\|\s*\x60?(GameOptimizer\.[^\|]+\.Tests)\x60?\s*\|\s*(\d+)\s*\|'))
    foreach ($suite in $expectedSuites) {
        if (@($suiteRows | Where-Object { $_.Groups[1].Value -eq $suite }).Count -ne 1) {
            $baselineMismatches.Add("$devSpecRel -> 测试项目 $suite 必须恰好出现一次（来源 GameOptimizer.slnx）")
        }
    }
    $suiteSum = 0
    foreach ($row in $suiteRows) {
        $suiteSum += [int]$row.Groups[2].Value
        if ($row.Groups[1].Value -notin $expectedSuites) {
            $baselineMismatches.Add("$devSpecRel -> 测试表含解决方案外项目 $($row.Groups[1].Value)")
        }
    }
    $proseTotals = [regex]::Matches($testSection, '通过\s*\**(\d+)\**\s*项')
    $tableTotals = [regex]::Matches($testSection, '(?m)^\|\s*合计\s*\|\s*(\d+)\s*\|')
    if ($proseTotals.Count -ne 1 -or $tableTotals.Count -ne 1) {
        $baselineMismatches.Add("$devSpecRel -> 当前测试基线必须含一个总数段落和一个表格合计")
    }
    elseif ([int]$proseTotals[0].Groups[1].Value -ne $suiteSum -or [int]$tableTotals[0].Groups[1].Value -ne $suiteSum) {
        $baselineMismatches.Add("$devSpecRel -> 当前测试段落 / 表格总数与套件行合计（$suiteSum）不一致")
    }

}


# --- pass 6c: open-risk registry IDs must be unique ---------------------------
# The 2026-12-02 audit: INS-05's accepted entry was registered as "57" while
# SET-05's atomic-write risk already owned that number, and nothing failed —
# the registry carried two risks under one ID. Every numeric first-column row
# in open-risks.md (main + accepted tables) is a risk ID; the registry is the
# single live risk index and there is no separate evidence-anchor document.
$riskIdProblems = [System.Collections.Generic.List[string]]::new()
$riskRegistryPath = Join-Path $repoRoot 'docs/development/open-risks.md'
if (Test-Path -LiteralPath $riskRegistryPath) {
    $riskIds = foreach ($line in (Get-Content -LiteralPath $riskRegistryPath)) {
        if ($line -match '^\|\s*(\d+)\s*\|') { $Matches[1] }
    }
    foreach ($dupe in ($riskIds | Group-Object | Where-Object Count -gt 1)) {
        $riskIdProblems.Add("docs/development/open-risks.md -> 风险编号重复：$($dupe.Name)（$($dupe.Count) 条）；开放风险编号必须全表唯一（主表与已接受表合计）")
    }
}

# --- pass 6b: fenced code blocks referencing scripts/ paths must exist --------
# DOC-07 (2026-11-24): the gate validated relative links but not the paths
# inside fenced code blocks — AGENTS.md's scripts listing drifted from the
# actual scripts/ directory. Live documents only: historical-docs/,
# historical-records/, docs/vm-acceptance-*.md and CHANGELOG.md are
# frozen history whose 2026-10-era references to deleted legacy scripts are
# deliberately kept verbatim. Bare listing names without a scripts/ prefix
# (e.g. the AGENTS.md layout tree) stay outside this probe: a mixed
# file/directory list has no single machine-checkable shape, and adding one
# would trade a real drift signal for guesswork (DOC-07's evaluated residual
# gap, recorded in the task archive).
$scriptPathFiles = @($files | Where-Object {
    $_ -notmatch '^historical-docs/' -and
    $_ -notmatch '^historical-records/' -and
    $_ -notmatch '^docs/vm-acceptance-' -and
    $_ -notmatch '^CHANGELOG\.md$'
})
$missingScriptPaths = [System.Collections.Generic.List[string]]::new()
$scriptPathRefCount = 0
foreach ($file in $scriptPathFiles) {
    $fullPath = Join-Path $repoRoot $file
    $inFence = $false
    foreach ($line in (Get-Content -LiteralPath $fullPath)) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if (-not $inFence) { continue }
        foreach ($match in [regex]::Matches($line, 'scripts/[A-Za-z0-9_\-][A-Za-z0-9_./\-]*')) {
            $scriptPathRefCount++
            $candidate = $match.Value.TrimEnd('/')
            if (-not (Test-Path -LiteralPath (Join-Path $repoRoot $candidate))) {
                $missingScriptPaths.Add("$file -> $($match.Value)（代码块内引用的 scripts 路径不存在）")
            }
        }
    }
}

$failed = ($brokenLinks.Count + $brokenAnchors.Count + $unbalanced.Count + $structure.Count + $tableProblems.Count + $staleCounts.Count + $baselineMismatches.Count + $missingScriptPaths.Count + $riskIdProblems.Count) -gt 0

# --- pass 7: AGENTS.md size hint (warning only, never fails the gate) ---------
# DOC-04 (2026-11-08) kept the "AGENTS.md vs specialized docs" residual
# duplication with re-trigger criterion ② "significant re-growth". The size
# baseline and threshold live in dev-spec's decision index row; this probe
# only surfaces the hint — whether the criterion has fired stays a human call.
$agentsSizeHintLimit = 50000
$agentsPath = Join-Path $repoRoot 'AGENTS.md'
if (Test-Path -LiteralPath $agentsPath) {
    $agentsSize = (Get-Item -LiteralPath $agentsPath).Length
    if ($agentsSize -gt $agentsSizeHintLimit) {
        Write-Host ''
        Write-Host ("hint: AGENTS.md is {0} bytes, over the {1}-byte review hint — DOC-04 re-trigger criterion ② ('significant re-growth') is approaching; baseline recorded in docs/dev-spec.md decision index." -f $agentsSize, $agentsSizeHintLimit) -ForegroundColor Yellow
    }
}

# --- pass 8: live-document stamp freshness (warning only, never fails) ---------
# The "最后核对 / 更新于" stamps are the maintainer's "verified against the code
# on this date" markers. A stamp older than the file's last commit means the
# content moved after the last verification — the drift class the 2026-11-22
# audit found (close-out commits updating content without refreshing stamps).
# All current Markdown files are subject to the date-stamp hint.
$stampHintFiles = @($files)
$stampHints = [System.Collections.Generic.List[string]]::new()
foreach ($file in $stampHintFiles) {
    $fullPath = Join-Path $repoRoot $file
    $stampDate = $null
    $inFence = $false
    foreach ($line in (Get-Content -LiteralPath $fullPath)) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        if ($null -eq $stampDate -and $line -match '(?:最后核对|更新于)[:：]?\s*(\d{4}-\d{2}-\d{2})') {
            $stampDate = $Matches[1]
        }
    }
    if ($null -eq $stampDate) { continue }
    # -C $repoRoot: the script may be invoked from any working directory; git
    # must resolve the relative tracked path against the repo root, not the CWD.
    $lastCommit = git -C $repoRoot -c core.quotepath=off log -1 --format=%cs -- $file 2>$null
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace("$lastCommit")) { continue }
    $lastCommit = ("$lastCommit".Trim() -split "`n")[0].Trim()
    if ($stampDate -lt $lastCommit) {
        $stampHints.Add($file)
    }
}
if ($stampHints.Count -gt 0) {
    Write-Host ''
    foreach ($hintFile in $stampHints) {
        Write-Host ("hint: {0} — 最后核对/更新于 stamp is older than the file's last commit; refresh the stamp or re-verify the content (non-fatal)." -f $hintFile) -ForegroundColor Yellow
    }
}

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
if ($tableProblems.Count -gt 0) {
    Write-Host 'Markdown table problems:' -ForegroundColor Red
    $tableProblems | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($staleCounts.Count -gt 0) {
    Write-Host 'Stale feature-count phrases in live user-facing docs:' -ForegroundColor Red
    $staleCounts | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($baselineMismatches.Count -gt 0) {
    Write-Host 'dev-spec baseline fact mismatches:' -ForegroundColor Red
    $baselineMismatches | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($riskIdProblems.Count -gt 0) {
    Write-Host 'Open-risk registry problems:' -ForegroundColor Red
    $riskIdProblems | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}
if ($missingScriptPaths.Count -gt 0) {
    Write-Host 'Missing scripts/ paths referenced inside fenced code blocks (live docs):' -ForegroundColor Red
    $missingScriptPaths | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}

if ($failed) {
    Write-Host ''
    Write-Host 'Docs check failed. Tips: heading anchors follow GitHub slugs — lowercased,' -ForegroundColor Yellow
    Write-Host "punctuation/emoji removed, spaces -> '-'; '{#id}' is not supported by GitHub." -ForegroundColor Yellow
    exit 1
}

Write-Host "docs OK: $linkCount relative link(s) + $anchorCount anchor(s) + $tableCount table(s) + $scriptPathRefCount fenced scripts-path reference(s) across $($files.Count) Markdown file(s); current document facts, CHANGELOG and open-risk IDs OK" -ForegroundColor Green
exit 0
