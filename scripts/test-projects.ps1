#Requires -Version 5.1
<#
.SYNOPSIS
    测试项目清单的单一来源（MAINT-19）：从 GameOptimizer.slnx 读取 tests/*.csproj，供
    build-winui.ps1 / build-release.yml / coverage.ps1 / concurrency-repeat.yml 共用。
.DESCRIPTION
    解决方案是"有哪些测试项目"的唯一事实来源（check-doc-links.ps1 也从同一文件反向对账 dev-spec）。
    本脚本只做读取与派生，不持有第二份清单：
      - Suite：项目文件名（如 GameOptimizer.Core.Tests）；
      - Path：仓库相对路径（正斜杠）；
      - Categories：项目源码里声明的 Trait Category 值（排序去重，如 Concurrency / Process / Integration）；
      - Concurrency：项目是否含 Trait("Category", "Concurrency") 用例（夜间重复门用）。
    输出按 slnx 声明顺序；单个项目时 PowerShell 会折叠为标量，调用方应使用 @(...) 包成数组。
.PARAMETER ConcurrencyOnly
    只输出含 Concurrency 用例的项目（concurrency-repeat.yml 的循环集合）。
#>
param(
    [switch]$ConcurrencyOnly
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot 'GameOptimizer.slnx'

[xml]$solution = Get-Content -LiteralPath $solutionPath -Raw
$projects = @()
$projectNodes = $solution.SelectNodes('//Project')
foreach ($node in $projectNodes) {
    $relative = [string]$node.Path
    if ($relative -notlike 'tests/*.csproj') { continue }
    $directory = Split-Path -Parent (Join-Path $repoRoot $relative)
    $sources = @(Get-ChildItem -LiteralPath $directory -Recurse -Filter '*.cs' -File -ErrorAction SilentlyContinue)
    $categoryValues = @()
    foreach ($file in $sources) {
        if ($file.FullName -match '[\\/](obj|bin)[\\/]') { continue }
        $sourceText = Get-Content -LiteralPath $file.FullName -Raw
        $hits = [regex]::Matches($sourceText, 'Trait\("Category", "([^"]+)"\)')
        foreach ($hit in $hits) { $categoryValues += $hit.Groups[1].Value }
    }
    $categories = @($categoryValues | Sort-Object -Unique)
    $concurrency = @($categories) -contains 'Concurrency'
    $project = [pscustomobject]@{
        Suite      = [IO.Path]::GetFileNameWithoutExtension($relative)
        Path       = $relative.Replace('\', '/')
        Categories = @($categories)
        Concurrency = $concurrency
    }
    $projects += $project
}

if ($ConcurrencyOnly) {
    $projects = @($projects | Where-Object { $_.Concurrency })
}

$projects
