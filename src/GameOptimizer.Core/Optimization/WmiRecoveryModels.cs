using GameOptimizer.Core.Events;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>WMI 证据检查发现的残留对象。</summary>
public sealed record WmiRecoveryResidue(string Kind, string Name);

/// <summary>WMI 证据检查发现的悬空绑定（只携带引用文本，不尝试猜测归属）。</summary>
public sealed record WmiDanglingBinding(string FilterReference, string ConsumerReference);

/// <summary>
/// 四条生产订阅之外的 WMI 现场证据。实现位于 Windows 适配器；Core 只消费结构化结果。
/// </summary>
public sealed record WmiRecoveryEvidence(
    bool QuerySucceeded,
    IReadOnlyList<WmiRecoveryResidue> StagingObjects,
    IReadOnlyList<WmiDanglingBinding> DanglingBindings,
    string? Error = null)
{
    public static WmiRecoveryEvidence Failed(string error) => new(false, [], [], error);
}

/// <summary>读取 WMI 临时对象和悬空绑定的只读端口。</summary>
public interface IWmiRecoveryInspector
{
    WmiRecoveryEvidence Inspect();
}

/// <summary>恢复中心的四条订阅标识与状态行。</summary>
public sealed record WmiRecoverySubscriptionStatus(
    WmiSubscriptionKind Kind,
    string Subject,
    string FilterName,
    string ConsumerName,
    WmiSubscriptionState State,
    WmiSubscriptionCompleteness ClassifiedCompleteness,
    bool ContentMatchesCurrentConfiguration,
    bool IsExpectedToBeEnabled);

/// <summary>Worker 回调在事件记录尾部中的只读成功/失败摘要。</summary>
public sealed record WmiWorkerCallbackStatus(
    string Operation,
    HeartbeatCommandState State,
    DateTimeOffset? LastEventAt,
    DateTimeOffset? LastSuccessAt,
    int Events,
    int Succeeded);

/// <summary>恢复中心只读报告（不包含任何写入动作）。</summary>
public sealed record WmiRecoveryCenterReport(
    DateTimeOffset GeneratedAt,
    SettingsLoadOutcome SettingsOutcome,
    string? SettingsError,
    IReadOnlyList<WmiRecoverySubscriptionStatus> Subscriptions,
    WmiRecoveryEvidence Evidence,
    IReadOnlyList<WmiWorkerCallbackStatus> WorkerCallbacks,
    WmiRecoveryOperationRecord? LastOperation)
{
    /// <summary>Worker 事件尾部是否成功读取；空列表本身不再被解释为“没有回调”。</summary>
    public bool WorkerCallbacksQuerySucceeded { get; init; } = true;

    /// <summary>事件尾部读取失败时保留底层原因。</summary>
    public string? WorkerCallbacksError { get; init; }
}

/// <summary>恢复中心上一次受控动作的结构化记录；仅记录本进程内已执行动作。</summary>
public sealed record WmiRecoveryOperationRecord(
    DateTimeOffset StartedAt,
    WmiRecoveryAction Action,
    bool Succeeded,
    IReadOnlyList<WmiRecoveryItemResult> Items);

public enum WmiRecoveryAction
{
    PauseAll,
    Rebuild,
}

/// <summary>恢复中心单条动作结果。WMI 失败时保留事务快照恢复结局。</summary>
public sealed record WmiRecoveryItemResult(
    WmiSubscriptionKind Kind,
    string Subject,
    bool Succeeded,
    bool ChangedSystem,
    string? Message = null,
    string? Error = null,
    WmiSubscriptionRestoreOutcome RestoreOutcome = WmiSubscriptionRestoreOutcome.NotAttempted,
    WmiSubscriptionRefreshOutcome? RefreshOutcome = null,
    WmiSubscriptionFailureReason? ReasonCode = null,
    IReadOnlyList<WmiStagingCleanupWarning>? Warnings = null)
{
    public IReadOnlyList<WmiStagingCleanupWarning> CleanupWarnings { get; init; } = Warnings ?? [];

    /// <summary>Stable machine-readable recovery action result; the legacy booleans remain source compatible.</summary>
    public WmiRecoveryItemOutcomeCode OutcomeCode => !Succeeded
        ? WmiRecoveryItemOutcomeCode.Failed
        : RefreshOutcome switch
        {
            WmiSubscriptionRefreshOutcome.Unchanged => WmiRecoveryItemOutcomeCode.Unchanged,
            WmiSubscriptionRefreshOutcome.Repaired => WmiRecoveryItemOutcomeCode.Repaired,
            WmiSubscriptionRefreshOutcome.Rebuilt => WmiRecoveryItemOutcomeCode.Rebuilt,
            WmiSubscriptionRefreshOutcome.ForeignReported => WmiRecoveryItemOutcomeCode.ForeignReported,
            WmiSubscriptionRefreshOutcome.Disabled => WmiRecoveryItemOutcomeCode.Disabled,
            _ => WmiRecoveryItemOutcomeCode.Completed,
        };
}

/// <summary>稳定、非本地化的 WMI 恢复中心逐项操作结局（MAINT-22）。</summary>
public enum WmiRecoveryItemOutcomeCode
{
    Completed,
    Unchanged,
    Repaired,
    Rebuilt,
    ForeignReported,
    Disabled,
    Failed,
}

/// <summary>恢复中心动作结果；一条失败不阻断其余订阅的处理。</summary>
public sealed record WmiRecoveryActionResult(
    WmiRecoveryAction Action,
    IReadOnlyList<WmiRecoveryItemResult> Items,
    WmiRecoveryCenterReport? Verification,
    DateTimeOffset StartedAt)
{
    public bool Succeeded => Items.All(item => item.Succeeded);

    public bool HasRestoreUncertainty => Items.Any(item =>
        item.RestoreOutcome is WmiSubscriptionRestoreOutcome.RestoreFailed
            or WmiSubscriptionRestoreOutcome.VerifyMismatch);
}
