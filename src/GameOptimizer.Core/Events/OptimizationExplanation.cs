using System.Diagnostics;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Core.Events;

// Persisted names are stable reason codes. Never replace them with localized messages.
public enum OptimizationReason
{
    Unknown, Applied, ConfigUnavailable, TargetRejected, IdentityRejected, IdentityUnavailable,
    EnumerationFailed, AccessFailed, Unsupported, PolicyOff, AlreadyTarget, AffinityFallback,
    ProcessNotRunning, EmptyAffinity, NoEligibleTargets, ForeignOwned, GameStillRunning,
    PlanNotActive, PlanMissing, ReadFailed, WriteFailed, BalancedFallback, LimitReached,
}

public enum OptimizationAction
{
    Callback, LoadConfiguration, LocateProcess, VerifyIdentity, Priority, Affinity,
    PowerThrottling, MemoryPriority, RestorePowerPlan, ActivatePowerPlan, IfeoRepair, Truncated,
}

public enum OptimizationEventSource { Worker, App }
public enum OptimizationPolicySource { Global, Inherited, Override }
public enum AffinityFallbackCode { TopologyUnavailable, TopologyReadFailed, TopologyIncomplete, NotHybrid, MultipleGroups, EmptyMasks }

/// <summary>FEAT-34：可选事实，无自由文本 / 路径 / 命令行；缺失表示未采集，不推测。
/// FEAT-37：<see cref="StartupToActionMs"/> 是"进程启动 → 动作写入"的时延，
/// 与 <see cref="DurationMs"/>（单个动作耗时）语义独立；启动时间不可读时如实缺席。</summary>
public sealed record OptimizationExplanation
{
    public OptimizationAction? Action { get; init; }
    public OptimizationReason? Reason { get; init; }
    public double? DurationMs { get; init; }
    public OptimizationPolicySource? PolicySource { get; init; }
    public AffinityPolicy? RequestedPolicy { get; init; }
    public AffinityPolicy? AppliedPolicy { get; init; }
    public AffinityFallbackCode? Fallback { get; init; }
    public OptimizationReason? SchedulingPolicyReason { get; init; }
    public int? OmittedEvents { get; init; }

    /// <summary>进程启动到动作写入的毫秒数（FEAT-37，仅成功动作记录）；null = 未采集。</summary>
    public double? StartupToActionMs { get; init; }

    /// <summary>启动时延的合理上界（30 天）；写入端截断、读取端按同一上界校验。</summary>
    public const double MaxStartupToActionMs = 2_592_000_000;

    public static OptimizationExplanation Measured(OptimizationAction action, OptimizationReason reason, long started) =>
        new() { Action = action, Reason = reason, DurationMs = ElapsedMilliseconds(started) };

    /// <summary>单调时钟，只表示动作耗时；24 小时上界避免异常诊断值，非游戏时长。</summary>
    internal static double ElapsedMilliseconds(long started) =>
        Math.Round(Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 0, 86_400_000), 3);

    /// <summary>
    /// "进程启动 → 动作写入"时延（FEAT-37）：启动时间不可读 / 时钟回拨（负值）返回 null，
    /// 超过 30 天的异常诊断值截断到上界。它不伪装成游戏时长或性能收益。
    /// </summary>
    internal static double? StartupToAction(DateTimeOffset? processStartedAt, DateTimeOffset actionAt)
    {
        if (processStartedAt is not { } started)
        {
            return null;
        }

        var elapsed = (actionAt - started).TotalMilliseconds;
        return elapsed < 0 ? null : Math.Round(Math.Min(elapsed, MaxStartupToActionMs), 3);
    }
}

/// <summary>一次调用的有界诊断批次。达到上限后只计数，最后一槽报告省略数，不阻断业务。</summary>
public sealed class OptimizationEventBatch(string operation, OptimizationEventSource source)
{
    public const int MaxEvents = 256;
    public Guid CorrelationId { get; } = Guid.NewGuid();
    private readonly List<OptimizationEvent> _events = [];
    private int _omitted;

    public void Add(string target, int processId, OperationStatus status, OptimizationExplanation? explanation)
    {
        if (_events.Count == MaxEvents)
        {
            if (_omitted < int.MaxValue - 1)
            {
                _omitted++;
            }
            return;
        }

        _events.Add(new OptimizationEvent(DateTimeOffset.Now, operation, target, processId, status)
        {
            Version = 2, Source = source, CorrelationId = CorrelationId, Explanation = explanation,
        });
    }

    public IReadOnlyList<OptimizationEvent> Complete()
    {
        if (_omitted > 0)
        {
            _events[^1] = new OptimizationEvent(DateTimeOffset.Now, operation, string.Empty, 0, OperationStatus.Skipped)
            {
                Version = 2, Source = source, CorrelationId = CorrelationId,
                Explanation = new() { Action = OptimizationAction.Truncated, Reason = OptimizationReason.LimitReached, OmittedEvents = _omitted + 1 },
            };
        }
        return _events;
    }
}
