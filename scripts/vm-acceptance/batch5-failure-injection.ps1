# VM-01 批次5：升级失败注入（MIG-01 失败回退路径）
# 注入方式：禁用并停止 WMI 服务（Winmgmt）→ 覆盖安装新版 → 安装期 migrate-wmi 查询失败 →
# 退出码 1 → NSIS 门禁生效：旧脚本 / 旧订阅 / 旧快捷方式原样保留（旧版可回退）。
# finally 恢复 WMI 服务后：验证旧订阅完好 → 第三次安装重试迁移成功（幂等/可重试）→
# 直接运行 Worker migrate-wmi 得到 AlreadyCurrent×2（重复运行证据）。
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$evd  = "$repo\temp\vmevidence"
Start-Transcript -Path "$evd\batch5-failure-injection.log" -Force | Out-Null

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
# 读取日志文件自 $offset 起的新增内容（异步刷盘由调用方先行等待）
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
function New-LegacySub([string]$filterName, [string]$consumerName, [string]$query, [string]$cmd, [bool]$bind) {
    $fClass = New-Object System.Management.ManagementClass('root/subscription', '__EventFilter', $null)
    $fObj = $fClass.CreateInstance()
    $fObj['Name'] = $filterName; $fObj['EventNamespace'] = 'root/cimv2'; $fObj['QueryLanguage'] = 'WQL'; $fObj['Query'] = $query
    $fObj.Put()
    $cClass = New-Object System.Management.ManagementClass('root/subscription', 'CommandLineEventConsumer', $null)
    $cObj = $cClass.CreateInstance()
    $cObj['Name'] = $consumerName; $cObj['CommandLineTemplate'] = $cmd
    $cObj.Put()
    if ($bind) {
        $bClass = New-Object System.Management.ManagementClass('root/subscription', '__FilterToConsumerBinding', $null)
        $bObj = $bClass.CreateInstance()
        $bObj['Filter'] = $fObj.Path; $bObj['Consumer'] = $cObj.Path
        $bObj.Put()
    }
}

$inst = Get-InstalledDir
if (-not $inst) { throw "未检测到 GameOptimizer 安装目录（批次前置条件失败）" }
Write-Output "实际安装目录：$inst"
$data = "$env:ProgramData\GameOptimizer"
$worker = "$inst\Worker\GameOptimizer.Worker.exe"
$setup = Get-ChildItem "$repo\dist\GameOptimizer-*-Setup.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$legacyPs = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$inst\SetAntiCheatOptimizer.ps1`""

Section '1. 重新预置旧版状态（当前订阅指向 Worker，需先移除再回置旧订阅）'
& $harness disable-anticheat
& $harness disable-affinity
New-Item -ItemType Directory -Force -Path $inst | Out-Null
Set-Content "$inst\SetAntiCheatOptimizer.ps1" '# legacy marker for failure injection'
Set-Content "$inst\GameOptimizer.Core.psm1" '# legacy module'
Set-Content "$inst\启动优化工具.bat" '@echo legacy entry'
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut("$env:USERPROFILE\Desktop\鱼腥味的游戏优化工具箱.lnk"); $lnk.TargetPath = "$inst\启动优化工具.bat"; $lnk.Save()
New-LegacySub 'SGuardProcessCreated' 'SGuardOptimizerConsumer' `
    "SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'goacc-legacy-ac.exe'" `
    "$legacyPs -Silent" $true
New-LegacySub 'GameProcessCreated' 'GameAffinityOptimizerConsumer' `
    "SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'goacc-legacy-game.exe'" `
    "$legacyPs -GameAffinity -Silent" $true
New-LegacySub 'GOAcceptStrayFilter_x' 'GOAcceptStrayConsumer' `
    "SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'never-matches-xyz.exe'" `
    "$legacyPs -FromStray" $false
Write-Output '旧版状态已回置'
Check '旧脚本存在' (Test-Path "$inst\SetAntiCheatOptimizer.ps1")
$preConsumer = Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer -Filter "Name='SGuardOptimizerConsumer'"
Check '旧订阅回调引用旧脚本' ($preConsumer.CommandLineTemplate -match 'SetAntiCheatOptimizer\.ps1')

Section '2. 注入：禁用并停止 WMI 服务，执行覆盖安装'
$logMark = (Get-Item "$data\logs\worker.log").Length
$svcStartType = (Get-Service WinMgmt).StartType
Write-Output "WinMgmt 原启动类型：$svcStartType"
try {
    Set-Service WinMgmt -StartupType Disabled
    Stop-Service WinMgmt -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Check 'WMI 服务已停止' ((Get-Service WinMgmt).Status -ne 'Running')

    $p = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
    Write-Output "安装器退出码：$($p.ExitCode)"
    Check '安装器整体仍完成（迁移失败不阻塞安装）' ($p.ExitCode -eq 0)
    Start-Sleep -Milliseconds 1500  # 等待异步日志刷盘

    Write-Output '--- worker.log 本次安装的迁移记录 ---'
    try {
        $fs = [System.IO.File]::Open("$data\logs\worker.log", 'Open', 'Read', 'ReadWrite')
        $fs.Seek($logMark, 'Begin') | Out-Null
        $reader = New-Object System.IO.StreamReader($fs)
        $newLog = $reader.ReadToEnd(); $reader.Close(); $fs.Close()
        Write-Output $newLog
        Check '迁移以失败告终（旧 WMI 订阅迁移失败）' ($newLog -match '旧 WMI 订阅迁移失败')
        Check '失败原因与 WMI 不可用相关（订阅状态查询失败）' ($newLog -match '订阅状态查询失败|RPC 服务器|服务无法启动|无法连接')
    } catch { Write-Output "读取 worker.log 失败：$_" }

    Section '3. 失败门禁验证：旧入口文件 / 快捷方式原样保留'
    Check '旧脚本 SetAntiCheatOptimizer.ps1 保留' (Test-Path "$inst\SetAntiCheatOptimizer.ps1")
    Check '旧模块 GameOptimizer.Core.psm1 保留' (Test-Path "$inst\GameOptimizer.Core.psm1")
    Check '旧入口 bat 保留' (Test-Path "$inst\启动优化工具.bat")
    Check '旧桌面快捷方式保留' (Test-Path "$env:USERPROFILE\Desktop\鱼腥味的游戏优化工具箱.lnk")
}
finally {
    Section 'finally：恢复 WMI 服务'
    Set-Service WinMgmt -StartupType Automatic
    Start-Service WinMgmt -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 3
    Write-Output "WinMgmt 状态：$((Get-Service WinMgmt).Status)"
}

Section '4. WMI 恢复后：旧订阅原样保留（旧版可回退）'
$consumer = Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer -Filter "Name='SGuardOptimizerConsumer'"
Check '旧反作弊订阅仍引用旧脚本' ($consumer.CommandLineTemplate -match 'SetAntiCheatOptimizer\.ps1')
$consumer2 = Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer -Filter "Name='GameAffinityOptimizerConsumer'"
Check '旧相关性订阅仍引用旧脚本' ($consumer2.CommandLineTemplate -match 'SetAntiCheatOptimizer\.ps1')
$binding = Get-CimInstance -Namespace root/subscription -ClassName __FilterToConsumerBinding | Where-Object { $_.Consumer -match 'SGuardOptimizerConsumer' }
Check '旧绑定仍存在（回调链路未断）' ($null -ne $binding)
$stray = Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer -Filter "Name='GOAcceptStrayConsumer'"
Check '散落旧订阅仍存在（未被半清理）' ($null -ne $stray)

Section '5. 重试：第三次安装（WMI 正常）→ 迁移成功 → 门禁放行删除旧文件'
$retryMark = (Get-Item "$data\logs\worker.log").Length
$p2 = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
Check '重试安装退出码 0' ($p2.ExitCode -eq 0)
Start-Sleep -Milliseconds 1500  # 等待异步日志刷盘
Write-Output '--- worker.log 重试迁移记录（仅本次新增）---'
$retryNew = Read-LogSuffix "$data\logs\worker.log" $retryMark
Write-Output $retryNew
Check '重试后迁移成功' ($retryNew -match '旧 WMI 订阅迁移完成')
Check '重试后旧脚本已删除（门禁放行）' (-not (Test-Path "$inst\SetAntiCheatOptimizer.ps1"))
Check '重试后旧 bat 已删除' (-not (Test-Path "$inst\启动优化工具.bat"))
$newLnk5 = $ws.CreateShortcut("$env:PUBLIC\Desktop\鱼腥味的游戏优化工具箱.lnk")
Check '重试后旧桌面快捷方式已被新安装重建且指向新 App（INS-05：公共桌面）' ((Test-Path "$env:PUBLIC\Desktop\鱼腥味的游戏优化工具箱.lnk") -and ($newLnk5.TargetPath -eq "$inst\GameOptimizer.App.exe")) "目标=$($newLnk5.TargetPath)"
Check '重试后旧"当前用户"桌面快捷方式已清理（INS-05）' (-not (Test-Path "$env:USERPROFILE\Desktop\鱼腥味的游戏优化工具箱.lnk"))
$strayAfter = Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer -Filter "Name='GOAcceptStrayConsumer'"
Check '重试后散落旧订阅已被精确清理' ($null -eq $strayAfter)
$nowConsumer = Get-CimInstance -Namespace root/subscription -ClassName CommandLineEventConsumer -Filter "Name='SGuardOptimizerConsumer'"
Check '订阅现指向 Worker' ($nowConsumer.CommandLineTemplate -match 'GameOptimizer\.Worker\.exe')

Section '6. 幂等：直接运行 Worker migrate-wmi（应 AlreadyCurrent×2）'
$idemMark = (Get-Item "$data\logs\worker.log").Length
& $worker migrate-wmi; $migExit = $LASTEXITCODE
Check 'Worker migrate-wmi 退出码 0' ($migExit -eq 0) "ExitCode=$migExit"
Start-Sleep -Milliseconds 1500  # 等待异步日志刷盘
$idem = Read-LogSuffix "$data\logs\worker.log" $idemMark
Write-Output $idem
Check '重复迁移报告 AlreadyCurrent（幂等）' ($idem -match 'AlreadyCurrent[\s\S]*AlreadyCurrent')

Section '批次5 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures


