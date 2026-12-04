using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 订阅描述符（MAINT-06）：一条 WMI 永久订阅的全部差异位 —— 固定 filter / consumer 名、
/// 监控目标选择（SEC-05 准入 + FEAT-19 参与）、WQL 构造（创建 / 退出事件）、
/// "应禁用"文案（空列表 / 全部被条目排除 / 全部被准入过滤的列表名）与核对主题。
/// 描述符是**静态代码注册**（各订阅 Service 类持有一份），不做配置数据、不做运行时动态注册；
/// 四对 Service / Refresher 与档案应用（<see cref="ScenarioProfileService"/>）经
/// <see cref="DescriptorSubscriptionService{TTarget}"/> / <see cref="DescriptorSubscriptionRefresher{TTarget}"/>
/// 消费同一实现 —— 新增第五条订阅 = 注册描述符 + 声明门面，Enable / Disable / Inspect /
/// 期望查询 / 核对语义（WMI-02）随之获得，无需再复制矩阵。
/// 语义差异位显式建模：<see cref="AllExcludedMessage"/> 仅退出还原（FEAT-08）与启动激活（FEAT-13）
/// 携带（目标选择含参与谓词），其余订阅为 null（全部被准入过滤 → 准入说明文案）。
/// </summary>
internal sealed record SubscriptionDescriptor<TTarget>
{
    /// <summary>固定 filter 名（KnownIdentifiers 登记名；删除 / 查询按精确名匹配，WMI-01）。</summary>
    public required string FilterName { get; init; }

    /// <summary>固定 consumer 名（与 filter 同步登记）。</summary>
    public required string ConsumerName { get; init; }

    /// <summary>监控目标选择（订阅类别各自的谓词：SEC-05 准入过滤 ± FEAT-19 参与过滤）。</summary>
    public required Func<IReadOnlyList<TTarget>, IReadOnlyList<TTarget>> SelectTargets { get; init; }

    /// <summary>由选中目标构造 WQL（<see cref="WmiQueryBuilder"/> 的创建 / 退出事件差异位）。</summary>
    public required Func<IReadOnlyList<TTarget>, string> BuildQuery { get; init; }

    /// <summary>条目到进程名的映射（SEC-05 准入判定与"全部被过滤"说明共用）。</summary>
    public required Func<TTarget, string> ProcessOf { get; init; }

    /// <summary>输入列表为空时"应禁用"的说明文案（WMI-02：空列表不能生成合法 WQL）。</summary>
    public required string EmptyTargetListMessage { get; init; }

    /// <summary>
    /// 列表非空但所有条目被**条目自身**排除（FEAT-19 参与）时的"应禁用"文案；
    /// 仅退出还原 / 启动激活携带，其余订阅为 null。
    /// </summary>
    public string? AllExcludedMessage { get; init; }

    /// <summary>SEC-05 准入说明文案里的列表名（"反作弊进程列表" / "游戏列表"）。</summary>
    public required string AdmissionListName { get; init; }

    /// <summary>核对 / 刷新文案的主题（"反作弊" / "游戏相关性" / "游戏退出还原" / "游戏启动激活"）。</summary>
    public required string Subject { get; init; }

    /// <summary>以加载结果驱动核对（CFG-01 门禁通过后取哪一段列表）。</summary>
    public required Func<OptimizerSettings, IReadOnlyList<TTarget>> SelectList { get; init; }
}

/// <summary>
/// 消费订阅描述符的 Enable / Disable / Inspect / 期望查询唯一实现（MAINT-06）：
/// 四对订阅 Service 的实例成员与静态纯函数塌缩于此 —— 空列表 / 全排除 / 全被准入过滤的
/// "应禁用"折算、WMI-01 事务创建、FEAT-14 基线触发与失败结局透传都是同一份代码。
/// 文案逐字节沿用原四份实现（描述符携带差异位），既有契约矩阵零修改锁定等价性。
/// </summary>
internal sealed class DescriptorSubscriptionService<TTarget>
{
    private readonly IWmiSubscriptionManager _manager;
    private readonly BaselineSnapshotGuard? _baselineGuard;
    private readonly SubscriptionDescriptor<TTarget> _descriptor;

    public DescriptorSubscriptionService(
        IWmiSubscriptionManager manager,
        BaselineSnapshotGuard? baselineGuard,
        SubscriptionDescriptor<TTarget> descriptor) =>
        (_manager, _baselineGuard, _descriptor) = (manager, baselineGuard, descriptor);

    /// <summary>
    /// 期望查询（诊断 / 修复 / 核对共用）：没有可监控目标时返回空查询（订阅应不存在），
    /// 否则按可监控目标生成 —— 与 <see cref="Enable"/> 实际创建的查询同一口径，比对不会漂移。
    /// </summary>
    public static string BuildExpectedQuery(SubscriptionDescriptor<TTarget> descriptor, IReadOnlyList<TTarget> targets)
    {
        var eligible = descriptor.SelectTargets(targets);
        return eligible.Count == 0 ? string.Empty : descriptor.BuildQuery(eligible);
    }

    /// <summary>
    /// 创建（或幂等重建）订阅。列表为空时返回
    /// <see cref="WmiSubscriptionEnableOutcome.DisableRequired"/> 且**不写系统** —— 调用方应改为禁用
    /// （WMI-02：空列表既不能生成查询，也不该留下监控已删除条目的陈旧订阅）。
    /// 列表非空但条目全部被准入策略过滤时同样返回应禁用（SEC-05：受保护进程绝不成为监控目标）；
    /// 全部条目被**条目自身**排除（FEAT-19，描述符携带 <see cref="SubscriptionDescriptor{TTarget}.AllExcludedMessage"/>）
    /// 时返回独立的"应禁用"说明 —— 空目标意味着订阅不应存在，绝不生成永不触发的 WQL。
    /// </summary>
    public WmiSubscriptionEnableResult Enable(IReadOnlyList<TTarget> targets, WorkerCallbackCommand callback)
    {
        if (targets.Count == 0)
        {
            return WmiSubscriptionEnableResult.DisableRequired(_descriptor.EmptyTargetListMessage);
        }

        var eligible = _descriptor.SelectTargets(targets);
        if (eligible.Count == 0)
        {
            var admissionEligible = targets
                .Where(t => ProcessTargetPolicy.IsEligibleTarget(_descriptor.ProcessOf(t)))
                .ToList();
            return WmiSubscriptionEnableResult.DisableRequired(admissionEligible.Count == 0
                ? ProcessTargetPolicy.DescribeNoEligibleTargets(_descriptor.AdmissionListName, targets.Select(_descriptor.ProcessOf))
                : _descriptor.AllExcludedMessage!);
        }

        var query = _descriptor.BuildQuery(eligible);
        // FEAT-14：订阅写入前确保基线快照（已存在则零写入；失败不阻断本次启用）。
        var baseline = _baselineGuard?.Ensure();
        var created = _manager.Create(new WmiSubscriptionRequest
        {
            FilterName = _descriptor.FilterName,
            ConsumerName = _descriptor.ConsumerName,
            Query = query,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });

        var result = created.Succeeded
            ? WmiSubscriptionEnableResult.Success()
            : WmiSubscriptionEnableResult.Fail(
                created.Error ?? "创建订阅失败",
                created.RestoreOutcome,
                created.ReasonCode ?? WmiSubscriptionFailureReason.Unknown);
        if (created.Warnings.Count > 0)
        {
            result = result with { Warnings = created.Warnings };
        }
        return baseline is null ? result : result with { Baseline = baseline };
    }

    /// <summary>精确移除订阅（幂等；按描述符的固定名，不做子串清理）。</summary>
    public WmiOperationResult Disable() =>
        _manager.Remove(_descriptor.FilterName, _descriptor.ConsumerName);

    /// <summary>读取该订阅的现网三要素状态（只读）。</summary>
    public WmiSubscriptionState Inspect() =>
        _manager.Inspect(_descriptor.FilterName, _descriptor.ConsumerName);
}

/// <summary>
/// 消费订阅描述符的核对实现（MAINT-06）：CFG-01 门禁（配置不可作为写入依据时保持现网原样）、
/// 现网状态查询失败如实上报、其余交由 <see cref="WmiSubscriptionReconciler"/> 按 WMI-02 分派
/// （一致零写入 / 结构不完整补齐 / 内容漂移重建 / 空列表禁用 / 未开启不动）。
/// 四个订阅 Refresher 的两处 <c>RefreshIfEnabled</c> 重载塌缩于此。
/// </summary>
internal sealed class DescriptorSubscriptionRefresher<TTarget>
{
    private readonly IWmiSubscriptionManager _manager;
    private readonly BaselineSnapshotGuard? _baselineGuard;
    private readonly SubscriptionDescriptor<TTarget> _descriptor;
    private readonly IWmiForeignSubscriptionPreferences? _foreignPolicy;

    public DescriptorSubscriptionRefresher(
        IWmiSubscriptionManager manager,
        BaselineSnapshotGuard? baselineGuard,
        SubscriptionDescriptor<TTarget> descriptor,
        IWmiForeignSubscriptionPreferences? foreignPolicy = null) =>
        (_manager, _baselineGuard, _descriptor, _foreignPolicy) = (manager, baselineGuard, descriptor, foreignPolicy);

    /// <summary>
    /// 以加载结果驱动核对（CFG-01）：只有 <see cref="SettingsLoadResult.CanApplyToSystem"/> 为真时才按列表比对；
    /// 配置存在但读不到 / 损坏时如实失败并保持现网订阅原样 —— 改用内置默认列表重建会静默改写 WQL。
    /// <paramref name="respectForeignPolicy"/>（FEAT-21，默认真）：核对路径尊重"Foreign 只报告"策略；
    /// 手工修复（FEAT-05，用户逐项确认）显式传 false 旁路策略位。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        SettingsLoadResult load, WorkerCallbackCommand callback, bool respectForeignPolicy = true)
    {
        if (!load.CanApplyToSystem)
        {
            return WmiSubscriptionRefreshResult.Fail(
                $"配置不可作为系统写入依据（{load.Outcome.Describe()}：{load.FallbackReason}），订阅保持原样",
                WmiSubscriptionFailureReason.ConfigurationUnavailable);
        }

        return RefreshIfEnabled(_descriptor.SelectList(load.Settings), callback, respectForeignPolicy);
    }

    /// <summary>
    /// 订阅开启时与当前列表核对：一致零写入、结构不完整补齐、内容漂移重建、列表为空禁用；
    /// 未开启时保持现状（没有订阅可刷新）；查询失败时如实报告失败。
    /// 调用方传入的列表必须是权威配置（保存 / 导入后的内存列表，或可应用的系统配置读取结果）。
    /// </summary>
    public WmiSubscriptionRefreshResult RefreshIfEnabled(
        IReadOnlyList<TTarget> targets, WorkerCallbackCommand callback, bool respectForeignPolicy = true)
    {
        var state = _manager.Inspect(_descriptor.FilterName, _descriptor.ConsumerName);
        if (!state.QuerySucceeded)
        {
            return WmiSubscriptionRefreshResult.Fail(
                $"无法确认{_descriptor.Subject}订阅状态，未刷新：{state.Error}",
                WmiSubscriptionFailureReason.SubscriptionStateQueryFailed);
        }

        var service = new DescriptorSubscriptionService<TTarget>(_manager, _baselineGuard, _descriptor);
        // SEC-05：核对口径与 Enable 一致 —— 受保护进程 / 不合法进程名不进入期望查询，全部被过滤时按空列表禁用。
        return WmiSubscriptionReconciler.Reconcile(
            state,
            _descriptor.SelectTargets(targets).Count,
            DescriptorSubscriptionService<TTarget>.BuildExpectedQuery(_descriptor, targets),
            callback.CommandLine,
            _descriptor.Subject,
            enable: () => service.Enable(targets, callback),
            disable: service.Disable,
            // FEAT-21：策略位只门 Foreign 分支；读取失败按默认关（保守方向），每次核对读一次。
            reportForeignOnly: respectForeignPolicy && _foreignPolicy?.GetReportForeignOnly() == true);
    }
}
