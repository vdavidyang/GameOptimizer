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

/// <summary>FEAT-34：可选事实，无自由文本 / 路径 / 命令行；缺失表示未采集，不推测。</summary>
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

    public static OptimizationExplanation Measured(OptimizationAction action, OptimizationReason reason, long started) =>
        new() { Action = action, Reason = reason, DurationMs = ElapsedMilliseconds(started) };

    /// <summary>单调时钟，只表示动作耗时；24 小时上界避免异常诊断值，非游戏时长。</summary>
    internal static double ElapsedMilliseconds(long started) =>
        Math.Round(Math.Clamp(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 0, 86_400_000), 3);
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
