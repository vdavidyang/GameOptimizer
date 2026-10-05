function Show-Line {
    param([string]$Char = "═", [int]$Length = 63)
    Write-Host ("    " + ($Char * $Length)) -ForegroundColor Cyan
}

# 计算字符串在控制台中的显示宽度：CJK / 全角字符计为 2，其余计为 1
function Get-DisplayWidth {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return 0 }
    $width = 0
    foreach ($ch in $Text.ToCharArray()) {
        # 常见 CJK / 全角区段：0x2E80 起（含中文、全角标点等）
        if ($ch -ge 0x2E80 -or ($ch -ge 0xFF00 -and $ch -le 0xFF60)) {
            $width += 2
        }
        else {
            $width += 1
        }
    }
    return $width
}

function Show-TitleBox {
    param([string]$Title)
    Write-Host
    Show-Line "═" 63
    $titleWidth = Get-DisplayWidth -Text $Title
    $padding = [math]::Max(0, 63 - $titleWidth)
    $leftPad = [math]::Floor($padding / 2)
    $rightPad = $padding - $leftPad
    Write-Host ("    ║" + (" " * $leftPad) + $Title + (" " * $rightPad) + "║") -ForegroundColor Cyan
    Show-Line "═" 63
    Write-Host
}

function Show-GameList {
    Write-Host "    游戏列表:" -ForegroundColor Yellow
    Write-Host
    for ($i = 0; $i -lt $script:GameList.Count; $i++) {
        $game = $script:GameList[$i]
        Write-Host ("    [" + $i + "] " + $game.Name + " (" + $game.Process + ")") -ForegroundColor White
    }
}

function Read-MenuInput {
    param(
        [string]$Prompt = "    请输入选项",
        [int]$TimeoutSeconds = 0
    )
    Write-Host $Prompt -NoNewline -ForegroundColor Cyan
    $buffer = ''
    $start = Get-Date
    while ($true) {
        if ($TimeoutSeconds -gt 0 -and ((Get-Date) - $start).TotalSeconds -ge $TimeoutSeconds) {
            Write-Host
            return ''
        }
        if ([Console]::KeyAvailable) {
            $key = [Console]::ReadKey($true)
            if ($key.Key -eq [ConsoleKey]::Escape) {
                Write-Host
                return $null
            }
            if ($key.Key -eq [ConsoleKey]::Enter) {
                Write-Host
                return $buffer
            }
            if ($key.Key -eq [ConsoleKey]::Backspace) {
                if ($buffer.Length -gt 0) {
                    $buffer = $buffer.Substring(0, $buffer.Length - 1)
                    Write-Host "`b `b" -NoNewline
                }
            }
            elseif ($key.KeyChar -and -not [char]::IsControl($key.KeyChar)) {
                $buffer += $key.KeyChar
                Write-Host $key.KeyChar -NoNewline
            }
        }
        Start-Sleep -Milliseconds 50
    }
}

# 一键全开：顺序应用全部优化（任一步失败不影响后续；仅静默执行，适合快速部署）
function Enable-AllOptimizations {
    param([switch]$Silent)

    if (-not $Silent) {
        Clear-Host
        Show-TitleBox "一键全开优化"
        Write-Host "    正在依次应用全部优化，请稍候..." -ForegroundColor Cyan
        Write-Host
    }

    # 1) 反作弊进程自动优化（WMI 永久订阅）
    try {
        if (Assert-WindowsPowerShell) {
            New-WMISubscription
            Write-Host "    [√] 反作弊自动优化（WMI 订阅）已开启" -ForegroundColor Green
        }
    }
    catch {
        Write-Host "    [!] 反作弊自动优化开启失败: $_" -ForegroundColor Red
        Write-Log -Message "一键全开-反作弊WMI失败: $_" -Level "ERROR"
    }

    # 2) 立即优化当前反作弊进程
    try {
        $ok = Optimize-RunningProcess -Silent
        Write-Host ("    [√] 立即优化反作弊进程完成" + $(if ($ok) { "" } else { "（当前无运行中的反作弊进程）" })) -ForegroundColor Green
    }
    catch {
        Write-Host "    [!] 立即优化反作弊进程失败: $_" -ForegroundColor Red
        Write-Log -Message "一键全开-立即优化失败: $_" -Level "ERROR"
    }

    # 3) 游戏进程优先级（IFEO 注册表）
    try {
        Set-AllGamePriorities -Silent
        Write-Host "    [√] 游戏进程优先级（IFEO）已写入" -ForegroundColor Green
    }
    catch {
        Write-Host "    [!] 游戏进程优先级写入失败: $_" -ForegroundColor Red
        Write-Log -Message "一键全开-游戏优先级失败: $_" -Level "ERROR"
    }

    # 4) 游戏进程 CPU 相关性自动优化（WMI 永久订阅）
    try {
        if (Assert-WindowsPowerShell) {
            New-GameAffinityWmiSubscription
            Write-Host "    [√] 游戏CPU相关性自动优化（WMI 订阅）已开启" -ForegroundColor Green
        }
    }
    catch {
        Write-Host "    [!] 游戏CPU相关性自动优化开启失败: $_" -ForegroundColor Red
        Write-Log -Message "一键全开-游戏相关性WMI失败: $_" -Level "ERROR"
    }

    # 5) 游戏专用电源计划
    try {
        New-GamePowerPlan -Silent
        Write-Host "    [√] 游戏专用电源计划已创建并激活" -ForegroundColor Green
    }
    catch {
        Write-Host "    [!] 游戏专用电源计划创建失败: $_" -ForegroundColor Red
        Write-Log -Message "一键全开-电源计划失败: $_" -Level "ERROR"
    }

    Write-Host
    Write-Host "    一键全开完成。可随时在分项菜单中关闭或单独调整。" -ForegroundColor Cyan
    Write-Log -Message "一键全开优化执行完毕" -Level "INFO"
    if (-not $Silent) { Read-Host "    按 Enter 键继续" }
}

function Invoke-OptimizeAndExit {
    Optimize-RunningProcess
    Start-Sleep -Seconds $script:SleepLong
}
# ===========================================


# ================= 模块初始化 =================
# 模块加载时填充游戏列表（外置 games.json，缺失则回退内置默认）
$script:GameList = Import-GameList

# ================= 模块导出（显式声明对外可见的函数） =================
# 仅导出入口脚本需要及菜单间互相调用所需的函数，避免模块内部辅助函数泄漏到全局作用域。
# 供 GUI 宿主查询当前状态（只读，无需用户交互）
