<#
.SYNOPSIS
  四组确定性测试的代码覆盖率采集、分层合并与 ratchet 门禁（TEST-05）。

.DESCRIPTION
  对 Core / Windows / App / Worker 四个测试项目分别执行
  `dotnet test --collect:"XPlat Code Coverage"`，把 coverlet 产出的四份 cobertura 文件
  按"程序集 + 源文件 + 行号"取并集（同一行被多组用例命中只算一次，分支按已覆盖数取最大），
  得到四个产品层的行 / 分支覆盖率，写入 artifacts/coverage/summary.md|json。

  ratchet：读取 docs/development/coverage-baseline.json，对 `enforced` 列出的层
  （CI-10 起为 Core / Worker / App / Windows）要求行覆盖率**与分支覆盖率**都只允许持平或上升；
  行下降超过 -Tolerance、分支下降超过 -BranchTolerance 个百分点时脚本退出 1（CI 变红）。
  CI-10 在固定代码基线上复测后纳入 Windows（行与分支），历史 CI-06 暂缓理由已解除。
  App 层的分母在合并时排除 XAML 生成代码（obj/ 下的 *.g.cs 与 WinRT 源生成器产物）：
  TEST-07 边界"不追求 XAML 生成代码的覆盖率"，生成代码无法被确定性 ViewModel 测试覆盖，
  留在分母里数字与测试面脱钩（手写 code-behind *.xaml.cs 仍是真实代码，保留在分母）。
  UiSmoke 刻意不引用采集器，不进分母。

  只加度量：脚本不修改任何被测代码，也不为覆盖率数字补测试。

.PARAMETER Configuration
  构建 / 测试配置，默认 Release（与提交门禁一致）。

.PARAMETER ResultsDirectory
  覆盖率产物目录，默认 artifacts/coverage（被 .gitignore 与卫生门禁忽略）。

.PARAMETER BaselinePath
  ratchet 基线文件，默认 docs/development/coverage-baseline.json（入库）。

.PARAMETER Tolerance
  ratchet 行覆盖容差（百分点），默认 0.1：只为吸收并发 / 时钟相关用例造成的覆盖面抖动，
  不得用来掩盖真实下降。

.PARAMETER BranchTolerance
  ratchet 分支覆盖容差（百分点），默认 0.25：实测（CI-06，同一提交树连续三轮采集）Core 分支覆盖
  存在 ±0.14 百分点的固有抖动——竞态类用例（LOG-02 三进程竞态、SET-03 并发、LIFECYCLE-01 锁时序）
  的走向决定个别分支臂是否被命中，行覆盖无此现象；0.25 ≈ 实测抖动的 1.8 倍裕量。
  不得用来掩盖真实下降。

.PARAMETER SkipBuild
  跳过脚本内的解决方案构建（项目级测试仍会按各自工程自行构建）。

.PARAMETER NoRatchet
  只采集与写摘要，不做基线比对（不改变基线文件）。

.PARAMETER UpdateBaseline
  用本次数据覆盖基线文件（等同于承认当前数字为新下限），不再执行比对。

.EXAMPLE
  pwsh scripts/coverage.ps1

.EXAMPLE
  pwsh scripts/coverage.ps1 -UpdateBaseline

.NOTES
  退出码：0 = 采集成功且 ratchet 通过（或被显式跳过）；1 = 测试失败 / 采集缺失 / 覆盖率下降。
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$ResultsDirectory = 'artifacts/coverage',
    [string]$BaselinePath = 'docs/development/coverage-baseline.json',
    [double]$Tolerance = 0.1,
    [double]$BranchTolerance = 0.25,
    [switch]$SkipBuild,
    [switch]$NoRatchet,
    [switch]$UpdateBaseline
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
$defaultEnforced = @('Core', 'Worker')

function Format-Rate([double]$rate) {
    return $rate.ToString('0.00', [System.Globalization.CultureInfo]::InvariantCulture)
}

function Format-Delta([double]$value) {
    # -0.0 在 .NET 里与 0 相等、格式化却会带负号，必须显式归零再拼符号。
    $rounded = [math]::Round($value, 2)
    if ($rounded -eq 0) { return '0.00' }
    if ($rounded -gt 0) { return '+' + (Format-Rate $rounded) }
    return (Format-Rate $rounded)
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
        Write-Host "==> [1/3] Build ($Configuration)" -ForegroundColor Cyan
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
        Write-Host '==> [1/3] Build skipped (-SkipBuild)' -ForegroundColor DarkGray
    }

    Write-Host "==> [2/3] Tests + coverage ($($layers.Count) suites)" -ForegroundColor Cyan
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

    Write-Host '==> [3/3] Merge + ratchet' -ForegroundColor Cyan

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
                if ($run.Assembly -eq 'GameOptimizer.App' -and ([string]$class.filename).Contains('/obj/')) { continue }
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

    # ── 基线 ──────────────────────────────────────────────────────────────────
    # -BaselinePath 允许绝对路径（注入 / 重定基线演练用临时基线文件），此时不再拼仓库根。
    $baselineFullPath = if ([System.IO.Path]::IsPathRooted($BaselinePath)) { $BaselinePath } else { Join-Path $repoRoot $BaselinePath }
    $baseline = $null
    if (Test-Path $baselineFullPath) {
        $baseline = Get-Content -LiteralPath $baselineFullPath -Encoding utf8 -Raw | ConvertFrom-Json
        if (-not $baseline.enforced) { $baseline | Add-Member -NotePropertyName enforced -NotePropertyValue $defaultEnforced -Force }
    }
    # enforced 由基线文件声明（首次落地时取默认 Core / Worker）；-UpdateBaseline 只改数字、
    # 不静默改写强制范围——扩缩强制层要改基线文件本身，是一次显式评审动作。
    $enforcedLayers = @($defaultEnforced)
    if ($baseline) { $enforcedLayers = @($baseline.enforced) }
    if (-not $baseline -and -not $UpdateBaseline) {
        Write-Host "    警告：未找到基线文件 $BaselinePath —— 强制层将按『无基线』判定失败；" -ForegroundColor Yellow
        Write-Host '          首次落地或有意重定基线时执行 pwsh scripts/coverage.ps1 -UpdateBaseline。' -ForegroundColor Yellow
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

    # ── ratchet 判定（CI-06：行覆盖与分支覆盖双口径，强制层都只允许持平或上升）──────────────
    $ratchetRows = @()
    $ratchetFailed = @()
    foreach ($entry in $stats.Values) {
        $enforced = $enforcedLayers -contains $entry.Layer
        $baselineRate = $null
        $baselineBranchRate = $null
        if ($baseline -and $baseline.layers -and $baseline.layers.($entry.Layer)) {
            $baselineRate = [double]$baseline.layers.($entry.Layer).lineRate
            if ($baseline.layers.($entry.Layer).PSObject.Properties['branchRate']) {
                $baselineBranchRate = [double]$baseline.layers.($entry.Layer).branchRate
            }
        }
        $delta = $null
        $branchDelta = $null
        if ($null -ne $baselineRate) { $delta = $entry.LineRate - $baselineRate }
        if ($null -ne $baselineBranchRate) { $branchDelta = $entry.BranchRate - $baselineBranchRate }

        $verdict = if ($enforced) { '记录' } else { '仅记录' }
        if ($enforced -and -not $UpdateBaseline -and -not $NoRatchet) {
            if ($entry.LinesValid -eq 0) {
                $verdict = 'FAIL (无数据)'
                $ratchetFailed += "$($entry.Layer) 没有采集到任何可覆盖行（$($entry.Assembly) 未被插桩？）"
            }
            elseif ($null -eq $baselineRate) {
                $verdict = 'FAIL (无基线)'
                $ratchetFailed += "$($entry.Layer) 在基线文件里没有记录（$BaselinePath）"
            }
            elseif ($null -eq $baselineBranchRate) {
                $verdict = 'FAIL (无基线)'
                $ratchetFailed += "$($entry.Layer) 在基线文件里没有分支覆盖记录（CI-06 双口径基线必需 branchRate）"
            }
            else {
                if ($delta -lt -$Tolerance) {
                    $verdict = 'FAIL (下降)'
                    $ratchetFailed += ("{0} 行覆盖 {1}% < 基线 {2}%（容差 {3} 百分点）" -f `
                            $entry.Layer, (Format-Rate $entry.LineRate), (Format-Rate $baselineRate), (Format-Rate $Tolerance))
                }
                if ($branchDelta -lt -$BranchTolerance) {
                    $verdict = 'FAIL (下降)'
                    $ratchetFailed += ("{0} 分支覆盖 {1}% < 基线 {2}%（容差 {3} 百分点）" -f `
                            $entry.Layer, (Format-Rate $entry.BranchRate), (Format-Rate $baselineBranchRate), (Format-Rate $BranchTolerance))
                }
                if ($verdict -ne 'FAIL (下降)') { $verdict = 'PASS' }
            }
        }
        elseif ($enforced) { $verdict = '记录' }

        $ratchetRows += [pscustomobject]@{
            Layer              = $entry.Layer
            Enforced           = $enforced
            LineRate           = [math]::Round($entry.LineRate, 2)
            BranchRate         = [math]::Round($entry.BranchRate, 2)
            BaselineRate       = if ($null -ne $baselineRate) { [math]::Round($baselineRate, 2) } else { $null }
            BranchBaselineRate = if ($null -ne $baselineBranchRate) { [math]::Round($baselineBranchRate, 2) } else { $null }
            Delta              = if ($null -ne $delta) { [math]::Round($delta, 2) } else { $null }
            BranchDelta        = if ($null -ne $branchDelta) { [math]::Round($branchDelta, 2) } else { $null }
            Verdict            = $verdict
        }
    }

    foreach ($row in $ratchetRows) {
        $baselineText = if ($null -ne $row.BaselineRate) { (Format-Rate $row.BaselineRate) + '%' } else { '-' }
        $branchBaselineText = if ($null -ne $row.BranchBaselineRate) { (Format-Rate $row.BranchBaselineRate) + '%' } else { '-' }
        $deltaText = if ($null -ne $row.Delta) { Format-Delta $row.Delta } else { '-' }
        $branchDeltaText = if ($null -ne $row.BranchDelta) { Format-Delta $row.BranchDelta } else { '-' }
        $color = switch -Wildcard ($row.Verdict) {
            'FAIL*' { 'Red' }
            'PASS' { 'Green' }
            default { 'DarkGray' }
        }
        $scope = if ($row.Enforced) { '（强制）' } else { '（仅记录）' }
        Write-Host ("    {0,-8} 行 {1,9}  基线 {2,-8} Δ{3,-7}  分支 {4,9}  基线 {5,-8} Δ{6,-7}  {7,-12} {8}" -f `
                $row.Layer, ((Format-Rate $row.LineRate) + '%'), $baselineText, $deltaText, `
                ((Format-Rate $row.BranchRate) + '%'), $branchBaselineText, $branchDeltaText, $row.Verdict, $scope) -ForegroundColor $color
    }

    # ── 摘要产物 ──────────────────────────────────────────────────────────────
    $summaryMarkdown = @()
    $summaryMarkdown += '# 代码覆盖率摘要'
    $summaryMarkdown += ''
    $summaryMarkdown += "日期：$measuredOn　配置：$Configuration　采集：coverlet.collector（XPlat Code Coverage）"
    $summaryMarkdown += ''
    $summaryMarkdown += '分层为四组 cobertura 的并集（同一源文件行只算一次）；UiSmoke 不进分母；App 层分母排除 XAML / WinRT 源生成器产物（obj/，TEST-07）。'
    $summaryMarkdown += ''
    $summaryMarkdown += '| 层 | 程序集 | 行覆盖 | 已覆盖 / 有效行 | 分支覆盖 | 已覆盖 / 有效分支 | ratchet |'
    $summaryMarkdown += '| --- | --- | --- | --- | --- | --- | --- |'
    foreach ($row in $ratchetRows) {
        $entry = $stats[$row.Layer]
        $ratchetCell = if ($row.Enforced) {
            "$($row.Verdict)（强制，行基线 $(if ($null -ne $row.BaselineRate) { (Format-Rate $row.BaselineRate) + '%' } else { '-' }) / 分支基线 $(if ($null -ne $row.BranchBaselineRate) { (Format-Rate $row.BranchBaselineRate) + '%' } else { '-' })）"
        } else { '仅记录' }
        $summaryMarkdown += ("| {0} | `{1}` | {2}% | {3} / {4} | {5}% | {6} / {7} | {8} |" -f `
                $row.Layer, $entry.Assembly, (Format-Rate $row.LineRate), $entry.LinesCovered, $entry.LinesValid, `
                (Format-Rate $row.BranchRate), $entry.BranchesCovered, $entry.BranchesValid, $ratchetCell)
    }
    $summaryMarkdown += ''
    $summaryMarkdown += '## 四组测试对各自目标层的覆盖（该组 cobertura 里同名 package）'
    $summaryMarkdown += ''
    $summaryMarkdown += '| 测试项目 | cobertura | 行覆盖 | 分支覆盖 |'
    $summaryMarkdown += '| --- | --- | --- | --- |'
    foreach ($suite in $suiteTable) {
        $summaryMarkdown += ("| {0} | `{1}` | {2}% | {3}% |" -f $suite.Suite, $suite.File, (Format-Rate $suite.LineRate), (Format-Rate $suite.BranchRate))
    }
    $summaryMarkdown += ''
    $summaryMarkdown += "命令：``pwsh scripts/coverage.ps1``（基线：``$BaselinePath``，行容差 $Tolerance / 分支容差 $BranchTolerance 百分点）"
    Write-TextFile (Join-Path $resultsRoot 'summary.md') (($summaryMarkdown -join [Environment]::NewLine) + [Environment]::NewLine)

    $summaryJson = [ordered]@{
        measuredOn = $measuredOn
        configuration = $Configuration
        collector = 'coverlet.collector'
        tolerance = $Tolerance
        branchTolerance = $BranchTolerance
        enforced = @($enforcedLayers)
        layers = [ordered]@{}
        suites = @($suiteTable)
    }
    foreach ($row in $ratchetRows) {
        $entry = $stats[$row.Layer]
        $summaryJson.layers[$row.Layer] = [ordered]@{
            assembly = $entry.Assembly
            lineRate = [math]::Round($entry.LineRate, 2)
            linesCovered = $entry.LinesCovered
            linesValid = $entry.LinesValid
            branchRate = [math]::Round($entry.BranchRate, 2)
            branchesCovered = $entry.BranchesCovered
            branchesValid = $entry.BranchesValid
            baselineLineRate = $row.BaselineRate
            baselineBranchRate = $row.BranchBaselineRate
            delta = $row.Delta
            branchDelta = $row.BranchDelta
            verdict = $row.Verdict
        }
    }
    Write-TextFile (Join-Path $resultsRoot 'summary.json') ($summaryJson | ConvertTo-Json -Depth 6)

    Write-Host ''
    Write-Host "    摘要：$([System.IO.Path]::GetRelativePath($repoRoot, (Join-Path $resultsRoot 'summary.md')))" -ForegroundColor DarkGray

    if ($UpdateBaseline) {
        $baselineJson = [ordered]@{
            note = 'TEST-05 ratchet 基线：由 scripts/coverage.ps1 -UpdateBaseline 生成；enforced 层行覆盖率（tolerance）与分支覆盖率（branchTolerance，CI-06：实测 Core 分支抖动 0.14 百分点，0.25 ≈ 1.8 倍裕量）都只允许持平或上升。'
            measuredOn = $measuredOn
            collector = 'coverlet.collector'
            command = 'pwsh scripts/coverage.ps1'
            tolerance = $Tolerance
            branchTolerance = $BranchTolerance
            enforced = @($enforcedLayers)
            layers = [ordered]@{}
        }
        foreach ($row in $ratchetRows) {
            $entry = $stats[$row.Layer]
            $baselineJson.layers[$row.Layer] = [ordered]@{
                assembly = $entry.Assembly
                lineRate = [math]::Round($entry.LineRate, 2)
                linesCovered = $entry.LinesCovered
                linesValid = $entry.LinesValid
                branchRate = [math]::Round($entry.BranchRate, 2)
                branchesCovered = $entry.BranchesCovered
                branchesValid = $entry.BranchesValid
            }
        }
        Write-TextFile $baselineFullPath ($baselineJson | ConvertTo-Json -Depth 6)
        Write-Host "    基线已更新：$BaselinePath" -ForegroundColor Yellow
    }

    if ($ratchetFailed.Count -gt 0) {
        Write-Host ''
        foreach ($message in $ratchetFailed) { Write-Host "  ratchet FAIL: $message" -ForegroundColor Red }
        Write-Host '  覆盖率下降：补测试或确认后用 -UpdateBaseline 显式下调基线（需评审说明）。' -ForegroundColor Red
        exit 1
    }

    Write-Host ''
    Write-Host '覆盖率门禁通过（ratchet: 强制层未下降）' -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "FAILED: $_" -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
