# check-agent-text.ps1
#
# Keeps agent-facing instructions measurable. The repository has one root agent
# contract. Mechanical rules belong in source, tests, or CI. This gate reports
# the Markdown inventory (tracked plus untracked non-ignored files, so new docs
# are checked before `git add`), enforces the root context budget, verifies the
# byte ledger in docs/agent-text-audit.md, and rejects unregistered agent-rule
# files.

[CmdletBinding()]
param(
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
# git outputs UTF-8; decode native stdout as UTF-8 so non-ASCII paths (docs/使用指南.md) are not mangled.
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$maxAgentsBytes = 4096

$classification = @{
    'AGENTS.md' = '混合：机械规则转移到测试/脚本，保留少量判断'
    'CONTRIBUTING.md' = '混合：工作流保留，重复工程约束删除'
    'DESIGN.md' = '混合：XAML 契约可测试，视觉取舍不可约'
    'README.md' = '保留：用户说明，不作为 agent 合同'
    'SECURITY.md' = '保留：安全披露与威胁模型判断'
    'CHANGELOG.md' = '保留：历史记录'
    'docs/README.md' = '转换：导航可由链接门禁校验，保留短索引'
    'docs/agent-text-audit.md' = '保留：审计结果和可重复预算测量'
    'docs/architecture.md' = '混合：源码清单删除，边界与流程判断保留'
    'docs/data-and-migrations.md' = '混合：格式由类型/测试约束，迁移取舍保留'
    'docs/dev-spec.md' = '混合：测试计数保留为单一事实，规则由 CI 执行'
    'docs/development/open-risks.md' = '保留：环境证据与风险判断不可由编译器替代'
    'docs/release-checklist.md' = '混合：CI 项删除，发布人工结论保留'
    'docs/system-integration.md' = '混合：稳定标识与行为由测试约束，系统取舍保留'
    'docs/testing-and-vm-acceptance.md' = '混合：确定性命令删除，VM 证据矩阵保留'
    'docs/troubleshooting.md' = '保留：用户恢复路径与诊断判断'
    'docs/使用指南.md' = '保留：用户操作说明'
    'scripts/vm-acceptance/README.md' = '保留：真实机器验收步骤与人工证据'
}

function Get-TrackedPaths {
    Push-Location $repoRoot
    try {
        $paths = @(git -c core.quotepath=off ls-files --cached --others --exclude-standard)
        if ($LASTEXITCODE -ne 0) { throw "git ls-files failed (exit $LASTEXITCODE)" }
        return $paths |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) -and (Test-Path -LiteralPath (Join-Path $repoRoot $_)) } |
            ForEach-Object { $_.Replace('\', '/') } |
            Sort-Object -Unique
    }
    finally { Pop-Location }
}

function Get-ByteLength([string]$relativePath) {
    $path = Join-Path $repoRoot $relativePath.Replace('/', [IO.Path]::DirectorySeparatorChar)
    $content = [IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8).Replace("`r`n", "`n")
    return [System.Text.Encoding]::UTF8.GetByteCount($content)
}

function Get-ApproximateTokens([int]$bytes) {
    return [int][Math]::Ceiling($bytes / 4.0)
}

$tracked = @(Get-TrackedPaths)
$markdown = @($tracked | Where-Object { $_ -match '(?i)\.(md|mdc|rules?|rule)$' })
$auditReport = 'docs/agent-text-audit.md'
if ((Test-Path -LiteralPath (Join-Path $repoRoot $auditReport)) -and $markdown -notcontains $auditReport) {
    $markdown += $auditReport
}
$agentFacing = @($tracked | Where-Object {
    $_ -eq 'AGENTS.md' -or
    $_ -match '(?i)(^|/)SKILL\.md$' -or
    $_ -match '(?i)(^|/)\.cursor/' -or
    $_ -match '(?i)(^|/)\.cursorrules$' -or
    $_ -match '(?i)(^|/)(cursor|windsurf|cline|copilot)-.*(instructions|rules?)\.(md|mdc|txt)$'
})

$unknownAgentFiles = @($agentFacing | Where-Object { $_ -ne 'AGENTS.md' })
if ($unknownAgentFiles.Count -gt 0) {
    $unknownAgentFiles | ForEach-Object { Write-Error "未登记的 agent 规则文件：$_" }
}

$agentsPath = Join-Path $repoRoot 'AGENTS.md'
$agentsBytes = if (Test-Path -LiteralPath $agentsPath) { Get-ByteLength 'AGENTS.md' } else { 0 }
if ($agentsBytes -gt $maxAgentsBytes) {
    Write-Error "AGENTS.md 为 $agentsBytes bytes，超过上下文预算 $maxAgentsBytes bytes。"
}

$allowedHeadings = @(
    '# AGENTS.md',
    '## Working loop',
    '## Human decisions',
    '## Executable checks'
)
if (Test-Path -LiteralPath $agentsPath) {
    $headings = @(Select-String -LiteralPath $agentsPath -Pattern '^#{1,6}\s' | ForEach-Object { $_.Line.Trim() })
    foreach ($heading in $headings) {
        if ($heading -notin $allowedHeadings) {
            Write-Error "AGENTS.md 含未登记标题：$heading"
        }
    }
}

if ($SelfTest) {
    if ($agentsBytes -le 0) { throw 'Self-test requires AGENTS.md' }
    if ($markdown.Count -lt 1) { throw 'Self-test requires Markdown files' }
    Write-Host "agent text self-test OK ($($markdown.Count) Markdown files; AGENTS.md $agentsBytes bytes)"
    exit 0
}

$rows = foreach ($path in $markdown) {
    $bytes = Get-ByteLength $path
    [pscustomobject]@{
        Path = $path
        Bytes = $bytes
        ApproxTokens = Get-ApproximateTokens $bytes
        Classification = if ($classification.ContainsKey($path)) { $classification[$path] } else { '保留：未列入 agent 合同的 Markdown' }
    }
}

$reportPath = Join-Path $repoRoot 'docs/agent-text-audit.md'
if (Test-Path -LiteralPath $reportPath) {
    $reportRows = @{}
    $reportText = [IO.File]::ReadAllText($reportPath)
    $inFence = $false
    foreach ($line in ($reportText -split "`r?`n")) {
        if ($line -match '^\s*(```|~~~)') { $inFence = -not $inFence; continue }
        if ($inFence) { continue }
        $m = [regex]::Match($line, '^\|\s*([^|]+?)\s*\|\s*[^|]+\s*\|\s*(\d+)\s*\|')
        if (-not $m.Success) { continue }
        $path = $m.Groups[1].Value.Trim()
        if ($path -match '(?i)\.md$') {
            if ($markdown -contains $path) {
                $reportRows[$path] = [int]$m.Groups[2].Value
            }
            else {
                Write-Error "docs/agent-text-audit.md 含已不在当前 Markdown 清单中的多余文件行：$path"
            }
        }
    }

    foreach ($row in $rows) {
        if (-not $reportRows.ContainsKey($row.Path)) {
            Write-Error "docs/agent-text-audit.md 缺少文件行：$($row.Path)"
        }
        elseif ($reportRows[$row.Path] -ne $row.Bytes) {
            Write-Error "docs/agent-text-audit.md 的 $($row.Path) 字节数为 $($reportRows[$row.Path])，实际为 $($row.Bytes)"
        }
    }
}

Write-Host "agent text inventory ($($rows.Count) Markdown/rule files in the audit set; byte ledger OK)" -ForegroundColor Cyan
$rows | Sort-Object Path | Format-Table -AutoSize
Write-Host "AGENTS.md context budget: $agentsBytes / $maxAgentsBytes bytes (approximately $(Get-ApproximateTokens $agentsBytes) tokens)" -ForegroundColor Cyan
Write-Host "Agent-rule files: $($agentFacing -join ', ')" -ForegroundColor Cyan

if ($unknownAgentFiles.Count -gt 0 -or $agentsBytes -gt $maxAgentsBytes) {
    exit 1
}

exit 0
