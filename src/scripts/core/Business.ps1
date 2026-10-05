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

# 精确判定某套 WMI 订阅是否已存在（filter 与 consumer 均按 Name 精确匹配，
# 不再依赖模糊的 -like 子串匹配，避免筛选器名互为子串时误判）。
function Test-WmiSubscriptionExists {
    param(
        [Parameter(Mandatory = $true)] [string] $FilterName,
        [Parameter(Mandatory = $true)] [string] $ConsumerName
    )
    $filter = Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue
    $consumer = Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue
    return ($null -ne $filter) -and ($null -ne $consumer)
}

# 内部：根据筛选器名/消费者名删除整套 WMI 订阅（filter + consumer + bindings）
function Remove-WmiSubscriptionByName {
    param(
        [Parameter(Mandatory = $true)] [string] $FilterName,
        [Parameter(Mandatory = $true)] [string] $ConsumerName
    )
    Get-WmiObject -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace | Where-Object {
        $_.Filter -like "*$FilterName*" -or $_.Consumer -like "*$ConsumerName*"
    } | Remove-WmiObject -ErrorAction SilentlyContinue

    Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" -ErrorAction SilentlyContinue | Remove-WmiObject
    Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" -ErrorAction SilentlyContinue | Remove-WmiObject
}

# 内部：创建一套 WMI 永久事件订阅（filter + consumer + binding，含冲突重试与回滚验证）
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
        return
    }

    # 先清理旧订阅，避免冲突
    Write-Host "正在清理旧的 WMI 订阅..." -ForegroundColor Cyan
    Remove-WmiSubscriptionByName -FilterName $FilterName -ConsumerName $ConsumerName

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
        return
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
        Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" | Remove-WmiObject
        Write-Log -Message "已回滚删除筛选器" -Level "WARN"
        return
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
        Write-Log -Message "首次创建绑定失败，尝试清理冲突绑定后重试: $firstErr" -Level "WARN"

        Get-WmiObject -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -ErrorAction SilentlyContinue | ForEach-Object {
            $shouldRemove = $false
            try {
                if (($null -eq $_.Filter) -or ($null -eq $_.Consumer)) { $shouldRemove = $true }
                elseif (($_.Filter.Name -eq $FilterName) -or ($_.Consumer.Name -eq $ConsumerName)) { $shouldRemove = $true }
            }
            catch { }
            if (-not $shouldRemove) {
                $relpath = $null
                try { $relpath = $_.__RELPATH } catch { }
                if ($relpath -and
                    (($relpath -match [regex]::Escape($FilterName)) -or
                    ($relpath -match [regex]::Escape($ConsumerName)))) {
                    $shouldRemove = $true
                }
            }
            if ($shouldRemove) { try { $_.Delete() } catch { } }
        }
        Start-Sleep -Milliseconds 300

        try {
            Set-WmiInstance -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -Arguments @{
                Filter   = $filterPath
                Consumer = $consumerPath
            } -ErrorAction Stop | Out-Null
            Write-Log -Message "清理冲突绑定后创建成功" -Level "INFO"
        }
        catch {
            $binding = Get-WmiObject -Class __FilterToConsumerBinding -Namespace $script:WmiNamespace -ErrorAction SilentlyContinue | Where-Object {
                $_.Filter -like "*$FilterName*"
            }
            if ($binding) {
                Write-Log -Message "绑定已存在，视为创建成功（幂等）" -Level "INFO"
            }
            else {
                $errMsg = "创建绑定失败: $_"
                Write-Error $errMsg
                Write-Log -Message $errMsg -Level "ERROR"
                Get-WmiObject -Class __EventFilter -Namespace $script:WmiNamespace -Filter "Name='$FilterName'" | Remove-WmiObject
                Get-WmiObject -Class CommandLineEventConsumer -Namespace $script:WmiNamespace -Filter "Name='$ConsumerName'" | Remove-WmiObject
                Write-Log -Message "已回滚删除筛选器和消费者" -Level "WARN"
                return
            }
        }
    }

    if (-not (Test-WmiSubscriptionExists -FilterName $FilterName -ConsumerName $ConsumerName)) {
        $errMsg = "订阅创建验证失败"
        Write-Error $errMsg
        Write-Log -Message $errMsg -Level "ERROR"
        return
    }

    Write-Log -Message "$SuccessMessage 创建并验证成功" -Level "INFO"
    Write-Host "------------------------------------------------" -ForegroundColor Cyan
    Write-Host "永久事件订阅创建成功！" -ForegroundColor Green
    Write-Host $SuccessMessage -ForegroundColor Cyan
    Write-Host "------------------------------------------------" -ForegroundColor Cyan
}

# 内部：根据进程名集合生成 WQL 进程创建事件监听查询（统一格式，避免与配置漂移）
function New-WmiProcessCreationQuery {
    param(
        [Parameter(Mandatory = $true)] [string[]] $ProcessNames
    )
    $conditions = ($ProcessNames | ForEach-Object { "TargetInstance.Name = '$_'" }) -join " OR "
    return @"
SELECT * FROM __InstanceCreationEvent WITHIN 5
WHERE TargetInstance ISA 'Win32_Process'
AND ($conditions)
"@
}

function Remove-WMISubscription {
    Write-Host "正在清理 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始清理 WMI 订阅" -Level "INFO"
    Remove-WmiSubscriptionByName -FilterName $script:WmiFilterName -ConsumerName $script:WmiConsumerName
    Write-Host "`n清理完成。" -ForegroundColor Cyan
    Write-Log -Message "清理操作完成" -Level "INFO"
}

function New-WMISubscription {
    Write-Host "正在创建 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始创建 WMI 订阅" -Level "INFO"
    # WQL 由配置（反作弊进程名）生成，避免与硬编码漂移
    $query = New-WmiProcessCreationQuery -ProcessNames ($script:AntiCheatProcessSettings.Keys | ForEach-Object { $_ + '.exe' })
    New-WmiSubscriptionInternal -FilterName $script:WmiFilterName -ConsumerName $script:WmiConsumerName -Query $query -CallbackArgs "-Silent" -SuccessMessage "监控目标: SGuard, SGuard64, SGuardSvc64"
}
# ===========================================


# ================= 游戏进程 CPU 相关性 WMI 永久订阅 =================

function Remove-GameAffinityWmiSubscription {
    Write-Host "正在清理游戏进程 CPU 相关性 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始清理游戏进程 CPU 相关性 WMI 订阅" -Level "INFO"
    Remove-WmiSubscriptionByName -FilterName $script:GameWmiFilterName -ConsumerName $script:GameWmiConsumerName
    Write-Host "`n清理完成。" -ForegroundColor Cyan
    Write-Log -Message "清理操作完成" -Level "INFO"
}

function New-GameAffinityWmiSubscription {
    Write-Host "正在创建游戏进程 CPU 相关性 WMI 永久事件订阅..." -ForegroundColor Cyan
    Write-Log -Message "开始创建游戏进程 CPU 相关性 WMI 订阅" -Level "INFO"
    # WQL 由配置（游戏列表进程名）生成，避免与硬编码漂移
    $query = New-WmiProcessCreationQuery -ProcessNames $script:GameList.Process
    New-WmiSubscriptionInternal -FilterName $script:GameWmiFilterName -ConsumerName $script:GameWmiConsumerName -Query $query -CallbackArgs "-GameAffinity -Silent" -SuccessMessage "监控目标: 游戏列表中的全部游戏进程"
}
# ===========================================


# ================= 桌面快捷方式 =================

function New-DesktopShortcut {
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
}
# ===========================================


# ================= 游戏注册表优先级 =================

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
        if (-not (Test-Path $processPath)) {
            New-Item -Path $processPath -Force | Out-Null
        }

        $perfPath = Join-Path $processPath "PerfOptions"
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
    param(
        [string]$GameName,
        [string]$ProcessName
    )

    try {
        $processPath = Join-Path $script:RegPath $ProcessName
        if (Test-Path $processPath) {
            Remove-Item -Path $processPath -Recurse -Force
            Write-Host ("    [√] 已删除 " + $GameName + "-" + $ProcessName + " 的优先级设置") -ForegroundColor Green
            Write-Log -Message "删除注册表优先级: $GameName ($ProcessName)" -Level "INFO"
            return $true
        }
        else {
            Write-Host ("    [×] 未找到 " + $GameName + "-" + $ProcessName + " 的注册表项") -ForegroundColor Yellow
            Write-Log -Message "未找到注册表项（无需删除）: $GameName ($ProcessName)" -Level "WARN"
            return $false
        }
    }
    catch {
        Write-Host ("    [×] 删除失败: " + $_.Exception.Message) -ForegroundColor Red
        Write-Log -Message "删除注册表优先级失败: $GameName ($ProcessName) - $($_.Exception.Message)" -Level "ERROR"
        return $false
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
    foreach ($game in $script:GameList) {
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
        return
    }
    [int]$cpuVal = $CpuPriority
    [int]$ioVal = $IoPriority
    if ($cpuVal -lt 1 -or $cpuVal -gt 6) {
        Write-Host "    [×] CPU 优先级无效（应为 1-6）。" -ForegroundColor Red
        return
    }
    if ($ioVal -lt 0 -or $ioVal -gt 3) {
        Write-Host "    [×] I/O 优先级无效（应为 0-3）。" -ForegroundColor Red
        return
    }
    Set-GamePriority -GameName $ProcessName -ProcessName $ProcessName -CpuPriority $cpuVal -IoPriority $ioVal
    Write-Host "    [√] 已设置 $ProcessName 优先级 (CPU=$cpuVal, IO=$ioVal)。" -ForegroundColor Green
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
            return
        }

        Clear-Host
        Show-TitleBox "正在删除所有游戏优先级设置..."
    }

    $success = 0
    $failed = 0

    foreach ($game in $script:GameList) {
        if (Remove-GamePriority -GameName $game.Name -ProcessName $game.Process) {
            $success++
        }
        else {
            $failed++
        }
    }

    Write-Host
    Show-Line "═" 63
    Write-Host "    ║                    删除统计                                   ║" -ForegroundColor Cyan
    Show-Line "═" 63
    Write-Host ("    ║              成功删除: " + $success + " 项") -ForegroundColor Green
    Write-Host ("    ║              未找到项: " + $failed + " 项") -ForegroundColor Yellow
    Show-Line "═" 63
    Write-Host
    Write-Host "  注意:未找到项可能表示之前未修改过该进程优先级" -ForegroundColor Gray
    Write-Host

    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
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
        return
    }
    Remove-GamePriority -GameName "自定义进程" -ProcessName $ProcessName
    Write-Host "    [√] 已删除 $ProcessName 的优先级设置。" -ForegroundColor Green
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
        return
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
    }

    Write-Host
    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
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
            powercfg /setactive $existingGuid | Out-Null
            Write-Host "`n[√] 电源方案已更新并激活：$($script:GamePowerPlanName)" -ForegroundColor Green
            Write-Log -Message "游戏电源计划已存在，已更新并激活" -Level "INFO"
        }
        catch {
            Write-Host "[!] 更新电源计划失败：$_" -ForegroundColor Red
            Write-Log -Message "更新游戏电源计划失败: $_" -Level "ERROR"
        }
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return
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
            return
        }

        Set-GamePowerPlanSettings -SchemeGuid $newSchemeGuid
        powercfg /setactive $newSchemeGuid | Out-Null

        Write-Host "`n[√] 电源方案“$($script:GamePowerPlanName)”已创建并成功应用！当前生效中。" -ForegroundColor Green
        Write-Log -Message "游戏电源计划已创建并激活: $newSchemeGuid" -Level "INFO"
    }
    catch {
        Write-Host "[!] 创建电源计划失败：$_" -ForegroundColor Red
        Write-Log -Message "创建游戏电源计划失败: $_" -Level "ERROR"
    }
    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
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
        Write-Log -Message "未找到游戏电源计划，无需删除" -Level "WARN"
        if (-not $Silent) { Read-Host "    按 Enter 键继续" }
        return
    }

    # 若该方案当前正被使用，需先切换到内置“平衡”方案（381b4222-...）才能删除
    $activeScheme = (powercfg /getactivescheme) -replace '.*:\s*'
    $activeGuid = $null
    if ($activeScheme -match '([a-fA-F0-9]{8}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{4}-[a-fA-F0-9]{12})') {
        $activeGuid = $matches[1]
    }
    if ($activeGuid -and $activeGuid -eq $guid) {
        Write-Host "    当前电源方案为待删除项，先切换到“平衡”方案..." -ForegroundColor Cyan
        powercfg /setactive 381b4222-f694-41f0-9685-ff5bb260df2e | Out-Null
    }

    try {
        powercfg /delete $guid | Out-Null
        Write-Host "[√] 已删除电源方案“$($script:GamePowerPlanName)”。" -ForegroundColor Green
        Write-Log -Message "已删除游戏电源计划: $guid" -Level "INFO"
    }
    catch {
        Write-Host "[!] 删除电源计划失败：$_" -ForegroundColor Red
        Write-Log -Message "删除游戏电源计划失败: $_" -Level "ERROR"
    }
    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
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

# 仅运行一次反作弊优化的快速入口（供快捷方式/手动一键优化场景）
function Get-GamePriorityState {
    param([string]$ProcessName)
    if ([string]::IsNullOrWhiteSpace($ProcessName)) { return $false }
    $perfPath = Join-Path (Join-Path $script:RegPath $ProcessName) "PerfOptions"
    return Test-Path $perfPath
}

function Get-OptimizerStatus {
    $antiCheatWmi = $false
    $gameAffinityWmi = $false
    if (Assert-WindowsPowerShell) {
        $antiCheatWmi = [bool](Get-WmiObject -Namespace $script:WmiNamespace -Class __EventFilter -Filter "Name='$($script:WmiFilterName)'" -ErrorAction SilentlyContinue)
        $gameAffinityWmi = [bool](Get-WmiObject -Namespace $script:WmiNamespace -Class __EventFilter -Filter "Name='$($script:GameWmiFilterName)'" -ErrorAction SilentlyContinue)
    }
    $powerPlanGuid = Find-GamePowerPlanGuid
    return [PSCustomObject]@{
        AntiCheatWmi   = $antiCheatWmi
        GameAffinityWmi = $gameAffinityWmi
        PowerPlanGuid  = $powerPlanGuid
        GameListCount  = if ($script:GameList) { $script:GameList.Count } else { 0 }
    }
}

Export-ModuleMember -Function `
    Write-Log, Test-Admin, Initialize-Console, Write-Status, `
    Optimize-RunningProcess, Assert-WindowsPowerShell, `
    Remove-WMISubscription, New-WMISubscription, `
    New-GameAffinityWmiSubscription, Remove-GameAffinityWmiSubscription, Optimize-GameAffinity, `
    New-DesktopShortcut, `
    Set-GamePriority, Remove-GamePriority, `
    Find-LoLPath, Clear-LoLCrossFolder, Test-LoLCrossFolder, `
    Show-Line, Show-TitleBox, Show-GameList, `
    Set-AllGamePriorities, Set-CustomGamePriority, Show-SetSingleGameMenu, `
    Remove-AllGamePriorities, Remove-CustomGamePriority, Show-DeleteSingleGameMenu, `
    Show-GamePriorityMenu, Show-GameAffinityMenu, Show-AntiCheatAutoMenu, Show-GamePowerPlanMenu, Show-MainMenu, Invoke-OptimizeAndExit, `
    New-GamePowerPlan, Remove-GamePowerPlan, Get-OptimizerStatus, Get-GamePriorityState, `
    Enable-AllOptimizations, Read-MenuInput, Show-About
# ===========================================
