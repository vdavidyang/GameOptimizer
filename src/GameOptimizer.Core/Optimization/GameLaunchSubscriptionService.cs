using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 游戏启动自动激活电源计划 WMI 永久订阅用例（FEAT-13）：由当前游戏列表生成进程**创建**事件查询
/// （<c>__InstanceCreationEvent</c>），绑定固定命名的 filter/consumer（KnownIdentifiers），
/// 回调经 <see cref="WorkerCallbackCommand"/> 指向 Worker 绝对路径 + 明确工作目录。
/// 与 <see cref="GameExitSubscriptionService"/>（FEAT-08 退出还原）对称且彼此独立：
/// 默认不存在（关闭），生命周期完全复用 WMI-01 事务替换与 WMI-02 完整度分派核对
/// （见 <see cref="GameLaunchSubscriptionRefresher"/>）。
/// FEAT-19：WQL 目标只含**参与启动激活**的游戏（<see cref="GamePowerPlanParticipationPolicy.ParticipatesInLaunchActivation"/>），
/// 被条目排除的游戏启动不触发激活；运行时优化（反作弊 / 游戏亲和性）不受参与排除影响。
/// </summary>
public sealed class GameLaunchSubscriptionService
{
    /// <summary>空列表时"应禁用"的说明文案（结构化结局见 <see cref="WmiSubscriptionEnableResult"/>）。</summary>
    internal const string EmptyTargetListMessage = "游戏列表为空：没有需要监控启动事件的进程，订阅应保持禁用";

    /// <summary>FEAT-19：列表非空但所有游戏都被条目排除（不参与启动激活）时的"应禁用"说明文案。</summary>
    internal const string AllExcludedMessage = "配置里的游戏都不参与游戏启动激活（已按条目排除）：订阅应保持禁用";

    private readonly IWmiSubscriptionManager _manager;
    private readonly BaselineSnapshotGuard? _baselineGuard;

    public GameLaunchSubscriptionService(IWmiSubscriptionManager manager, BaselineSnapshotGuard? baselineGuard = null) =>
        (_manager, _baselineGuard) = (manager, baselineGuard);

    /// <summary>
    /// 由游戏列表构造创建事件查询（纯函数）：<see cref="Enable"/> 与刷新核对共用同一构造，
    /// 保证"比对用的期望查询"与"实际创建的查询"不会漂移。列表为空时抛出（空列表不能生成合法 WQL）。
    /// </summary>
    public static string BuildQuery(IReadOnlyList<GameDefinition> games) =>
        WmiQueryBuilder.BuildProcessCreationQuery(
            games.Select(g => WmiQueryBuilder.NormalizeProcessName(g.Process)));

    /// <summary>
    /// 只保留可作为监控目标的条目（SEC-05 运行时纵深防御 + FEAT-19 参与）：受保护进程与路径形态进程名
    /// 不进入 WQL（手工编辑 <c>games.json</c> 留下的条目在运行时同样被过滤），
    /// 被条目排除（不参与启动激活）的游戏也不进入 WQL。
    /// </summary>
    public static IReadOnlyList<GameDefinition> SelectTargets(IReadOnlyList<GameDefinition> games) =>
        games.Where(g => GamePowerPlanParticipationPolicy.ParticipatesInLaunchActivation(g)
                         && ProcessTargetPolicy.IsEligibleTarget(g.Process)).ToList();

    /// <summary>
    /// 期望查询（诊断 / 修复 / 核对共用）：没有可监控目标时返回空查询（订阅应不存在），
    /// 否则按可监控目标生成 —— 与 <see cref="Enable"/> 实际创建的查询同一口径，比对不会漂移。
    /// </summary>
    public static string BuildExpectedQuery(IReadOnlyList<GameDefinition> games)
    {
        var eligible = SelectTargets(games);
        return eligible.Count == 0 ? string.Empty : BuildQuery(eligible);
    }

    /// <summary>
    /// 创建（或幂等重建）游戏启动激活订阅。列表为空时返回
    /// <see cref="WmiSubscriptionEnableOutcome.DisableRequired"/> 且**不写系统** —— 调用方应改为禁用
    /// （WMI-02：空列表既不能生成查询，也不该留下监控已删除条目的陈旧订阅）。
    /// 列表非空但条目全部被准入策略过滤时同样返回应禁用（SEC-05：受保护进程绝不成为监控目标）；
    /// 全部游戏被条目排除（FEAT-19，不参与启动激活）时返回独立的"应禁用"说明 ——
    /// 空目标意味着订阅不应存在，绝不生成永不触发的 WQL。
    /// </summary>
    public WmiSubscriptionEnableResult Enable(IReadOnlyList<GameDefinition> games, WorkerCallbackCommand callback)
    {
        if (games.Count == 0)
        {
            return WmiSubscriptionEnableResult.DisableRequired(EmptyTargetListMessage);
        }

        var eligible = SelectTargets(games);
        if (eligible.Count == 0)
        {
            var admissionEligible = games.Where(g => ProcessTargetPolicy.IsEligibleTarget(g.Process)).ToList();
            return WmiSubscriptionEnableResult.DisableRequired(admissionEligible.Count == 0
                ? ProcessTargetPolicy.DescribeNoEligibleTargets("游戏列表", games.Select(g => g.Process))
                : AllExcludedMessage);
        }

        var query = BuildQuery(eligible);
        // FEAT-14：订阅写入前确保基线快照（已存在则零写入；失败不阻断本次启用）。
        var baseline = _baselineGuard?.Ensure();
        var created = _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = KnownIdentifiers.GameLaunchWmiFilterName,
            ConsumerName = KnownIdentifiers.GameLaunchWmiConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });

        var result = created.Succeeded
            ? WmiSubscriptionEnableResult.Success()
            : WmiSubscriptionEnableResult.Fail(created.Error ?? "创建订阅失败", created.RestoreOutcome);
        return baseline is null ? result : result with { Baseline = baseline };
    }

    /// <summary>精确移除游戏启动激活订阅（幂等）。</summary>
    public WmiOperationResult Disable() =>
        _manager.Remove(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName);

    /// <summary>读取该订阅的现网三要素状态（只读；自动优化页用它回填开关）。</summary>
    public WmiSubscriptionState Inspect() =>
        _manager.Inspect(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName);
}
