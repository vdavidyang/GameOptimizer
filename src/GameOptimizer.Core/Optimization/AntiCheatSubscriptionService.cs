using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 反作弊进程自动优化 WMI 永久订阅用例（P4，对齐旧版 New-WMISubscription 的系统行为）：
/// 由当前反作弊配置动态生成 WQL（与配置不漂移），绑定固定命名的 filter/consumer（KnownIdentifiers），
/// 回调指向 Worker 的固定命令（绝对路径 + 明确工作目录）。
/// MAINT-06：Enable / Disable / Inspect / 期望查询的实现单点在
/// <see cref="DescriptorSubscriptionService{TTarget}"/>，本类只承载描述符（差异位）与公共签名。
/// </summary>
public sealed class AntiCheatSubscriptionService
{
    /// <summary>空列表时"应禁用"的说明文案（结构化结局见 <see cref="WmiSubscriptionEnableResult"/>）。</summary>
    internal const string EmptyTargetListMessage = "反作弊进程列表为空：没有需要监控的进程，订阅应保持禁用";

    /// <summary>本订阅的描述符（MAINT-06 静态注册）：固定名称、SEC-05 准入过滤、创建事件 WQL 与文案差异位。</summary>
    internal static readonly SubscriptionDescriptor<AntiCheatDefinition> Descriptor = new()
    {
        FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
        ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
        SelectTargets = static targets => targets
            .Where(t => ProcessTargetPolicy.IsEligibleTarget(t.Process))
            .ToList(),
        BuildQuery = static targets => WmiQueryBuilder.BuildProcessCreationQuery(
            targets.Select(t => WmiQueryBuilder.NormalizeProcessName(t.Process))),
        ProcessOf = static target => target.Process,
        EmptyTargetListMessage = EmptyTargetListMessage,
        AdmissionListName = "反作弊进程列表",
        Subject = "反作弊",
        SelectList = static settings => settings.AntiCheat,
    };

    private readonly DescriptorSubscriptionService<AntiCheatDefinition> _core;

    public AntiCheatSubscriptionService(IWmiSubscriptionManager manager, BaselineSnapshotGuard? baselineGuard = null) =>
        _core = new(manager, baselineGuard, Descriptor);

    /// <summary>
    /// 由反作弊列表构造监控查询（纯函数）：<see cref="Enable"/> 与刷新核对共用同一构造，
    /// 保证"比对用的期望查询"与"实际创建的查询"不会漂移。列表为空时抛出（空列表不能生成合法 WQL）。
    /// </summary>
    public static string BuildQuery(IReadOnlyList<AntiCheatDefinition> targets) => Descriptor.BuildQuery(targets);

    /// <summary>
    /// 只保留可作为监控目标的条目（SEC-05 运行时纵深防御）：受保护进程与路径形态进程名不进入 WQL，
    /// 手工编辑 <c>games.json</c> 留下的条目在运行时同样被过滤。
    /// </summary>
    public static IReadOnlyList<AntiCheatDefinition> SelectTargets(IReadOnlyList<AntiCheatDefinition> targets) =>
        Descriptor.SelectTargets(targets);

    /// <summary>
    /// 期望查询（诊断 / 修复 / 核对共用）：没有可监控目标时返回空查询（订阅应不存在），
    /// 否则按可监控目标生成 —— 与 <see cref="Enable"/> 实际创建的查询同一口径，比对不会漂移。
    /// </summary>
    public static string BuildExpectedQuery(IReadOnlyList<AntiCheatDefinition> targets) =>
        DescriptorSubscriptionService<AntiCheatDefinition>.BuildExpectedQuery(Descriptor, targets);

    /// <summary>
    /// 创建（或幂等重建）反作弊进程自动优化订阅。列表为空时返回
    /// <see cref="WmiSubscriptionEnableOutcome.DisableRequired"/> 且**不写系统** —— 调用方应改为禁用
    /// （WMI-02：空列表既不能生成查询，也不该留下监控已删除条目的陈旧订阅）。
    /// 列表非空但条目全部被准入策略过滤时同样返回应禁用（SEC-05：受保护进程绝不成为监控目标）。
    /// </summary>
    public WmiSubscriptionEnableResult Enable(IReadOnlyList<AntiCheatDefinition> targets, WorkerCallbackCommand callback) =>
        _core.Enable(targets, callback);

    /// <summary>精确移除反作弊进程自动优化订阅（幂等）。</summary>
    public WmiOperationResult Disable() => _core.Disable();

    /// <summary>读取该订阅的现网三要素状态（只读；一键全开用它判定"一键前是否已开启"，OC-01）。</summary>
    public WmiSubscriptionState Inspect() => _core.Inspect();
}
