using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏进程 CPU 相关性 WMI 永久订阅用例（P3-3，P4 接入 Worker 回调）：
/// 由当前游戏列表动态生成 WQL（与配置不漂移），绑定固定命名的 filter/consumer（KnownIdentifiers），
/// 回调经 <see cref="WorkerCallbackCommand"/> 指向 Worker 绝对路径 + 明确工作目录。
/// </summary>
public sealed class GameAffinitySubscriptionService
{
    private readonly IWmiSubscriptionManager _manager;

    public GameAffinitySubscriptionService(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>
    /// 由游戏列表构造监控查询（纯函数）：<see cref="Enable"/> 与刷新核对共用同一构造，
    /// 保证"比对用的期望查询"与"实际创建的查询"不会漂移。
    /// </summary>
    public static string BuildQuery(IReadOnlyList<GameDefinition> games) =>
        WmiQueryBuilder.BuildProcessCreationQuery(
            games.Select(g => WmiQueryBuilder.NormalizeProcessName(g.Process)));

    /// <summary>创建（或幂等重建）游戏进程 CPU 相关性订阅。</summary>
    public WmiOperationResult Enable(IReadOnlyList<GameDefinition> games, WorkerCallbackCommand callback)
    {
        if (games.Count == 0)
        {
            return WmiOperationResult.Fail("游戏列表为空，无法生成监控查询");
        }

        var query = BuildQuery(games);
        return _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });
    }

    /// <summary>精确移除游戏进程 CPU 相关性订阅（幂等）。</summary>
    public WmiOperationResult Disable() =>
        _manager.Remove(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
}
