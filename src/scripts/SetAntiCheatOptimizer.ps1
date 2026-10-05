<#
  @Author: vdavidyang vdavidyang@gmail.com
  @GitHub: https://github.com/vdavidyang

  本文件是 GameOptimizer 的一部分。

  GameOptimizer 以 MIT 许可证发布。
  版权所有 (c) 2024 vdavidyang

  特此免费授予任何获得本软件及相关文档文件（"软件"）副本的人不受限制地
  使用本软件的权利，包括不受限制地使用权、复制权、修改权、合并权、发布权、
  分发权、再许可权和/或出售本软件副本的权利，并允许向其提供本软件的人适用
  上述同样的条件。

  上述版权声明和本许可声明应包含在本软件的所有副本或主要部分中。

  本软件按"原样"提供，不提供任何明示或暗示的担保，包括但不限于对适销性、
  特定用途适用性和非侵权性的担保。在任何情况下，作者或版权持有人均不对因
  使用本软件或与之相关的任何索赔、损害或其他责任负责，无论是在合同诉讼、
  侵权行为还是其他方面。
#>

#Requires -RunAsAdministrator
param(
    [switch]$Silent,
    [switch]$GameAffinity,
    # —— 以下开关供 GUI（方案 B 宿主）静默调用，交互菜单路径不受影响 ——
    [switch]$InstallAntiCheatWmi,
    [switch]$RemoveAntiCheatWmi,
    [switch]$InstallGameAffinityWmi,
    [switch]$RemoveGameAffinityWmi,
    [switch]$NewPowerPlan,
    [switch]$RemovePowerPlan,
    [switch]$ClearLoLCross,
    [switch]$NewShortcut,
    [switch]$ReloadGameList,
    [switch]$SetAllGamePriorities,
    [switch]$RemoveAllGamePriorities,
    [switch]$SetCustomGamePriority,
    [switch]$RemoveCustomGamePriority,
    [string]$CustomProcess,
    [int]$CustomCpu = 3,
    [int]$CustomIo = 3,
    [switch]$QueryAntiCheatWmi,
    [switch]$QueryGameAffinityWmi,
    [switch]$QueryPowerPlan,
    [switch]$QueryGamePriority,
    # 一键全开：顺序应用全部优化（供 CLI / 快捷方式静默调用）
    [switch]$OneClickOptimize
)

# WMI 功能（主菜单 [1][2]）仅在 Windows PowerShell 5.1 可用，自动切换（透传所有开关）
if ($PSVersionTable.PSVersion.Major -gt 5) {
    $winPS = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
    if (Test-Path $winPS) {
        & $winPS -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath @PSBoundParameters
        exit $LASTEXITCODE
    }
    else {
        Write-Error "找不到 Windows PowerShell 5.1，请手动使用 powershell.exe 运行本工具。"
        exit 1
    }
}

$modulePath = Join-Path $PSScriptRoot "GameOptimizer.Core.psm1"
Import-Module $modulePath -Force

# 保证 GUI 子进程重定向输出为中文 UTF-8（避免乱码）
$OutputEncoding = [System.Text.Encoding]::UTF8
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

# 游戏进程 CPU 相关性优化回调（WMI 永久订阅触发）
if ($GameAffinity) {
    Optimize-GameAffinity -Silent
    exit 0
}

# 静默模式：供 WMI 回调，无交互、无输出
if ($Silent) {
    $ok = Optimize-RunningProcess -Silent
    # 退出码：0=已优化；2=未找到目标进程（无操作）；其他异常已由函数内 Write-Error 体现
    if ($ok) { exit 0 } else { exit 2 }
}

# —— GUI 静默开关分支（全部无交互、仅输出到 stdout / 日志）——
if ($InstallAntiCheatWmi)  { New-WMISubscription; exit 0 }
if ($RemoveAntiCheatWmi)  { Remove-WMISubscription; exit 0 }
if ($InstallGameAffinityWmi) { New-GameAffinityWmiSubscription; exit 0 }
if ($RemoveGameAffinityWmi) { Remove-GameAffinityWmiSubscription; exit 0 }
if ($NewPowerPlan)  { New-GamePowerPlan -Silent; exit 0 }
if ($RemovePowerPlan) { Remove-GamePowerPlan -Silent; exit 0 }
if ($ClearLoLCross)  { Clear-LoLCrossFolder -Silent; exit 0 }
if ($NewShortcut)   { New-DesktopShortcut; exit 0 }
if ($ReloadGameList) { Import-GameList; Write-Host "[√] 游戏列表已从 games.json 重新加载。"; exit 0 }
if ($SetAllGamePriorities)    { Set-AllGamePriorities -Silent; exit 0 }
if ($RemoveAllGamePriorities) { Remove-AllGamePriorities -Silent; exit 0 }
if ($SetCustomGamePriority) {
    Set-CustomGamePriority -Silent -ProcessName $CustomProcess -CpuPriority $CustomCpu -IoPriority $CustomIo
    exit 0
}
if ($RemoveCustomGamePriority) {
    Remove-CustomGamePriority -Silent -ProcessName $CustomProcess
    exit 0
}

# 只读状态查询：输出固定标记行，便于 GUI 解析
if ($QueryAntiCheatWmi -or $QueryGameAffinityWmi -or $QueryPowerPlan -or $QueryGamePriority) {
    $status = Get-OptimizerStatus
    if ($QueryAntiCheatWmi)   { Write-Output ($(if ($status.AntiCheatWmi) { "OK" } else { "MISSING" })) }
    if ($QueryGameAffinityWmi){ Write-Output ($(if ($status.GameAffinityWmi) { "OK" } else { "MISSING" })) }
    if ($QueryPowerPlan)      { Write-Output ($(if ($status.PowerPlanGuid) { "OK|" + $status.PowerPlanGuid } else { "MISSING" })) }
    if ($QueryGamePriority)   { Write-Output ($(if (Get-GamePriorityState -ProcessName $CustomProcess) { "ON" } else { "OFF" })) }
    exit 0
}

# 一键全开：顺序应用全部优化（无交互）
if ($OneClickOptimize) {
    Enable-AllOptimizations -Silent
    exit 0
}

Initialize-Console -Title "鱼腥味的游戏优化工具箱"

if (-not (Test-Admin)) {
    Write-Host "请右键以管理员身份运行此脚本（或双击 启动优化工具.bat）！" -ForegroundColor Red
    Read-Host "按 Enter 键退出"
    exit 1
}

Show-MainMenu
