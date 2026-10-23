using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 反作弊订阅与当前配置的核对用例（P6 升级迁移；MIG-01 定案）：订阅开启时把实际 WQL 和
/// 回调命令行同当前反作弊列表生成的期望值比对 —— 一致则不做任何写入，漂移才幂等重建。
/// 安装期 migrate-wmi 是安全门迁移（机器级配置可能尚不存在，查询或基于内置默认），
/// App 启动时以最终配置核对收敛，保证订阅 WQL 与配置一致；每次启动都可调用，
/// 上次核对失败也会在本次重试。未开启时不做任何修改。
/// 与 <see cref="GameAffinitySubscriptionRefresher"/> 对称。
/// </summary>
public sealed class AntiCheatSubscriptionRefresher
{
    private readonly IWmiSubscriptionManager _manager;

    public AntiCheatSubscriptionRefresher(IWmiSubscriptionManager manager) => _manager = manager;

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

        return RefreshIfEnabled(load.Settings.AntiCheat, callback);
    }

    /// <summary>
    /// 订阅开启时与当前反作弊列表核对，仅在不一致（WQL 或回调命令行漂移）时重建；
    /// 未开启时保持现状；查询失败时如实报告失败。
    /// 调用方传入的列表必须是权威配置（保存 / 导入后的内存列表，或可应用的系统配置读取结果）。
    /// </summary>
    public WmiOperationResult RefreshIfEnabled(
        IReadOnlyList<Domain.AntiCheatDefinition> targets, WorkerCallbackCommand callback)
    {
        var state = _manager.Inspect(Domain.KnownIdentifiers.AntiCheatWmiFilterName, Domain.KnownIdentifiers.AntiCheatWmiConsumerName);
        if (!state.QuerySucceeded)
        {
            return WmiOperationResult.Fail($"无法确认反作弊订阅状态，未刷新：{state.Error}");
        }

        if (!state.IsComplete)
        {
            return WmiOperationResult.Ok;
        }

        if (state.FilterQuery == AntiCheatSubscriptionService.BuildQuery(targets)
            && state.ConsumerCommandLine == callback.CommandLine)
        {
            return WmiOperationResult.Ok;
        }

        return new AntiCheatSubscriptionService(_manager).Enable(targets, callback);
    }
}
