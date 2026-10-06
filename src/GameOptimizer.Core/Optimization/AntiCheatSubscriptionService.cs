using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 反作弊进程自动优化 WMI 永久订阅用例（P4，对齐旧版 New-WMISubscription 的系统行为）：
/// 由当前反作弊配置动态生成 WQL（与配置不漂移），绑定固定命名的 filter/consumer（KnownIdentifiers），
/// 回调指向 Worker 的固定命令（绝对路径 + 明确工作目录）。
/// </summary>
public sealed class AntiCheatSubscriptionService
{
    private readonly IWmiSubscriptionManager _manager;

    public AntiCheatSubscriptionService(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>
    /// 由反作弊列表构造监控查询（纯函数）：<see cref="Enable"/> 与刷新核对共用同一构造，
    /// 保证"比对用的期望查询"与"实际创建的查询"不会漂移。
    /// </summary>
    public static string BuildQuery(IReadOnlyList<AntiCheatDefinition> targets) =>
        WmiQueryBuilder.BuildProcessCreationQuery(
            targets.Select(t => WmiQueryBuilder.NormalizeProcessName(t.Process)));

    /// <summary>创建（或幂等重建）反作弊进程自动优化订阅。</summary>
    public WmiOperationResult Enable(IReadOnlyList<AntiCheatDefinition> targets, WorkerCallbackCommand callback)
    {
        if (targets.Count == 0)
        {
            return WmiOperationResult.Fail("反作弊进程列表为空，无法生成监控查询");
        }

        var query = BuildQuery(targets);
        return _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });
    }

    /// <summary>精确移除反作弊进程自动优化订阅（幂等）。</summary>
    public WmiOperationResult Disable() =>
        _manager.Remove(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
}
