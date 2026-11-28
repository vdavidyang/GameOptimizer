using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Maintenance;

/// <summary>
/// IFEO 漂移自愈的机器级偏好（FEAT-32，opt-in 默认关）：关闭 = 启动维护不查询、不写入，
/// 行为与引入前逐字节一致。实现位于 GameOptimizer.Windows（注册表适配器）。
/// </summary>
public interface IIfeoDriftRepairPreferences
{
    /// <summary>读取开关；值缺失 / 读取失败 / 非 1 值一律按关折算（保守方向：关 = 零调用）。</summary>
    bool GetEnabled();

    /// <summary>保存开关；写入失败如实上抛（调用方回退开关并说明需要管理员权限）。</summary>
    void Save(bool enabled);
}

/// <summary>单个配置条目的自愈结局。</summary>
public enum IfeoDriftRepairItemAction
{
    /// <summary>已写入且与当前配置一致（Owned）：无需动作。</summary>
    NoActionOwned,

    /// <summary>有值但无本工具备份（Foreign，外部写入）：只报告，绝不接管。</summary>
    SkippedForeign,

    /// <summary>现网事实读不到（查询失败 / 进程名非法被拒）：未知即不写，保守跳过。</summary>
    SkippedQueryFailed,

    /// <summary>未写入（Missing）或已漂移（Drift）：已按当前配置经既有快照 / 写入路径重写。</summary>
    Rewritten,

    /// <summary>重写失败：只记该项，不中断其他条目。</summary>
    RewriteFailed,

    /// <summary>目标准入拒绝（与常规 IFEO 写入共用规则），零查询零写入。</summary>
    SkippedTargetRejected,
}

/// <summary>单个配置条目的自愈记录（IFEO-01 同一归类口径；前后值是结构化事实，不做文案拼装）。</summary>
public sealed record IfeoDriftRepairItem
{
    public required string Process { get; init; }

    public IfeoDriftRepairItemAction Action { get; init; }

    /// <summary>修复前（或跳过时现势）的归类与两值事实；现网查询失败时为 null。</summary>
    public GamePriorityStatus? Before { get; init; }

    /// <summary>重写后的现网复核事实（仅在 Rewritten 且复核读取成功时非空；未写时不复核）。</summary>
    public GamePriorityStatus? After { get; init; }

    /// <summary>查询失败 / 写失败 / 复核异常的原因（如实留痕）。</summary>
    public string? Error { get; init; }

    /// <summary>不改变结局的说明（如"复核读取失败""复核仍不一致，可能被并发改写"）。</summary>
    public string? Note { get; init; }

    /// <summary>两值事实的紧凑呈现（日志与诊断用）：缺失 / 非整数 / 整数值三类，与 IFEO-01 的事实口径一致。</summary>
    public static string FormatValues(GamePriorityStatus? status)
    {
        if (status is null)
        {
            return "读取失败";
        }

        return $"Cpu={DescribeValue(status.CpuPresent, status.CpuValue)}，Io={DescribeValue(status.IoPresent, status.IoValue)}";
    }

    private static string DescribeValue(bool present, int? value) => !present
        ? "缺失"
        : value is { } v ? v.ToString() : "非整数值";
}

/// <summary>
/// 一次自愈运行的结果。<see cref="EnabledRun"/>=false 表示开关关闭（零查询零写入）；
/// <see cref="ConfigUsable"/>=false 表示 CFG-01 拒绝（配置不可读，零写入）。
/// </summary>
public sealed record IfeoDriftRepairResult
{
    public bool EnabledRun { get; init; }

    public bool ConfigUsable { get; init; }

    /// <summary>配置不可读时的原因（CFG-01 的 Outcome / FallbackReason，供日志留痕）。</summary>
    public string? RefusalReason { get; init; }

    public IReadOnlyList<IfeoDriftRepairItem> Items { get; init; } = [];

    /// <summary>重写成功条数（每条对应事件记录里一条 Succeeded 行）。</summary>
    public int RewrittenCount => Items.Count(item => item.Action == IfeoDriftRepairItemAction.Rewritten);

    /// <summary>重写失败条数（每条对应事件记录里一条 Failed 行）。</summary>
    public int FailedCount => Items.Count(item => item.Action == IfeoDriftRepairItemAction.RewriteFailed);

    /// <summary>结构化事件追加失败的原因（追加从不打断修复流程，失败只留痕）。</summary>
    public string? EventAppendError { get; init; }

    /// <summary>首次实际写入前的基线结局；失败留痕但不阻断既有写入。</summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }
}

/// <summary>
/// 事件记录尾部里"最近一次自愈运行"的聚合结果（FEAT-32）。记录本身不携带修复前后值
/// （字段是冻结契约），呈现层只陈述"何时 + 重写 / 失败计数"；前后值在调用方日志逐项行里。
/// </summary>
public sealed record IfeoDriftRepairEventRun(DateTimeOffset StartedAt, int Rewritten, int Failed);

/// <summary>
/// 自愈事件行的消费侧聚合（FEAT-32）：从事件记录尾部筛出自愈行，按会话空闲窗口取最新一段 ——
/// 同一次启动维护的多条自愈行彼此间隔远小于窗口，构成"一次运行"。纯函数，供诊断报告与状态页共用。
/// </summary>
public static class IfeoDriftRepairEventQueries
{
    /// <summary>尾部里没有自愈行时返回 null（自愈未开启或从未触发）。</summary>
    public static IfeoDriftRepairEventRun? LastRun(IReadOnlyList<OptimizationEvent> tail)
    {
        ArgumentNullException.ThrowIfNull(tail);
        var repairs = tail
            .Where(entry => entry.Operation == KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair)
            .ToList();
        if (repairs.Count == 0)
        {
            return null;
        }

        var lastRun = OptimizationEventSessions.Group(repairs)[^1];
        var events = lastRun.Events.ToList();
        return new IfeoDriftRepairEventRun(
            lastRun.StartedAt,
            events.Count(entry => entry.Status == OperationStatus.Succeeded),
            events.Count(entry => entry.Status.IsFailure()));
    }
}

/// <summary>
/// IFEO 漂移可选自愈（FEAT-32）：启动维护的最后一步 —— 开启后按当前配置归类每个游戏条目的
/// IFEO 所有权（IFEO-01），对 <c>Missing</c>（未写入）与 <c>Drift</c>（本工具写入但与配置不一致）
/// 经 <see cref="IProcessPriorityStore"/> 的既有快照 / 写入路径重写（快照语义零改动：
/// Missing 的新写入把"原始不存在"记进备份，Drift 的重写保留最初备份记录）。
/// <see cref="IfeoPriorityOwnership.Foreign"/>（外部写入）只报告、绝不接管；查询失败保守跳过；
/// 单项失败不中断其他条目。CFG-01：配置不可读（Corrupt / Transient）时零查询零写入。
/// 每次重写向优化事件记录追加一条结构化行（operation = <see cref="KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair"/>，
/// App 侧写入者，事件记录格式零改动）；修复前后值随逐项记录进调用方日志，不进事件行（记录无明细字段，FEAT-30 同一口径：不发明结构）。
/// </summary>
public sealed class IfeoDriftRepairService(
    IIfeoDriftRepairPreferences preferences,
    IGameSettingsStore settingsStore,
    IProcessPriorityStore priorityStore,
    IOptimizationEventLog? eventLog = null,
    BaselineSnapshotGuard? baselineGuard = null)
{
    public IfeoDriftRepairResult Repair()
    {
        // 开关关闭：连配置与 IFEO 的只读查询都不发起（验收面"关闭零调用"）。
        if (!preferences.GetEnabled())
        {
            return new IfeoDriftRepairResult { EnabledRun = false };
        }

        // CFG-01：配置不可作为写入依据时不逐项检查（兜底列表只是展示值，不能当作用户配置去修系统）。
        var load = settingsStore.Load();
        if (!load.CanApplyToSystem)
        {
            return new IfeoDriftRepairResult
            {
                EnabledRun = true,
                ConfigUsable = false,
                RefusalReason = load.FallbackReason ?? load.Outcome.Describe(),
            };
        }

        var items = new List<IfeoDriftRepairItem>();
        var eventRows = new List<OptimizationEvent>();
        var now = DateTimeOffset.Now;
        BaselineSnapshotEnsureResult? baseline = null;
        foreach (var game in load.Settings.Games)
        {
            if (ProcessTargetPolicy.DescribeRejection(game.Process) is { } rejection)
            {
                items.Add(new IfeoDriftRepairItem
                {
                    Process = game.Process,
                    Action = IfeoDriftRepairItemAction.SkippedTargetRejected,
                    Error = rejection,
                });
                continue;
            }

            GamePriorityStatus before;
            try
            {
                before = priorityStore.GetPriorityState(game.Process);
            }
            catch (Exception ex)
            {
                items.Add(new IfeoDriftRepairItem
                {
                    Process = game.Process,
                    Action = IfeoDriftRepairItemAction.SkippedQueryFailed,
                    Error = ex.Message,
                });
                continue;
            }

            if (!before.QuerySucceeded)
            {
                items.Add(new IfeoDriftRepairItem
                {
                    Process = game.Process,
                    Action = IfeoDriftRepairItemAction.SkippedQueryFailed,
                    Error = before.Error,
                });
                continue;
            }

            var classified = before.Classify(game.Cpu, game.Io);
            switch (classified.Ownership)
            {
                case IfeoPriorityOwnership.Owned:
                    items.Add(new IfeoDriftRepairItem
                    {
                        Process = game.Process,
                        Action = IfeoDriftRepairItemAction.NoActionOwned,
                        Before = classified,
                    });
                    continue;

                case IfeoPriorityOwnership.Foreign:
                    // 外部写入（有值无备份）：只报告，绝不接管 —— 写入会覆盖他人的原始值。
                    items.Add(new IfeoDriftRepairItem
                    {
                        Process = game.Process,
                        Action = IfeoDriftRepairItemAction.SkippedForeign,
                        Before = classified,
                    });
                    continue;
            }

            // Missing / Drift：经既有写入路径重写（SetPriority 自带"已有备份则保留最初记录"的快照语义）。
            baseline ??= baselineGuard?.Ensure();
            var write = priorityStore.SetPriority(game.Process, game.Cpu, game.Io);
            if (!write.Succeeded)
            {
                items.Add(new IfeoDriftRepairItem
                {
                    Process = game.Process,
                    Action = IfeoDriftRepairItemAction.RewriteFailed,
                    Before = classified,
                    Error = write.Error,
                });
                eventRows.Add(new OptimizationEvent(
                    now, KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, game.Process, 0, OperationStatus.Failed));
                continue;
            }

            var (after, note) = VerifyAfter(game);
            items.Add(new IfeoDriftRepairItem
            {
                Process = game.Process,
                Action = IfeoDriftRepairItemAction.Rewritten,
                Before = classified,
                After = after,
                Note = note,
            });
            eventRows.Add(new OptimizationEvent(
                now, KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, game.Process, 0, OperationStatus.Succeeded));
        }

        string? appendError = null;
        if (eventLog is not null && eventRows.Count > 0)
        {
            var appended = eventLog.Append(eventRows);
            appendError = appended.Succeeded ? null : appended.Error;
        }

        return new IfeoDriftRepairResult
        {
            EnabledRun = true,
            ConfigUsable = true,
            Items = items,
            EventAppendError = appendError,
            Baseline = baseline,
        };
    }

    /// <summary>重写后的现网复核：读取失败 / 仍与配置不一致都不改变"已写入"的结局，只以 Note 如实说明。
    /// 返回的是**按当前配置归类后的**状态 —— 适配器原始事实不带所有权（IFEO-01：归类是 Core 的职责）。</summary>
    private (GamePriorityStatus? After, string? Note) VerifyAfter(GameDefinition game)
    {
        GamePriorityStatus? after;
        try
        {
            var status = priorityStore.GetPriorityState(game.Process);
            after = status.QuerySucceeded ? status : null;
        }
        catch (Exception)
        {
            after = null;
        }

        if (after is null)
        {
            return (null, "修复后复核读取失败（写入本身已成功）");
        }

        var verified = after.Classify(game.Cpu, game.Io);
        return verified.Ownership == IfeoPriorityOwnership.Owned
            ? (verified, null)
            : (verified, "修复后复核仍与配置不一致（可能被其他工具并发改写）");
    }
}
