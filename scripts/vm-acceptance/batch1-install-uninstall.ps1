# VM-01 批次1（修订版）：基线快照 + 全新安装验证 + Worker 自检 + 静默卸载（保留数据）
# 修订：
#   1) NSIS 为 32 位安装器，但 InstallDir 使用 $PROGRAMFILES64 —— 全新安装默认落在 Program Files。
#   2) INS-01 起注册表统一写 64 位视图（与 App / Worker 的 PerfOptionsBackup / PowerPlan 同视图），
#      脚本按 64 位视图 InstallDir 动态探测，同时保留 32 位视图读取以兼容旧版安装（并断言旧视图已清空）。
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$evd  = "$repo\temp\vmevidence"
Start-Transcript -Path "$evd\batch1-install-uninstall.log" -Force | Out-Null

$script:failures = 0
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if (-not $ok) { $script:failures++ }
    $mark = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Output "[$mark] $name $detail"
}
function Section([string]$t) { Write-Output "`n========== $t ==========" }

# 注册表视图：本版本安装器写 64 位视图（INS-01），旧版 32 位安装器写 WOW6432Node —— 两条读取路径都保留。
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

Section '0. 基线快照（安装前）'
Write-Output "OS: $([Environment]::OSVersion.VersionString)  LogicalProcessors: $([Environment]::ProcessorCount)"
(Get-CimInstance Win32_ComputerSystem | Select-Object NumberOfLogicalProcessors, NumberOfProcessors | Format-List | Out-String).Trim()
Write-Output "--- powercfg /list ---"; powercfg -list
Write-Output "--- powercfg /getactivescheme ---"; powercfg /getactivescheme
Write-Output "--- WMI root\subscription（安装前）---"
Get-CimInstance -Namespace root/subscription -ClassName __EventFilter | Select-Object Name | Out-String
Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer | Select-Object Name | Out-String
Write-Output "--- 注册表（安装前，两个视图）---"
$k64 = Get-Reg64 'SOFTWARE\GameOptimizer'
Write-Output ("SOFTWARE\GameOptimizer(64): " + $(if ($k64) { $k64.GetValue('InstallDir') } else { '<不存在>' }))
$k = Get-Reg32 'SOFTWARE\GameOptimizer'
Write-Output ("SOFTWARE\GameOptimizer(32): " + $(if ($k) { $k.GetValue('InstallDir') } else { '<不存在>' }))
$k2 = Get-Reg32 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer'
Write-Output ("Uninstall\GameOptimizer(32): " + $(if ($k2) { $k2.GetValue('UninstallString') } else { '<不存在>' }))
Write-Output "--- HKLM\SOFTWARE\GameOptimizer（64 位视图，reg query）---"
if (Test-Path 'HKLM:\SOFTWARE\GameOptimizer') { reg query 'HKLM\SOFTWARE\GameOptimizer' /s } else { Write-Output '<不存在>' }
Write-Output "--- ProgramData\GameOptimizer（安装前）---"
if (Test-Path "$env:ProgramData\GameOptimizer") { (Get-ChildItem -Recurse "$env:ProgramData\GameOptimizer" | Select-Object -ExpandProperty FullName | Out-String).Trim() } else { Write-Output '<不存在>' }

Section '0.5 清理本批次前残留安装（如有）——恢复干净状态'
$existing = Get-InstalledDir
if ($existing) {
    Write-Output "检测到残留安装：$existing —— 先静默卸载"
    Start-Process "$existing\Uninstall.exe" -ArgumentList '/S' -Wait
    Start-Sleep -Seconds 2
    Write-Output "残留卸载后安装目录存在：$(Test-Path $existing)"
} else {
    Write-Output '无残留安装'
}
Check '清理后无安装残留' ($null -eq (Get-InstalledDir))

Section '0.7 INS-02 复制失败注入（全新安装路径）：占位锁定 Worker exe → 安装器退出码 2 且不写卸载注册'
$instDefault = "$env:ProgramFiles\GameOptimizer"
New-Item -ItemType Directory -Force -Path "$instDefault\Worker" | Out-Null
Set-Content -Path "$instDefault\Worker\GameOptimizer.Worker.exe" -Value 'placeholder'
$lock = [System.IO.File]::Open("$instDefault\Worker\GameOptimizer.Worker.exe", 'Open', 'Read', 'None')
try {
    $setupProbe = Get-ChildItem "$repo\dist\GameOptimizer-*-Setup.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    $p0 = Start-Process $setupProbe.FullName -ArgumentList '/S' -Wait -PassThru
    Check '复制失败注入：安装器退出码 = 2（EXIT_COPY_FAILED，不再以 0 接受混合目录）' ($p0.ExitCode -eq 2) "ExitCode=$($p0.ExitCode)"
    Check '复制失败注入：未写入卸载注册表项（安装中止于复制段）' ($null -eq (Get-Reg64 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer'))
    Check '复制失败注入：占位文件未被覆盖（仍为本注入写入的内容）' ((Get-Content "$instDefault\Worker\GameOptimizer.Worker.exe" -Raw).Trim() -eq 'placeholder')
    Check '复制失败注入：未安装出 Uninstall.exe（正常段未执行）' (-not (Test-Path "$instDefault\Uninstall.exe"))
} finally {
    $lock.Close()
    Remove-Item -Recurse -Force $instDefault -ErrorAction SilentlyContinue
}
Write-Output '注入现场已清理（解锁并删除占位目录）'

Section '1. 全新安装（Setup.exe /S）'
$setup = Get-ChildItem "$repo\dist\GameOptimizer-*-Setup.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
Write-Output "安装包：$($setup.FullName)  大小：$([math]::Round($setup.Length/1MB,1)) MB  版本：1.0.0"
$p = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
Check '安装器退出码 = 0' ($p.ExitCode -eq 0) "ExitCode=$($p.ExitCode)"

$inst = Get-InstalledDir
Check '安装目录可定位' ($null -ne $inst) "实际安装目录：$inst"
Write-Output "（NSIS 32 位安装器在 x64 系统上：若 32 位视图存在旧 InstallDir 则沿用，否则默认 \$PROGRAMFILES64 = Program Files）"

Section '2. 安装结果验证'
Check 'GameOptimizer.App.exe 存在' (Test-Path "$inst\GameOptimizer.App.exe")
Check 'Worker\GameOptimizer.Worker.exe 存在' (Test-Path "$inst\Worker\GameOptimizer.Worker.exe")
Check 'Uninstall.exe 存在' (Test-Path "$inst\Uninstall.exe")
Write-Output "--- 安装目录顶层内容 ---"
(Get-ChildItem $inst | Select-Object -ExpandProperty Name | Out-String).Trim()
$k3 = Get-Reg64 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer'
$uninstallString = if ($k3) { $k3.GetValue('UninstallString') } else { $null }
$displayVersion = if ($k3) { $k3.GetValue('DisplayVersion') } else { $null }
Check '卸载注册表键存在（64 位视图）' ($null -ne $k3) "UninstallString=$uninstallString Version=$displayVersion"
$k4 = Get-Reg64 'SOFTWARE\GameOptimizer'
$installDir64 = if ($k4) { $k4.GetValue('InstallDir') } else { $null }
Check 'HKLM(64)\Software\GameOptimizer\InstallDir 记录安装目录' ($null -ne $k4 -and $installDir64 -eq $inst) "InstallDir=$installDir64"
# INS-01：安装器在写入 64 位视图后按精确名清理旧版 32 位视图，避免两个视图同名分裂 /
# "程序和功能"出现两条记录。
Check '32 位视图无本工具键（旧版残留已清理）' ($null -eq (Get-Reg32 'SOFTWARE\GameOptimizer')) 'HKLM\SOFTWARE\WOW6432Node\GameOptimizer'
Check '32 位视图无卸载项（旧版残留已清理）' ($null -eq (Get-Reg32 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer')) 'HKLM\SOFTWARE\WOW6432Node\...\Uninstall\GameOptimizer'
# INS-03：NSIS 侧 icacls 的 SID 字面量与 Core 侧唯一基线 DataDirectoryAclBaseline（SYSTEM /
# Administrators / Users + (OI)(CI)，WellKnownSidType 展开即这三个 SID）做常量文本比对 ——
# 两侧各自演化时本断言翻红；不解析 C# 源码、不引入构建期联动（比对的是 .nsi 文本与既定常量）。
$nsiText = Get-Content "$repo\src\Installer\GameOptimizer.nsi" -Raw
$nsiSids = [regex]::Matches($nsiText, '\*S-1-5-\d+(?:-\d+)*:\(OI\)\(CI\)(F|RX)') |
    ForEach-Object { $_.Value } | Select-Object -Unique
$expectedBaselineSids = @(
    '*S-1-5-18:(OI)(CI)F',      # LocalSystemSid      → SYSTEM 完全控制
    '*S-1-5-32-544:(OI)(CI)F',  # BuiltinAdministratorsSid → Administrators 完全控制
    '*S-1-5-32-545:(OI)(CI)RX'  # BuiltinUsersSid     → Users 只读 / 执行
)
$missing = $expectedBaselineSids | Where-Object { $_ -notin $nsiSids }
$extra = $nsiSids | Where-Object { $_ -notin $expectedBaselineSids }
Check 'NSIS ACL 字面量与 DataDirectoryAclBaseline 基线一致（INS-03 常量比对）' (-not $missing -and -not $extra) "缺失：[$($missing -join ', ')] 多出：[$($extra -join ', ')]"
Check '开始菜单快捷方式 GameOptimizer.lnk（all-users）' (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\GameOptimizer\GameOptimizer.lnk")
Check '开始菜单快捷方式 卸载 GameOptimizer.lnk（all-users）' (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\GameOptimizer\卸载 GameOptimizer.lnk")
Check '桌面快捷方式 鱼腥味的游戏优化工具箱.lnk（公共桌面）' (Test-Path "$env:PUBLIC\Desktop\鱼腥味的游戏优化工具箱.lnk")
Write-Output '（INS-05：SetShellVarContext all —— 快捷方式写入 all-users 公共开始菜单 / 公共桌面，与提权账户无关）'

Section '3. ProgramData 数据目录与 ACL'
$data = "$env:ProgramData\GameOptimizer"
Check '数据目录存在' (Test-Path $data)
Write-Output "--- icacls 输出 ---"
$acl = (icacls $data 2>&1) -join "`n"
Write-Output $acl
$sysLine = ($acl -split "`n") | Where-Object { $_ -match 'S-1-5-18|\\SYSTEM' } | Select-Object -First 1
$admLine = ($acl -split "`n") | Where-Object { $_ -match 'S-1-5-32-544|Administrators' } | Select-Object -First 1
$usrLine = ($acl -split "`n") | Where-Object { $_ -match 'S-1-5-32-545|\\Users' } | Select-Object -First 1
Check 'ACL：SYSTEM 完全控制 (OI)(CI)(F)' ($null -ne $sysLine -and $sysLine -match '\(OI\)\(CI\)\(F\)')
Check 'ACL：Administrators 完全控制 (OI)(CI)(F)' ($null -ne $admLine -and $admLine -match '\(OI\)\(CI\)\(F\)')
Check 'ACL：Users 只读/执行 (OI)(CI)(RX)' ($null -ne $usrLine -and $usrLine -match '\(OI\)\(CI\)\(RX\)')

Section '3.5 数据目录 ACL 漂移修复（ACL-01：已存在目录与 games.json 也会被修复）'
$worker = "$inst\Worker\GameOptimizer.Worker.exe"
if (Test-Path $data) {
    icacls $data /grant '*S-1-1-0:(OI)(CI)F' | Out-Null
    if (Test-Path "$data\games.json") { icacls "$data\games.json" /grant '*S-1-1-0:F' | Out-Null }
}
$drifted = (icacls $data 2>&1) -join "`n"
Check '漂移已注入（Everyone 授权出现）' ($drifted -match 'S-1-1-0|Everyone')
$workerLogBefore = (Get-Item "$data\logs\worker.log" -ErrorAction SilentlyContinue)?.Length ?? 0
$p0 = Start-Process $worker -ArgumentList '--version' -Wait -PassThru
Check 'Worker --version 退出码 0（修复触发于 Program.Main 的供应步骤）' ($p0.ExitCode -eq 0) "ExitCode=$($p0.ExitCode)"
$repaired = (icacls $data 2>&1) -join "`n"
Check '修复后目录无 Everyone 授权' (-not ($repaired -match 'S-1-1-0'))
$sysLine2 = ($repaired -split "`n") | Where-Object { $_ -match 'S-1-5-18|\\SYSTEM' } | Select-Object -First 1
Check '修复后基线仍在（SYSTEM (OI)(CI)(F)）' ($null -ne $sysLine2 -and $sysLine2 -match '\(OI\)\(CI\)\(F\)')
if (Test-Path "$data\games.json") {
    $fileAcl = (icacls "$data\games.json" 2>&1) -join "`n"
    Check '修复后 games.json 无独立授权（继承数据目录）' (-not ($fileAcl -match 'S-1-1-0'))
}
$repairLog = Get-Content "$data\logs\worker.log" | Select-Object -Skip 0 | Select-String -Pattern '已按基线修复|数据目录 ACL' | Select-Object -Last 4
Write-Output "--- worker.log（修复留痕）---"
$repairLog | ForEach-Object { $_.Line }
Check 'worker.log 记录修复动作（修复前审计不缺席）' ($null -ne ($repairLog | Where-Object { $_.Line -match '已按基线修复' }))

Section '4. Worker 自检（selfcheck / --version / 用法错误）'
$worker = "$inst\Worker\GameOptimizer.Worker.exe"
$p1 = Start-Process $worker -ArgumentList '--version' -Wait -PassThru
Check 'Worker --version 退出码 0' ($p1.ExitCode -eq 0) "ExitCode=$($p1.ExitCode)"
$p2 = Start-Process $worker -ArgumentList 'selfcheck' -Wait -PassThru
Check 'Worker selfcheck 退出码 0' ($p2.ExitCode -eq 0) "ExitCode=$($p2.ExitCode)"
$p3 = Start-Process $worker -ArgumentList 'bogus-command' -Wait -PassThru
Check 'Worker 未知命令退出码 2' ($p3.ExitCode -eq 2) "ExitCode=$($p3.ExitCode)"
Write-Output '--- worker.log（selfcheck 后）---'
Get-Content "$data\logs\worker.log" -Tail 10

Section '5. 安装期 migrate-wmi 记录（干净机器：NotPresent×2 安全门）'
Select-String -Path "$data\logs\worker.log" -Pattern '迁移' | Select-Object -Last 6 | ForEach-Object { $_.Line }

Section '6. App 启动冒烟（gui.log 证据）'
$guiLog = "$data\logs\gui.log"
$offset = (Get-Item $guiLog -ErrorAction SilentlyContinue)?.Length ?? 0
Start-Process "$inst\GameOptimizer.App.exe"
$deadline = (Get-Date).AddSeconds(90)
$ready = $false
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Seconds 2
    try {
        $fs = [System.IO.File]::Open($guiLog, 'Open', 'Read', 'ReadWrite')
        $fs.Seek($offset, 'Begin') | Out-Null
        $reader = New-Object System.IO.StreamReader($fs)
        $newText = $reader.ReadToEnd(); $reader.Close(); $fs.Close()
    } catch { continue }
    if ($newText -match '状态刷新完成') { $ready = $true; $newTextSnapshot = $newText; break }
}
Check 'App 启动并完成状态页首次刷新' $ready
Write-Output '--- gui.log 本次启动片段 ---'
if ($newTextSnapshot) { $newTextSnapshot -split "`n" | Select-String -Pattern 'App 启动|导入|迁移|核对|状态刷新完成' | ForEach-Object { $_.Line } }
Stop-Process -Name 'GameOptimizer.App' -Force -ErrorAction SilentlyContinue

Section '7. 静默卸载（/S，MessageBox 默认"否"= 保留数据）'
$workerLogLen = (Get-Item "$data\logs\worker.log").Length
$p4 = Start-Process "$inst\Uninstall.exe" -ArgumentList '/S' -Wait -PassThru
Check '卸载器退出码 0' ($p4.ExitCode -eq 0) "ExitCode=$($p4.ExitCode)"
Start-Sleep -Seconds 2
Check "安装目录已删除（$inst）" (-not (Test-Path $inst))
Check '开始菜单 GameOptimizer 目录已删除（all-users）' (-not (Test-Path "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\GameOptimizer"))
Check '桌面快捷方式已删除（公共桌面）' (-not (Test-Path "$env:PUBLIC\Desktop\鱼腥味的游戏优化工具箱.lnk"))
Check '卸载注册表键已删除（64 位视图）' ($null -eq (Get-Reg64 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer'))
Check 'HKLM(64)\Software\GameOptimizer 已删除（含 PerfOptionsBackup / PowerPlan）' ($null -eq (Get-Reg64 'SOFTWARE\GameOptimizer'))
# INS-01 验收：卸载后 32 / 64 位两个视图都不留空壳（旧版 32 位安装器的残留键一并清理）
Check '卸载后 32 位视图无残留壳' ($null -eq (Get-Reg32 'SOFTWARE\GameOptimizer')) 'WOW6432Node\GameOptimizer'
Check '卸载后 32 位视图无卸载项残留' ($null -eq (Get-Reg32 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\GameOptimizer')) 'WOW6432Node\...\Uninstall\GameOptimizer'
Check '用户数据保留（keep-data 路径）' (Test-Path "$data\logs\worker.log")
Write-Output '--- worker.log 卸载清理记录（本次新增）---'
try {
    $fs = [System.IO.File]::Open("$data\logs\worker.log", 'Open', 'Read', 'ReadWrite')
    $fs.Seek($workerLogLen, 'Begin') | Out-Null
    $reader = New-Object System.IO.StreamReader($fs)
    $reader.ReadToEnd() -split "`n" | Where-Object { $_ -match '卸载清理|迁移' } | ForEach-Object { Write-Output $_ }
    $reader.Close(); $fs.Close()
} catch { Write-Output "读取 worker.log 失败：$_" }
Write-Output '--- 卸载后 WMI 订阅（应只有系统自带）---'
(Get-CimInstance -Namespace root/subscription -ClassName __EventFilter | Select-Object -ExpandProperty Name | Out-String).Trim()
(Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer | Select-Object -ExpandProperty Name | Out-String).Trim()

Section '批次1 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures
