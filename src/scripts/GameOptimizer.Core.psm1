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

<#
  ============================================================
  聚合模块（门面）

  为消除"巨型模块 / 上帝文件"，原 GameOptimizer.Core.psm1 已按职责
  拆分为以下点源（dot-source）片段，本文件仅负责按顺序加载它们并统一导出，
  对外仍保持单一 Import-Module 入口（CLI / GUI 调用方式不变）：

    core\Config.ps1   配置常量、数据目录解析、日志/通用工具所需的脚本作用域变量
    core\Common.ps1   通用函数：日志、状态输出、管理员检测、控制台初始化、游戏列表加载
    core\Business.ps1 业务逻辑：WMI 订阅、IFEO 优先级、电源计划、CPU 相关性、快捷方式、Cross 清理
    core\Tui.ps1      交互层：菜单渲染、一键全开、主菜单

  说明：采用点源（. 操作符）而非独立子模块，是为了让所有片段共享同一模块脚本
  作用域（$script: 变量与函数互相可见），避免 PowerShell 子模块作用域隔离带来的
  复杂度，同时实现物理文件拆分与清晰职责边界。
  ============================================================
#>

$coreDir = $PSScriptRoot

# 加载顺序：配置 -> 通用 -> 业务 -> 交互（后者依赖前者）
. (Join-Path -Path $coreDir -ChildPath 'core\Config.ps1')
. (Join-Path -Path $coreDir -ChildPath 'core\Common.ps1')
. (Join-Path -Path $coreDir -ChildPath 'core\Business.ps1')
. (Join-Path -Path $coreDir -ChildPath 'core\Tui.ps1')

# ================= 模块初始化 =================
# 模块加载时填充游戏列表（外置 games.json，缺失则回退内置默认）
$script:GameList = Import-GameList

# ================= 模块导出（显式声明对外可见的函数） =================
# 仅导出入口脚本需要及菜单间互相调用所需的函数，避免模块内部辅助函数泄漏到全局作用域。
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
    New-GamePowerPlan, Remove-GamePowerPlan, Get-OptimizerStatus, Get-GamePriorityState, ConvertTo-StatusDto, `
    Enable-AllOptimizations, Read-MenuInput, Show-About
