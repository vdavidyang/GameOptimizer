# check-agent-text.ps1
#
# Inventories repository text and applies its registered classification. The
# report uses exact UTF-8 file sizes and a clearly approximate bytes/4 token
# estimate. New documents require an audit entry before the CI gate passes.

[CmdletBinding()]
param(
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
# git outputs UTF-8; decode native stdout as UTF-8 so non-ASCII paths (docs/使用指南.md) are not mangled.
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot '..')
$maxAgentsBytes = 4096
$documentExtensions = @('.md', '.mdc', '.mdx', '.rst', '.adoc', '.txt', '.rule', '.rules')

$classification = @{
    'AGENTS.md' = '不可机械判定：改动取舍与人工恢复结论'
    'CHANGELOG.md' = '不可机械判定：历史记录'
    'CONTRIBUTING.md' = '混合：机械开发门禁与贡献判断'
    'DESIGN.md' = '混合：可测试交互契约与视觉取舍'
    'README.md' = '不可机械判定：用户安装与使用'
    'SECURITY.md' = '混合：代码事实与威胁模型判断'
    'docs/README.md' = '可机械检查：文档导航与链接'
    'docs/agent-text-audit.md' = '混合：实测清单、分类与审计判断'
    'docs/architecture.md' = '混合：源码职责复述与跨进程流程判断'
    'docs/data-and-migrations.md' = '混合：格式事实、恢复语义与迁移判断'
    'docs/dev-spec.md' = '可机械检查：事实来源与覆盖率基线位置'
    'docs/development/open-risks.md' = '不可机械判定：风险证据与接受判断'
    'docs/release-checklist.md' = '混合：CI 事实与发布人工结论'
    'docs/system-integration.md' = '混合：代码合同、操作后果与恢复判断'
    'docs/testing-and-vm-acceptance.md' = '混合：CI 事实与 VM 取证步骤'
    'docs/troubleshooting.md' = '不可机械判定：用户症状与恢复路径'
    'docs/使用指南.md' = '不可机械判定：用户操作说明'
    'scripts/vm-acceptance/README.md' = '混合：脚本事实与机器验收步骤'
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
    return [IO.File]::ReadAllBytes($path).Length
}

function Get-ApproximateTokens([int]$bytes) {
    return [int][Math]::Ceiling($bytes / 4.0)
}

function Test-AgentRulePath([string]$path) {
    $normalizedPath = $path.Replace('\\', '/')
    $name = [IO.Path]::GetFileName($normalizedPath)
    if ($name -match '(?i)^(AGENTS|SKILL)\.md$|^\.(cursor|windsurf|clinerules|cursorrules|windsurfrules)$|^copilot-instructions\.md$|\.instructions\.md$|\.prompt\.md$') {
        return $true
    }
    return $normalizedPath -match '(?i)(^|/)\.(cursor|windsurf|clinerules|roo)/|^\.github/(instructions|prompts)/'
}

$tracked = @(Get-TrackedPaths)
$documents = @($tracked | Where-Object {
    $extension = [IO.Path]::GetExtension($_)
    $extension -in $documentExtensions
})
$agentFacing = @($tracked | Where-Object { Test-AgentRulePath $_ })
$knownAgentRules = @('AGENTS.md')

$unknownAgentFiles = @($agentFacing | Where-Object { $_ -notin $knownAgentRules })
$unclassifiedDocuments = @($documents | Where-Object { -not $classification.ContainsKey($_) })

$agentsPath = Join-Path $repoRoot 'AGENTS.md'
$agentsBytes = if (Test-Path -LiteralPath $agentsPath) { Get-ByteLength 'AGENTS.md' } else { 0 }

if ($SelfTest) {
    if ($agentsBytes -le 0) { throw 'Self-test requires AGENTS.md' }
    if ($documents.Count -lt 1) { throw 'Self-test requires documentation files' }
    if ((Get-ApproximateTokens 0) -ne 0 -or (Get-ApproximateTokens 5) -ne 2) { throw 'Self-test failed: bytes/4 estimate changed' }
    foreach ($path in $knownAgentRules) {
        if (-not (Test-AgentRulePath $path)) { throw "Self-test failed: reviewed agent rule was not found: $path" }
    }
    foreach ($path in @(
        'docs/SKILL.md', '.cursorrules', '.windsurfrules', '.clinerules',
        '.cursor/rules/product.mdc', '.windsurf/rules/product.md',
        '.github/instructions/review.instructions.md', '.github/copilot-instructions.md'
    )) {
        if (-not (Test-AgentRulePath $path)) { throw "Self-test failed: agent rule was not found: $path" }
        if ($path -in $knownAgentRules) { throw "Self-test failed: unreviewed agent rule was treated as known: $path" }
    }
    foreach ($path in @('README.md', 'docs/architecture.md', 'scripts/check-doc-links.ps1')) {
        if (Test-AgentRulePath $path) { throw "Self-test failed: ordinary file was classified as an agent rule: $path" }
    }
    if ($unclassifiedDocuments.Count -gt 0) { throw "Self-test failed: documents need classifications: $($unclassifiedDocuments -join ', ')" }
    Write-Host "agent text self-test OK ($($documents.Count) documents; $($agentFacing.Count) agent-rule files; exact-byte inventory)"
    exit 0
}

$rows = foreach ($path in $documents) {
    $bytes = Get-ByteLength $path
    [pscustomobject]@{
        Path = $path
        Bytes = $bytes
        ApproxTokens = Get-ApproximateTokens $bytes
        Classification = $classification[$path]
    }
}

Write-Host "documentation inventory ($($rows.Count) files; exact UTF-8 bytes and approximate tokens = bytes / 4)" -ForegroundColor Cyan
$rows | Sort-Object Path | Format-Table -AutoSize
Write-Host "AGENTS.md context budget: $agentsBytes / $maxAgentsBytes bytes (approximately $(Get-ApproximateTokens $agentsBytes) tokens)" -ForegroundColor Cyan
Write-Host "Agent-rule files: $($agentFacing -join ', ')" -ForegroundColor Cyan

if ($unknownAgentFiles.Count -gt 0) {
    $unknownAgentFiles | ForEach-Object { Write-Host "Unreviewed agent-rule file: $_" -ForegroundColor Red }
}
if ($unclassifiedDocuments.Count -gt 0) {
    $unclassifiedDocuments | ForEach-Object { Write-Host "Unclassified documentation file: $_" -ForegroundColor Red }
}
if ($agentsBytes -gt $maxAgentsBytes) {
    Write-Host "AGENTS.md is $agentsBytes bytes, above its $maxAgentsBytes byte budget." -ForegroundColor Red
}

if ($unknownAgentFiles.Count -gt 0 -or $unclassifiedDocuments.Count -gt 0 -or $agentsBytes -gt $maxAgentsBytes) {
    exit 1
}

exit 0
