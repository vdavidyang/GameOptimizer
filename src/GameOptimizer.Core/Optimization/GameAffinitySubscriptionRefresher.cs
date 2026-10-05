namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏列表变更后刷新订阅所用配置（P5）：相关性订阅开启时用新列表幂等重建（WQL 与当前配置不漂移）；
/// 未开启时不做任何修改。供 GUI 在保存游戏列表后调用。
/// </summary>
public sealed class GameAffinitySubscriptionRefresher
{
    private readonly IWmiSubscriptionManager _manager;

    public GameAffinitySubscriptionRefresher(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>订阅开启时以新游戏列表重建；未开启时保持现状（无订阅可刷新）；查询失败时如实报告失败。</summary>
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

        return new GameAffinitySubscriptionService(_manager).Enable(games, callback);
    }
}
