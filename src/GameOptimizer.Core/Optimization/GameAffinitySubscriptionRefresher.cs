using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏相关性订阅与当前配置的核对用例（P5；MIG-01 定案核对语义）：订阅开启时把实际 WQL 和
/// 回调命令行同当前游戏列表生成的期望值比对 —— 一致则不做任何写入，漂移才幂等重建。
/// 供 GUI 在保存游戏列表后调用，也可在 App 启动时按最终配置核对收敛
/// （安装期 migrate-wmi 是安全门迁移，查询或基于内置默认）。
/// 未开启时不做任何修改。与 <see cref="AntiCheatSubscriptionRefresher"/> 对称。
/// </summary>
public sealed class GameAffinitySubscriptionRefresher
{
    private readonly IWmiSubscriptionManager _manager;

    public GameAffinitySubscriptionRefresher(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>
    /// 以加载结果驱动核对（CFG-01）：只有 <see cref="SettingsLoadResult.CanApplyToSystem"/> 为真时才按列表比对；
    /// 配置存在但读不到 / 损坏时如实失败并保持现网订阅原样 —— 改用内置默认列表重建会静默改写 WQL。
    /// </summary>
    public WmiOperationResult RefreshIfEnabled(SettingsLoadResult load, WorkerCallbackCommand callback)
    {
        if (!load.CanApplyToSystem)
        {
            return WmiOperationResult.Fail(
                $"配置不可作为系统写入依据（{load.Outcome.Describe()}：{load.FallbackReason}），订阅保持原样");
        }

        return RefreshIfEnabled(load.Settings.Games, callback);
    }

    /// <summary>
    /// 订阅开启时与当前游戏列表核对，仅在不一致（WQL 或回调命令行漂移）时重建；
    /// 未开启时保持现状（无订阅可刷新）；查询失败时如实报告失败。
    /// 调用方传入的列表必须是权威配置（保存 / 导入后的内存列表，或可应用的系统配置读取结果）。
    /// </summary>
    public WmiOperationResult RefreshIfEnabled(IReadOnlyList<Domain.GameDefinition> games, WorkerCallbackCommand callback)
    {
        var state = _manager.Inspect(Domain.KnownIdentifiers.GameAffinityWmiFilterName, Domain.KnownIdentifiers.GameAffinityWmiConsumerName);
        if (!state.QuerySucceeded)
        {
            return WmiOperationResult.Fail($"无法确认相关性订阅状态，未刷新：{state.Error}");
        }

        if (!state.IsComplete)
        {
            return WmiOperationResult.Ok;
        }

        if (state.FilterQuery == GameAffinitySubscriptionService.BuildQuery(games)
            && state.ConsumerCommandLine == callback.CommandLine)
        {
            return WmiOperationResult.Ok;
        }

        return new GameAffinitySubscriptionService(_manager).Enable(games, callback);
    }
}
