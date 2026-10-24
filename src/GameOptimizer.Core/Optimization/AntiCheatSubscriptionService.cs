using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 反作弊进程自动优化 WMI 永久订阅用例（P4，对齐旧版 New-WMISubscription 的系统行为）：
/// 由当前反作弊配置动态生成 WQL（与配置不漂移），绑定固定命名的 filter/consumer（KnownIdentifiers），
/// 回调指向 Worker 的固定命令（绝对路径 + 明确工作目录）。
/// </summary>
public sealed class AntiCheatSubscriptionService
{
    /// <summary>空列表时"应禁用"的说明文案（结构化结局见 <see cref="WmiSubscriptionEnableResult"/>）。</summary>
    internal const string EmptyTargetListMessage = "反作弊进程列表为空：没有需要监控的进程，订阅应保持禁用";

    private readonly IWmiSubscriptionManager _manager;

    public AntiCheatSubscriptionService(IWmiSubscriptionManager manager) => _manager = manager;

    /// <summary>
    /// 由反作弊列表构造监控查询（纯函数）：<see cref="Enable"/> 与刷新核对共用同一构造，
    /// 保证"比对用的期望查询"与"实际创建的查询"不会漂移。列表为空时抛出（空列表不能生成合法 WQL）。
    /// </summary>
    public static string BuildQuery(IReadOnlyList<AntiCheatDefinition> targets) =>
        WmiQueryBuilder.BuildProcessCreationQuery(
            targets.Select(t => WmiQueryBuilder.NormalizeProcessName(t.Process)));

    /// <summary>
    /// 创建（或幂等重建）反作弊进程自动优化订阅。列表为空时返回
    /// <see cref="WmiSubscriptionEnableOutcome.DisableRequired"/> 且**不写系统** —— 调用方应改为禁用
    /// （WMI-02：空列表既不能生成查询，也不该留下监控已删除条目的陈旧订阅）。
    /// </summary>
    public WmiSubscriptionEnableResult Enable(IReadOnlyList<AntiCheatDefinition> targets, WorkerCallbackCommand callback)
    {
        if (targets.Count == 0)
        {
            return WmiSubscriptionEnableResult.DisableRequired(EmptyTargetListMessage);
        }

        var query = BuildQuery(targets);
        var created = _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });

        return created.Succeeded
            ? WmiSubscriptionEnableResult.Success()
            : WmiSubscriptionEnableResult.Fail(created.Error ?? "创建订阅失败", created.RestoreOutcome);
    }

    /// <summary>精确移除反作弊进程自动优化订阅（幂等）。</summary>
    public WmiOperationResult Disable() =>
        _manager.Remove(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);

    /// <summary>读取该订阅的现网三要素状态（只读；一键全开用它判定"一键前是否已开启"，OC-01）。</summary>
    public WmiSubscriptionState Inspect() =>
        _manager.Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
}
