using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// Stable, non-localized reason codes for WMI subscription failures (MAINT-22 first migration batch).
/// Existing error text remains available for people; code values are for logs and machine decisions.
/// </summary>
public enum WmiSubscriptionFailureReason
{
    Unknown,
    ConfigurationUnavailable,
    SystemLockUnavailable,
    OperationGateTimeout,
    SnapshotReadFailed,
    StagingValidationFailed,
    ReplacementFailed,
    VerificationReadFailed,
    VerificationMismatch,
    RemovalFailed,
    ObjectsRemain,
    SubscriptionStateQueryFailed,
}

/// <summary>
/// A warning produced while reclaiming this tool's temporary WMI objects.
/// Warnings are structured so callers can report an exact name and residual state without parsing text.
/// </summary>
public enum WmiStagingCleanupPart
{
    Binding,
    Filter,
    Consumer,
    Verification,
}

public sealed record WmiStagingCleanupWarning(
    WmiStagingCleanupPart Part,
    string Name,
    string Operation,
    string Error,
    bool? Remains);

/// <summary>
/// 订阅替换事务失败时"旧订阅快照恢复"的结构化结局（WMI-04）。
/// 中文失败文本继续按 WMI-01 的要求说明恢复结果；本枚举与文本并行携带，
/// 让诊断 / 修复计划 / 日志分析不必解析本地化文本即可判定自动优化链路是否可能已断开。
/// </summary>
public enum WmiSubscriptionRestoreOutcome
{
    /// <summary>失败发生在删除 / 重建之前（或移除路径不涉及恢复）：旧订阅未被动过，无需恢复。</summary>
    NotAttempted,

    /// <summary>旧订阅已按快照恢复并复核一致；快照原本为空时表示已清理本次创建的对象。</summary>
    Restored,

    /// <summary>恢复步骤失败，或恢复后无法复核 —— 无法证明链路完好，需人工处理。</summary>
    RestoreFailed,

    /// <summary>恢复步骤执行完毕，但复核结果与快照不一致 —— 链路可能已断开，需人工处理。</summary>
    VerifyMismatch,
}

/// <summary>订阅启用请求的结构化结局（WMI-02 定案）。</summary>
public enum WmiSubscriptionEnableOutcome
{
    /// <summary>三要素已按当前列表写入（现网内容本就一致时为幂等零写入）。</summary>
    Enabled,

    /// <summary>
    /// 目标列表为空：订阅不应存在，调用方应改为禁用（本次**没有**写系统）。
    /// 空列表不能拼出合法 WQL，也不该留下一个监控空集合的订阅。
    /// </summary>
    DisableRequired,

    /// <summary>写入失败（<see cref="WmiSubscriptionEnableResult.Error"/> 说明步骤与恢复结论）。</summary>
    Failed,
}

/// <summary>
/// 启用订阅的结果（替代布尔结果，让"列表为空 → 应禁用"成为可判定的结局而不是一条失败文案）。
/// </summary>
public sealed record WmiSubscriptionEnableResult(WmiSubscriptionEnableOutcome Outcome, string? Message = null, string? Error = null)
{
    /// <summary>写入失败时旧订阅快照恢复的结构化结局（WMI-04）；非失败或未进入替换阶段为 NotAttempted。</summary>
    public WmiSubscriptionRestoreOutcome RestoreOutcome { get; init; } = WmiSubscriptionRestoreOutcome.NotAttempted;

    /// <summary>失败的稳定机器可读原因（MAINT-22）；不替代中文 <see cref="Error"/> 或 WMI-04 恢复结局。</summary>
    public WmiSubscriptionFailureReason? ReasonCode { get; init; }

    /// <summary>staging 回收的结构化 warning；主订阅结论成功时 warning 不翻转 <see cref="Succeeded"/>。</summary>
    public IReadOnlyList<WmiStagingCleanupWarning> Warnings { get; init; } = [];

    /// <summary>
    /// FEAT-14：本次启用前自动基线快照的结局（空目标列表等零写入路径为 null；未接线基线闸时同样为 null）。
    /// </summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }

    /// <summary>三要素已按请求落地（含幂等零写入）。"应禁用"不算成功：调用的意图是开启。</summary>
    public bool Succeeded => Outcome == WmiSubscriptionEnableOutcome.Enabled;

    /// <summary>目标列表为空：调用方应禁用订阅（按需收敛可能残留的旧订阅）。</summary>
    public bool RequiresDisable => Outcome == WmiSubscriptionEnableOutcome.DisableRequired;

    public static WmiSubscriptionEnableResult Success(string? message = null) =>
        new(WmiSubscriptionEnableOutcome.Enabled, message);

    public static WmiSubscriptionEnableResult DisableRequired(string message) =>
        new(WmiSubscriptionEnableOutcome.DisableRequired, message);

    public static WmiSubscriptionEnableResult Fail(
        string error,
        WmiSubscriptionFailureReason reasonCode = WmiSubscriptionFailureReason.Unknown) =>
        new(WmiSubscriptionEnableOutcome.Failed, Error: error) { ReasonCode = reasonCode };

    /// <summary>带结构化恢复结局的失败结果（WMI-04）：中文错误文本与枚举并存。</summary>
    public static WmiSubscriptionEnableResult Fail(
        string error,
        WmiSubscriptionRestoreOutcome restoreOutcome,
        WmiSubscriptionFailureReason reasonCode = WmiSubscriptionFailureReason.Unknown) =>
        new(WmiSubscriptionEnableOutcome.Failed, Error: error)
        {
            RestoreOutcome = restoreOutcome,
            ReasonCode = reasonCode,
        };
}

/// <summary>订阅核对（与当前配置收敛）的结构化结局（WMI-02 定案）。</summary>
public enum WmiSubscriptionRefreshOutcome
{
    /// <summary>零写入：订阅未开启（<see cref="Status.WmiSubscriptionCompleteness.Absent"/>），或现网已与配置一致。</summary>
    Unchanged,

    /// <summary>结构不完整（<see cref="Status.WmiSubscriptionCompleteness.Partial"/>）：已按当前配置补齐三要素。</summary>
    Repaired,

    /// <summary>三要素齐全但内容非当前配置（<see cref="Status.WmiSubscriptionCompleteness.Foreign"/>）：已按当前配置重建。</summary>
    Rebuilt,

    /// <summary>
    /// 三要素齐全但内容非当前配置（<see cref="Status.WmiSubscriptionCompleteness.Foreign"/>），
    /// 且用户开启了 FEAT-21"Foreign 只报告"策略：只报告未重建（零写入）。关闭开关后下次核对
    /// 按当前配置收敛（<see cref="Rebuilt"/>）。
    /// </summary>
    ForeignReported,

    /// <summary>目标列表为空：订阅已禁用，不再监控任何进程。</summary>
    Disabled,

    /// <summary>核对失败（查询 / 写入 / 禁用失败），系统可能仍处于原状态，错误文本说明原因。</summary>
    Failed,
}

/// <summary>
/// 核对结果：<see cref="ChangedSystem"/> 区分"零写入"和"真的改了系统"，供界面只在有变化时提示用户。
/// </summary>
public sealed record WmiSubscriptionRefreshResult(WmiSubscriptionRefreshOutcome Outcome, string? Message = null, string? Error = null)
{
    /// <summary>写入失败时旧订阅快照恢复的结构化结局（WMI-04）；零写入或禁用路径为 NotAttempted。</summary>
    public WmiSubscriptionRestoreOutcome RestoreOutcome { get; init; } = WmiSubscriptionRestoreOutcome.NotAttempted;

    /// <summary>失败的稳定机器可读原因（MAINT-22）；不替代中文 <see cref="Error"/> 或 WMI-04 恢复结局。</summary>
    public WmiSubscriptionFailureReason? ReasonCode { get; init; }

    /// <summary>staging 回收的结构化 warning；不改变核对主结局。</summary>
    public IReadOnlyList<WmiStagingCleanupWarning> Warnings { get; init; } = [];

    /// <summary>FEAT-14：核对补齐 / 重建前自动基线快照的结局（零写入路径为 null；未接线基线闸时同样为 null）。</summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }

    /// <summary>核对过程没有失败（未开启 / 一致 / 修复 / 重建 / 按空列表禁用都算完成）。</summary>
    public bool Succeeded => Outcome != WmiSubscriptionRefreshOutcome.Failed;

    /// <summary>本次核对是否改动了系统状态（修复 / 重建 / 禁用）。</summary>
    public bool ChangedSystem => Outcome is WmiSubscriptionRefreshOutcome.Repaired
        or WmiSubscriptionRefreshOutcome.Rebuilt
        or WmiSubscriptionRefreshOutcome.Disabled;

    public static WmiSubscriptionRefreshResult Unchanged(string message) =>
        new(WmiSubscriptionRefreshOutcome.Unchanged, message);

    public static WmiSubscriptionRefreshResult Repaired(string message) =>
        new(WmiSubscriptionRefreshOutcome.Repaired, message);

    public static WmiSubscriptionRefreshResult Rebuilt(string message) =>
        new(WmiSubscriptionRefreshOutcome.Rebuilt, message);

    /// <summary>FEAT-21：Foreign 判定在"只报告"策略下的报告跳过结局（跳过是成功信封，零写入）。</summary>
    public static WmiSubscriptionRefreshResult ForeignReported(string message) =>
        new(WmiSubscriptionRefreshOutcome.ForeignReported, message);

    public static WmiSubscriptionRefreshResult Disabled(string message) =>
        new(WmiSubscriptionRefreshOutcome.Disabled, message);

    public static WmiSubscriptionRefreshResult Fail(
        string error,
        WmiSubscriptionFailureReason reasonCode = WmiSubscriptionFailureReason.Unknown) =>
        new(WmiSubscriptionRefreshOutcome.Failed, Error: error) { ReasonCode = reasonCode };

    /// <summary>带结构化恢复结局的失败结果（WMI-04）：中文错误文本与枚举并存。</summary>
    public static WmiSubscriptionRefreshResult Fail(
        string error,
        WmiSubscriptionRestoreOutcome restoreOutcome,
        WmiSubscriptionFailureReason reasonCode = WmiSubscriptionFailureReason.Unknown) =>
        new(WmiSubscriptionRefreshOutcome.Failed, Error: error)
        {
            RestoreOutcome = restoreOutcome,
            ReasonCode = reasonCode,
        };
}
