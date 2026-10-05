namespace GameOptimizer.Core.Domain;

/// <summary>
/// 本工具拥有的系统对象标识（与 PowerShell 版 core/Config.ps1 的同名常量一致）：
/// WMI 订阅的 filter/consumer 名称与游戏电源计划名称。
/// </summary>
public static class KnownIdentifiers
{
    /// <summary>反作弊进程自动优化：__EventFilter 名称。</summary>
    public const string AntiCheatWmiFilterName = "SGuardProcessCreated";

    /// <summary>反作弊进程自动优化：CommandLineEventConsumer 名称。</summary>
    public const string AntiCheatWmiConsumerName = "SGuardOptimizerConsumer";

    /// <summary>游戏进程 CPU 相关性：__EventFilter 名称。</summary>
    public const string GameAffinityWmiFilterName = "GameProcessCreated";

    /// <summary>游戏进程 CPU 相关性：CommandLineEventConsumer 名称。</summary>
    public const string GameAffinityWmiConsumerName = "GameAffinityOptimizerConsumer";

    /// <summary>游戏专用电源计划名称（创建/查询/删除标识）。</summary>
    public const string PowerPlanName = "游戏专用高性能";

    /// <summary>Windows 内置"高性能"电源方案固定 GUID（跨语言环境可用的复制模板）。</summary>
    public const string HighPerformancePlanTemplateGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    /// <summary>游戏专用电源计划的固定 GUID（duplicatescheme 的目标，与 PS 版一致）。</summary>
    public const string GamePowerPlanGuid = "af527407-532b-4391-90c8-5e943dd66c90";

    /// <summary>Windows 内置"平衡"方案固定 GUID（记录的原活动方案不可恢复时的兜底）。</summary>
    public const string BalancedPowerPlanGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";

    /// <summary>旧 PowerShell 版入口脚本文件名（P4 迁移识别依据：订阅消费者命令行引用此脚本即视为旧订阅）。</summary>
    public const string LegacyPowerShellScriptName = "SetAntiCheatOptimizer.ps1";

    /// <summary>Worker 回调命令：反作弊进程即时优化（对齐旧版 -Silent 回调）。</summary>
    public const string WorkerCommandOptimizeAntiCheat = "optimize-anticheat";

    /// <summary>Worker 回调命令：游戏进程 CPU 相关性优化（对齐旧版 -GameAffinity -Silent 回调）。</summary>
    public const string WorkerCommandOptimizeGameAffinity = "optimize-game-affinity";
}
