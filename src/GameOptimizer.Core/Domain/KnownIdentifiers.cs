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
}
