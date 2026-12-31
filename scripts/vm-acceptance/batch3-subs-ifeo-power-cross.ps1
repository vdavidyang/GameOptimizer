# VM-01 批次3：订阅完整性（三件套 + 精确删除不误伤第三方对象）、IFEO 快照/精确还原/NotOwned、
# 电源计划生命周期、Cross 缓存清理（伪造目录树 + 非法路径 + 父级标记 + 预览/确认 + 游戏进程占用阻断）。
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$evd  = "$repo\temp\vmevidence"

# 运行前将该 GUID 改为本次 VM 验收开始时的活动电源方案 GUID。
$baselinePlanGuid = 'b3700455-1a40-4754-9352-fc99a63055db'
Start-Transcript -Path "$evd\batch3-subscriptions-ifeo-powerplan-cross.log" -Force | Out-Null

$harness = "$PSScriptRoot\AcceptanceHarness\bin\x64\Release\net10.0-windows10.0.19041.0\AcceptanceHarness.exe"
if (-not (Test-Path -LiteralPath $harness -PathType Leaf)) {
    throw "AcceptanceHarness x64 Release binary not found: $harness. Run first: dotnet build scripts/vm-acceptance/AcceptanceHarness/AcceptanceHarness.csproj -c Release -p:Platform=x64"
}

# 仅读 32 位视图 InstallDir（兼容旧版 32 位安装器）；现行 64 位视图写入不在此处读取，找不到时回退默认 Program Files 等候选目录
function Get-Reg32([string]$path) {
    return [Microsoft.Win32.RegistryKey]::OpenBaseKey('LocalMachine', 'Registry32').OpenSubKey($path)
}
function Get-InstalledDir {
    $key32 = Get-Reg32 'SOFTWARE\GameOptimizer'
    $d = if ($key32) { $key32.GetValue('InstallDir') } else { $null }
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

$inst = Get-InstalledDir
if (-not $inst) { throw "未检测到 GameOptimizer 安装目录（批次前置条件失败）" }
Write-Output "实际安装目录：$inst"
$worker = "$inst\Worker\GameOptimizer.Worker.exe"
$ns = 'root/subscription'

Section '0. 清理上一轮残留（若有）：产品电源计划与活动方案复位'
$leftover = powercfg /list | Out-String
if ($leftover -match 'af527407-532b-4391-90c8-5e943dd66c90') {
    Write-Output '检测到上轮残留的产品电源计划，先恢复活动方案再删除'
    powercfg /setactive $baselinePlanGuid
    powercfg /delete af527407-532b-4391-90c8-5e943dd66c90
    Remove-ItemProperty -Path 'HKLM:\SOFTWARE\GameOptimizer\PowerPlan' -Name 'PreviousActiveSchemeGuid' -ErrorAction SilentlyContinue
}
Write-Output "--- 复位后电源方案列表 ---"
powercfg /list

Section '1. 订阅完整性：第三方对象保护 + 启用/停用三件套'
# 预置"第三方"订阅（非本工具命名，指向恒不匹配进程与无害命令）
$fClass = New-Object System.Management.ManagementClass($ns, '__EventFilter', $null)
$f = $fClass.CreateInstance(); $f['Name']='GOAcceptForeignFilter'; $f['EventNamespace']='root/cimv2'; $f['QueryLanguage']='WQL'
$f['Query']="SELECT * FROM __InstanceCreationEvent WITHIN 5 WHERE TargetInstance ISA 'Win32_Process' AND TargetInstance.Name = 'go-accept-foreign-never.exe'"; $f.Put()
$cClass = New-Object System.Management.ManagementClass($ns, 'CommandLineEventConsumer', $null)
$c = $cClass.CreateInstance(); $c['Name']='GOAcceptForeignConsumer'; $c['CommandLineTemplate']='cmd.exe /c echo foreign-subscriber'; $c.Put()
$bClass = New-Object System.Management.ManagementClass($ns, '__FilterToConsumerBinding', $null)
$b = $bClass.CreateInstance(); $b['Filter']=$f.Path; $b['Consumer']=$c.Path; $b.Put()
Write-Output '第三方测试订阅已创建（GOAcceptForeign*）'

Write-Output '--- 启用两类订阅（经 Core 用例，等价自动优化页开关）---'
& $harness enable-anticheat $worker
& $harness enable-affinity $worker
& $harness inspect

$insp = (& $harness inspect | Out-String)
Check '反作弊订阅三件套完整' ($insp -match '\[反作弊\][\s\S]*IsComplete=True')
Check '相关性订阅三件套完整' ($insp -match '\[相关性\][\s\S]*IsComplete=True')
Check '反作弊回调命令行 = Worker 绝对路径 + optimize-anticheat' ($insp -match [regex]::Escape("`"$worker`" optimize-anticheat"))
Check '相关性回调命令行 = Worker 绝对路径 + optimize-game-affinity' ($insp -match [regex]::Escape("`"$worker`" optimize-game-affinity"))
$foreign = Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer -Filter "Name='GOAcceptForeignConsumer'"
Check '启用后第三方消费者仍在' ($null -ne $foreign)

Write-Output '--- 停用两类订阅 ---'
& $harness disable-anticheat
& $harness disable-affinity
& $harness inspect
$insp2 = (& $harness inspect | Out-String)
$acConsumerGone = $null -eq (Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer -Filter "Name='SGuardOptimizerConsumer'")
$acFilterGone = $null -eq (Get-CimInstance -Namespace $ns -ClassName __EventFilter -Filter "Name='SGuardProcessCreated'")
$acBindingGone = $null -eq (Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding | Where-Object { $_.Consumer -match 'SGuardOptimizerConsumer' })
Check '停用后反作弊 filter/consumer/binding 全部不存在' ($acConsumerGone -and $acFilterGone -and $acBindingGone) "filter=$acFilterGone consumer=$acConsumerGone binding=$acBindingGone"
$gaConsumerGone = $null -eq (Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer -Filter "Name='GameAffinityOptimizerConsumer'")
$gaFilterGone = $null -eq (Get-CimInstance -Namespace $ns -ClassName __EventFilter -Filter "Name='GameProcessCreated'")
$gaBindingGone = $null -eq (Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding | Where-Object { $_.Consumer -match 'GameAffinityOptimizerConsumer' })
Check '停用后相关性 filter/consumer/binding 全部不存在' ($gaConsumerGone -and $gaFilterGone -and $gaBindingGone) "filter=$gaFilterGone consumer=$gaConsumerGone binding=$gaBindingGone"
$foreignAfter = Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer -Filter "Name='GOAcceptForeignConsumer'"
Check '停用后第三方消费者仍完好（未误删）' ($null -ne $foreignAfter)
$foreignFilter = Get-CimInstance -Namespace $ns -ClassName __EventFilter -Filter "Name='GOAcceptForeignFilter'"
Check '停用后第三方筛选器仍完好' ($null -ne $foreignFilter)
$fBind = Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding | Where-Object { $_.Filter -match 'GOAcceptForeignFilter' }
Check '停用后第三方绑定仍完好' ($null -ne $fBind)
# 清理第三方测试对象
(Get-CimInstance -Namespace $ns -ClassName __FilterToConsumerBinding | Where-Object { $_.Filter -match 'GOAcceptForeignFilter' }) | Remove-CimInstance
(Get-CimInstance -Namespace $ns -ClassName CommandLineEventConsumer -Filter "Name='GOAcceptForeignConsumer'") | Remove-CimInstance
(Get-CimInstance -Namespace $ns -ClassName __EventFilter -Filter "Name='GOAcceptForeignFilter'") | Remove-CimInstance
Write-Output '第三方测试订阅已清理'

Section '2. IFEO 精确快照与还原（含异构值类型 / 无关值保护 / NotOwned）'
$proc = 'goacc-ifeo-target.exe'
$ifeoKey = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$proc"
# 预置：进程键 + PerfOptions（CpuPriorityClass 为 REG_SZ 类型、值 "7"）+ 他人值 Debugger / GlobalFlag
New-Item -ItemType Directory -Force -Path "$ifeoKey\PerfOptions" | Out-Null
Set-ItemProperty -Path "$ifeoKey\PerfOptions" -Name 'CpuPriorityClass' -Value '7' -Type String
Set-ItemProperty -Path $ifeoKey -Name 'Debugger' -Value 'fake-debugger.exe' -Type String
Set-ItemProperty -Path $ifeoKey -Name 'GlobalFlag' -Value 0x1234 -Type DWord
Write-Output "预置完成：CpuPriorityClass=REG_SZ '7'，Debugger/GlobalFlag 为他人值"
Check 'IFEO 备份子键初始不存在（根键允许因上轮运行残留空壳）' (-not (Test-Path 'HKLM:\SOFTWARE\GameOptimizer\PerfOptionsBackup\goacc-ifeo-target.exe'))

& $harness ifeo-set $proc High Normal
Write-Output "--- 启用后 PerfOptions 实际值 ---"
$reg = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$proc\PerfOptions")
Write-Output ("CpuPriorityClass Kind={0} Value={1}" -f $reg.GetValueKind('CpuPriorityClass'), $reg.GetValue('CpuPriorityClass'))
Write-Output ("IoPriority Kind={0} Value={1}" -f $reg.GetValueKind('IoPriority'), $reg.GetValue('IoPriority'))
Check 'CpuPriorityClass 已写为 DWord 3' ($reg.GetValueKind('CpuPriorityClass') -eq 'DWord' -and $reg.GetValue('CpuPriorityClass') -eq 3)
Check 'IoPriority 已写为 DWord 2' ($reg.GetValueKind('IoPriority') -eq 'DWord' -and $reg.GetValue('IoPriority') -eq 2)
$reg.Close()
$procKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$proc")
Check '他人值 Debugger 保留' ($procKey.GetValue('Debugger') -eq 'fake-debugger.exe')
Check '他人值 GlobalFlag 保留' ($procKey.GetValue('GlobalFlag') -eq 0x1234)
$procKey.Close()
$bk = Get-ItemProperty 'HKLM:\SOFTWARE\GameOptimizer\PerfOptionsBackup\goacc-ifeo-target.exe' -ErrorAction SilentlyContinue
Check '备份键已创建' ($null -ne $bk)
Check '备份记录原始类型 CpuKind=String' ($bk.CpuKind -eq 'String')
Check '备份记录原始值 CpuValue=7' ("$($bk.CpuValue)" -eq '7')
Check '备份记录原始 Io 不存在（IoExists=0）' ($bk.IoExists -eq 0)
Write-Output "备份键内容：$($bk | Out-String)"

& $harness ifeo-remove $proc
$reg = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$proc\PerfOptions")
Check '还原后 CpuPriorityClass 恢复为 REG_SZ "7"（精确类型）' ($reg.GetValueKind('CpuPriorityClass') -eq 'String' -and "$($reg.GetValue('CpuPriorityClass'))" -eq '7')
Check '还原后 IoPriority 值已删除' ($reg.GetValue('IoPriority') -eq $null)
$reg.Close()
$procKey = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\$proc")
Check '还原后 Debugger 仍保留' ($procKey.GetValue('Debugger') -eq 'fake-debugger.exe')
Check '还原后 GlobalFlag 仍保留' ($procKey.GetValue('GlobalFlag') -eq 0x1234)
$procKey.Close()
Check '备份键已随还原清除' (-not (Test-Path 'HKLM:\SOFTWARE\GameOptimizer\PerfOptionsBackup\goacc-ifeo-target.exe'))
& $harness ifeo-state $proc

Write-Output '--- 无备份进程的移除 = NotOwned（不改他人键）---'
New-Item -ItemType Directory -Force -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\goacc-unowned.exe\PerfOptions" | Out-Null
Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\goacc-unowned.exe\PerfOptions" -Name 'CpuPriorityClass' -Value 3 -Type DWord
& $harness ifeo-remove 'goacc-unowned.exe'  # 期望 Status=NotOwned（退出码 1）
$reg = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey("SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\goacc-unowned.exe\PerfOptions")
Check 'NotOwned：他人 CpuPriorityClass 未被删除' ($reg.GetValue('CpuPriorityClass') -eq 3)
$reg.Close()
Remove-Item "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\goacc-unowned.exe" -Recurse -Force
Remove-Item $ifeoKey -Recurse -Force

Section '3. 电源计划生命周期（重复启用复用 / 关闭恢复原方案）'
$before = powercfg /getactivescheme | Out-String
Write-Output "启用前活动方案：$before"
Check '启用前产品方案不存在' (-not (powercfg /list | Select-String 'af527407-532b-4391-90c8-5e943dd66c90'))

& $harness powerplan-create
$listed = powercfg /list | Out-String
Write-Output $listed
Check '产品方案 GUID 已创建' ($listed -match 'af527407-532b-4391-90c8-5e943dd66c90')
Check '产品方案已激活' ((powercfg /getactivescheme | Out-String) -match 'af527407-532b-4391-90c8-5e943dd66c90')
$prev = (Get-ItemProperty 'HKLM:\SOFTWARE\GameOptimizer\PowerPlan' -ErrorAction SilentlyContinue).PreviousActiveSchemeGuid
Check '原活动方案 GUID 已记录到状态存储' ("$prev" -match $baselinePlanGuid) "记录值=$prev"

& $harness powerplan-create
$listed2 = powercfg /list | Out-String
$count = ([regex]::Matches($listed2, 'af527407-532b-4391-90c8-5e943dd66c90')).Count
Check '重复启用后仍只有一个产品方案' ($count -eq 1) "出现次数=$count"

& $harness powerplan-remove
$listed3 = powercfg /list | Out-String
Write-Output $listed3
Check '关闭后产品方案已删除' (-not ($listed3 -match 'af527407-532b-4391-90c8-5e943dd66c90'))
Check '关闭后活动方案恢复为基线方案' ((powercfg /getactivescheme | Out-String) -match $baselinePlanGuid)
$prevAfter = (Get-ItemProperty 'HKLM:\SOFTWARE\GameOptimizer\PowerPlan' -ErrorAction SilentlyContinue).PreviousActiveSchemeGuid
Check '状态存储记录已清除' ([string]::IsNullOrEmpty("$prevAfter")) "记录值=$prevAfter"

Section '4. Cross 缓存清理（手动路径 / 非法路径 / 父级标记 / 预览确认 / 进程占用阻断）'
$fakeRoot = "$env:TEMP\goacc-lolfake"
$cross = "$fakeRoot\Game\英雄联盟\Cross"
New-Item -ItemType Directory -Force -Path "$cross\CacheDir" | Out-Null
Set-Content "$cross\junk1.tmp" 'x'
Set-Content "$cross\CacheDir\junk2.tmp" 'x'
Set-Content "$cross\CacheDir\junk3.log" 'x'
# CROSS-01 父级结构校验：安装根必须含 LeagueClient.exe 或 Game\League of Legends.exe
Set-Content "$fakeRoot\Game\英雄联盟\LeagueClient.exe" '' -NoNewline
Write-Output "伪造 Cross 树：$cross（含 LeagueClient.exe 标记）"

Write-Output '--- 4a. 非法路径（目录树中完全不存在 Cross）应被拒绝 ---'
$emptyDir = "$env:TEMP\goacc-empty-target"
New-Item -ItemType Directory -Force -Path $emptyDir | Out-Null
& $harness cross-clean $emptyDir
$crossItems = Get-ChildItem $cross -Recurse | Measure-Object
Check '非法路径拒绝后目标未受影响' ($crossItems.Count -gt 0) "剩余条目=$($crossItems.Count)"

Write-Output '--- 4b. 同名 Cross 但没有英雄联盟结构标记：拒绝且不删除 ---'
$notLolRoot = "$env:TEMP\goacc-notlol"
New-Item -ItemType Directory -Force -Path "$notLolRoot\Cross" | Out-Null
Set-Content "$notLolRoot\Cross\keep.tmp" 'x'
& $harness cross-clean $notLolRoot confirm
Check '非 LoL 目录被拒绝（退出码 1）' ($LASTEXITCODE -eq 1) "退出码=$LASTEXITCODE"
Check '拒绝后目标文件保留' (Test-Path "$notLolRoot\Cross\keep.tmp")
Remove-Item $notLolRoot -Recurse -Force -ErrorAction SilentlyContinue

Write-Output '--- 4c. 预览不删除，确认后才清理 ---'
& $harness cross-clean "$fakeRoot\Game\英雄联盟"
$previewLeft = Get-ChildItem $cross -ErrorAction SilentlyContinue | Measure-Object
Check '预览后 Cross 内容仍在' ($previewLeft.Count -gt 0) "剩余条目=$($previewLeft.Count)"
& $harness cross-clean "$fakeRoot\Game\英雄联盟" confirm
$left = Get-ChildItem $cross -ErrorAction SilentlyContinue | Measure-Object
Check '确认后 Cross 内容已清空' ($left.Count -eq 0) "剩余条目=$($left.Count)"
Check 'Cross 目录本身保留' (Test-Path $cross)

Write-Output '--- 4d. 游戏进程运行时清理被阻断 ---'
Set-Content "$cross\junk4.tmp" 'x'
$tmpHost = "$env:TEMP\goacc-proc"
New-Item -ItemType Directory -Force -Path $tmpHost | Out-Null
# notepad 副本在本机启动即退出（批次3 首轮实测），改用 cmd.exe 副本保活
Copy-Item "$env:SystemRoot\System32\cmd.exe" "$tmpHost\League of Legends.exe" -Force
$gameProc = Start-Process "$tmpHost\League of Legends.exe" -ArgumentList '/k','ping','127.0.0.1','-n','120' -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 2
$gameProc.Refresh()
Write-Output "假游戏进程：Id=$($gameProc.Id) HasExited=$($gameProc.HasExited)"
Check '假游戏进程在运行' (-not $gameProc.HasExited)
& $harness cross-clean "$fakeRoot\Game\英雄联盟" confirm  # 期望被阻断（退出码 1）
$blocked = Get-ChildItem $cross | Measure-Object
Check '进程运行时清理被阻断且文件保留' ($blocked.Count -eq 1) "剩余条目=$($blocked.Count)"

Write-Output '--- 4e. 忽略占用仍先预览，确认后才清理 ---'
& $harness cross-clean "$fakeRoot\Game\英雄联盟" ignore-running
$ignoredPreview = Get-ChildItem $cross -ErrorAction SilentlyContinue | Measure-Object
Check '忽略占用只预览，文件仍在' ($ignoredPreview.Count -eq 1) "剩余条目=$($ignoredPreview.Count)"
& $harness cross-clean "$fakeRoot\Game\英雄联盟" ignore-running confirm
$left2 = Get-ChildItem $cross -ErrorAction SilentlyContinue | Measure-Object
Check '忽略占用并确认后清理成功' ($left2.Count -eq 0) "剩余条目=$($left2.Count)"
Stop-Process -Id $gameProc.Id -Force -ErrorAction SilentlyContinue
Start-Sleep -Seconds 1
Remove-Item $fakeRoot -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $tmpHost -Recurse -Force -ErrorAction SilentlyContinue

Section '5. 配置导出 / 导入（FEAT-03）：导出文件、差异预览、导入后订阅按新列表收敛与覆盖前备份'
$dataDir = "$env:ProgramData\GameOptimizer"
$gamesJson = "$dataDir\games.json"
$exportFile = "$env:TEMP\goacc-export-config.json"
$importFile = "$env:TEMP\goacc-import-config.json"
$beforeJson = if (Test-Path $gamesJson) { Get-Content $gamesJson -Raw } else { $null }

Write-Output '--- 5a. 导出：生成与 games.json 同 schema 的文件（预览后写入用户选定路径）---'
& $harness add-test-processes | Out-Null
& $harness config-export $exportFile
Check '导出文件已生成' (Test-Path $exportFile)
$exported = Get-Content $exportFile -Raw
$exportParsed = $exported | ConvertFrom-Json
Check '导出内容是当前根对象格式（schemaVersion/games/antiCheat）' `
    ($null -ne $exportParsed.schemaVersion -and $null -ne $exportParsed.games -and $null -ne $exportParsed.antiCheat)
Check '导出条目与机器级配置一致（含验收测试进程）' (($exportParsed.games | Where-Object { $_.Process -eq 'goacc-game-target.exe' }).Count -eq 1)
$head = [System.IO.File]::ReadAllBytes($exportFile)[0..2]
Check '导出文件为 UTF-8 无 BOM' (-not ($head[0] -eq 0xEF -and $head[1] -eq 0xBB -and $head[2] -eq 0xBF))

Write-Output '--- 5b. 差异预览：只算差异、不写任何文件 ---'
$hashBeforePreview = if (Test-Path $gamesJson) { (Get-FileHash $gamesJson -Algorithm SHA256).Hash } else { $null }
$previewInput = @{
    schemaVersion = 1
    games = @(
        @{ Name = '验收导入新游戏'; Process = 'goacc-import-new.exe'; Cpu = 3; Io = 3 }
        @{ Name = '验收测试游戏改写'; Process = 'goacc-game-target.exe'; Cpu = 1; Io = 0 }
        @{ Name = '无效条目'; Process = ''; Cpu = 3; Io = 3 }
    )
    antiCheat = @()
} | ConvertTo-Json -Depth 6
Set-Content -Path $importFile -Value $previewInput -Encoding UTF8
$preview = (& $harness config-preview $importFile | Out-String)
Write-Output $preview
Check '预览报告新增 / 覆盖 / 无效三类' ($preview -match 'Added=1' -and $preview -match 'Overwrite=1' -and $preview -match 'Invalid=1')
$hashAfterPreview = if (Test-Path $gamesJson) { (Get-FileHash $gamesJson -Algorithm SHA256).Hash } else { $null }
Check '预览不写入 games.json（哈希不变）' ($hashBeforePreview -eq $hashAfterPreview)
Check '预览不产生 Import 备份' ((Get-ChildItem $dataDir -Filter 'games.json.Import-*.bak' -ErrorAction SilentlyContinue).Count -eq 0)

Write-Output '--- 5c. 导入：备份现文件 → 按进程名合并 → 相关性订阅按新列表核对重建 ---'
& $harness enable-affinity $worker | Out-Null
# 备份基线必须取在导入前一刻：$beforeJson 是"本批次开始前"的快照（5a 会先注入测试进程），
# 用它比对会把产品正确的备份判成失败（2026-11-07 VM-02 批次实测）。
$beforeImportJson = if (Test-Path $gamesJson) { Get-Content $gamesJson -Raw } else { $null }
$importOut = (& $harness config-import $importFile | Out-String)
Write-Output $importOut
Check '导入已执行（Performed=True）' ($importOut -match 'Performed=True')
$backup = Get-ChildItem $dataDir -Filter 'games.json.Import-*.bak' -ErrorAction SilentlyContinue | Select-Object -First 1
Check '导入产生覆盖前备份（games.json.Import-<时间戳>.bak）' ($null -ne $backup)
if ($backup) {
    Check '备份内容为覆盖前的原文件' ((Get-Content $backup.FullName -Raw) -eq $beforeImportJson)
    Write-Output '--- 备份文件 ACL（应与数据目录同口径：SYSTEM/Administrators 全控、Users 只读）---'
    icacls $backup.FullName
}
$mergedJson = Get-Content $gamesJson -Raw | ConvertFrom-Json
Check '新条目已加入机器级配置' (($mergedJson.games | Where-Object { $_.Process -eq 'goacc-import-new.exe' }).Count -eq 1)
Check '同名条目按导入文件覆盖（Cpu=1）' ((($mergedJson.games | Where-Object { $_.Process -eq 'goacc-game-target.exe' }).Cpu) -eq 1)
Check '导入文件里没有的现有条目保持不变（反作弊条目仍在）' `
    (($mergedJson.antiCheat | Where-Object { $_.Process -eq 'goacc-anti-target.exe' }).Count -eq 1)
$inspAfterImport = (& $harness inspect | Out-String)
Check '导入后相关性订阅 WQL 已按新列表收敛（含新进程）' ($inspAfterImport -match [regex]::Escape('goacc-import-new.exe'))
Check '导入后相关性订阅仍三件套完整' ($inspAfterImport -match '\[相关性\][\s\S]*IsComplete=True')

Write-Output '--- 5d. 清理：停用订阅、还原配置（备份即回滚源）---'
& $harness disable-affinity | Out-Null
if ($null -ne $beforeJson) {
    Set-Content -Path $gamesJson -Value $beforeJson -Encoding UTF8 -NoNewline
    Check '已用导入前内容还原 games.json' ((Get-Content $gamesJson -Raw) -eq $beforeJson)
} else {
    & $harness remove-test-processes | Out-Null
    Write-Output '导入前不存在 games.json：已移除验收测试进程'
}
Remove-Item $exportFile, $importFile -Force -ErrorAction SilentlyContinue

Section '批次3 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures

