function Optimize-RunningProcess {
    param([switch]$Silent)

    if ($Silent) {
        $ErrorActionPreference = 'SilentlyContinue'
        Write-Log -Message "===== 静默模式启动（运行时优化）=====" -Level "INFO"
    }
    else {
        Write-Log -Message "===== 交互模式启动（运行时优化）=====" -Level "INFO"
    }

    # 获取 CPU 逻辑核心数。
    # 注意：$env:NUMBER_OF_PROCESSORS 上限为 64 且可能不可靠，优先用 CIM 取真实逻辑核心数。
    # 超过 64 逻辑核心（需处理器组）时单个 Int64 掩码无法跨组表达，这里保守拒绝并提示。
    try {
        $cpuCount = (Get-CimInstance -ClassName Win32_ComputerSystem -ErrorAction Stop).NumberOfLogicalProcessors
    }
    catch {
        $cpuCount = [int]$env:NUMBER_OF_PROCESSORS
    }
    if ($cpuCount -le 0 -or $cpuCount -gt 64) {
        Write-Status "[错误] 当前逻辑核心数为 $cpuCount（超过 64 核心需要处理器组支持，暂未支持）。" -Color "Red" -LogLevel "ERROR" -Silent:$Silent
        return
    }

    # 计算最后一个核心的掩码
    $lastCoreMask = [Int64]1 -shl ($cpuCount - 1)
    # Write-Status "CPU 逻辑核心数: $cpuCount, 掩码: $lastCoreMask" -Color "Cyan" -LogLevel "INFO" -Silent:$Silent

    # 处理每个反作弊进程
    $appliedCount = 0
    foreach ($processName in $script:AntiCheatProcessSettings.Keys) {
        try {
            $processes = Get-Process -Name $processName -ErrorAction $(if ($Silent) { 'SilentlyContinue' } else { 'Stop' })

            foreach ($process in $processes) {
                try {
                    $priority = $script:AntiCheatProcessSettings[$processName].Priority
                    $process.PriorityClass = [System.Diagnostics.ProcessPriorityClass]::$priority
                    $process.ProcessorAffinity = [IntPtr]$lastCoreMask

                    Write-Status "[成功] $($process.Name) (PID:$($process.Id)): 优先级=$($script:PriorityMap[$priority]), CPU相关性：最后一个核心" -Color "Green" -LogLevel "INFO" -Silent:$Silent
                    $appliedCount++
                }
                catch {
                    Write-Status "[错误] 设置进程 $($process.Name) 失败: $_" -Color "Red" -LogLevel "ERROR" -Silent:$Silent
                }
            }
        }
        catch [Microsoft.PowerShell.Commands.ProcessCommandException] {
            Write-Status "[警告] 未找到进程: $processName" -Color "Yellow" -LogLevel "WARN" -Silent:$Silent
        }
        catch {
            Write-Status "[错误] 处理进程 $processName 时发生未知错误: $_" -Color "Red" -LogLevel "ERROR" -Silent:$Silent
        }
    }

    # 交互模式：倒计时后返回（由调用方决定下一步）
    if (-not $Silent) {
        Write-Status "`n操作完成。" -Color "Cyan" -LogLevel "INFO"
    }

    Write-Log -Message "===== 运行时优化结束（已优化 $appliedCount 个进程）=====" -Level "INFO"
    # 返回是否至少成功优化一个进程，供 GUI / 快捷方式场景判断退出码
    return ($appliedCount -gt 0)
}
# ===========================================


# ================= 游戏进程 CPU 相关性优化（WMI 回调 / 子菜单 [3] 共用） =================

function Optimize-GameAffinity {
    param([switch]$Silent)

    if ($Silent) {
        $ErrorActionPreference = 'SilentlyContinue'
        Write-Log -Message "===== 静默模式启动（游戏进程 CPU 相关性优化）=====" -Level "INFO"
    }
    else {
        Write-Log -Message "===== 交互模式启动（游戏进程 CPU 相关性优化）=====" -Level "INFO"
    }

    $applied = 0
    foreach ($game in $script:GameList) {
        $procName = $game.Process -replace '\.exe$', ''
        $processes = Get-Process -Name $procName -ErrorAction SilentlyContinue
        foreach ($process in $processes) {
            try {
                # 读取进程当前的 CPU 亲和性掩码，仅清除“核心 0”对应的 bit 0
                # 其余核心保持系统默认分配不变（即“取消第 0 个核心的绑定”，而非强制重新绑定其它所有核心）
                # 也更兼容处理器组 / 超过 64 逻辑核心的场景
                $currentMask = $process.ProcessorAffinity.ToInt64()
                $newMask = $currentMask -band (-bnot [Int64]1)
                if ($newMask -eq 0) {
                    Write-Status "[跳过] $($game.Name) ($($process.Name), PID:$($process.Id)): 当前仅绑定核心0，移除后将无可用核心" -Color "Yellow" -LogLevel "WARN" -Silent:$Silent
                    continue
                }
                $process.ProcessorAffinity = [IntPtr]$newMask
                Write-Status "[成功] $($game.Name) ($($process.Name), PID:$($process.Id)): 已取消核心0绑定（保留其余核心）" -Color "Green" -LogLevel "INFO" -Silent:$Silent
                $applied++
            }
            catch {
                Write-Status "[错误] 设置进程 $($game.Name) 亲和性失败: $_" -Color "Red" -LogLevel "ERROR" -Silent:$Silent
            }
        }
    }

    if (-not $Silent) {
        Write-Status "`n共优化 $applied 个游戏进程。" -Color "Cyan" -LogLevel "INFO"
    }
    Write-Log -Message "===== 游戏进程 CPU 相关性优化结束（共 $applied 个）=====" -Level "INFO"
}
# ===========================================


# ================= WMI 永久事件订阅 =================

# Get-WmiObject / Set-WmiInstance 仅在 Windows PowerShell 5.1 可用。
# 真正的 PS 5.1 切换由入口脚本在导入模块前完成（见 SetAntiCheatOptimizer.ps1
# 顶部的重启逻辑）。此处仅作为守卫：若当前非 PS 5.1 则给出
# 提示并返回 $false，由调用方决定是否终止 WMI 相关操作。
function Assert-WindowsPowerShell {
    if ($PSVersionTable.PSVersion.Major -gt 5) {
        Write-Host "WMI 订阅功能仅支持 Windows PowerShell 5.1，请使用 powershell.exe (5.1) 运行本功能。" -ForegroundColor Red
        Write-Log -Message "WMI 操作被跳过：当前 PowerShell 版本 $($PSVersionTable.PSVersion.Major) 非 5.1" -Level "WARN"
        return $false
    }
    return $true
}

# 精确判定某套 WMI 永久事件订阅是否完整存在：
# filter、consumer、binding（且 binding 同时精确引用这两个对象）三要素缺一不可。
# 引用匹配基于对象 __RELPATH 的后缀精确匹配（以引号结尾，名称不可能为子串误命中），
# 避免筛选器名互为子串时误判。
function Test-WmiSubscriptionExists {
    param(
        [Parameter(Mandatory = $true)] [string] $FilterName,
        [Parameter(Mandatory = $true)] [string] $ConsumerName
    )
    $filter = Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue
    $consumer = Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue
    if ($null -eq $filter -or $null -eq $consumer) { return $false }
    return ($null -ne (Get-WmiSubscriptionBinding -FilterRelPath ([string]$filter.__RELPATH) -ConsumerRelPath ([string]$consumer.__RELPATH)))
}

# 查找同时精确引用给定 filter 与 consumer __RELPATH 的绑定（两者都给定时要求同时匹配；
# 只给其一时按该引用匹配）。引用形如 \\.\root\subscription:__EventFilter.Name="Xxx"，
# 按后缀匹配并以引号封尾，等价于完整 __RELPATH 精确匹配（不含机器名前缀差异）。
function Get-WmiSubscriptionBinding {
    param(
        [string] $FilterRelPath,
        [string] $ConsumerRelPath
    )
    foreach ($binding in @(Get-WmiObject -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -ErrorAction SilentlyContinue)) {
        $filterRef = $binding.Filter
        $consumerRef = $binding.Consumer
        $filterMatch = (-not $FilterRelPath) -or ($filterRef -and ([string]$filterRef).EndsWith($FilterRelPath, [System.StringComparison]::OrdinalIgnoreCase))
        $consumerMatch = (-not $ConsumerRelPath) -or ($consumerRef -and ([string]$consumerRef).EndsWith($ConsumerRelPath, [System.StringComparison]::OrdinalIgnoreCase))
        if ($filterMatch -and $consumerMatch) { return $binding }
    }
    return $null
}

# 内部：根据筛选器名/消费者名删除整套 WMI 订阅（filter + consumer + 绑定）。
# 所有权边界：只删除按精确 Name 命中的本工具对象，以及精确引用这些对象的绑定；
# 不使用子串通配，不清理其他订阅或 Filter/Consumer 为空的悬空绑定（归属不可判定，保守保留）。
# 返回 $true 表示删除后 filter 与 consumer 均已不存在（幂等：本就不存在也返回 $true）。
function Remove-WmiSubscriptionByName {
    param(
        [Parameter(Mandatory = $true)] [string] $FilterName,
        [Parameter(Mandatory = $true)] [string] $ConsumerName
    )
    $filter = Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue
    $consumer = Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue

    # 先删引用了本工具 filter/consumer 的绑定（必须先于对象删除）
    foreach ($binding in @(Get-WmiObject -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -ErrorAction SilentlyContinue)) {
        $shouldRemove = $false
        if ($filter -and $binding.Filter -and ([string]$binding.Filter).EndsWith([string]$filter.__RELPATH, [System.StringComparison]::OrdinalIgnoreCase)) { $shouldRemove = $true }
        if ($consumer -and $binding.Consumer -and ([string]$binding.Consumer).EndsWith([string]$consumer.__RELPATH, [System.StringComparison]::OrdinalIgnoreCase)) { $shouldRemove = $true }
        if ($shouldRemove) {
            try { Remove-WmiObject -InputObject $binding -ErrorAction SilentlyContinue } catch { }
        }
    }

    if ($filter) { $filter | Remove-WmiObject -ErrorAction SilentlyContinue }
    if ($consumer) { $consumer | Remove-WmiObject -ErrorAction SilentlyContinue }

    $filterLeft = Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue
    $consumerLeft = Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue
    return ($null -eq $filterLeft -and $null -eq $consumerLeft)
}

# 内部：创建一套 WMI 永久事件订阅（filter + consumer + binding，含冲突重试与回滚验证）。
# 返回 $true/$false 表示订阅是否创建并验证成功。
function New-WmiSubscriptionInternal {
    param(
        [Parameter(Mandatory = $true)] [string] $FilterName,
        [Parameter(Mandatory = $true)] [string] $ConsumerName,
        [Parameter(Mandatory = $true)] [string] $Query,
        [Parameter(Mandatory = $true)] [string] $CallbackArgs,
        [Parameter(Mandatory = $true)] [string] $SuccessMessage
    )

    if (-not (Test-Path $script:WmiScriptPath)) {
        $errMsg = "错误：找不到脚本文件: $($script:WmiScriptPath)"
        Write-Error $errMsg
        Write-Log -Message $errMsg -Level "ERROR"
        return $false
    }

    # 先清理旧订阅（仅本工具精确名称的对象与引用），避免冲突
    Write-Host "正在清理旧的 WMI 订阅..." -ForegroundColor Cyan
    Remove-WmiSubscriptionByName -FilterName $FilterName -ConsumerName $ConsumerName | Out-Null

    try {
        $filterPath = Set-WmiInstance -Class __EventFilter -Namespace $script:WmiNamespace -Arguments @{
            Name           = $FilterName
            EventNamespace = "root\cimv2"
            QueryLanguage  = "WQL"
            Query          = $Query
        } -ErrorAction Stop
        Write-Log -Message "事件筛选器创建成功" -Level "INFO"
    }
    catch {
        $errMsg = "创建筛选器失败: $_"
        Write-Error $errMsg
        Write-Log -Message $errMsg -Level "ERROR"
        return $false
    }

    try {
        $consumerPath = Set-WmiInstance -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Arguments @{
            Name                = $ConsumerName
            CommandLineTemplate = "PowerShell -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$($script:WmiScriptPath)`" $CallbackArgs"
        } -ErrorAction Stop
        Write-Log -Message "命令行消费者创建成功" -Level "INFO"
    }
    catch {
        $errMsg = "创建消费者失败: $_"
        Write-Error $errMsg
        Write-Log -Message $errMsg -Level "ERROR"
        Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue | Remove-WmiObject
        Write-Log -Message "已回滚删除筛选器" -Level "WARN"
        return $false
    }

    try {
        Set-WmiInstance -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -Arguments @{
            Filter   = $filterPath
            Consumer = $consumerPath
        } -ErrorAction Stop | Out-Null
        Write-Log -Message "绑定创建成功" -Level "INFO"
    }
    catch {
        $firstErr = $_
        Write-Log -Message "首次创建绑定失败，检查是否已存在等效绑定后重试: $firstErr" -Level "WARN"

        # 仅当已存在同时精确引用本工具 filter 与 consumer 的绑定时视为幂等成功；
        # 其他冲突不做模糊清理（不可判定归属的对象一律保留）。
        $filterRel = $null
        $consumerRel = $null
        try { $filterRel = [string](Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue).__RELPATH } catch { }
        try { $consumerRel = [string](Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue).__RELPATH } catch { }
        if ($filterRel -and $consumerRel -and (Get-WmiSubscriptionBinding -FilterRelPath $filterRel -ConsumerRelPath $consumerRel)) {
            Write-Log -Message "绑定已存在，视为创建成功（幂等）" -Level "INFO"
        }
        else {
            try {
                Set-WmiInstance -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -Arguments @{
                    Filter   = $filterPath
                    Consumer = $consumerPath
                } -ErrorAction Stop | Out-Null
                Write-Log -Message "重试创建绑定成功" -Level "INFO"
            }
            catch {
                $errMsg = "创建绑定失败: $_"
                Write-Error $errMsg
                Write-Log -Message $errMsg -Level "ERROR"
                Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue | Remove-WmiObject
                Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue | Remove-WmiObject
                Write-Log -Message "已回滚删除筛选器和消费者" -Level "WARN"
                return $false
            }
        }
    }

    if (-not (Test-WmiSubscriptionExists -FilterName $FilterName -ConsumerName $ConsumerName)) {
        $errMsg = "订阅创建验证失败"
        Write-Error $errMsg
        Write-Log -Message $errMsg -Level "ERROR"
        return $false
    }

    Write-Log -Message "$SuccessMessage 创建并验证成功" -Level "INFO"
    Write-Host "------------------------------------------------" -ForegroundColor Cyan
    Write-Host "永久事件订阅创建成功！" -ForegroundColor Green
    Write-Host $SuccessMessage -ForegroundColor Cyan
    Write-Host "------------------------------------------------" -ForegroundColor Cyan
    return $true
}

# 内部：根据进程名集合生成 WQL 进程创建事件监听查询（统一格式，避免与配置漂移）。
# WQL 字符串中的单引号按 WQL 规则转义为两个单引号，防止进程名破坏查询结构。
function New-WmiProcessCreationQuery {
    param(
        [Parameter(Mandatory = $true)] [string[]] $ProcessNames
    )
    $conditions = ($ProcessNames | ForEach-Object {
        $escapedName = $_.Replace("'", "''")
        "TargetInstance.Name = '$escapedName'"
    }) -join " OR "
    return @"
SELECT * FROM __InstanceCreationEvent WITHIN 5
WHERE TargetInstance ISA 'Win32_Process'
AND ($conditions)
"@
}

function Remove-WMISubscription {
    Write-Host "正在清理 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始清理 WMI 订阅" -Level "INFO"
    $ok = Remove-WmiSubscriptionByName -FilterName $script:WmiFilterName -ConsumerName $script:WmiConsumerName
    Write-Host "`n清理完成。" -ForegroundColor Cyan
    Write-Log -Message "清理操作完成（结果: $ok）" -Level "INFO"
    return $ok
}

function New-WMISubscription {
    Write-Host "正在创建 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始创建 WMI 订阅" -Level "INFO"
    # WQL 由配置（反作弊进程名）生成，避免与硬编码漂移
    $query = New-WmiProcessCreationQuery -ProcessNames ($script:AntiCheatProcessSettings.Keys | ForEach-Object { $_ + '.exe' })
    return (New-WmiSubscriptionInternal -FilterName $script:WmiFilterName -ConsumerName $script:WmiConsumerName -Query $query -CallbackArgs "-Silent" -SuccessMessage "监控目标: SGuard, SGuard64, SGuardSvc64")
}
# ===========================================


# ================= 游戏进程 CPU 相关性 WMI 永久订阅 =================

function Remove-GameAffinityWmiSubscription {
    Write-Host "正在清理游戏进程 CPU 相关性 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始清理游戏进程 CPU 相关性 WMI 订阅" -Level "INFO"
    $ok = Remove-WmiSubscriptionByName -FilterName $script:GameWmiFilterName -ConsumerName $script:GameWmiConsumerName
    Write-Host "`n清理完成。" -ForegroundColor Cyan
    Write-Log -Message "清理操作完成（结果: $ok）" -Level "INFO"
    return $ok
}

function New-GameAffinityWmiSubscription {
    Write-Host "正在创建游戏进程 CPU 相关性 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始创建游戏进程 CPU 相关性 WMI 订阅" -Level "INFO"
    # WQL 由配置（游戏列表进程名）生成，避免与硬编码漂移
    $query = New-WmiProcessCreationQuery -ProcessNames $script:GameList.Process
    return (New-WmiSubscriptionInternal -FilterName $script:GameWmiFilterName -ConsumerName $script:GameWmiConsumerName -Query $query -CallbackArgs "-GameAffinity -Silent" -SuccessMessage "监控目标: 游戏列表中的全部游戏进程")
}
# ===========================================


# ================= 桌面快捷方式 =================

function New-DesktopShortcut {
    try {
        $desktop = [Environment]::GetFolderPath('Desktop')
        $lnkPath = Join-Path $desktop "鱼腥味的游戏优化工具箱.lnk"
        # 快捷方式直接指向脚本，双击即用且自动提权，不再依赖任何 .bat
        # 本函数位于 core\ 子目录，入口脚本在上级 scripts\ 目录，需回退一级定位。
        $target = Join-Path (Split-Path -Path $PSScriptRoot -Parent) "SetAntiCheatOptimizer.ps1"

        # 防御性：确保快捷方式所在目录存在
        $lnkDir = Split-Path -Parent $lnkPath
        if (-not (Test-Path $lnkDir)) { New-Item -ItemType Directory -Path $lnkDir -Force | Out-Null }

        $WshShell = New-Object -ComObject WScript.Shell
        $shortcut = $WshShell.CreateShortcut($lnkPath)
        $shortcut.TargetPath = "PowerShell.exe"
        $shortcut.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$target`""
        $shortcut.WorkingDirectory = $PSScriptRoot
        $shortcut.Description = "鱼腥味的游戏优化工具箱"
        $shortcut.Save()

        # 勾选"以管理员身份运行"：置位 .lnk LinkFlags 的 RunAsUser 位（0x15 字节的 0x20 位 = 整体 0x2000 = SLDF_RUN_AS_USER），
        $bytes = [System.IO.File]::ReadAllBytes($lnkPath)
        # 双击快捷方式时触发 UAC 自提权。写入前校验文件长度，避免畸形 .lnk 引发越界。
        if ($bytes.Length -gt 0x15) {
            $bytes[0x15] = $bytes[0x15] -bor 0x20
            [System.IO.File]::WriteAllBytes($lnkPath, $bytes)
        }
        Write-Host "[√] 已在桌面创建快捷方式: $lnkPath" -ForegroundColor Green
        Write-Log -Message "已在桌面创建快捷方式: $lnkPath" -Level "INFO"
        return $true
    }
    catch {
        Write-Host "[!] 创建快捷方式失败: $_" -ForegroundColor Red
        Write-Log -Message "创建桌面快捷方式失败: $_" -Level "ERROR"
        return $false
    }
}
# ===========================================


# ================= 游戏注册表优先级（IFEO，含所有权边界） =================

# 所有权规则（P0 基线 §6.3 原则 2）：
#   - Set 前记录 PerfOptions 原始值/类型/是否存在到 HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup；
#   - Remove 仅恢复/移除本工具写入的 CpuPriorityClass、IoPriority 两个值，并按备份精确还原；
#   - 仅当键由本工具创建（原始不存在）且现已为空时才删除键；绝不递归删除整个进程键，
#     以保留 Debugger、GlobalFlag 等其他工具写入的值。

# 注册表键名只允许有限字符，进程名做防御性清洗（仅用于备份键命名，不影响真实路径）
function Get-SafeRegistryKeyName {
    param([Parameter(Mandatory = $true)][string]$Name)
    return [regex]::Replace($Name, '[\\/:*?"<>|]', '_')
}

# 读取 PerfOptions 当前状态快照（值是否存在、原始值与注册表类型）
function Get-PerfOptionsSnapshot {
    param([Parameter(Mandatory = $true)][string]$ProcessName)
    $processPath = Join-Path $script:RegPath $ProcessName
    $perfPath = Join-Path $processPath "PerfOptions"
    $snap = [ordered]@{
        ProcessKeyExists  = (Test-Path $processPath)
        PerfOptionsExists = (Test-Path $perfPath)
        CpuExists         = $false
        CpuValue          = $null
        CpuKind           = $null
        IoExists          = $false
        IoValue           = $null
        IoKind            = $null
    }
    if ($snap.PerfOptionsExists) {
        $key = Get-Item -Path $perfPath
        foreach ($pair in @(@('CpuPriorityClass', 'Cpu'), @('IoPriority', 'Io'))) {
            $valueName = $pair[0]
            $prefix = $pair[1]
            if ($null -ne $key.GetValue($valueName)) {
                $snap."$($prefix)Exists" = $true
                $snap."$($prefix)Value" = $key.GetValue($valueName)
                $snap."$($prefix)Kind" = [string]$key.GetValueKind($valueName)
            }
        }
    }
    return [PSCustomObject]$snap
}

# 把快照持久化到本工具的备份键。已有备份时保留最初记录（避免二次设置把"我们写的值"当成原始值）。
function Save-PerfOptionsSnapshot {
    param(
        [Parameter(Mandatory = $true)][string]$ProcessName,
        [Parameter(Mandatory = $true)]$Snapshot
    )
    try {
        $backupKey = Join-Path $script:IfeoBackupRegPath (Get-SafeRegistryKeyName -Name $ProcessName)
        if (Test-Path $backupKey) { return }
        New-Item -Path $backupKey -Force | Out-Null
        Set-ItemProperty -Path $backupKey -Name ProcessKeyExists -Value ([int]$Snapshot.ProcessKeyExists) -Type DWord
        Set-ItemProperty -Path $backupKey -Name PerfOptionsExists -Value ([int]$Snapshot.PerfOptionsExists) -Type DWord
        foreach ($prefix in @('Cpu', 'Io')) {
            Set-ItemProperty -Path $backupKey -Name "$($prefix)Exists" -Value ([int]$Snapshot."$($prefix)Exists") -Type DWord
            if ($Snapshot."$($prefix)Exists") {
                $kind = [Microsoft.Win32.RegistryValueKind]::String
                try { $kind = [Microsoft.Win32.RegistryValueKind]$Snapshot."$($prefix)Kind" } catch { }
                Set-ItemProperty -Path $backupKey -Name "$($prefix)Value" -Value $Snapshot."$($prefix)Value" -Type $kind
                Set-ItemProperty -Path $backupKey -Name "$($prefix)Kind" -Value ([string]$kind) -Type String
            }
        }
        Write-Log -Message "已记录 $ProcessName 的 PerfOptions 原始状态（供恢复）" -Level "INFO"
    }
    catch {
        # 备份失败时不阻断设置，但 Remove 将无法精确恢复——记录错误提示用户
        Write-Log -Message "记录 PerfOptions 原始状态失败（删除时将保守处理）: $ProcessName - $_" -Level "ERROR"
    }
}

# 读取持久化的快照；无记录返回 $null
function Get-PerfOptionsBackup {
    param([Parameter(Mandatory = $true)][string]$ProcessName)
    $backupKey = Join-Path $script:IfeoBackupRegPath (Get-SafeRegistryKeyName -Name $ProcessName)
    if (-not (Test-Path $backupKey)) { return $null }
    $p = Get-ItemProperty -Path $backupKey
    return [PSCustomObject]@{
        ProcessKeyExists  = [bool]$p.ProcessKeyExists
        PerfOptionsExists = [bool]$p.PerfOptionsExists
        CpuExists         = [bool]$p.CpuExists
        CpuValue          = $p.CpuValue
        CpuKind           = [string]$p.CpuKind
        IoExists          = [bool]$p.IoExists
        IoValue           = $p.IoValue
        IoKind            = [string]$p.IoKind
    }
}

function Remove-PerfOptionsBackup {
    param([Parameter(Mandatory = $true)][string]$ProcessName)
    $backupKey = Join-Path $script:IfeoBackupRegPath (Get-SafeRegistryKeyName -Name $ProcessName)
    if (Test-Path $backupKey) {
        Remove-Item -Path $backupKey -Force -ErrorAction SilentlyContinue
    }
}

# 仅当键存在且不含任何子键与值时删除（用于清理本工具创建的空壳键）
function Remove-RegistryKeyIfEmpty {
    param([Parameter(Mandatory = $true)][string]$Path)
    if (-not (Test-Path $Path)) { return }
    $key = Get-Item -Path $Path
    if ($key.SubKeyCount -eq 0 -and $key.ValueCount -eq 0) {
        Remove-Item -Path $Path -Force
        Write-Log -Message "已删除本工具创建的空注册表键: $Path" -Level "INFO"
    }
    else {
        Write-Log -Message "注册表键仍含其他内容，保留不动: $Path" -Level "INFO"
    }
}

function Set-GamePriority {
    param(
        [string]$GameName,
        [string]$ProcessName,
        [int]$CpuPriority,
        [int]$IoPriority
    )

    $cpuText = $script:CpuPriorityMap[$CpuPriority]
    $ioText = $script:IoPriorityMap[$IoPriority]

    try {
        $processPath = Join-Path $script:RegPath $ProcessName
        $perfPath = Join-Path $processPath "PerfOptions"

        # 写入前记录原始状态（已有备份则保留最初记录），供删除时精确恢复
        $snapshot = Get-PerfOptionsSnapshot -ProcessName $ProcessName
        Save-PerfOptionsSnapshot -ProcessName $ProcessName -Snapshot $snapshot

        if (-not (Test-Path $processPath)) {
            New-Item -Path $processPath -Force | Out-Null
        }

        if (-not (Test-Path $perfPath)) {
            New-Item -Path $perfPath -Force | Out-Null
        }

        Set-ItemProperty -Path $perfPath -Name "CpuPriorityClass" -Value $CpuPriority -Type DWord -Force
        Set-ItemProperty -Path $perfPath -Name "IoPriority" -Value $IoPriority -Type DWord -Force

        Write-Host ("    [√] 成功设置： " + $GameName + "-" + $ProcessName + " 的CPU和I/O优先级设置") -ForegroundColor Green

        Write-Log -Message "设置注册表优先级: $GameName ($ProcessName) CPU=$cpuText I/O=$ioText" -Level "INFO"
        return $true
    }
    catch {
        Write-Host ("    [×] 设置失败: " + $_.Exception.Message) -ForegroundColor Red
        Write-Log -Message "设置注册表优先级失败: $GameName ($ProcessName) - $($_.Exception.Message)" -Level "ERROR"
        return $false
    }
}

function Remove-GamePriority {
    <#
    .SYNOPSIS
        移除本工具对指定进程写入的 IFEO 优先级，并精确恢复原始值。
    .RETURNS
        "Removed"   已恢复/移除本工具写入的值
        "NotOwned"  无本工具的设置记录，未做任何修改（幂等无操作，不算失败）
        "Error"     操作失败
    #>
    param(
        [string]$GameName,
        [string]$ProcessName
    )

    try {
        $backup = Get-PerfOptionsBackup -ProcessName $ProcessName
        if ($null -eq $backup) {
            # 无本工具的设置记录：绝不递归删除他人的 IFEO 键/值
            Write-Host ("    [!] 未找到本工具对 " + $ProcessName + " 的优先级设置记录，跳过（不修改其他工具写入的 IFEO 值）") -ForegroundColor Yellow
            Write-Log -Message "无本工具的设置记录，跳过: $GameName ($ProcessName)" -Level "WARN"
            return "NotOwned"
        }

        $processPath = Join-Path $script:RegPath $ProcessName
        $perfPath = Join-Path $processPath "PerfOptions"

        if (Test-Path $perfPath) {
            foreach ($pair in @(@('CpuPriorityClass', 'Cpu'), @('IoPriority', 'Io'))) {
                $valueName = $pair[0]
                $prefix = $pair[1]
                if ($backup."$($prefix)Exists") {
                    $kind = [Microsoft.Win32.RegistryValueKind]::String
                    try { $kind = [Microsoft.Win32.RegistryValueKind]$backup."$($prefix)Kind" } catch { }
                    Set-ItemProperty -Path $perfPath -Name $valueName -Value $backup."$($prefix)Value" -Type $kind -Force
                    Write-Log -Message "已恢复原始值 $valueName（$($backup."$($prefix)Kind")）: $ProcessName" -Level "INFO"
                }
                else {
                    Remove-ItemProperty -Path $perfPath -Name $valueName -ErrorAction SilentlyContinue
                }
            }
        }

        # 仅清理本工具创建（原始不存在）的键，且只在完全为空时删除；他人内容一律保留
        if (-not $backup.PerfOptionsExists) {
            Remove-RegistryKeyIfEmpty -Path $perfPath
        }
        if (-not $backup.ProcessKeyExists) {
            Remove-RegistryKeyIfEmpty -Path $perfPath
            Remove-RegistryKeyIfEmpty -Path $processPath
        }

        Remove-PerfOptionsBackup -ProcessName $ProcessName

        Write-Host ("    [√] 已恢复/移除 " + $GameName + "-" + $ProcessName + " 的优先级设置") -ForegroundColor Green
        Write-Log -Message "已恢复/移除注册表优先级: $GameName ($ProcessName)" -Level "INFO"
        return "Removed"
    }
    catch {
        Write-Host ("    [×] 删除失败: " + $_.Exception.Message) -ForegroundColor Red
        Write-Log -Message "删除注册表优先级失败: $GameName ($ProcessName) - $($_.Exception.Message)" -Level "ERROR"
        return "Error"
    }
}

# —— 游戏注册表 TUI——
function Set-AllGamePriorities {
    param([switch]$Silent)

    if (-not $Silent) {
        Clear-Host
        Show-TitleBox "正在设置所有游戏优先级..."
    }

    $setSuccess = 0
    $total = 0
    foreach ($game in $script:GameList) {
        $total++
        if (Set-GamePriority -GameName $game.Name -ProcessName $game.Process -CpuPriority $game.Cpu -IoPriority $game.Io) {
            $setSuccess++
        }
    }

    Write-Host
    Show-Line "═" 63
    Write-Host ("    ║                   设置完成                                    ║") -ForegroundColor Cyan
    Write-Host ("    ║              成功设置: " + $setSuccess + " 项") -ForegroundColor Cyan
    Show-Line "═" 63
    Write-Host

    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
    return ($total -gt 0 -and $setSuccess -eq $total)
}

function Set-CustomGamePriority {
    param(
        [switch]$Silent,
        [string]$ProcessName,
        [int]$CpuPriority = 3,
        [int]$IoPriority = 3
    )

    if (-not $Silent) {
        Clear-Host
        Show-TitleBox "自定义进程优先级设置"

        $customName = Read-Host "    请输入进程显示名称"
        $customProcess = Read-Host "    请输入进程文件名(如: game.exe)"

        Write-Host
        Write-Host "    CPU优先级:" -ForegroundColor Yellow
        Write-Host "    [1] 空闲    [2] 正常    [3] 高(推荐)" -ForegroundColor Gray
        Write-Host "    [4] 实时    [5] 低于正常 [6] 高于正常" -ForegroundColor Gray
        $customCpu = Read-Host "    请选择CPU优先级 (1-6, 默认3)"
        if ([string]::IsNullOrWhiteSpace($customCpu)) { $customCpu = 3 }

        Write-Host
        Write-Host "    I/O优先级:" -ForegroundColor Yellow
        Write-Host "    [0] 非常低  [1] 低      [2] 正常" -ForegroundColor Gray
        Write-Host "    [3] 高(推荐)" -ForegroundColor Gray
        $customIo = Read-Host "    请选择I/O优先级 (0-3, 默认3)"
        if ([string]::IsNullOrWhiteSpace($customIo)) { $customIo = 3 }

        # 用户输入校验：必须为整数且落在合法范围，避免 [int] 强转导致整个脚本崩溃
        [int]$cpuVal = 0
        [int]$ioVal = 0
        if (-not [int]::TryParse($customCpu, [ref]$cpuVal) -or $cpuVal -lt 1 -or $cpuVal -gt 6) {
            Write-Host "    [×] CPU 优先级无效（应为 1-6），请重新输入！" -ForegroundColor Red
            Start-Sleep -Seconds $script:SleepShort
            return
        }
        if (-not [int]::TryParse($customIo, [ref]$ioVal) -or $ioVal -lt 0 -or $ioVal -gt 3) {
            Write-Host "    [×] I/O 优先级无效（应为 0-3），请重新输入！" -ForegroundColor Red
            Start-Sleep -Seconds $script:SleepShort
            return
        }

        Set-GamePriority -GameName $customName -ProcessName $customProcess -CpuPriority $cpuVal -IoPriority $ioVal

        Write-Host
        Show-Line "═" 63
        Write-Host "    ║                   自定义设置完成                              ║" -ForegroundColor Cyan
        Show-Line "═" 63
        Write-Host

        Read-Host "    按 Enter 键继续"
        return
    }

    # —— 静默模式：直接以参数调用，跳过所有交互 ——
    if ([string]::IsNullOrWhiteSpace($ProcessName)) {
        Write-Host "    [×] 静默模式必须提供 -ProcessName。" -ForegroundColor Red
        return $false
    }
    [int]$cpuVal = $CpuPriority
    [int]$ioVal = $IoPriority
    if ($cpuVal -lt 1 -or $cpuVal -gt 6) {
        Write-Host "    [×] CPU 优先级无效（应为 1-6）。" -ForegroundColor Red
        return $false
    }
    if ($ioVal -lt 0 -or $ioVal -gt 3) {
        Write-Host "    [×] I/O 优先级无效（应为 0-3）。" -ForegroundColor Red
        return $false
    }
    $ok = Set-GamePriority -GameName $ProcessName -ProcessName $ProcessName -CpuPriority $cpuVal -IoPriority $ioVal
    if ($ok) {
        Write-Host "    [√] 已设置 $ProcessName 优先级 (CPU=$cpuVal, IO=$ioVal)。" -ForegroundColor Green
    }
    return $ok
}

function Show-SetSingleGameMenu {
    Clear-Host
    Show-TitleBox "单独设置游戏优先级"

    Show-GameList

    Write-Host
    Write-Host "    [99] 自定义进程" -ForegroundColor Yellow
    Write-Host "    [0]  返回上级菜单" -ForegroundColor Gray
    Write-Host

    $choice = Read-Host "    请选择要设置的游戏编号"

    if ($choice -eq "0") { return }
    if ($choice -eq "99") { Set-CustomGamePriority; return }

    [int]$index = 0
    if (-not [int]::TryParse($choice, [ref]$index) -or $index -lt 0 -or $index -ge $script:GameList.Count) {
        Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
        Start-Sleep -Seconds $script:SleepShort
        return
    }

    $game = $script:GameList[$index]
    Set-GamePriority -GameName $game.Name -ProcessName $game.Process -CpuPriority $game.Cpu -IoPriority $game.Io

    Write-Host
    Show-Line "═" 63
    Write-Host "    ║                   设置完成                                    ║" -ForegroundColor Cyan
    Show-Line "═" 63
    Write-Host

    Read-Host "    按 Enter 键继续"
}

function Remove-AllGamePriorities {
    param([switch]$Silent)

    if (-not $Silent) {
        Write-Host
        $confirmDel = Read-Host "    确认删除所有游戏优先级设置? (Y-是/N-否, 默认N)"
        if ([string]::IsNullOrWhiteSpace($confirmDel)) { $confirmDel = "n" }

        if ($confirmDel -ne "Y" -and $confirmDel -ne "y") {
            Write-Host "    已取消删除操作" -ForegroundColor Yellow
            Start-Sleep -Seconds $script:SleepShort
            return $true
        }

        Clear-Host
        Show-TitleBox "正在删除所有游戏优先级设置..."
    }

    $removed = 0
    $notOwned = 0
    $failed = 0

    foreach ($game in $script:GameList) {
        $result = Remove-GamePriority -GameName $game.Name -ProcessName $game.Process
        switch ($result) {
            "Removed"  { $removed++ }
            "NotOwned" { $notOwned++ }
            default    { $failed++ }
        }
    }

    Write-Host
    Show-Line "═" 63
    Write-Host "    ║                    删除统计                                   ║" -ForegroundColor Cyan
    Show-Line "═" 63
    Write-Host ("    ║              已移除/恢复: " + $removed + " 项") -ForegroundColor Green
    Write-Host ("    ║              无需处理:   " + $notOwned + " 项（本工具未设置过）") -ForegroundColor Yellow
    Write-Host ("    ║              失败:       " + $failed + " 项") -ForegroundColor Red
    Show-Line "═" 63
    Write-Host
    Write-Host "  注意:无需处理表示此前未通过本工具修改过该进程优先级" -ForegroundColor Gray
    Write-Host

    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
    return ($failed -eq 0)
}

function Remove-CustomGamePriority {
    param(
        [switch]$Silent,
        [string]$ProcessName
    )

    if (-not $Silent) {
        Write-Host
        $delCustomProcess = Read-Host "    请输入要删除的进程文件名(如: game.exe)"
        Remove-GamePriority -GameName "自定义进程" -ProcessName $delCustomProcess

        Write-Host
        Show-Line "═" 63
        Write-Host "    ║                   删除完成                                    ║" -ForegroundColor Cyan
        Show-Line "═" 63
        Write-Host

        Read-Host "    按 Enter 键继续"
        return
    }

    if ([string]::IsNullOrWhiteSpace($ProcessName)) {
        Write-Host "    [×] 静默模式必须提供 -ProcessName。" -ForegroundColor Red
        return $false
    }
    $result = Remove-GamePriority -GameName "自定义进程" -ProcessName $ProcessName
    if ($result -eq "Removed") {
        Write-Host "    [√] 已恢复/移除 $ProcessName 的优先级设置。" -ForegroundColor Green
    }
    return ($result -ne "Error")
}

function Show-DeleteSingleGameMenu {
    Clear-Host
    Show-TitleBox "单独删除游戏优先级"

    Show-GameList

    Write-Host
    Write-Host "    [99] 自定义进程" -ForegroundColor Yellow
    Write-Host "    [0]  返回上级菜单" -ForegroundColor Gray
    Write-Host

    $choice = Read-Host "    请选择要删除的游戏编号"

    if ($choice -eq "0") { return }
    if ($choice -eq "99") { Remove-CustomGamePriority; return }

    [int]$index = 0
    if (-not [int]::TryParse($choice, [ref]$index) -or $index -lt 0 -or $index -ge $script:GameList.Count) {
        Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
        Start-Sleep -Seconds $script:SleepShort
        return
    }

    $game = $script:GameList[$index]
    Remove-GamePriority -GameName $game.Name -ProcessName $game.Process

    Write-Host
    Show-Line "═" 63
    Write-Host "    ║                   删除完成                                    ║" -ForegroundColor Cyan
    Show-Line "═" 63
    Write-Host

    Read-Host "    按 Enter 键继续"
}

# 游戏注册表优化子菜单
function Show-GamePriorityMenu {
    while ($true) {
        Clear-Host
        Show-TitleBox "游戏 注册表优先级优化（仅游戏进程）"

        Write-Host "    [1] 设置优先级优化" -ForegroundColor Green
        Write-Host "    [2] 删除优先级优化" -ForegroundColor Red
        Write-Host "    [0] 返回上一级菜单" -ForegroundColor Gray
        Write-Host

        $choice = Read-Host "    请选择操作 (0-2)"

        switch ($choice) {
            "1" {
                while ($true) {
                    Clear-Host
                    Show-TitleBox "设置游戏优先级优化"

                    Write-Host "    [1] 全部设置（推荐）" -ForegroundColor Green
                    Write-Host "    [2] 单独设置某个游戏" -ForegroundColor Yellow
                    Write-Host "    [0] 返回上级菜单" -ForegroundColor Gray
                    Write-Host

                    $sub = Read-Host "    请选择操作 (0-2)"
                    switch ($sub) {
                        "1" { Set-AllGamePriorities; break }
                        "2" { Show-SetSingleGameMenu; break }
                        "0" { break }
                        default {
                            Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
                            Start-Sleep -Seconds $script:SleepShort
                        }
                    }
                    if ($sub -eq "0") { break }
                }
            }
            "2" {
                while ($true) {
                    Clear-Host
                    Show-TitleBox "删除游戏优先级优化"

                    Write-Host "    [1] 全部删除" -ForegroundColor Red
                    Write-Host "    [2] 单独删除某个游戏" -ForegroundColor Yellow
                    Write-Host "    [0] 返回上级菜单" -ForegroundColor Gray
                    Write-Host

                    $sub = Read-Host "    请选择操作 (0-2)"
                    switch ($sub) {
                        "1" { Remove-AllGamePriorities; break }
                        "2" { Show-DeleteSingleGameMenu; break }
                        "0" { break }
                        default {
                            Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
                            Start-Sleep -Seconds $script:SleepShort
                        }
                    }
                    if ($sub -eq "0") { break }
                }
            }
            "0" { return }
            default {
                Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
                Start-Sleep -Seconds $script:SleepShort
            }
        }
    }
}
# ===========================================


# ================= 游戏进程 CPU 相关性优化子菜单 =================

function Show-GameAffinityMenu {
    while ($true) {
        Clear-Host
        Show-TitleBox "游戏进程 CPU 相关性优化"

        Write-Host "    [1] 开启自动优化" -ForegroundColor Green
        Write-Host "    [2] 关闭自动优化" -ForegroundColor Red
        Write-Host "    [3] 立即优化当前游戏进程" -ForegroundColor Green
        Write-Host "    [0] 返回上一级菜单" -ForegroundColor Gray
        Write-Host

        $choice = Read-Host "    请选择操作 (0-3)"

        switch ($choice) {
            "1" {
                if (-not (Assert-WindowsPowerShell)) { break }
                New-GameAffinityWmiSubscription
                Read-Host "    按 Enter 键继续"
            }
            "2" {
                if (-not (Assert-WindowsPowerShell)) { break }
                Remove-GameAffinityWmiSubscription
                Read-Host "    按 Enter 键继续"
            }
            "3" {
                Optimize-GameAffinity
                Start-Sleep -Seconds $script:SleepMedium
            }
            "0" { return }
            default {
                Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
                Start-Sleep -Seconds $script:SleepShort
            }
        }
    }
}
# ===========================================


# ================= 反作弊进程自动优化子菜单（开启/关闭 WMI 永久订阅） =================

function Show-AntiCheatAutoMenu {
    while ($true) {
        Clear-Host
        Show-TitleBox "反作弊进程自动优化"

        Write-Host "    [1] 开启自动优化" -ForegroundColor Green
        Write-Host "    [2] 关闭自动优化" -ForegroundColor Red
        Write-Host "    [0] 返回上一级菜单" -ForegroundColor Gray
        Write-Host

        $choice = Read-Host "    请选择操作 (0-2)"

        switch ($choice) {
            "1" {
                if (-not (Assert-WindowsPowerShell)) { break }
                New-WMISubscription
                Read-Host "    按 Enter 键继续"
            }
            "2" {
                if (-not (Assert-WindowsPowerShell)) { break }
                Remove-WMISubscription
                Read-Host "    按 Enter 键继续"
            }
            "0" { return }
            default {
                Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
                Start-Sleep -Seconds $script:SleepShort
            }
        }
    }
}
# ===========================================


# ================= 英雄联盟 Cross 文件夹清理 =================

# 判断给定路径下是否存在 Cross 文件夹，存在则返回"实际含 Cross 的根目录"，
# 否则返回 $null。集中此处避免 Find-LoLPath 与 Clear-LoLCrossFolder 两套判定逻辑不一致。
function Test-LoLCrossFolder {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path $Path)) {
        return $null
    }
    $cross = Join-Path $Path 'Cross'
    if (Test-Path $cross) {
        return $Path
    }
    $child = Join-Path $Path '英雄联盟'
    if (Test-Path (Join-Path $child 'Cross')) {
        return $child
    }
    return $null
}

function Find-LoLPath {
    $candidates = @()

    # 常见驱动器下的 WeGame 安装目录（仅扫描本地固定磁盘，排除网络盘/光驱避免卡顿）
    try {
        $drives = (Get-CimInstance -ClassName Win32_LogicalDisk -Filter "DriveType=3" -ErrorAction Stop).DeviceID | ForEach-Object { $_ + '\' }
    }
    catch {
        $drives = (Get-PSDrive -PSProvider FileSystem).Root
    }
    foreach ($root in $drives) {
        $candidates += Join-Path $root 'WeGameApps\英雄联盟'
        $candidates += Join-Path $root 'WeGameApps\英雄联盟\英雄联盟'
    }

    # Riot 官方默认路径
    $candidates += 'C:\Riot Games\League of Legends'
    $candidates += Join-Path $env:ProgramFiles 'Riot Games\League of Legends'
    if ($env:ProgramFilesX86) {
        $candidates += Join-Path $env:ProgramFilesX86 'Riot Games\League of Legends'
    }

    # WeGame 本体安装路径（从注册表读取，再推导其游戏库 WeGameApps 目录）
    $wegameRegRoots = @(
        'HKCU:\Software\Tencent\WeGame',
        'HKLM:\Software\Tencent\WeGame',
        'HKLM:\Software\WOW6432Node\Tencent\WeGame'
    )
    foreach ($wr in $wegameRegRoots) {
        if (Test-Path $wr) {
            try {
                $wg = Get-ItemProperty -Path $wr -ErrorAction SilentlyContinue
                $wgInstall = if ($wg.InstallPath) { $wg.InstallPath }
                elseif ($wg.Path) { $wg.Path }
                else { $null }
                if ($wgInstall -and (Test-Path $wgInstall)) {
                    $candidates += Join-Path $wgInstall 'WeGameApps\英雄联盟'
                    $candidates += Join-Path $wgInstall 'WeGameApps\英雄联盟\英雄联盟'
                }
            }
            catch { Write-Log -Message "读取 WeGame 注册表失败: $_" -Level "WARN" }
        }
    }

    # 解析 WeGame 配置文件，提取自定义游戏库目录（适配用户改过安装盘的情况）
    $wgConfig = Join-Path $env:LOCALAPPDATA 'Tencent\WeGame\config\config.json'
    if (Test-Path $wgConfig) {
        try {
            $raw = Get-Content -Path $wgConfig -Raw -ErrorAction SilentlyContinue
            if ($raw) {
                $libs = [regex]::Matches($raw, '[A-Za-z]:\\(?:[^"\\]+\\)*WeGameApps') |
                ForEach-Object { $_.Value }
                foreach ($lib in $libs) {
                    $candidates += Join-Path $lib '英雄联盟'
                    $candidates += Join-Path $lib '英雄联盟\英雄联盟'
                }
            }
        }
        catch { Write-Log -Message "解析 WeGame 配置文件失败: $_" -Level "WARN" }
    }

    # 通过注册表检测（WeGame 配置 / 系统卸载项）
    $regPaths = @(
        'HKCU:\Software\Tencent\WeGameApp',
        'HKCU:\Software\Tencent\WeGame',
        'HKLM:\Software\Tencent\WeGameApp',
        'HKLM:\Software\WOW6432Node\Tencent\WeGameApp'
    )
    foreach ($rp in $regPaths) {
        if (Test-Path $rp) {
            try {
                $props = Get-ItemProperty -Path $rp -ErrorAction SilentlyContinue
                foreach ($val in $props.PSObject.Properties) {
                    # 精确匹配安装路径类属性，避免 -match 'Path' 误命中 UninstallString/DisplayIcon 等
                    if (($val.Name -eq 'InstallLocation' -or $val.Name -match 'League|英雄联盟|安装路径') -and
                        $val.Value -and (Test-Path $val.Value)) {
                        $candidates += $val.Value
                    }
                }
            }
            catch { Write-Log -Message "读取 WeGameApp 注册表失败: $_" -Level "WARN" }
        }
    }

    # 从“卸载”注册表项中查找含 League of Legends 的 InstallLocation
    $uninstallRoots = @(
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall'
    )
    foreach ($ur in $uninstallRoots) {
        if (Test-Path $ur) {
            try {
                Get-ChildItem -Path $ur -ErrorAction SilentlyContinue | ForEach-Object {
                    $props = Get-ItemProperty -Path $_.PSPath -ErrorAction SilentlyContinue
                    $name = $props.DisplayName
                    if ($name -match 'League of Legends|英雄联盟') {
                        if ($props.InstallLocation -and (Test-Path $props.InstallLocation)) {
                            $candidates += $props.InstallLocation
                        }
                    }
                }
            }
            catch { Write-Log -Message "读取卸载项注册表失败: $_" -Level "WARN" }
        }
    }

    # 去重并验证是否存在 Cross 文件夹（复用统一判定函数）
    $unique = $candidates | Where-Object { $_ } | Select-Object -Unique
    foreach ($path in $unique) {
        $resolved = Test-LoLCrossFolder -Path $path
        if ($resolved) {
            return $resolved
        }
    }
    return $null
}

function Clear-LoLCrossFolder {
    param([switch]$Silent)

    if (-not $Silent) {
        Clear-Host
        Show-TitleBox "英雄联盟 Cross 文件夹清理"
    }

    $lolPath = Find-LoLPath
    if (-not $lolPath) {
        # 静默模式（GUI / WMI 回调）无交互能力，找不到路径直接报告失败，避免 Read-Host 挂起
        if ($Silent) {
            Write-Log -Message "未找到英雄联盟安装路径，静默模式跳过 Cross 清理" -Level "WARN"
            return $false
        }
        Write-Host "    未自动找到英雄联盟安装路径，请手动输入。" -ForegroundColor Yellow
        while ($true) {
            $inputPath = Read-Host "    请输入英雄联盟安装目录（如 C:\Riot Games\League of Legends）"
            if ([string]::IsNullOrWhiteSpace($inputPath)) {
                Write-Host "    路径不能为空。" -ForegroundColor Red
                continue
            }
            $resolved = Test-LoLCrossFolder -Path $inputPath
            if ($resolved) {
                $lolPath = $resolved
                break
            }
            Write-Host "    错误：该目录下找不到 Cross 文件夹，请检查路径是否正确。" -ForegroundColor Red
        }
    }

    $crossPath = Join-Path $lolPath 'Cross'

    # 检测游戏 / 客户端是否正在运行（运行中文件会被占用导致删除失败）
    $processNames = @('LeagueClient', 'LeagueClientUx', 'LeagueClientUxRender', 'League of Legends')
    $running = foreach ($pn in $processNames) {
        Get-Process -Name $pn -ErrorAction SilentlyContinue
    }
    if ($running) {
        Write-Host "    检测到以下英雄联盟相关进程正在运行：" -ForegroundColor Red
        $running | Select-Object -ExpandProperty Name -Unique | ForEach-Object { Write-Host "      $_.exe" -ForegroundColor Red }
        Write-Host "    文件可能被占用导致删除失败，建议先关闭游戏 / 客户端。" -ForegroundColor Yellow
        if (-not $Silent) {
            $cont = Read-Host "    仍要继续清理吗？(输入 Y 继续，其他取消)"
            if ($cont -notmatch '^[Yy]$') {
                Write-Host "    操作已取消。" -ForegroundColor Cyan
                Read-Host "    按 Enter 键继续"
                return
            }
        }
    }

    Write-Host
    Write-Host "    找到 Cross 文件夹：$crossPath" -ForegroundColor Green
    Write-Host

    # 仅检测有无内容，不逐项列出
    $items = Get-ChildItem -Path $crossPath -ErrorAction SilentlyContinue
    if (-not $items) {
        Write-Host "    Cross 文件夹已干净，无需清理。" -ForegroundColor Green
        Write-Host
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $true
    }

    Write-Host "    检测到 Cross 文件夹中存在 $($items.Count) 个项目。" -ForegroundColor Yellow
    Write-Host

    if (-not $Silent) {
        $confirm = Read-Host "    确认删除 Cross 文件夹内所有文件吗？(输入 Y 确认，其他取消)"
        if ($confirm -notmatch '^[Yy]$') {
            Write-Host "    操作已取消。" -ForegroundColor Cyan
            Read-Host "    按 Enter 键继续"
            return
        }
    }

    Write-Host "    正在清理..." -ForegroundColor Cyan
    $failedItems = @()
    Get-ChildItem -Path $crossPath -File -ErrorAction SilentlyContinue | ForEach-Object {
        try { Remove-Item -Path $_.FullName -Force -ErrorAction Stop }
        catch { $failedItems += $_.FullName }
    }
    Get-ChildItem -Path $crossPath -Directory -ErrorAction SilentlyContinue | ForEach-Object {
        try { Remove-Item -Path $_.FullName -Recurse -Force -ErrorAction Stop }
        catch { $failedItems += $_.FullName }
    }

    Write-Log -Message "清理英雄联盟 Cross 文件夹: $crossPath" -Level "INFO"
    Write-Host "    清理完成！" -ForegroundColor Green

    if ($failedItems.Count -gt 0) {
        Write-Host
        Write-Host "    有 $($failedItems.Count) 个项目删除失败：" -ForegroundColor Red
        $failedItems | ForEach-Object { Write-Host "      $_" -ForegroundColor Red }
        Write-Host "    提示：请以管理员身份运行，并确认游戏 / 客户端已完全关闭后重试。" -ForegroundColor Yellow
        Write-Log -Message "Cross 文件夹清理失败 $($failedItems.Count) 项" -Level "WARN"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $false
    }

    Write-Host
    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
    return $true
}
# ===========================================


# ================= 游戏电源计划 =================

# 电源计划名称
$script:GamePowerPlanName = "游戏专用高性能"
# Windows 内置“高性能”电源方案的固定 GUID
$script:HighPerformancePlanGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"
# 游戏专用高性能电源方案的固定 GUID
$script:GamePerformancePlanGuid = "af527407-532b-4391-90c8-5e943dd66c90"

# 通过 powercfg /list 按名称查找电源方案 GUID（找不到返回 $null）
function Find-GamePowerPlanGuid {
    $schemeList = powercfg /list
    $escaped = [regex]::Escape($script:GamePowerPlanName)
    $line = $schemeList | Where-Object { $_ -match $escaped }
    if ($line -match '([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})') {
        return $matches[1]
    }
    # 未找到时返回 $null，交由调用方决定“创建”还是“跳过”，
    # 切忌返回假定 GUID，否则首次创建会被误判为“已存在”而静默失败。
    return $null
}

# 应用“游戏优化高性能”方案的各项电源设置（USB 与处理器电源管理）
function Set-GamePowerPlanSettings {
    param([string]$SchemeGuid)

    # USB 设置子组
    $usbSubGroup = '2a737441-1930-4402-8d77-b2bebba308a3'
    # USB 选择性暂停设置（AC/DC）
    powercfg /setacvalueindex $SchemeGuid $usbSubGroup 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0 | Out-Null
    powercfg /setdcvalueindex $SchemeGuid $usbSubGroup 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0 | Out-Null
    # USB 3 链接电源管理（AC/DC）
    powercfg /setacvalueindex $SchemeGuid $usbSubGroup d4e98f31-5ffe-4ce1-be31-1b38b384c009 0 | Out-Null
    powercfg /setdcvalueindex $SchemeGuid $usbSubGroup d4e98f31-5ffe-4ce1-be31-1b38b384c009 0 | Out-Null

    # 处理器电源管理子组
    $processorSubGroup = '54533251-82be-4824-96c1-47b60b740d00'
    $processorSettings = @(
        # [设置GUID, AC值, DC值]
        ('06cadf0e-64ed-448a-8927-ce7bf90eb35d', 1, 1),       # 性能提高阈值
        ('06cadf0e-64ed-448a-8927-ce7bf90eb35e', 1, 1),       # 第1类性能提升阈值
        ('0cc5b647-c1df-4637-891a-dec35c318583', 100, 100),   # 最小核心处理器状态（核心放置）
        ('0cc5b647-c1df-4637-891a-dec35c318584', 100, 100),   # 第1类最小核心处理器状态
        ('3b04d4fd-1cc7-4f23-ab1c-d1337819c4bb', 0, 0),       # 允许节流状态
        ('4b92d758-5a24-4851-a470-815d78aee119', 100, 100),   # 闲置降级阈值
        ('4d2b0152-7d5c-498b-88e2-34345392a2c5', 5000, 5000), # 性能时间检查间隔
        ('893dee8e-2bef-41e0-89c6-b55d0929964c', 100, 100),   # 最小处理器状态
        ('93b8b6dc-0698-4d1c-9ee4-0644e900c85d', 0, 0)        # 异类线程调度策略
    )
    foreach ($setting in $processorSettings) {
        powercfg /setacvalueindex $SchemeGuid $processorSubGroup $setting[0] $setting[1] | Out-Null
        powercfg /setdcvalueindex $SchemeGuid $processorSubGroup $setting[0] $setting[2] | Out-Null
    }
}

# 读取当前活动电源方案 GUID（解析失败返回 $null）
function Get-ActivePowerPlanGuid {
    $out = (powercfg /getactivescheme) 2>$null
    if ($out -match '([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})') {
        return $matches[1]
    }
    return $null
}

# 激活本工具电源方案前，把"当前活动方案"记录到 HKLM\SOFTWARE\GameOptimizer\PowerPlan，
# 供删除时恢复（P1 所有权边界：不再固定切换到“平衡”）。记录失败仅告警。
function Save-PreviousActivePowerPlan {
    param([Parameter(Mandatory = $true)][string]$GamePlanGuid)
    try {
        $active = Get-ActivePowerPlanGuid
        if (-not $active -or $active -ieq $GamePlanGuid) { return }
        if (-not (Test-Path $script:PowerPlanStateRegPath)) {
            New-Item -Path $script:PowerPlanStateRegPath -Force | Out-Null
        }
        Set-ItemProperty -Path $script:PowerPlanStateRegPath -Name PreviousActiveSchemeGuid -Value $active -Type String
        Write-Log -Message "已记录激活游戏电源计划前的活动方案: $active" -Level "INFO"
    }
    catch {
        Write-Log -Message "记录原活动电源方案失败（删除时将回退内置“平衡”）: $_" -Level "WARN"
    }
}

# 恢复记录的“原活动方案”；记录缺失或方案已不存在时回退内置“平衡”。
# 返回实际切换到的方案 GUID。
function Restore-PreviousActivePowerPlan {
    param([Parameter(Mandatory = $true)][string]$GamePlanGuid)
    try {
        if (Test-Path $script:PowerPlanStateRegPath) {
            $recorded = (Get-ItemProperty -Path $script:PowerPlanStateRegPath -Name PreviousActiveSchemeGuid -ErrorAction SilentlyContinue).PreviousActiveSchemeGuid
            if ($recorded -and ($recorded -ne $GamePlanGuid)) {
                # 仅当记录的方案仍然存在时才恢复，避免切换到不存在的 GUID
                $stillExists = powercfg /list | Select-String -SimpleMatch -Pattern $recorded
                if ($stillExists) {
                    powercfg /setactive $recorded 2>&1 | Out-Null
                    if ($LASTEXITCODE -eq 0) {
                        Write-Log -Message "已恢复删除前的活动电源方案: $recorded" -Level "INFO"
                        return $recorded
                    }
                    Write-Log -Message "恢复原活动方案失败（exit $LASTEXITCODE），回退内置“平衡”" -Level "WARN"
                }
                else {
                    Write-Log -Message "记录的原活动方案已不存在: $recorded，回退内置“平衡”" -Level "WARN"
                }
            }
        }
    }
    catch {
        Write-Log -Message "恢复原活动电源方案失败: $_" -Level "WARN"
    }
    powercfg /setactive 381b4222-f694-41f0-9685-ff5bb260df2e 2>&1 | Out-Null
    Write-Log -Message "已切换到内置“平衡”方案（兜底）" -Level "INFO"
    return "381b4222-f694-41f0-9685-ff5bb260df2e"
}

# 清除"原活动方案"记录（删除电源计划成功后调用）
function Clear-PreviousActivePowerPlanRecord {
    try {
        if (Test-Path $script:PowerPlanStateRegPath) {
            Remove-ItemProperty -Path $script:PowerPlanStateRegPath -Name PreviousActiveSchemeGuid -ErrorAction SilentlyContinue
        }
    }
    catch {
        Write-Log -Message "清除原活动方案记录失败: $_" -Level "WARN"
    }
}

function New-GamePowerPlan {
    param([switch]$Silent)

    if (-not $Silent) {
        Clear-Host
        Show-TitleBox "创建游戏电源计划"
    }

    # 若已存在则复用，避免重复创建导致多个同名方案
    $existingGuid = Find-GamePowerPlanGuid
    if ($existingGuid) {
        Write-Host "    检测到已存在电源方案“$($script:GamePowerPlanName)”，将直接应用优化设置并激活。" -ForegroundColor Yellow
        try {
            Set-GamePowerPlanSettings -SchemeGuid $existingGuid
            Save-PreviousActivePowerPlan -GamePlanGuid $existingGuid
            powercfg /setactive $existingGuid 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "powercfg /setactive 失败 (exit $LASTEXITCODE)" }
            Write-Host "`n[√] 电源方案已更新并激活：$($script:GamePowerPlanName)" -ForegroundColor Green
            Write-Log -Message "游戏电源计划已存在，已更新并激活" -Level "INFO"
            if (-not $Silent) { Read-Host "    按 Enter 键继续" }
            return $true
        }
        catch {
            Write-Host "[!] 更新电源计划失败：$_" -ForegroundColor Red
            Write-Log -Message "更新游戏电源计划失败: $_" -Level "ERROR"
            if (-not $Silent) { Read-Host "    按 Enter 键继续" }
            return $false
        }
    }

    Write-Host "    正在基于“高性能”模板创建电源方案..." -ForegroundColor Cyan
    try {
        # 使用固定 GUID 复制“高性能”模板
        $result = powercfg /duplicatescheme $script:HighPerformancePlanGuid $script:GamePerformancePlanGuid 2>&1
        if ($result -match '([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})') {
            $newSchemeGuid = $matches[1]
            # 修改新方案名称为游戏专用高性能电源计划
            powercfg /changename $newSchemeGuid $script:GamePowerPlanName | Out-Null
        }
        else {
            # 回退：从 /list 中按名称查找
            $newSchemeGuid = Find-GamePowerPlanGuid
        }

        if (-not $newSchemeGuid) {
            Write-Host "[!] 无法获取新电源方案的 GUID，创建失败。" -ForegroundColor Red
            Write-Log -Message "获取游戏电源计划 GUID 失败" -Level "ERROR"
            if (-not $Silent) { Read-Host "    按 Enter 键继续" }
            return $false
        }

        Set-GamePowerPlanSettings -SchemeGuid $newSchemeGuid
        Save-PreviousActivePowerPlan -GamePlanGuid $newSchemeGuid
        powercfg /setactive $newSchemeGuid 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "powercfg /setactive 失败 (exit $LASTEXITCODE)" }

        Write-Host "`n[√] 电源方案“$($script:GamePowerPlanName)”已创建并成功应用！当前生效中。" -ForegroundColor Green
        Write-Log -Message "游戏电源计划已创建并激活: $newSchemeGuid" -Level "INFO"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $true
    }
    catch {
        Write-Host "[!] 创建电源计划失败：$_" -ForegroundColor Red
        Write-Log -Message "创建游戏电源计划失败: $_" -Level "ERROR"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $false
    }
}

function Remove-GamePowerPlan {
    param([switch]$Silent)

    if (-not $Silent) {
        Clear-Host
        Show-TitleBox "删除游戏电源计划"
    }

    $guid = Find-GamePowerPlanGuid
    if (-not $guid) {
        Write-Host "    未找到电源方案“$($script:GamePowerPlanName)”，可能已被删除。" -ForegroundColor Yellow
        Write-Log -Message "未找到游戏电源计划，无需删除（幂等）" -Level "WARN"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $true
    }

    # 若该方案当前正被使用，先恢复记录的“原活动方案”（无记录时回退内置“平衡”）再删除
    $activeGuid = Get-ActivePowerPlanGuid
    if ($activeGuid -and $activeGuid -ieq $guid) {
        $restored = Restore-PreviousActivePowerPlan -GamePlanGuid $guid
        Write-Host "    当前电源方案为待删除项，已恢复原活动方案: $restored" -ForegroundColor Cyan
    }

    try {
        powercfg /delete $guid 2>&1 | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "powercfg /delete 失败 (exit $LASTEXITCODE)" }
        Clear-PreviousActivePowerPlanRecord
        Write-Host "[√] 已删除电源方案“$($script:GamePowerPlanName)”。" -ForegroundColor Green
        Write-Log -Message "已删除游戏电源计划: $guid" -Level "INFO"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $true
    }
    catch {
        Write-Host "[!] 删除电源计划失败：$_" -ForegroundColor Red
        Write-Log -Message "删除游戏电源计划失败: $_" -Level "ERROR"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return $false
    }
}
# ===========================================


# ================= 游戏专用电源计划子菜单（创建/删除） =================

function Show-GamePowerPlanMenu {
    while ($true) {
        Clear-Host
        Show-TitleBox "游戏专用电源计划"

        Write-Host "    [1] 创建游戏专用电源计划" -ForegroundColor Green
        Write-Host "    [2] 删除游戏专用电源计划" -ForegroundColor Red
        Write-Host "    [0] 返回上一级菜单" -ForegroundColor Gray
        Write-Host

        $choice = Read-Host "    请选择操作 (0-2)"

        switch ($choice) {
            "1" { New-GamePowerPlan }
            "2" { Remove-GamePowerPlan }
            "0" { return }
            default {
                Write-Host "    无效选择，请重新输入！" -ForegroundColor Red
                Start-Sleep -Seconds $script:SleepShort
            }
        }
    }
}
# ===========================================


# ================= 统一主菜单（供 SetAntiCheatOptimizer.ps1 调用） =================

# 菜单输入辅助：基于 Console.ReadKey 实现
#   - 按 ESC 返回 $null（调用方据此退出/取消当前菜单，满足"ESC 中断"）
#   - TimeoutSeconds>0 时超时返回空字符串（可用于无人值守自动退出）
#   - 支持退格编辑，回车提交
function Show-MainMenu {
    while ($true) {
        Clear-Host
        Show-TitleBox "游戏/反作弊进程优化工具"

        Write-Host "    [1] 开启/关闭反作弊进程自动优化" -ForegroundColor Green
        Write-Host "    [2] 立即优化当前反作弊进程" -ForegroundColor Green
        Write-Host "    [3] 游戏进程优先级优化" -ForegroundColor Green
        Write-Host "    [4] 清理英雄联盟Cross文件夹" -ForegroundColor Green
        Write-Host "    [5] 创建/删除游戏专用电源计划" -ForegroundColor Green
        Write-Host "    [6] 游戏进程CPU相关性优化" -ForegroundColor Green
        Write-Host "    [7] 创建桌面快捷方式" -ForegroundColor Green
        Write-Host "    [A] 一键全开优化（自动优化+优先级+电源计划）" -ForegroundColor Yellow
        Write-Host "    [H] 关于 / 捐赠支持" -ForegroundColor Cyan
        Write-Host "    [Q] 退出（ESC 亦可取消当前输入）" -ForegroundColor Green
        Write-Host

        $choice = Read-MenuInput -Prompt "    请输入选项"
        if ($null -eq $choice) {
            Write-Host "    已退出。" -ForegroundColor Gray
            return
        }

        switch ($choice.Trim().ToUpper()) {
            "1" { Show-AntiCheatAutoMenu }
            "2" {
                Optimize-RunningProcess
                Start-Sleep -Seconds $script:SleepMedium
            }
            "3" { Show-GamePriorityMenu }
            "4" { Clear-LoLCrossFolder }
            "5" { Show-GamePowerPlanMenu }
            "6" { Show-GameAffinityMenu }
            "7" {
                New-DesktopShortcut
                Start-Sleep -Seconds $script:SleepShort
            }
            "A" { Enable-AllOptimizations }
            "H" { Show-About }
            "Q" {
                Write-Host "    已退出。" -ForegroundColor Gray
                return
            }
            default {
                Write-Host "    无效选项，请重新输入！" -ForegroundColor Red
                Start-Sleep -Seconds $script:SleepShort
            }
        }
    }
}

# 关于 / 捐赠信息（与 GUI“关于”页保持一致）
function Show-About {
    Clear-Host
    Show-TitleBox "关于 / 捐赠支持"
    Write-Host "    鱼腥味的游戏优化工具箱" -ForegroundColor Cyan
    Write-Host "    作者：鱼腥味（vdavidyang）" -ForegroundColor White
    Write-Host "    许可证：MIT" -ForegroundColor White
    Write-Host
    Write-Host "    GitHub 主页（欢迎 Star / Issue / PR）：" -ForegroundColor Yellow
    Write-Host "      https://github.com/vdavidyang/GameOptimizer" -ForegroundColor White
    Write-Host
    Write-Host "    如果这个工具帮你减少了游戏卡顿，欢迎在 GitHub 主页" -ForegroundColor White
    Write-Host "    右上角 Star 或 Sponsor 支持作者持续维护，感谢！" -ForegroundColor White
    Write-Host
    Write-Host "    免责声明：本工具仅调整系统调度规则（注册表 IFEO / WMI" -ForegroundColor Gray
    Write-Host "    永久订阅 / 电源计划），不修改任何游戏内存或文件。" -ForegroundColor Gray
    Write-Host
    Write-Log -Message "查看关于/捐赠信息" -Level "INFO"
    Read-Host "    按 Enter 键返回主菜单"
}

# 查询指定进程是否由本工具写入过 IFEO 优先级（检查本工具拥有的两个值，而非仅键是否存在，
# 避免"键由其他工具创建但含其他值"时误报 ON）
function Get-GamePriorityState {
    param([string]$ProcessName)
    if ([string]::IsNullOrWhiteSpace($ProcessName)) { return $false }
    $perfPath = Join-Path (Join-Path $script:RegPath $ProcessName) "PerfOptions"
    $key = Get-Item -Path $perfPath -ErrorAction SilentlyContinue
    if ($null -eq $key) { return $false }
    return ($null -ne $key.GetValue('CpuPriorityClass') -or $null -ne $key.GetValue('IoPriority'))
}

# 只读状态查询。WMI 开关按 filter + consumer + binding 完整组合判定（而非仅 filter）。
# 传入 -ProcessName 时附加 GamePriority 字段（该进程是否由本工具写入过 IFEO 优先级）。
function Get-OptimizerStatus {
    param([string]$ProcessName)
    $antiCheatWmi = $false
    $gameAffinityWmi = $false
    if (Assert-WindowsPowerShell) {
        $antiCheatWmi = Test-WmiSubscriptionExists -FilterName $script:WmiFilterName -ConsumerName $script:WmiConsumerName
        $gameAffinityWmi = Test-WmiSubscriptionExists -FilterName $script:GameWmiFilterName -ConsumerName $script:GameWmiConsumerName
    }
    $powerPlanGuid = Find-GamePowerPlanGuid
    $status = [PSCustomObject]@{
        AntiCheatWmi    = [bool]$antiCheatWmi
        GameAffinityWmi = [bool]$gameAffinityWmi
        PowerPlanGuid   = $powerPlanGuid
        GameListCount   = if ($script:GameList) { $script:GameList.Count } else { 0 }
    }
    if (-not [string]::IsNullOrWhiteSpace($ProcessName)) {
        $status | Add-Member -NotePropertyName GamePriority -NotePropertyValue ([bool](Get-GamePriorityState -ProcessName $ProcessName))
    }
    return $status
}

# 把 Get-OptimizerStatus 的结果转换为结构化状态 DTO（供 GUI 解析 JSON，不依赖 stdout 文本标记）
function ConvertTo-StatusDto {
    param(
        [Parameter(Mandatory = $true)] $Status
    )
    $dto = [ordered]@{
        antiCheatWmi    = [bool]$Status.AntiCheatWmi
        gameAffinityWmi = [bool]$Status.GameAffinityWmi
        powerPlan       = [PSCustomObject]@{
            exists = [bool]$Status.PowerPlanGuid
            guid   = $Status.PowerPlanGuid
        }
    }
    if ($Status.PSObject.Properties['GamePriority']) {
        $dto.gamePriority = [PSCustomObject]@{ on = [bool]$Status.GamePriority }
    }
    return [PSCustomObject]$dto
}

# 模块导出统一由聚合门面 GameOptimizer.Core.psm1 末尾的 Export-ModuleMember 声明
# （基线报告 §7.8：收敛为门面单点，避免两份导出清单漂移）。
# ===========================================
