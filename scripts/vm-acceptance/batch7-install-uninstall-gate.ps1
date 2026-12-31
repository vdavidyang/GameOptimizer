# 批次7（INS-01）：安装 / 升级前的运行中程序门禁 + 卸载清理失败时保留 Worker + 卸载后校验与双视图清理
#
# 覆盖安装 / 卸载门禁验收场景：
#   A. 运行 App 时执行安装 / 升级：静默模式下安装器请求 App 正常退出后继续（交互模式为"请关闭后重试"弹窗，
#      无法自动断言，属人工核对项）；退出码 0 且安装目录完整。
#   B. 模拟 `uninstall` 失败（停 WMI 服务）：卸载器退出码 1，**安装文件与 Worker 全部保留**、卸载注册表项与
#      快捷方式保留（用户可"程序和功能"重试），worker.log 记录失败；WMI 恢复后两条订阅仍完整（回调链路未断）。
#   C. 卸载后校验与注册表双视图：重试卸载退出码 0，安装目录删除，四条订阅移除，32 / 64 位视图均无残留壳。
#   D. 显式 /FORCE：同一失败注入下卸载器退出码 0 并删除安装文件（放弃残留订阅的修复能力）。
#   INS-04（2026-11-24）：$inst\Uninstall.exe 改为可传播退出码的启动器，真正的卸载逻辑在
#   UninstallCore.exe；§3 的"退出码 1"断言即覆盖退出码传播，§2 / §3 额外断言两个文件齐全。
#
# 前置：先按 batch1（全新安装）或 batch2（覆盖升级）准备一台已安装的验收机；本批次会卸载并重装一次。
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$evd  = "$repo\temp\vmevidence"
Start-Transcript -Path "$evd\batch7-install-uninstall-gate.log" -Force | Out-Null

$harness = "$PSScriptRoot\AcceptanceHarness\bin\x64\Release\net10.0-windows10.0.19041.0\AcceptanceHarness.exe"
if (-not (Test-Path -LiteralPath $harness -PathType Leaf)) {
    throw "AcceptanceHarness x64 Release binary not found: $harness. Run first: dotnet build scripts/vm-acceptance/AcceptanceHarness/AcceptanceHarness.csproj -c Release -p:Platform=x64"
}

# 注册表视图：INS-01 起安装器写 64 位视图，旧版 32 位安装器写 WOW6432Node —— 两条读取路径都保留
function Get-Reg64([string]$path) {
    return [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry64').OpenSubKey($path)
}
function Get-Reg32([string]$path) {
    return [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry32').OpenSubKey($path)
}
function Get-InstalledDir {
    $key64 = Get-Reg64 'SOFTWARE\GameOptimizer'
    $d = if ($key64) { $key64.GetValue('InstallDir') } else { $null }
    if (-not $d) {
        $key32 = Get-Reg32 'SOFTWARE\GameOptimizer'
        $d = if ($key32) { $key32.GetValue('InstallDir') } else { $null }
    }
    if ($d -and (Test-Path $d)) { return $d }
    foreach ($c in @("$env:ProgramFiles\GameOptimizer", "${env:ProgramFiles(x86)}\GameOptimizer", 'D:\GameOptimizer')) {
        if (Test-Path "$c\GameOptimizer.App.exe") { return $c }
    }
    return $null
}
$script:failures = 0
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:failures++ }
    $mark = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Output "[$mark] $name $detail"
}
function Section([string]$t) { Write-Output "`n========== $t ==========" }
function Read-LogSuffix([string]$path, [long]$offset) {
    try {
        $fs = [System.IO.File]::Open($path, 'Open', 'Read', 'ReadWrite')
        $fs.Seek($offset, 'Begin') | Out-Null
        $reader = New-Object System.IO.StreamReader($fs)
        $text = $reader.ReadToEnd()
        $reader.Close(); $fs.Close()
        return $text
    } catch { return "<读取失败：$_>" }
}
# 两条订阅三件套齐全的个数（0 / 1 / 2）；inspect 输出每个订阅一行 IsComplete=
function Get-CompleteCount([string]$text) {
    return ([regex]::Matches($text, 'IsComplete=True')).Count
}

$inst = Get-InstalledDir
if (-not $inst) { throw "未检测到 GameOptimizer 安装目录（批次前置条件失败：先跑 batch1 或 batch2）" }
$data = "$env:ProgramData\GameOptimizer"
$worker = "$inst\Worker\GameOptimizer.Worker.exe"
$uninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer'
$ownedFilterNames = @('SGuardProcessCreated', 'GameProcessCreated', 'GameProcessExited', 'GameProcessLaunched')
$appShortcut = "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\GameOptimizer\GameOptimizer.lnk"
$setup = Get-ChildItem "$repo\dist\GameOptimizer-*-Setup.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Write-Output "安装目录：$inst"
Write-Output "安装包：$($setup.FullName)"

Section '1. 前置：关闭 App、启用两条订阅（作为卸载清理对象）'
Stop-Process -Name 'GameOptimizer.App' -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
& $harness enable-anticheat $worker | ForEach-Object { Write-Output "  enable-anticheat: $_" }
& $harness enable-affinity $worker  | ForEach-Object { Write-Output "  enable-affinity: $_" }
$insp = (& $harness inspect 2>&1) -join "`n"
Write-Output $insp
Check '两条订阅三件套完整（卸载清理对象已就绪）' ((Get-CompleteCount $insp) -eq 2)

Section '2. 安装门禁：App 运行中执行静默覆盖安装（应请求 App 退出后继续）'
$guiLog = "$data\logs\gui.log"
$offset = (Get-Item $guiLog -ErrorAction SilentlyContinue)?.Length ?? 0
Start-Process "$inst\GameOptimizer.App.exe"
$deadline = (Get-Date).AddSeconds(90)
$ready = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 2
    $newText = ''
    try {
        $fs = [System.IO.File]::Open($guiLog, 'Open', 'Read', 'ReadWrite')
        $fs.Seek($offset, 'Begin') | Out-Null
        $reader = New-Object System.IO.StreamReader($fs)
        $newText = $reader.ReadToEnd(); $reader.Close(); $fs.Close()
    } catch { continue }
    if ($newText -match '状态刷新完成') { $ready = $true; break }
}
Check 'App 已启动并完成状态页首次刷新' $ready
Check '安装前 App 正在运行' ($null -ne (Get-Process -Name 'GameOptimizer.App' -ErrorAction SilentlyContinue))

$p1 = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
Check '静默安装 / 升级退出码 0（App 被请求退出后继续）' ($p1.ExitCode -eq 0) "ExitCode=$($p1.ExitCode)"
Start-Sleep -Seconds 2
Check 'App 已被关闭（不会在运行中被覆盖）' ($null -eq (Get-Process -Name 'GameOptimizer.App' -ErrorAction SilentlyContinue))
Check '安装目录完整（App + Worker + Uninstall.exe 启动器 + UninstallCore.exe）' ((Test-Path "$inst\GameOptimizer.App.exe") -and (Test-Path $worker) -and (Test-Path "$inst\Uninstall.exe") -and (Test-Path "$inst\UninstallCore.exe"))
Check '开始菜单快捷方式在 all-users 位置（INS-05）' (Test-Path $appShortcut)
Check '卸载注册表项在 64 位视图' ($null -ne (Get-Reg64 $uninstallKey))
Check '32 位视图无本工具键' ($null -eq (Get-Reg32 'SOFTWARE\GameOptimizer'))

Section '2.5 INS-02 复制失败注入（覆盖升级路径）：占位锁定 Worker exe → 安装器退出码 2 且卸载注册保持旧版'
$uninstTsBefore = (Get-Item "$inst\Uninstall.exe").LastWriteTime
$lock = [System.IO.File]::Open($worker, 'Open', 'Read', 'None')
try {
    $p15 = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
    Check '复制失败注入：安装器退出码 = 2（EXIT_COPY_FAILED）' ($p15.ExitCode -eq 2) "ExitCode=$($p15.ExitCode)"
    Check '复制失败注入：旧版卸载注册表项未被破坏（64 位视图仍在）' ($null -ne (Get-Reg64 $uninstallKey))
    Check '复制失败注入：安装中止于复制段（Uninstall.exe 未被重写）' ((Get-Item "$inst\Uninstall.exe").LastWriteTime -eq $uninstTsBefore)
} finally {
    $lock.Close()
}
Write-Output '注入结束：继续按批次流程执行（下一节先用正常安装恢复完整目录）'

Section '3. 卸载门禁：注入清理失败（停 WMI）→ 保留 Worker 与安装文件'
$inspBefore = (& $harness inspect 2>&1) -join "`n"
Check '注入前两条订阅仍完整' ((Get-CompleteCount $inspBefore) -eq 2)
$logMark = (Get-Item "$data\logs\worker.log").Length
$svcStartType = (Get-Service WinMgmt).StartType
Write-Output "WinMgmt 原启动类型：$svcStartType"
try {
    Set-Service WinMgmt -StartupType Disabled
    Stop-Service WinMgmt -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Check 'WMI 服务已停止（失败注入就绪）' ((Get-Service WinMgmt).Status -ne 'Running')

    $u1 = Start-Process "$inst\Uninstall.exe" -ArgumentList '/S' -Wait -PassThru
    Check '卸载器退出码 1（清理未完成）' ($u1.ExitCode -eq 1) "ExitCode=$($u1.ExitCode)"
    Start-Sleep -Milliseconds 1500

    Check '安装目录保留（未删除任何程序文件）' (Test-Path $inst)
    Check 'Worker 保留（WMI 回调目标未被删除）' (Test-Path $worker)
    Check '卸载启动器与核心保留（INS-04：可重试）' ((Test-Path "$inst\Uninstall.exe") -and (Test-Path "$inst\UninstallCore.exe"))
    Check '卸载注册表项保留（可从"程序和功能"重试）' ($null -ne (Get-Reg64 $uninstallKey))
    Check '开始菜单快捷方式保留' (Test-Path $appShortcut)

    $newLog = Read-LogSuffix "$data\logs\worker.log" $logMark
    Write-Output '--- worker.log 本次卸载清理记录（仅本次新增）---'
    Write-Output $newLog
    Check 'worker.log 记录了失败的清理步骤' ($newLog -match '卸载清理\[[^\]]+\]：失败')
} finally {
    Section 'finally：恢复 WMI 服务'
    Set-Service WinMgmt -StartupType Automatic
    Start-Service WinMgmt -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
    Write-Output "WinMgmt 状态：$((Get-Service WinMgmt).Status)"
}

Section '4. 失败卸载之后：订阅仍可用（回调链路未断）'
$inspAfter = (& $harness inspect 2>&1) -join "`n"
Write-Output $inspAfter
Check '两条订阅仍完整（订阅仍可用）' ((Get-CompleteCount $inspAfter) -eq 2)
Check 'Consumer 仍指向保留下来的 Worker' ($inspAfter -match 'GameOptimizer\.Worker\.exe')

Section '5. 重试卸载（WMI 正常）→ 退出码 0、目录删除、订阅移除、两个视图无残留'
$u2 = Start-Process "$inst\Uninstall.exe" -ArgumentList '/S' -Wait -PassThru
Check '重试卸载退出码 0' ($u2.ExitCode -eq 0) "ExitCode=$($u2.ExitCode)"
Start-Sleep -Seconds 2
Check '安装目录已删除' (-not (Test-Path $inst))
Check '开始菜单快捷方式已删除' (-not (Test-Path $appShortcut))
Check '64 位视图无残留键' (($null -eq (Get-Reg64 'SOFTWARE\GameOptimizer')) -and ($null -eq (Get-Reg64 $uninstallKey)))
Check '32 位视图无残留壳' (($null -eq (Get-Reg32 'SOFTWARE\GameOptimizer')) -and ($null -eq (Get-Reg32 $uninstallKey)))
$filters = Get-CimInstance -Namespace root/subscription -ClassName __EventFilter |
    Where-Object { $_.Name -in $ownedFilterNames }
Check '四条订阅已移除' ($null -eq $filters) "残留：$($filters.Name -join ',')"

Section '6. /FORCE 路径：同一失败注入下强制卸载（退出码 0，放弃残留订阅的修复能力）'
$p2 = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
Check '重装退出码 0' ($p2.ExitCode -eq 0) "ExitCode=$($p2.ExitCode)"
$inst = Get-InstalledDir
Check '重装后安装目录可定位' ($null -ne $inst) "实际：$inst"
& $harness enable-anticheat $worker | Out-Null
& $harness enable-affinity $worker  | Out-Null
$logMark = (Get-Item "$data\logs\worker.log").Length
try {
    Set-Service WinMgmt -StartupType Disabled
    Stop-Service WinMgmt -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    $u3 = Start-Process "$inst\Uninstall.exe" -ArgumentList '/S /FORCE' -Wait -PassThru
    Check '/FORCE 卸载退出码 0' ($u3.ExitCode -eq 0) "ExitCode=$($u3.ExitCode)"
    Start-Sleep -Seconds 2
    Check '/FORCE 卸载删除了安装目录' (-not (Test-Path $inst))
    $forceLog = Read-LogSuffix "$data\logs\worker.log" $logMark
    Write-Output '--- worker.log 本次 /FORCE 卸载记录 ---'
    Write-Output $forceLog
} finally {
    Section 'finally：恢复 WMI 服务并清理 /FORCE 留下的订阅'
    Set-Service WinMgmt -StartupType Automatic
    Start-Service WinMgmt -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
    # /FORCE 保留了 WMI 订阅（预期）；用真实管理器的精确移除收尾，保证批次可重复运行
    & $harness disable-anticheat | ForEach-Object { Write-Output "  disable-anticheat: $_" }
    & $harness disable-affinity  | ForEach-Object { Write-Output "  disable-affinity: $_" }
    $left = Get-CimInstance -Namespace root/subscription -ClassName __EventFilter |
        Where-Object { $_.Name -in $ownedFilterNames }
    Check '收尾后四条订阅已移除（批次可重复运行）' ($null -eq $left) "残留：$($left.Name -join ',')"
}

Section '批次7 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures
