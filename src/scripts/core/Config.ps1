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

# ================= 配置区 =================

# 暂停时间定义
$script:SleepShort = 2
$script:SleepMedium = 3
$script:SleepLong = 5

# 反作弊运行时优化配置（内置默认，可被 games.json 的 AntiCheat 数组覆盖）
$script:AntiCheatProcessDefault = @{
    "SGuard"      = @{ Priority = "Idle"; Name = "TX反作弊-SGuard" }
    "SGuard64"    = @{ Priority = "Idle"; Name = "TX反作弊-SGuard64" }
    "SGuardSvc64" = @{ Priority = "Idle"; Name = "TX反作弊-SGuardSvc64" }
}
# 实际生效的反作弊配置；模块加载时由 Import-GameList 依据 games.json 填充，
# 缺失/解析失败/无 AntiCheat 段时回退 $script:AntiCheatProcessDefault。
$script:AntiCheatProcessSettings = $script:AntiCheatProcessDefault.Clone()

# 命名优先级 
$script:PriorityMap = @{
    "Idle"        = "低"
    "BelowNormal" = "低于正常"
    "Normal"      = "正常"
    "AboveNormal" = "高于正常"
    "High"        = "高"
}

# 游戏优先级数值 -> 文本映射（供 Set-GamePriority 日志/提示使用）
#   Cpu 优先级类：Idle=1, BelowNormal=2, Normal=3, AboveNormal=4, High=5, Realtime=6
#   Io 优先级：0=VeryLow, 1=Low, 2=Normal, 3=High
$script:CpuPriorityMap = @{
    1 = "空闲 (Idle)"
    2 = "正常 (Normal)"
    3 = "高 (High)"
    4 = "实时 (Realtime)"
    5 = "低于正常 (BelowNormal)"
    6 = "高于正常 (AboveNormal)"
}
$script:IoPriorityMap = @{
    0 = "非常低 (VeryLow)"
    1 = "低 (Low)"
    2 = "正常 (Normal)"
    3 = "高 (High)"
}

# WMI 永久订阅配置
$script:WmiFilterName = "SGuardProcessCreated"
$script:WmiConsumerName = "SGuardOptimizerConsumer"
$script:WmiNamespace = "root\subscription"

# WMI 消费者回调的脚本路径，指向统一入口（同时支持 -Silent / -GameAffinity 静默回调）。
# 注意：本配置文件位于 core\ 子目录，入口脚本 SetAntiCheatOptimizer.ps1 在上级 scripts\ 目录，
# 因此需回退一级（Split-Path -Parent）定位到与 core\ 同级的 scripts\ 目录。
$script:WmiScriptPath = Join-Path (Split-Path -Path $PSScriptRoot -Parent) "SetAntiCheatOptimizer.ps1"

# 游戏进程 CPU 相关性 WMI 永久订阅配置
$script:GameWmiFilterName = "GameProcessCreated"
$script:GameWmiConsumerName = "GameAffinityOptimizerConsumer"

# 游戏 / 反作弊 注册表优先级（IFEO）配置
$script:RegPath = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options"

# 游戏进程列表（外置于 games.json，可直接编辑增删，无需改源码）
# 若设置了 $env:GameOptimizerDataDir（MSIX 沙箱等只读安装场景），优先使用可写数据目录，
# 否则沿用模块同目录。脚本版不设置该变量，行为不变。
$script:DataDir = if ($env:GameOptimizerDataDir -and (Test-Path $env:GameOptimizerDataDir)) {
    $env:GameOptimizerDataDir
} else {
    $PSScriptRoot
}
$script:GameListFile = Join-Path $script:DataDir "games.json"

# 内置兜底列表：games.json 缺失 / 解析失败时回退，确保工具仍可使用
#   Cpu 优先级类：Idle=1, BelowNormal=2, Normal=3, AboveNormal=4, High=5, Realtime=6
#   Io 优先级：0=VeryLow, 1=Low, 2=Normal, 3=High
$script:GameListDefault = @(
    @{ Name = "英雄联盟"; Process = "League of Legends.exe"; Cpu = 3; Io = 3 }
    @{ Name = "穿越火线"; Process = "crossfire.exe"; Cpu = 3; Io = 3 }
    @{ Name = "无畏契约(WeGame版)"; Process = "VALORANT-Win64-Shipping.exe"; Cpu = 3; Io = 3 }
    @{ Name = "无畏契约(官方版)"; Process = "VALORANT.exe"; Cpu = 3; Io = 3 }
    @{ Name = "三角洲(WeGame版)"; Process = "DeltaForce-Win64-Shipping.exe"; Cpu = 3; Io = 3 }
    @{ Name = "三角洲(官方版)"; Process = "DeltaForceClient-Win64-Shipping.exe"; Cpu = 3; Io = 3 }
    @{ Name = "枪神纪"; Process = "TPS.exe"; Cpu = 3; Io = 3 }
    @{ Name = "界外狂潮"; Process = "FragPunk.exe"; Cpu = 3; Io = 3 }
    @{ Name = "守望先锋"; Process = "Overwatch.exe"; Cpu = 3; Io = 3 }
    @{ Name = "CSGO2"; Process = "cs2.exe"; Cpu = 3; Io = 3 }
    @{ Name = "暗区突围"; Process = "UAgame.exe"; Cpu = 3; Io = 3 }
    @{ Name = "永劫无间"; Process = "NarakaBladepoint.exe"; Cpu = 3; Io = 3 }
)

# 游戏列表在模块加载时由 Import-GameList 填充（见文件末尾调用）
$script:GameList = $null

# ---------- 游戏列表加载 ----------

