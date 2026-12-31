<#
.SYNOPSIS
  采集四组确定性测试的代码覆盖率并生成当前运行摘要。
.DESCRIPTION
  对 Core / Windows / App / Worker 四个测试项目分别执行 dotnet test --collect，
  合并 cobertura 结果并输出 artifacts/coverage/summary.md、summary.json，
  再按 scripts/coverage-baseline.json 检查行覆盖率与分支覆盖率。
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$ResultsDirectory = 'artifacts/coverage',
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Resolve-Path (Join-Path $scriptDir '..')

# 层 → (程序集, 测试项目)。程序集名是 cobertura package 的 name，也是分层汇总的唯一键；
# 测试项目路径来自 scripts/test-projects.ps1（GameOptimizer.slnx 派生，MAINT-19 单一来源），
# 这里只保留"哪一层由哪套测试覆盖"的语义映射。
$testProjects = @(& (Join-Path $scriptDir 'test-projects.ps1'))
function Find-CoverageTestProject([string]$suite) {
    $match = @($testProjects | Where-Object { $_.Suite -eq $suite })
    if ($match.Count -ne 1) {
        throw "test-projects.ps1 未提供 $suite —— 检查 GameOptimizer.slnx 的 tests/*.csproj 声明"
    }
    return $match[0].Path
}

$layers = @(
    [pscustomobject]@{
        Layer    = 'Core'
        Assembly = 'GameOptimizer.Core'
        Project  = Find-CoverageTestProject 'GameOptimizer.Core.Tests'
        Suite    = 'GameOptimizer.Core.Tests'
    },
    [pscustomobject]@{
        Layer    = 'Windows'
        Assembly = 'GameOptimizer.Windows'
        Project  = Find-CoverageTestProject 'GameOptimizer.Windows.Tests'
        Suite    = 'GameOptimizer.Windows.Tests'
    },
    [pscustomobject]@{
        Layer    = 'App'
        Assembly = 'GameOptimizer.App'
        Project  = Find-CoverageTestProject 'GameOptimizer.App.Tests'
        Suite    = 'GameOptimizer.App.Tests'
    },
    [pscustomobject]@{
        Layer    = 'Worker'
        Assembly = 'GameOptimizer.Worker'
        Project  = Find-CoverageTestProject 'GameOptimizer.Worker.Tests'
        Suite    = 'GameOptimizer.Worker.Tests'
    }
)
$productAssemblies = @($layers | ForEach-Object { $_.Assembly })

function Format-Rate([double]$rate) {
    return $rate.ToString('0.00', [System.Globalization.CultureInfo]::InvariantCulture)
}

function Write-TextFile([string]$path, [string]$content) {
    $dir = Split-Path -Parent $path
    if ($dir -and -not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    # UTF-8 无 BOM：与仓库既有文本产物口径一致。
    [System.IO.File]::WriteAllText($path, $content, [System.Text.UTF8Encoding]::new($false))
}

Push-Location $repoRoot
try {
    $resultsRoot = Join-Path $repoRoot $ResultsDirectory
    if (Test-Path $resultsRoot) {
        # 旧产物必须先清掉：否则历史 cobertura 会被一起合并，数字虚高且不可复现。
        Remove-Item -LiteralPath $resultsRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Path $resultsRoot -Force | Out-Null

    if (-not $SkipBuild) {
        Write-Host "==> [1/4] Build ($Configuration)" -ForegroundColor Cyan
        # CI-11：唯一构建口径是显式 -p:Platform=x64（解决方案级与项目级一致），所有产物恒在
        # bin\x64\<cfg>\...；不再依赖 Directory.Build.props 对 slnx 全局 "Any CPU" 的改写
        # （全局属性无法被 props 覆盖）。这里的显式构建让失败在第一步就暴露（产品程序集经
        # ProjectReference 一并构建，App 的 XAML 编译随 App.Tests 的引用照常发生）；
        # 测试步骤仍不带 --no-build，-SkipBuild 时每组测试也会按各自工程自行构建。
        foreach ($layer in $layers) {
            dotnet build $layer.Project -c $Configuration --nologo -p:Platform=x64
            if ($LASTEXITCODE -ne 0) { throw "build failed: $($layer.Suite) (exit $LASTEXITCODE)" }
        }
    }
    else {
        Write-Host '==> [1/4] Build skipped (-SkipBuild)' -ForegroundColor DarkGray
    }

    Write-Host "==> [2/4] Tests + coverage ($($layers.Count) suites)" -ForegroundColor Cyan
    $suiteRuns = @()
    foreach ($layer in $layers) {
        $suiteDir = Join-Path $resultsRoot $layer.Layer.ToLowerInvariant()
        Write-Host ("    {0} → {1}" -f $layer.Suite, $layer.Project) -ForegroundColor DarkCyan
        # CI-11：测试同样显式带 -p:Platform=x64，与上面的构建落在同一棵 bin\x64\<cfg> 树。
        $testArgs = @(
            'test', $layer.Project,
            '-c', $Configuration,
            '--nologo',
            '-p:Platform=x64',
            '--collect:XPlat Code Coverage',
            '--results-directory', $suiteDir
        )
        & dotnet @testArgs
        if ($LASTEXITCODE -ne 0) { throw "$($layer.Suite) failed (exit $LASTEXITCODE)" }
        $suiteRuns += [pscustomobject]@{ Layer = $layer.Layer; Suite = $layer.Suite; Assembly = $layer.Assembly; Directory = $suiteDir }
    }

    Write-Host '==> [3/4] Merge current coverage summary' -ForegroundColor Cyan

    # ── 合并：同一程序集 / 源文件 / 行号在多份 cobertura 里出现时取并集（命中即算覆盖），
    #    分支按已覆盖数取最大（对跨组并集是保守下界）。
    $lineState = @{}     # 'assembly|file|line' -> [bool] covered
    $branchState = @{}   # 'assembly|file|line' -> @{ Covered = n; Total = n }

    foreach ($run in $suiteRuns) {
        $files = @(Get-ChildItem -LiteralPath $run.Directory -Recurse -Filter 'coverage.cobertura.xml' -File -ErrorAction SilentlyContinue)
        if ($files.Count -eq 0) {
            throw "未找到 cobertura 文件：$($run.Suite)（--results-directory $($run.Directory)）；确认 coverlet.collector 已还原且 --collect 参数拼写正确。"
        }
        foreach ($file in $files) {
            [xml]$doc = Get-Content -LiteralPath $file.FullName -Encoding utf8 -Raw
            # class@filename 的基准目录随运行而变（测试自身工程给相对路径，被引用的工程给
            # "<工程目录>/..." 前缀），必须先按 <sources> 归一成绝对路径，否则同一行会被
            # 不同组的 cobertura 重复计入（Core 的分母会凭空翻倍）。
            $sources = @($doc.coverage.sources.source | Where-Object { $_ })
            $sourceCache = @{}
            foreach ($package in @($doc.coverage.packages.package)) {
                $assembly = [string]$package.name
                if ($productAssemblies -notcontains $assembly) { continue }
                foreach ($class in @($package.classes.class)) {
                    if ($null -eq $class.lines) { continue }
                    $fileName = [string]$class.filename
                    if (-not $sourceCache.ContainsKey($fileName)) {
                        $resolved = $null
                        foreach ($source in $sources) {
                            $candidate = Join-Path -Path ([string]$source) -ChildPath $fileName
                            if (Test-Path -LiteralPath $candidate) { $resolved = $candidate; break }
                        }
                        if (-not $resolved) {
                            $resolved = if ($sources.Count -gt 0) { Join-Path -Path ([string]$sources[0]) -ChildPath $fileName } else { $fileName }
                        }
                        $sourceCache[$fileName] = ($resolved -replace '\\', '/').ToLowerInvariant()
                    }
                    $sourceFile = $sourceCache[$fileName]
                    # TEST-07：App 层排除 XAML / WinRT 源生成器产物（obj/ 下的生成文件）——
                    # 生成代码不进 App 分母（见头注）；其余层不受此过滤影响。
                    if ($assembly -eq 'GameOptimizer.App' -and $sourceFile -like '*/obj/*') { continue }
                    foreach ($line in @($class.lines.line)) {
                        $key = '{0}|{1}|{2}' -f $assembly, $sourceFile, ([string]$line.number)
                        $hit = ([int]$line.hits) -gt 0
                        if ($hit -or -not $lineState.ContainsKey($key)) { $lineState[$key] = $hit }

                        if ([string]$line.branch -eq 'true') {
                            $condition = [string]$line.'condition-coverage'
                            if ($condition -match '\((\d+)/(\d+)\)') {
                                $covered = [int]$Matches[1]
                                $total = [int]$Matches[2]
                                if ($branchState.ContainsKey($key)) {
                                    $entry = $branchState[$key]
                                    if ($covered -gt $entry.Covered) { $entry.Covered = $covered }
                                    if ($total -gt $entry.Total) { $entry.Total = $total }
                                }
                                else {
                                    $branchState[$key] = @{ Covered = $covered; Total = $total }
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    $stats = [ordered]@{}
    foreach ($layer in $layers) {
        $stats[$layer.Layer] = [pscustomobject]@{
            Layer           = $layer.Layer
            Assembly        = $layer.Assembly
            LinesCovered    = 0
            LinesValid      = 0
            BranchesCovered = 0
            BranchesValid   = 0
            LineRate        = 0.0
            BranchRate      = 0.0
        }
    }
    foreach ($key in $lineState.Keys) {
        $layerName = ($layers | Where-Object { $key.StartsWith($_.Assembly + '|') } | Select-Object -First 1).Layer
        if (-not $layerName) { continue }
        $entry = $stats[$layerName]
        $entry.LinesValid++
        if ($lineState[$key]) { $entry.LinesCovered++ }
        if ($branchState.ContainsKey($key)) {
            $entry.BranchesValid += $branchState[$key].Total
            $entry.BranchesCovered += $branchState[$key].Covered
        }
    }
    foreach ($entry in $stats.Values) {
        if ($entry.LinesValid -gt 0) { $entry.LineRate = 100.0 * $entry.LinesCovered / $entry.LinesValid }
        if ($entry.BranchesValid -gt 0) { $entry.BranchRate = 100.0 * $entry.BranchesCovered / $entry.BranchesValid }
    }

    # 每组测试对**自己那一层**的覆盖率（取该组 cobertura 里同名的 package）。
    # 不取 root coverage：root 会把该组输出目录里所有被引用程序集一起计入（Core 分母会被
    # 稀释成几百行里的一小部分），既不可比也不可解释。
    $suiteTable = @()
    foreach ($run in $suiteRuns) {
        $file = @(Get-ChildItem -LiteralPath $run.Directory -Recurse -Filter 'coverage.cobertura.xml' -File | Select-Object -First 1)[0]
        [xml]$doc = Get-Content -LiteralPath $file.FullName -Encoding utf8 -Raw
        $package = @($doc.coverage.packages.package | Where-Object { $_.name -eq $run.Assembly }) | Select-Object -First 1
        $suiteCovered = 0; $suiteValid = 0; $suiteBranchCovered = 0; $suiteBranchTotal = 0
        if ($package) {
            foreach ($class in @($package.classes.class)) {
                if ($null -eq $class.lines) { continue }
                # 与合并口径一致：App 组的 obj/ 生成代码不进本表分母（TEST-07）。
                if ($run.Assembly -eq 'GameOptimizer.App' -and ([string]$class.filename).Replace('\', '/').Contains('/obj/')) { continue }
                foreach ($line in @($class.lines.line)) {
                    $suiteValid++
                    if (([int]$line.hits) -gt 0) { $suiteCovered++ }
                    if ([string]$line.branch -eq 'true') {
                        # condition-coverage 形如 "50/100 (50%)"：字符串切分取 Covered/Total，避开正则转义。
                        $cond = [string]$line.'condition-coverage'
                        $open = $cond.IndexOf('(')
                        $slash = $cond.IndexOf('/')
                        if ($open -ge 0 -and $slash -gt $open) {
                            $suiteBranchCovered += [int]$cond.Substring($open + 1, $slash - $open - 1)
                            $rest = $cond.Substring($slash + 1)
                            $end = $rest.IndexOf(' ')
                            if ($end -lt 0) { $end = $rest.IndexOf(')') }
                            $suiteBranchTotal += [int]($end -ge 0 ? $rest.Substring(0, $end) : $rest)
                        }
                    }
                }
            }
        }

        $suiteTable += [pscustomobject]@{
            Suite      = $run.Suite
            File       = [System.IO.Path]::GetRelativePath($repoRoot, $file.FullName) -replace '\\', '/'
            LineRate   = if ($suiteValid -gt 0) { 100.0 * $suiteCovered / $suiteValid } else { 0.0 }
            BranchRate = if ($suiteBranchTotal -gt 0) { 100.0 * $suiteBranchCovered / $suiteBranchTotal } else { 0.0 }
        }
    }

    $measuredOn = Get-Date -Format 'yyyy-MM-dd'

    # ── 控制台汇总 ────────────────────────────────────────────────────────────
    Write-Host ''
    Write-Host ("{0,-8} {1,-22} {2,10} {3,16} {4,10} {5,16}" -f 'Layer', 'Assembly', 'Line', 'Lines(cov/valid)', 'Branch', 'Branches(cov/valid)') -ForegroundColor Cyan
    foreach ($entry in $stats.Values) {
        Write-Host ("{0,-8} {1,-22} {2,9}% {3,16} {4,9}% {5,16}" -f `
                $entry.Layer, $entry.Assembly, (Format-Rate $entry.LineRate), `
                ("{0}/{1}" -f $entry.LinesCovered, $entry.LinesValid), (Format-Rate $entry.BranchRate), `
                ("{0}/{1}" -f $entry.BranchesCovered, $entry.BranchesValid))
    }
    Write-Host ''

    $summaryRows = @($stats.Values | ForEach-Object {
        [pscustomobject]@{
            Layer = $_.Layer
            LineRate = [math]::Round($_.LineRate, 2)
            BranchRate = [math]::Round($_.BranchRate, 2)
        }
    })

    # ── 摘要产物 ──────────────────────────────────────────────────────────────
    $summaryMarkdown = @()
    $summaryMarkdown += '# 代码覆盖率摘要'
    $summaryMarkdown += ''
    $summaryMarkdown += "日期：$measuredOn　配置：$Configuration　采集：coverlet.collector（XPlat Code Coverage）"
    $summaryMarkdown += ''
    $summaryMarkdown += '分层为四组 cobertura 的并集（同一源文件行只算一次）；UiSmoke 不进分母；App 层分母排除 XAML / WinRT 源生成器产物（obj/）。'
    $summaryMarkdown += ''
    $summaryMarkdown += '| 层 | 程序集 | 行覆盖 | 已覆盖 / 有效行 | 分支覆盖 | 已覆盖 / 有效分支 |'
    $summaryMarkdown += '| --- | --- | --- | --- | --- | --- |'
    foreach ($row in $summaryRows) {
        $entry = $stats[$row.Layer]
        $summaryMarkdown += ('| {0} | {1} | {2}% | {3} / {4} | {5}% | {6} / {7} |' -f $row.Layer, $entry.Assembly, (Format-Rate $row.LineRate), $entry.LinesCovered, $entry.LinesValid, (Format-Rate $row.BranchRate), $entry.BranchesCovered, $entry.BranchesValid)
    }
    $summaryMarkdown += ''
    $summaryMarkdown += '## 四组测试对各自目标层的覆盖'
    $summaryMarkdown += ''
    $summaryMarkdown += '| 测试项目 | cobertura | 行覆盖 | 分支覆盖 |'
    $summaryMarkdown += '| --- | --- | --- | --- |'
    foreach ($suite in $suiteTable) {
        $summaryMarkdown += ('| {0} | {1} | {2}% | {3}% |' -f $suite.Suite, $suite.File, (Format-Rate $suite.LineRate), (Format-Rate $suite.BranchRate))
    }
    $summaryMarkdown += ''
    $summaryMarkdown += '命令：pwsh scripts/coverage.ps1。摘要只描述本次运行。'
    Write-TextFile (Join-Path $resultsRoot 'summary.md') (($summaryMarkdown -join [Environment]::NewLine) + [Environment]::NewLine)

    $summaryJson = [ordered]@{
        measuredOn = $measuredOn
        configuration = $Configuration
        collector = 'coverlet.collector'
        layers = [ordered]@{}
        suites = @($suiteTable)
    }
    foreach ($entry in $stats.Values) {
        $summaryJson.layers[$entry.Layer] = [ordered]@{
            assembly = $entry.Assembly
            lineRate = [math]::Round($entry.LineRate, 2)
            linesCovered = $entry.LinesCovered
            linesValid = $entry.LinesValid
            branchRate = [math]::Round($entry.BranchRate, 2)
            branchesCovered = $entry.BranchesCovered
            branchesValid = $entry.BranchesValid
        }
    }
    Write-TextFile (Join-Path $resultsRoot 'summary.json') ($summaryJson | ConvertTo-Json -Depth 6)

    Write-Host '==> [4/4] Enforce committed coverage baseline' -ForegroundColor Cyan
    & (Join-Path $scriptDir 'check-coverage-baseline.ps1') `
        -SummaryPath (Join-Path $resultsRoot 'summary.json') `
        -BaselinePath (Join-Path $scriptDir 'coverage-baseline.json')

    Write-Host ''
    Write-Host "    摘要：$([System.IO.Path]::GetRelativePath($repoRoot, (Join-Path $resultsRoot 'summary.md')))" -ForegroundColor DarkGray

    Write-Host ''
    Write-Host '覆盖率摘要生成完成' -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "FAILED: $_" -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
