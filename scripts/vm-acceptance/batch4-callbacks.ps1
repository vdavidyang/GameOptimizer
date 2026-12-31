# VM-01 批次4：WMI 回调端到端（进程创建事件 → Worker → 系统状态变化）
#   - 反作弊回调：优先级 Idle + 绑定最后一个逻辑处理器（掩码按机器 ProcessorCount 动态计算）
#   - 游戏亲和性回调：只清 bit 0（全掩码 → 全掩码-1）
#   - 仅绑定核心 0 的进程：跳过不动
#   - 捕获 Worker 进程的属主与 SessionId（Session 0 / SYSTEM 证据）
$ErrorActionPreference = 'Continue'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $PSScriptRoot 'EventContract.ps1')
$evd  = "$repo\temp\vmevidence"
Start-Transcript -Path "$evd\batch4-callbacks.log" -Force | Out-Null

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
$data = "$env:ProgramData\GameOptimizer"
$lp = [Environment]::ProcessorCount
$lastCoreMask = [IntPtr]([math]::Pow(2, $lp - 1))
$fullMask = [IntPtr]([math]::Pow(2, $lp) - 1)
Write-Output "逻辑处理器=$lp 最后核掩码=$lastCoreMask 全掩码=$fullMask"

Section '1. 配置测试进程并启用订阅（WQL 应包含测试进程名）'
& $harness add-test-processes
& $harness print-games-json
& $harness enable-anticheat $worker
& $harness enable-affinity $worker
$insp = (& $harness inspect | Out-String)
Write-Output $insp
Check '反作弊 WQL 含 goacc-anti-target.exe' ($insp -match 'goacc-anti-target\.exe')
Check '相关性 WQL 含 goacc-game-target.exe' ($insp -match 'goacc-game-target\.exe')
Check '两类订阅三件套完整' ($insp -match 'IsComplete=True')

Section '2. 准备测试宿主进程（cmd.exe 副本，保活约 120 秒）与 SYSTEM 上下文观察者'
# notepad 副本在本机启动即退出（批次3 首轮实测），改用 cmd.exe /k ping 保活。
$host_ = "$env:TEMP\goacc-proc"
New-Item -ItemType Directory -Force -Path $host_ | Out-Null
Copy-Item "$env:SystemRoot\System32\cmd.exe" "$host_\goacc-anti-target.exe" -Force
Copy-Item "$env:SystemRoot\System32\cmd.exe" "$host_\goacc-game-target.exe" -Force
Copy-Item "$env:SystemRoot\System32\cmd.exe" "$host_\goacc-game-target2.exe" -Force
$keepAliveArgs = '/k','ping','127.0.0.1','-n','120'

# 后台观察者：100ms 轮询 Worker 进程，捕获 PID / SessionId / 属主（Session 0 + SYSTEM 证据）
$observer = {
    param($deadline)
    $seen = @()
    while ((Get-Date) -lt (Get-Date).AddSeconds($deadline)) {
        $procs = Get-CimInstance Win32_Process -Filter "Name='GameOptimizer.Worker.exe'" -ErrorAction SilentlyContinue
        foreach ($proc in $procs) {
            if ($seen -contains $proc.ProcessId) { continue }
            $seen += $proc.ProcessId
            $owner = Invoke-CimMethod -InputObject $proc -MethodName GetOwner
            $ownerSid = (Invoke-CimMethod -InputObject $proc -MethodName GetOwnerSid).Sid
            Write-Output ("OBSERVED Worker PID={0} SessionId={1} Domain={2} User={3} Sid={4} CommandLine={5}" -f `
                $proc.ProcessId, $proc.SessionId, $owner.Domain, $owner.User, $ownerSid, $proc.CommandLine)
        }
        Start-Sleep -Milliseconds 100
    }
    if ($seen.Count -eq 0) { Write-Output 'OBSERVED none' }
}
$obsJob = Start-Job -ScriptBlock $observer -ArgumentList 120

Section '3. 反作弊回调端到端'
$workerLog = "$data\logs\worker.log"
$logMark = (Get-Item $workerLog).Length
$p1 = Start-Process "$host_\goacc-anti-target.exe" -ArgumentList $keepAliveArgs -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 15
$p1.Refresh()
Write-Output "反作弊目标：Id=$($p1.Id) HasExited=$($p1.HasExited) PriorityClass=$($p1.PriorityClass) Affinity=$($p1.ProcessorAffinity) (期望 Idle + $lastCoreMask)"
Check '反作弊回调：优先级已设为 Idle' ($p1.PriorityClass -eq [System.Diagnostics.ProcessPriorityClass]::Idle) "实际=$($p1.PriorityClass)"
Check "反作弊回调：亲和性已绑定最后核 0x$($lastCoreMask.ToString('X'))" ($p1.ProcessorAffinity -eq $lastCoreMask) "实际=0x$($p1.ProcessorAffinity.ToString('X'))"

Section '4. 游戏亲和性回调端到端（全掩码 → 只清 bit 0）'
$p2 = Start-Process "$host_\goacc-game-target.exe" -ArgumentList $keepAliveArgs -WindowStyle Hidden -PassThru
Start-Sleep -Seconds 15
$p2.Refresh()
$expected = [IntPtr]($fullMask.ToInt64() - 1)
Write-Output "游戏目标：Affinity=$($p2.ProcessorAffinity) (期望 $expected)"
Check "游戏回调：只清除 bit 0（0x$($fullMask.ToString('X')) → 0x$($expected.ToString('X'))）" ($p2.ProcessorAffinity -eq $expected) "实际=0x$($p2.ProcessorAffinity.ToString('X'))"

Section '5. 仅绑定核心 0 的进程：跳过不动'
$p3 = Start-Process "$host_\goacc-game-target2.exe" -ArgumentList $keepAliveArgs -WindowStyle Hidden -PassThru
$p3.ProcessorAffinity = [IntPtr]1
Start-Sleep -Seconds 15
$p3.Refresh()
Write-Output "仅核0目标：Affinity=$($p3.ProcessorAffinity) (期望仍为 1)"
Check '仅绑定核心 0 的进程未被改动（跳过）' ($p3.ProcessorAffinity -eq [IntPtr]1) "实际=0x$($p3.ProcessorAffinity.ToString('X'))"

Stop-Process -Id $p1.Id, $p2.Id, $p3.Id -Force -ErrorAction SilentlyContinue
Wait-Job $obsJob -Timeout 130 | Out-Null
Receive-Job $obsJob
Remove-Job $obsJob -Force

Section '6. worker.log 回调证据'
try {
    $fs = [System.IO.File]::Open($workerLog, 'Open', 'Read', 'ReadWrite')
    $fs.Seek($logMark, 'Begin') | Out-Null
    $reader = New-Object System.IO.StreamReader($fs)
    $newLog = $reader.ReadToEnd(); $reader.Close(); $fs.Close()
    Write-Output $newLog
    Check 'worker.log 记录反作弊逐进程结果' ($newLog -match '反作弊优化')
    Check 'worker.log 记录游戏相关性逐进程结果' ($newLog -match '游戏相关性')
    Check 'worker.log 记录仅核0进程跳过' ($newLog -match '\[Skipped\].*仅绑定核心0')
} catch { Write-Output "读取 worker.log 失败：$_" }

Section '6b. 优化事件记录（FEAT-01：Worker 追加的结构化事件文件）'
$eventsFile = "$data\logs\optimize-events.jsonl"
Check '事件记录文件已由回调生成' (Test-Path $eventsFile)
if (Test-Path $eventsFile) {
    $rows = @(Get-Content $eventsFile -Encoding UTF8 | Where-Object { $_ } | ForEach-Object { $_ | ConvertFrom-Json })
    Write-Output ("--- 事件行（{0} 条）---" -f $rows.Count)
    Write-Output ($rows | Select-Object timestamp, operation, target, processId, status | Out-String).Trim()
    Check '事件含反作弊回调命令名' (@($rows | Where-Object { $_.operation -eq 'optimize-anticheat' }).Count -ge 1)
    Check '事件含游戏相关性回调命令名' (@($rows | Where-Object { $_.operation -eq 'optimize-game-affinity' }).Count -ge 1)
    Check '仅核0进程按 Skipped 记录' (@($rows | Where-Object { $_.status -eq 'Skipped' }).Count -ge 1)
    # 基础五字段保持稳定；FEAT-34 起允许 version=2 的可选扩展，新旧记录可混读。
    $contract = Test-OptimizationEventContract -Rows $rows
    Check '事件字段符合基础契约或 v2 兼容扩展' ($contract.IsValid) ($contract.Errors -join '; ')
    $fields = (@($rows | Get-Member -MemberType NoteProperty).Name | Sort-Object -Unique) -join ','
    Write-Output "事件字段并集：$fields"
    Write-Output '--- 事件文件 ACL（应与数据目录同一加固口径）---'
    (Get-Acl $eventsFile).Access | Format-Table IdentityReference, FileSystemRights, AccessControlType -AutoSize | Out-String
}

Section '7. 清理测试进程配置（订阅保持启用，交由卸载批次移除）'
& $harness remove-test-processes
& $harness print-games-json
Remove-Item $host_ -Recurse -Force -ErrorAction SilentlyContinue

Section '批次4 结束'
Write-Output "FAILURES=$script:failures"
Stop-Transcript | Out-Null
exit $script:failures

