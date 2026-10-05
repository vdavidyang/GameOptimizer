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

# 命名优先级（反作弊运行时 ProcessPriorityClass 名称 -> 中文；仅这 5 个允许出现在
# games.json 的 antiCheat 配置中，Realtime 对反作弊过于危险故不开放）
$script:PriorityMap = @{
    "Idle"        = "低"
    "BelowNormal" = "低于正常"
    "Normal"      = "正常"
    "AboveNormal" = "高于正常"
    "High"        = "高"
}

# 游戏优先级具名映射（领域模型的唯一权威定义，配置 / GUI 显示 / IFEO 写入 / 文档共用）
#   Cpu 优先级类（与 Windows IFEO CpuPriorityClass 语义严格一致）：
#     1=Idle, 2=Normal, 3=High, 4=Realtime, 5=BelowNormal, 6=AboveNormal
#   Io 优先级（与 Windows IoPriority 语义一致）：0=VeryLow, 1=Low, 2=Normal, 3=High
$script:CpuPriorityNames = @{
    1 = "Idle"
    2 = "Normal"
    3 = "High"
    4 = "Realtime"
    5 = "BelowNormal"
    6 = "AboveNormal"
}
$script:IoPriorityNames = @{
    0 = "VeryLow"
    1 = "Low"
    2 = "Normal"
    3 = "High"
}

# 数值 -> 中文显示文本（供 CLI 日志/提示使用，数值语义以上方 *PriorityNames 为准）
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

# 本工具拥有的系统状态记录（所有权边界）：
#   PerfOptionsBackup  记录写入 IFEO PerfOptions 前的原始值/类型/是否存在，供精确恢复
#   PowerPlan          记录创建游戏电源计划前的活动方案 GUID，供删除时恢复
$script:IfeoBackupRegPath = "HKLM:\SOFTWARE\GameOptimizer\PerfOptionsBackup"
$script:PowerPlanStateRegPath = "HKLM:\SOFTWARE\GameOptimizer\PowerPlan"

# 游戏进程列表（外置于 games.json，可直接编辑增删，无需改源码）
# 若设置了 $env:GameOptimizerDataDir（MSIX 沙箱等只读安装场景），优先使用可写数据目录，
# 否则沿用模块根目录。脚本版不设置该变量，行为不变。
# 注意：本片段位于 core\ 子目录，$PSScriptRoot 指向 core\，模块根目录需回退一级
# （与 WmiScriptPath 的定位方式一致；修复 core/ 拆分引入的数据目录回归）。
$script:ModuleDir = Split-Path -Path $PSScriptRoot -Parent
$script:DataDir = if ($env:GameOptimizerDataDir -and (Test-Path $env:GameOptimizerDataDir)) {
    $env:GameOptimizerDataDir
} else {
    $script:ModuleDir
}
$script:GameListFile = Join-Path $script:DataDir "games.json"

# games.json 根对象格式的当前 schema 版本：
#   { "schemaVersion": 1, "games": [...], "antiCheat": [...] }
# 旧数组格式在加载时自动迁移为本结构（保留全部自定义项）。
$script:GameListSchemaVersion = 1

# 日志文件与轮转阈值（日志写入数据目录，与 games.json 同目录）
$script:LogFile = Join-Path $script:DataDir "optimizer.log"
$script:LogMaxBytes = 5MB
$script:LogMaxBackups = 2

# 内置兜底列表：games.json 缺失 / 解析失败时回退，确保工具仍可使用
#   Cpu 优先级类（IFEO 语义）：1=Idle 2=Normal 3=High 4=Realtime 5=BelowNormal 6=AboveNormal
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

