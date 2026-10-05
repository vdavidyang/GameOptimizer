using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏进程 CPU 相关性 WMI 永久订阅用例（P3-3）：
/// 由当前游戏列表动态生成 WQL（与配置不漂移），绑定固定命名的 filter/consumer（KnownIdentifiers）。
/// 回调命令行模板由调用方提供（P4 将传入 Worker 绝对路径 + 固定命令；本阶段保持参数化）。
/// </summary>
public sealed class GameAffinitySubscriptionService
{
    private readonly IWmiSubscriptionManager _manager;

    public GameAffinitySubscriptionService(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>创建（或幂等重建）游戏进程 CPU 相关性订阅。</summary>
    public WmiOperationResult Enable(IReadOnlyList<GameDefinition> games, string callbackCommandLineTemplate)
    {
        if (games.Count == 0)
        {
            return WmiOperationResult.Fail("游戏列表为空，无法生成监控查询");
        }

        var query = WmiQueryBuilder.BuildProcessCreationQuery(games.Select(g => g.Process));
        return _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callbackCommandLineTemplate,
        });
    }

    /// <summary>精确移除游戏进程 CPU 相关性订阅（幂等）。</summary>
    public WmiOperationResult Disable() =>
        _manager.Remove(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
}
