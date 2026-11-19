using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏退出还原订阅与当前配置的核对用例（FEAT-08；MIG-01 核对语义 + WMI-02 完整度分派）：
/// 订阅开启时把实际 WQL 和回调命令行同当前游戏列表生成的期望值比对 —— 一致则不做任何写入，
/// 漂移才幂等重建；结构不完整按当前配置补齐，列表为空时禁用，未开启时不动。
/// 与 <see cref="AntiCheatSubscriptionRefresher"/> / <see cref="GameAffinitySubscriptionRefresher"/> 对称，
/// 但**独立**：本订阅默认不存在，核对不负责开启自动优化。
/// MAINT-06：两处 <c>RefreshIfEnabled</c> 的实现单点在
/// <see cref="DescriptorSubscriptionRefresher{TTarget}"/>，本类只承载公共签名与描述符接线。
/// </summary>
public sealed class GameExitSubscriptionRefresher
{
    private readonly DescriptorSubscriptionRefresher<Domain.GameDefinition> _core;

    public GameExitSubscriptionRefresher(
        IWmiSubscriptionManager manager,
        BaselineSnapshotGuard? baselineGuard = null,
        IWmiForeignSubscriptionPreferences? foreignPolicy = null) =>
        _core = new(manager, baselineGuard, GameExitSubscriptionService.Descriptor, foreignPolicy);

    /// <summary>
    /// 以加载结果驱动核对（CFG-01）：只有 <see cref="SettingsLoadResult.CanApplyToSystem"/> 为真时才按列表比对；
    /// 配置存在但读不到 / 损坏时如实失败并保持现网订阅原样 —— 改用内置默认列表重建会静默改写 WQL。
    /// <paramref name="respectForeignPolicy"/>（FEAT-21，默认真）：核对尊重"Foreign 只报告"策略。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        SettingsLoadResult load, WorkerCallbackCommand callback, bool respectForeignPolicy = true) =>
        _core.RefreshIfEnabled(load, callback, respectForeignPolicy);

    /// <summary>
    /// 订阅开启时与当前游戏列表核对：一致零写入、结构不完整补齐、内容漂移重建、列表为空禁用；
    /// 未开启时保持现状（没有订阅可刷新）；查询失败时如实报告失败。
    /// 调用方传入的列表必须是权威配置（保存 / 导入后的内存列表，或可应用的系统配置读取结果）。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        IReadOnlyList<Domain.GameDefinition> games, WorkerCallbackCommand callback, bool respectForeignPolicy = true) =>
        _core.RefreshIfEnabled(games, callback, respectForeignPolicy);
}
