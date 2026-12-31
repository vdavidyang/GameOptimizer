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
#      subscription cards). CHANGELOG.md is deliberately NOT scanned: dated
#      release entries may legitimately use the counts of their time.
#      AGENTS.md's 4096-byte budget, allowed headings and the agent rule-file
#      inventory are enforced separately by scripts/check-agent-text.ps1.
#   7. docs/dev-spec.md's "## 当前测试基线" table lists GameOptimizer.slnx's test
#      projects (each exactly once, none extra) with non-negative integer count
#      cells. Hand-typed pass counts and totals are an informational baseline,
#      NOT checked against source or summed across rows (running tests inside a
#      doc check would be circular, and byte-exact count sync on every test
#      addition was brittle governance).
#   8. CHANGELOG.md has one [Unreleased] section with unique subsection headings.
#   9. live-document stamp freshness (NON-fatal hint): a document carrying a
#      "最后核对 / 更新于" date stamp older than the file's last git commit gets
#      a hint — content moved after the last verification.
#  10. fenced code blocks in live documents (excluding CHANGELOG.md) may not
#      reference a scripts/<path> that does not exist in the repository. Bare
#      listing names without a scripts/ prefix are out of scope because they do
#      not identify a single machine-checkable path.
#  11. open-risk registry IDs are unique: every numeric first-column row in
#      docs/development/open-risks.md (main + accepted tables) is a risk ID;
#      duplicate IDs break cross-document numeric references.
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
#   0  all links, anchors, code fences, headings, tables, dev-spec suite table shape,
#      and CHANGELOG / open-risk checks are valid (or -SelfTest passed)
#   1  broken link / broken anchor / unbalanced fence / structure or table problem
#      / stale count phrase in a live user-facing doc / dev-spec suite row drift /
#      duplicate open-risk ID / malformed CHANGELOG [Unreleased] section / not a git working tree

[CmdletBinding()]
param(
    [switch]$SelfTest
)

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

function Get-DevSpecBaselineProblems([string]$DevSpecRaw, [string[]]$ExpectedSuites, [string]$SourceLabel = 'docs/dev-spec.md') {
    $problems = [System.Collections.Generic.List[string]]::new()
    # Ignore bold markers so formatting cannot silently disable the check.
    $devSpec = $DevSpecRaw.Replace('**', '')
    $match = [regex]::Match($devSpec, '(?ms)^## 当前测试基线\r?\n(.*?)(?=^#{1,3} |\z)')
    if (-not $match.Success) {
        $problems.Add("$SourceLabel -> 缺少 '## 当前测试基线' 小节")
        return $problems.ToArray()
    }
    $testSection = $match.Groups[1].Value
    $foundSuites = @()
    foreach ($line in ($testSection -split "`r?`n")) {
        if ($line -notmatch '^\|\s*\x60?GameOptimizer\.') { continue }
        $row = [regex]::Match($line, '^\|\s*\x60?(GameOptimizer\.[^\|\x60]+?\.Tests)\x60?\s*\|\s*(\d+)\s*\|')
        if (-not $row.Success) {
            $problems.Add("$SourceLabel -> 测试基线行格式无效（第二列须为非负整数通过数）：$($line.Trim())")
            continue
        }
        $foundSuites += $row.Groups[1].Value
    }
    foreach ($suite in $ExpectedSuites) {
        if (@($foundSuites | Where-Object { $_ -eq $suite }).Count -ne 1) {
            $problems.Add("$SourceLabel -> 测试项目 $suite 必须恰好出现一次（来源 GameOptimizer.slnx）")
        }
    }
    foreach ($found in $foundSuites) {
        if ($found -notin $ExpectedSuites) {
            $problems.Add("$SourceLabel -> 测试表含解决方案外项目 $found")
        }
    }
    return $problems.ToArray()
}

if ($SelfTest) {
    $suites = @('GameOptimizer.Core.Tests', 'GameOptimizer.App.Tests')
    $validDoc = @'
# Fixture

## 当前测试基线

段落里的人工计数（通过 **9999** 项）故意与表格不等，门禁不再核对实测总数或合计。

| 测试项目 | 通过 | 说明 |
| --- | ---: | --- |
| GameOptimizer.Core.Tests | 10 | x |
| GameOptimizer.App.Tests | 20 | y |
| 合计 | 1 | 不再核对合计 |

## 下一节
'@
    $p0 = @(Get-DevSpecBaselineProblems $validDoc $suites 'fixture.md')
    if ($p0.Count -ne 0) { throw "SelfTest: valid baseline table rejected: $($p0 -join '; ')" }

    $missing = $validDoc -replace '(?m)^\| GameOptimizer\.App\.Tests \|.*\r?\n', ''
    if (@(Get-DevSpecBaselineProblems $missing $suites 'fixture.md').Count -eq 0) { throw 'SelfTest: missing suite row was accepted' }

    $duplicate = $validDoc -replace '(?m)^(\| GameOptimizer\.App\.Tests \|.*)$', "`$1`n`$1"
    if (@(Get-DevSpecBaselineProblems $duplicate $suites 'fixture.md').Count -eq 0) { throw 'SelfTest: duplicate suite row was accepted' }

    $extra = $validDoc -replace '(\| GameOptimizer\.App\.Tests \| 20 \| y \|)', "`$1`n| GameOptimizer.Extra.Tests | 5 | z |"
    if (@(Get-DevSpecBaselineProblems $extra $suites 'fixture.md').Count -eq 0) { throw 'SelfTest: solution-external suite row was accepted' }

    $nonInt = $validDoc -replace '(\| GameOptimizer\.Core\.Tests \|) 10', '$1 —'
    if (@(Get-DevSpecBaselineProblems $nonInt $suites 'fixture.md').Count -eq 0) { throw 'SelfTest: non-integer count cell was accepted' }

    if (@(Get-DevSpecBaselineProblems '# No baseline section' $suites 'fixture.md').Count -eq 0) { throw 'SelfTest: missing baseline section was accepted' }

    Write-Host 'check-doc-links self-test passed (pass 5 suite-set parity + integer cells; totals not gated).'
    exit 0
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
    '第四开关', '第五开关', '拓扑只用于呈现', 'Windows 节能默认值', '待 SYS-01 验证')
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

# --- pass 5: current dev-spec suite table shape vs GameOptimizer.slnx ---------
$baselineMismatches = [System.Collections.Generic.List[string]]::new()
$devSpecRel = 'docs/dev-spec.md'
if ($files -contains $devSpecRel) {
    $devSpecRaw = Get-Content -LiteralPath (Join-Path $repoRoot $devSpecRel) -Raw
    [xml]$solution = Get-Content -LiteralPath (Join-Path $repoRoot 'GameOptimizer.slnx') -Raw
    $expectedSuites = @($solution.SelectNodes('//Project') | Where-Object { $_.Path -like 'tests/*.csproj' } |
        ForEach-Object { [System.IO.Path]::GetFileNameWithoutExtension($_.Path) })
    foreach ($problem in @(Get-DevSpecBaselineProblems $devSpecRaw $expectedSuites $devSpecRel)) {
        $baselineMismatches.Add($problem)
    }
}


# --- pass 6: open-risk registry IDs must be unique ---------------------------
# Every numeric first-column row in open-risks.md (main + accepted tables) is a
# risk ID; the registry is the single live risk index.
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

# --- pass 7: fenced code blocks referencing scripts/ paths must exist --------
# Exclude CHANGELOG.md only: dated release entries may reference scripts that
# have since been removed or renamed. All other live docs must resolve.
$scriptPathFiles = @($files | Where-Object { $_ -ne 'CHANGELOG.md' })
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

# --- pass 8: CHANGELOG.md [Unreleased] structure -----------------------------
# Exactly one "## [Unreleased]" heading (outside fenced code blocks), and its
# "### ..." subsection headings must be unique within that section.
$changelogProblems = [System.Collections.Generic.List[string]]::new()
$changelogRel = 'CHANGELOG.md'
if ($files -contains $changelogRel) {
    $inFence = $false
    $unreleasedCount = 0
    $inUnreleased = $false
    $subsections = @{}
    foreach ($line in (Get-Content -LiteralPath (Join-Path $repoRoot $changelogRel))) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        if ($line -match '^## \[Unreleased\]\s*$') {
            $unreleasedCount++
            $inUnreleased = $true
            continue
        }
        if ($line -match '^##\s+') {
            $inUnreleased = $false
        }
        if ($inUnreleased -and $line -match '^###\s+(.+?)\s*$') {
            $sub = $Matches[1].Trim().ToLowerInvariant()
            if ($subsections.ContainsKey($sub)) {
                $changelogProblems.Add("$changelogRel -> [Unreleased] 下 ### 小节标题重复：$($Matches[1].Trim())")
            }
            else {
                $subsections[$sub] = $true
            }
        }
    }
    if ($unreleasedCount -ne 1) {
        $changelogProblems.Add("$changelogRel -> 必须且只能有一个 ## [Unreleased] 标题（当前 $unreleasedCount 个）")
    }
}

# --- pass 9: live-document stamp freshness (warning only, never fails) ---------
# The "最后核对 / 更新于" stamps are the maintainer's "verified against the code
# on this date" markers. A stamp older than the file's last commit means the
# content moved after the last verification.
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
if ($changelogProblems.Count -gt 0) {
    Write-Host 'CHANGELOG [Unreleased] structure problems:' -ForegroundColor Red
    $changelogProblems | Sort-Object | ForEach-Object { Write-Host "  $_" -ForegroundColor Red }
}

$failed = ($brokenLinks.Count + $brokenAnchors.Count + $unbalanced.Count + $structure.Count + $tableProblems.Count + $staleCounts.Count + $baselineMismatches.Count + $missingScriptPaths.Count + $riskIdProblems.Count + $changelogProblems.Count) -gt 0
if ($failed) {
    Write-Host ''
    Write-Host 'Docs check failed. Tips: heading anchors follow GitHub slugs — lowercased,' -ForegroundColor Yellow
    Write-Host "punctuation/emoji removed, spaces -> '-'; '{#id}' is not supported by GitHub." -ForegroundColor Yellow
    exit 1
}

Write-Host "docs OK: $linkCount relative link(s) + $anchorCount anchor(s) + $tableCount table(s) + $scriptPathRefCount fenced scripts-path reference(s) across $($files.Count) Markdown file(s); dev-spec suite table, CHANGELOG and open-risk IDs OK" -ForegroundColor Green
exit 0
