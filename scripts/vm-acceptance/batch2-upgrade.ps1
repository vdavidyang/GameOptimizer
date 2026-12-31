# VM-01 批次2：旧版升级成功场景（MIG-01 全链路）
# 预置旧版状态（脚本版入口文件 + 旧 WMI 订阅 + 旧用户配置），覆盖安装新版：
#   1) 安装期 migrate-wmi = 安全门：旧订阅替换为 Worker 回调，WQL 基于内置默认（机器级配置尚不存在）
#   2) 旧入口文件仅在迁移成功后删除；$INSTDIR\games.json 保留作为导入来源
#   3) 首次 App 启动：导入旧配置 → 备份改名 → 后台核对发现 WQL 漂移 → 重建为最终配置的 WQL
# 记录安装器执行后与首次启动后的 Filter.Query / Consumer 命令行 / Binding 三份证据。
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$evd  = "$repo\temp\vmevidence"
Start-Transcript -Path "$evd\batch2-upgrade.log" -Force | Out-Null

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
function Dump-Wmi([string]$tag) {
    Write-Output "--- WMI 快照 [$tag] ---"
    foreach ($cls in '__EventFilter','CommandLineEventConsumer','__FilterToConsumerBinding') {
        Write-Output "[$cls]"
        Get-CimInstance -Namespace root/subscription -ClassName $cls | ForEach-Object {
            if ($cls -eq '__EventFilter') { Write-Output "  Filter '$($_.Name)': $($_.Query)" }
            elseif ($cls -eq 'CommandLineEventConsumer') { Write-Output "  Consumer '$($_.Name)': $($_.CommandLineTemplate)  [WorkDir=$($_.WorkingDirectory)]" }
            else { Write-Output "  Binding Filter=$($_.Filter) Consumer=$($_.Consumer)" }
        }
    }
}

# 安装目标目录预测：NSIS 优先沿用 64 位视图 InstallDir（本版本），其次 32 位视图（旧版遗留），
# 都没有时默认 $PROGRAMFILES64（= Program Files）
$key64 = Get-Reg64 'SOFTWARE\GameOptimizer'
$inst = if ($key64) { $key64.GetValue('InstallDir') } else { $null }
if (-not $inst) {
    $key32 = Get-Reg32 'SOFTWARE\GameOptimizer'
    $inst = if ($key32) { $key32.GetValue('InstallDir') } else { $null }
}
if (-not $inst) { $inst = "$env:ProgramFiles\GameOptimizer" }
Write-Output "预测安装目录（预置旧版状态于此）：$inst"
$data = "$env:ProgramData\GameOptimizer"
$setup = Get-ChildItem "$repo\dist\GameOptimizer-*-Setup.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1

Section '1. 预置旧版状态（脚本版入口文件 / 快捷方式 / WMI 订阅 / 用户配置）'
New-Item -ItemType Directory -Force -Path $inst, "$inst\core", "$env:LOCALAPPDATA\GameOptimizer" | Out-Null

# 旧版入口文件（NSIS 在 migrate-wmi 成功后删除的精确清单）
Set-Content -Path "$inst\SetAntiCheatOptimizer.ps1"    -Value '# legacy marker script'
Set-Content -Path "$inst\GameOptimizer.Core.psm1"      -Value '# legacy module'
Set-Content -Path "$inst\core\legacy-core.txt"         -Value 'legacy core payload'
Set-Content -Path "$inst\启动优化工具.bat"              -Value '@echo legacy entry'
Set-Content -Path "$inst\GameOptimizer.GuiHost.exe"            -Value 'legacy host'
Set-Content -Path "$inst\GameOptimizer.GuiHost.dll"            -Value 'legacy host'
Set-Content -Path "$inst\GameOptimizer.GuiHost.pdb"            -Value 'legacy host'
Set-Content -Path "$inst\GameOptimizer.GuiHost.deps.json"      -Value '{}'
Set-Content -Path "$inst\GameOptimizer.GuiHost.runtimeconfig.json" -Value '{}'
$ws = New-Object -ComObject WScript.Shell
$lnk1 = $ws.CreateShortcut("$env:APPDATA\Microsoft\Windows\Start Menu\Programs\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"); $lnk1.TargetPath = "$inst\启动优化工具.bat"; $lnk1.Save()
$lnk2 = $ws.CreateShortcut("$env:USERPROFILE\Desktop\鱼腥味的游戏优化工具箱.lnk"); $lnk2.TargetPath = "$inst\启动优化工具.bat"; $lnk2.Save()
Write-Output '旧版入口文件与快捷方式已写入'

# 旧版 WMI 订阅（稳定命名 + 一条散落副本，全部引用旧脚本文件名）
$ns = 'root/subscription'
function New-LegacySub([string]$filterName, [string]$consumerName, [string]$query, [string]$cmd, [bool]$bind) {
    $fClass = New-Object System.Management.ManagementClass($ns, '__EventFilter', $null)
    $fObj = $fClass.CreateInstance()
    $fObj['Name'] = $filterName; $fObj['EventNamespace'] = 'root/cimv2'; $fObj['QueryLanguage'] = 'WQL'; $fObj['Query'] = $query
    $fObj.Put()
    $cClass = New-Object System.Management.ManagementClass($ns, 'CommandLineEventConsumer', $null)
    $cObj = $cClass.CreateInstance()
    $cObj['Name'] = $consumerName; $cObj['CommandLineTemplate'] = $cmd
    $cObj.Put()
    if ($bind) {
        $bClass = New-Object System.Management.ManagementClass($ns, '__FilterToConsumerBinding', $null)
        $bObj = $bClass.CreateInstance()
        $bObj['Filter'] = $fObj.Path; $bObj['Consumer'] = $cObj.Path
        $bObj.Put()
    }
}
$legacyPs = "powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$inst\SetAntiCheatOptimizer.ps1`""
New-LegacySub 'SGuardProcessCreated' 'SGuardOptimizerConsumer' `
    "SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'goacc-legacy-ac.exe'" `
    "$legacyPs -Silent" $true
New-LegacySub 'GameProcessCreated' 'GameAffinityOptimizerConsumer' `
    "SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'goacc-legacy-game.exe'" `
    "$legacyPs -GameAffinity -Silent" $true
New-LegacySub 'GOAcceptStrayFilter_x' 'GOAcceptStrayConsumer' `
    "SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'never-matches-xyz.exe'" `
    "$legacyPs -FromStray" $false
Write-Output '旧版 WMI 订阅已写入（2 稳定命名 + 1 散落副本）'
Dump-Wmi '安装前（旧版状态）'

# 旧版用户配置：安装目录副本（较旧） + 当前用户 LocalAppData 副本（较新，冲突胜出方）
$legacyInst = @'
[
  { "Name": "旧版测试游戏A安装目录版", "Process": "goacc-legacy-game.exe", "Cpu": 2, "Io": 2 },
  { "Name": "旧版安装目录游戏B", "Process": "goacc-legacy-inst.exe", "Cpu": 3, "Io": 3 },
  { "AntiCheat": [ { "Name": "旧版反作弊安装目录", "Process": "goacc-legacy-ac2.exe", "Priority": "Idle" } ] }
]
'@
$legacyUser = @'
[
  { "Name": "旧版测试游戏A", "Process": "goacc-legacy-game.exe", "Cpu": 3, "Io": 3 },
  { "AntiCheat": [ { "Name": "旧版反作弊测试", "Process": "goacc-legacy-ac.exe", "Priority": "Idle" } ] }
]
'@
Set-Content -Path "$inst\games.json" -Value $legacyInst -Encoding UTF8
(Get-Item "$inst\games.json").LastWriteTime = (Get-Date).AddHours(-2)
Set-Content -Path "$env:LOCALAPPDATA\GameOptimizer\games.json" -Value $legacyUser -Encoding UTF8
(Get-Item "$env:LOCALAPPDATA\GameOptimizer\games.json").LastWriteTime = (Get-Date).AddHours(-1)
Write-Output '旧版用户配置已写入（安装目录 -2h / LocalAppData -1h）'

Section '2. 覆盖安装新版（Setup.exe /S）'
$p = Start-Process $setup.FullName -ArgumentList '/S' -Wait -PassThru
Check '安装器退出码 = 0' ($p.ExitCode -eq 0) "ExitCode=$($p.ExitCode)"

$actual = Get-InstalledDir
Check '实际安装目录与预置目录一致' ($actual -eq $inst) "实际=$actual 预测=$inst"
$worker = "$inst\Worker\GameOptimizer.Worker.exe"

Section '3. 安装期迁移验证（安全门：migrate-wmi 成功后删除旧入口文件）'
Write-Output "--- worker.log 迁移记录 ---"
Get-Content "$data\logs\worker.log" -Tail 25
$migLines = Get-Content "$data\logs\worker.log" -Tail 25 | Out-String
Check '迁移[反作弊自动优化]：Migrated' ($migLines -match '迁移\[反作弊自动优化\]：Migrated')
Check '迁移[游戏CPU相关性]：Migrated' ($migLines -match '迁移\[游戏CPU相关性\]：Migrated')
Check '散落旧订阅已清理 1 条' ($migLines -match '散落旧订阅 1 条')

Check '旧脚本 SetAntiCheatOptimizer.ps1 已删除' (-not (Test-Path "$inst\SetAntiCheatOptimizer.ps1"))
Check '旧模块 GameOptimizer.Core.psm1 已删除' (-not (Test-Path "$inst\GameOptimizer.Core.psm1"))
Check '旧 core 目录已删除' (-not (Test-Path "$inst\core"))
Check '旧入口 bat 已删除' (-not (Test-Path "$inst\启动优化工具.bat"))
Check '旧 GuiHost.exe 已删除' (-not (Test-Path "$inst\GameOptimizer.GuiHost.exe"))
Check '旧开始菜单快捷方式已删除' (-not (Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\GameOptimizer\鱼腥味的游戏优化工具箱(脚本版).lnk"))
$newLnk = $ws.CreateShortcut("$env:PUBLIC\Desktop\鱼腥味的游戏优化工具箱.lnk")
Check '旧桌面快捷方式已被新安装重建且指向新 App（INS-05：公共桌面）' ((Test-Path "$env:PUBLIC\Desktop\鱼腥味的游戏优化工具箱.lnk") -and ($newLnk.TargetPath -eq "$inst\GameOptimizer.App.exe")) "目标=$($newLnk.TargetPath)"
Check '旧"当前用户"桌面快捷方式已随迁移成功清理（INS-05）' (-not (Test-Path "$env:USERPROFILE\Desktop\鱼腥味的游戏优化工具箱.lnk"))
Check '$INSTDIR\games.json 保留（导入来源）' (Test-Path "$inst\games.json")
Check '机器级 games.json 此时尚不存在（导入未发生）' (-not (Test-Path "$data\games.json"))

Section '4. 安装器执行后的订阅状态（应基于内置默认 WQL + Worker 回调）'
Dump-Wmi '安装器执行后'
& $harness inspect 2>&1 | Tee-Object -Variable insp | Out-Null
Write-Output ($insp -join "`n")
Check '安装后：反作弊 Filter.Query 含内置默认 SGuard64.exe' (($insp -join "`n") -match 'SGuard64\.exe')
Check '安装后：相关性 Filter.Query 含内置默认 League of Legends.exe' (($insp -join "`n") -match 'League of Legends\.exe')
Check '安装后：Consumer 命令行指向 Worker（optimize-anticheat）' (($insp -join "`n") -match 'GameOptimizer\.Worker\.exe"\s+optimize-anticheat')
Check '安装后：订阅三件套完整' (($insp -join "`n") -match 'IsComplete=True')
& $harness worker-callback $worker optimize-anticheat 2>&1 | ForEach-Object { Write-Output "回调命令行核验：$_" }

Section '5. 首次 App 启动（导入旧配置 → 核对收敛）'
$guiLog = "$data\logs\gui.log"
$offset = (Get-Item $guiLog).Length
Start-Process "$inst\GameOptimizer.App.exe"
$deadline = (Get-Date).AddSeconds(120)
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
    if ($newText -match '后台维护完成：启动维护') { $ready = $true; break }
}
Check 'App 启动并完成后台核对' $ready
Write-Output "--- gui.log 本次启动片段 ---"
try {
    $fs = [System.IO.File]::Open($guiLog, 'Open', 'Read', 'ReadWrite')
    $fs.Seek($offset, 'Begin') | Out-Null
    $reader = New-Object System.IO.StreamReader($fs)
    $reader.ReadToEnd() -split "`n" | Select-String -Pattern 'App 启动|导入|迁移|核对|备份' | ForEach-Object { $_.Line }
    $reader.Close(); $fs.Close()
} catch { }
Stop-Process -Name 'GameOptimizer.App' -Force -ErrorAction SilentlyContinue

Section '6. 首次启动后验证（导入 + 备份 + WQL 收敛）'
Check '机器级 games.json 已创建（导入结果）' (Test-Path "$data\games.json")
Write-Output "--- 机器级 games.json ---"
Get-Content "$data\games.json"
$machine = Get-Content "$data\games.json" -Raw
Check '导入含旧版游戏 goacc-legacy-game.exe' ($machine -match 'goacc-legacy-game\.exe')
Check '导入含旧版游戏 goacc-legacy-inst.exe' ($machine -match 'goacc-legacy-inst\.exe')
Check '导入含旧版反作弊 goacc-legacy-ac.exe' ($machine -match 'goacc-legacy-ac\.exe')
Check '导入含旧版反作弊 goacc-legacy-ac2.exe' ($machine -match 'goacc-legacy-ac2\.exe')
$uBak = Get-ChildItem "$env:LOCALAPPDATA\GameOptimizer\games.json.migrated-*.bak" -ErrorAction SilentlyContinue
Check '用户配置已改名备份（migrated-<用户>-<ts>.bak）' ($null -ne $uBak -and $uBak.Count -ge 1) "$($uBak.FullName)"
$iBak = Get-ChildItem "$inst\games.json.migrated-*.bak" -ErrorAction SilentlyContinue
Check '安装目录配置已改名备份（migrated-安装目录-<ts>.bak）' ($null -ne $iBak -and $iBak.Count -ge 1) "$($iBak.FullName)"

Dump-Wmi '首次启动后（应收敛为导入配置的 WQL）'
& $harness inspect 2>&1 | Tee-Object -Variable insp2 | Out-Null
Write-Output ($insp2 -join "`n")
$insp2Text = $insp2 -join "`n"
Check '启动后：反作弊 WQL 已收敛为导入配置（goacc-legacy-ac.exe）' ($insp2Text -match 'goacc-legacy-ac\.exe')
Check '启动后：反作弊 WQL 含第二个旧配置 goacc-legacy-ac2.exe' ($insp2Text -match 'goacc-legacy-ac2\.exe')
Check '启动后：相关性 WQL 已收敛为导入配置（goacc-legacy-game.exe）' ($insp2Text -match 'goacc-legacy-game\.exe')
Check '启动后：WQL 不再包含内置默认 SGuard64.exe（漂移已重建）' ($insp2Text -notmatch 'SGuard64\.exe')
Check '启动后：Consumer 命令行仍指向 Worker' ($insp2Text -match 'GameOptimizer\.Worker\.exe')
Check '启动后：订阅三件套完整' ($insp2Text -match 'IsComplete=True')

Section '批次2 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures

