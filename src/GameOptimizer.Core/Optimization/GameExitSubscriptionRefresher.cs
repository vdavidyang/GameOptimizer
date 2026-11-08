using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏退出还原订阅与当前配置的核对用例（FEAT-08；MIG-01 核对语义 + WMI-02 完整度分派）：
/// 订阅开启时把实际 WQL 和回调命令行同当前游戏列表生成的期望值比对 —— 一致则不做任何写入，
/// 漂移才幂等重建；结构不完整按当前配置补齐，列表为空时禁用，未开启时不动。
/// 与 <see cref="AntiCheatSubscriptionRefresher"/> / <see cref="GameAffinitySubscriptionRefresher"/> 对称，
/// 但**独立**：本订阅默认不存在，核对不负责开启自动优化。
/// </summary>
public sealed class GameExitSubscriptionRefresher
{
    private const string Subject = "游戏退出还原";

    private readonly IWmiSubscriptionManager _manager;
    private readonly BaselineSnapshotGuard? _baselineGuard;

    public GameExitSubscriptionRefresher(IWmiSubscriptionManager manager, BaselineSnapshotGuard? baselineGuard = null) =>
        (_manager, _baselineGuard) = (manager, baselineGuard);

    /// <summary>
    /// 以加载结果驱动核对（CFG-01）：只有 <see cref="SettingsLoadResult.CanApplyToSystem"/> 为真时才按列表比对；
    /// 配置存在但读不到 / 损坏时如实失败并保持现网订阅原样 —— 改用内置默认列表重建会静默改写 WQL。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(SettingsLoadResult load, WorkerCallbackCommand callback)
    {
        if (!load.CanApplyToSystem)
        {
            return WmiSubscriptionRefreshResult.Fail(
                $"配置不可作为系统写入依据（{load.Outcome.Describe()}：{load.FallbackReason}），订阅保持原样");
        }

        return RefreshIfEnabled(load.Settings.Games, callback);
    }

    /// <summary>
    /// 订阅开启时与当前游戏列表核对：一致零写入、结构不完整补齐、内容漂移重建、列表为空禁用；
    /// 未开启时保持现状（没有订阅可刷新）；查询失败时如实报告失败。
    /// 调用方传入的列表必须是权威配置（保存 / 导入后的内存列表，或可应用的系统配置读取结果）。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        IReadOnlyList<Domain.GameDefinition> games, WorkerCallbackCommand callback)
    {
        var state = _manager.Inspect(
            Domain.KnownIdentifiers.GameExitWmiFilterName,
            Domain.KnownIdentifiers.GameExitWmiConsumerName);
        if (!state.QuerySucceeded)
        {
            return WmiSubscriptionRefreshResult.Fail($"无法确认游戏退出还原订阅状态，未刷新：{state.Error}");
        }

        var service = new GameExitSubscriptionService(_manager, _baselineGuard);
        // SEC-05：核对口径与 Enable 一致 —— 受保护进程 / 不合法进程名不进入期望查询，全部被过滤时按空列表禁用。
        return WmiSubscriptionReconciler.Reconcile(
            state,
            GameExitSubscriptionService.SelectTargets(games).Count,
            GameExitSubscriptionService.BuildExpectedQuery(games),
            callback.CommandLine,
            Subject,
            enable: () => service.Enable(games, callback),
            disable: service.Disable);
    }
}
