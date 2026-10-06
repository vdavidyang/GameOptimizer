using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 反作弊配置变更后刷新订阅所用 WQL（P6 升级迁移）：订阅开启时以当前反作弊列表幂等重建，
/// 未开启时不做任何修改。与 <see cref="GameAffinitySubscriptionRefresher"/> 对称 —— 升级安装时
/// 旧订阅先被迁移到 Worker（此时机器级配置可能尚未生成），导入旧版配置后再调用本用例，
/// 保证订阅的 WQL 与最终生效的配置一致。
/// </summary>
public sealed class AntiCheatSubscriptionRefresher
{
    private readonly IWmiSubscriptionManager _manager;

    public AntiCheatSubscriptionRefresher(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>订阅开启时以当前反作弊列表重建；未开启时保持现状；查询失败时如实报告失败。</summary>
    public WmiOperationResult RefreshIfEnabled(
        IReadOnlyList<AntiCheatDefinition> targets, WorkerCallbackCommand callback)
    {
        var state = _manager.Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        if (!state.QuerySucceeded)
        {
            return WmiOperationResult.Fail($"无法确认反作弊订阅状态，未刷新：{state.Error}");
        }

        if (!state.IsComplete)
        {
            return WmiOperationResult.Ok;
        }

        return new AntiCheatSubscriptionService(_manager).Enable(targets, callback);
    }
}
