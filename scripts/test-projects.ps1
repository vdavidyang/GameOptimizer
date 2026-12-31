#Requires -Version 5.1
<#
.SYNOPSIS
    测试项目清单的单一来源（MAINT-19）：从 GameOptimizer.slnx 读取 tests/*.csproj，供
    build-winui.ps1 / build-release.yml / coverage.ps1 / concurrency-repeat.yml 共用。
.DESCRIPTION
    解决方案是"有哪些测试项目"的唯一事实来源，并与磁盘做双向对账（反向 parity）：
    磁盘上 tests/ 下所有 .Tests.csproj（排除 bin/obj）必须出现在 GameOptimizer.slnx，
    slnx 声明的每个 tests/*.csproj 也必须在磁盘存在；遗漏任一方向立即失败，避免新增
    测试项目忘记加入解决方案后被所有确定性门禁静默跳过。非 .Tests.csproj 工程
    （交互式 tests/GameOptimizer.UiSmoke、辅助进程 GameOptimizer.LogRaceHelper）不参与 parity。
    字段派生：
      - Suite：项目文件名（如 GameOptimizer.Core.Tests）；
      - Path：仓库相对路径（正斜杠）；
      - Categories：项目源码里声明的 Trait Category 值（排序去重，容忍空白差异并剔除注释）；
      - Concurrency：项目是否含 Category=Concurrency 用例（夜间重复门用）。
    输出按 slnx 声明顺序；单个项目时 PowerShell 会折叠为标量，调用方应使用 @(...) 包成数组。
.PARAMETER ConcurrencyOnly
    只输出含 Concurrency 用例的项目（concurrency-repeat.yml 的循环集合）。
.PARAMETER SelfTest
    在临时合成目录验证反向 parity、非 .Tests 工程排除、Trait 空白与注释处理；不触碰仓库文件。
#>
param(
    [switch]$ConcurrencyOnly,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot

function Get-TraitCategories([string]$SourceText) {
    # Strip // line comments and /* */ block comments while preserving string literals (so "https://..." is not cut).
    $withoutComments = [regex]::Replace($SourceText, '("(?:\\.|[^"\\])*")|//[^\r\n]*|/\*[\s\S]*?\*/', '$1')
    $hits = [regex]::Matches($withoutComments, 'Trait(?:Attribute)?\s*\(\s*"Category"\s*,\s*"([^"]+)"\s*\)')
    return @($hits | ForEach-Object { $_.Groups[1].Value })
}

function Read-SlnxTestProjectPaths([string]$Root) {
    $solutionPath = Join-Path $Root 'GameOptimizer.slnx'
    [xml]$solution = Get-Content -LiteralPath $solutionPath -Raw
    $paths = @()
    foreach ($node in @($solution.SelectNodes('//Project'))) {
        $relative = ([string]$node.Path).Replace('\', '/')
        if ($relative -like 'tests/*.csproj') { $paths += $relative }
    }
    return @($paths)
}

function Assert-TestProjectParity([string]$Root) {
    $slnxTestPaths = @(Read-SlnxTestProjectPaths $Root)
    $slnxSet = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($p in $slnxTestPaths) { [void]$slnxSet.Add($p) }

    $missingOnDisk = @($slnxTestPaths | Where-Object { -not (Test-Path -LiteralPath (Join-Path $Root $_) -PathType Leaf) })
    if ($missingOnDisk.Count -gt 0) {
        throw "GameOptimizer.slnx declares test project(s) missing on disk: $($missingOnDisk -join ', ')"
    }

    $testsRoot = Join-Path $Root 'tests'
    $diskTests = @()
    if (Test-Path -LiteralPath $testsRoot) {
        $rootPrefix = [IO.Path]::GetFullPath($Root).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        $diskTests = @(Get-ChildItem -LiteralPath $testsRoot -Filter '*.Tests.csproj' -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' } |
            ForEach-Object { $_.FullName.Substring($rootPrefix.Length).Replace('\', '/') })
    }
    $omittedFromSlnx = @($diskTests | Where-Object { -not $slnxSet.Contains($_) })
    if ($omittedFromSlnx.Count -gt 0) {
        throw "Test project(s) (*.Tests.csproj) exist on disk but are omitted from GameOptimizer.slnx and would be skipped by deterministic gates: $($omittedFromSlnx -join ', ')"
    }
}

function Get-TestProjectEntries([string]$Root, [bool]$OnlyConcurrency) {
    Assert-TestProjectParity $Root
    $slnxTestPaths = @(Read-SlnxTestProjectPaths $Root)
    $projects = @()
    foreach ($relative in $slnxTestPaths) {
        $directory = Split-Path -Parent (Join-Path $Root $relative)
        $sources = @(Get-ChildItem -LiteralPath $directory -Recurse -Filter '*.cs' -File -ErrorAction SilentlyContinue)
        $categoryValues = @()
        foreach ($file in $sources) {
            if ($file.FullName -match '[\\/](obj|bin)[\\/]') { continue }
            $sourceText = Get-Content -LiteralPath $file.FullName -Raw
            foreach ($value in (Get-TraitCategories $sourceText)) { $categoryValues += $value }
        }
        $categories = @($categoryValues | Sort-Object -Unique)
        $concurrency = @($categories) -contains 'Concurrency'
        $projects += [pscustomobject]@{
            Suite       = [IO.Path]::GetFileNameWithoutExtension($relative)
            Path        = $relative.Replace('\', '/')
            Categories  = @($categories)
            Concurrency = $concurrency
        }
    }
    if ($OnlyConcurrency) {
        $projects = @($projects | Where-Object { $_.Concurrency })
    }
    return @($projects)
}

if ($SelfTest) {
    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerTestProjects-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tempRoot | Out-Null
    try {
        $alphaDir = Join-Path $tempRoot 'tests\GameOptimizer.Alpha.Tests'
        $betaDir = Join-Path $tempRoot 'tests\GameOptimizer.Beta.Tests'
        $uiDir = Join-Path $tempRoot 'tests\GameOptimizer.UiSmoke'
        $helperDir = Join-Path $tempRoot 'tests\GameOptimizer.LogRaceHelper'
        New-Item -ItemType Directory -Force -Path $alphaDir, $betaDir, $uiDir, $helperDir | Out-Null
        [IO.File]::WriteAllText((Join-Path $alphaDir 'GameOptimizer.Alpha.Tests.csproj'), '<Project />')
        [IO.File]::WriteAllText((Join-Path $betaDir 'GameOptimizer.Beta.Tests.csproj'), '<Project />')
        [IO.File]::WriteAllText((Join-Path $uiDir 'GameOptimizer.UiSmoke.csproj'), '<Project />')
        [IO.File]::WriteAllText((Join-Path $helperDir 'GameOptimizer.LogRaceHelper.csproj'), '<Project />')
        $cs = @'
class A {
    [Trait("Category","Process")] void M1() {}
    [Trait( "Category" , "Concurrency" )] void M2() {}
    [TraitAttribute("Category", "IO")] void M3() {}
    // [Trait("Category", "LineCommented")] void M4() {}
    /* [Trait("Category", "BlockCommented")] void M5() {} */
    string Url = "https://example.com/path"; [Trait("Category", "Net")] void M6() {}
}
'@
        [IO.File]::WriteAllText((Join-Path $alphaDir 'Sample.cs'), $cs)

        $alphaRel = 'tests/GameOptimizer.Alpha.Tests/GameOptimizer.Alpha.Tests.csproj'
        $betaRel = 'tests/GameOptimizer.Beta.Tests/GameOptimizer.Beta.Tests.csproj'
        $writeSlnx = {
            param([string[]]$Paths)
            $inner = ($Paths | ForEach-Object { "    <Project Path=`"$_`" />" }) -join "`n"
            [IO.File]::WriteAllText((Join-Path $tempRoot 'GameOptimizer.slnx'), "<Solution>`n  <Folder Name=`"/tests/`">`n$inner`n  </Folder>`n</Solution>`n")
        }

        # Only Alpha in slnx while Beta .Tests.csproj exists on disk -> reverse parity must reject.
        & $writeSlnx @($alphaRel)
        $rejectedOmission = $false
        try { [void](Get-TestProjectEntries $tempRoot $false) } catch { $rejectedOmission = ($_.Exception.Message -match 'omitted from GameOptimizer\.slnx') }
        if (-not $rejectedOmission) { throw 'SelfTest: disk .Tests.csproj omitted from slnx was not rejected' }

        # Add Beta -> parity passes, UiSmoke and LogRaceHelper are excluded, traits ignore comments and whitespace.
        & $writeSlnx @($alphaRel, $betaRel)
        $all = @(Get-TestProjectEntries $tempRoot $false)
        if ($all.Count -ne 2) { throw "SelfTest: expected 2 suites, got $($all.Count)" }
        $alpha = $all | Where-Object { $_.Suite -eq 'GameOptimizer.Alpha.Tests' }
        $expectedCats = 'Concurrency,IO,Net,Process'
        if (($alpha.Categories -join ',') -ne $expectedCats) { throw "SelfTest: unexpected Categories: $($alpha.Categories -join ',')" }
        if (-not $alpha.Concurrency) { throw 'SelfTest: Alpha should be marked Concurrency' }
        $onlyConc = @(Get-TestProjectEntries $tempRoot $true)
        if ($onlyConc.Count -ne 1 -or $onlyConc[0].Suite -ne 'GameOptimizer.Alpha.Tests') { throw 'SelfTest: -ConcurrencyOnly filter failed' }

        # Ghost project in slnx missing on disk -> must reject.
        & $writeSlnx @($alphaRel, $betaRel, 'tests/GameOptimizer.Ghost.Tests/GameOptimizer.Ghost.Tests.csproj')
        $rejectedGhost = $false
        try { [void](Get-TestProjectEntries $tempRoot $false) } catch { $rejectedGhost = ($_.Exception.Message -match 'missing on disk') }
        if (-not $rejectedGhost) { throw 'SelfTest: slnx project missing on disk was not rejected' }

        Write-Host "test-projects self-test passed (parity both directions, UiSmoke/helper exclusion, trait whitespace/comments)."
        exit 0
    }
    finally {
        $resolved = [IO.Path]::GetFullPath($tempRoot)
        $prefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        if ($resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $resolved) -like 'GameOptimizerTestProjects-*') {
            Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

Get-TestProjectEntries $repoRoot ([bool]$ConcurrencyOnly)
