using System.Diagnostics;
using GameOptimizer.Core.Events;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 单个进程一项调度提示的结局（FEAT-31）：结构化、逐条 —— 呈现与留痕由调用方折算，
/// Core 不携带中文文案（COPY-01）。能力不支持折算为 <see cref="ProcessSchedulingHintOutcomeKind.SkippedUnsupported"/>
/// （不是失败），进程已 Normal 的内存优先级折算为 <see cref="ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal"/>（零写入）。
/// </summary>
/// <param name="ProcessId">目标进程 PID。</param>
/// <param name="Hint">提示项（电源节流 / 内存优先级）。</param>
/// <param name="Outcome">结局类别。</param>
/// <param name="Error">失败原因（仅 <see cref="ProcessSchedulingHintOutcomeKind.Failed"/> 携带，原样来自适配器）。</param>
public sealed record ProcessSchedulingHintItem(
    int ProcessId,
    ProcessSchedulingHintKind Hint,
    ProcessSchedulingHintOutcomeKind Outcome,
    string? Error = null)
{
    public double? DurationMs { get; init; }
}

/// <summary>调度提示项（FEAT-31）。</summary>
public enum ProcessSchedulingHintKind
{
    PowerThrottling,
    MemoryPriority,
}

/// <summary>调度提示项的结局类别（FEAT-31）。</summary>
public enum ProcessSchedulingHintOutcomeKind
{
    /// <summary>已应用（电源节流：关断写成功；内存优先级：原值低于 Normal 且写入成功）。</summary>
    Applied,

    /// <summary>零写入跳过：内存优先级已是 Normal（电源节流项没有"已关断"可读确认，不产生此结局）。</summary>
    SkippedAlreadyNormal,

    /// <summary>结构化跳过：系统不支持该调度提示能力（不是失败）。</summary>
    SkippedUnsupported,

    /// <summary>失败（进程退出 / 权限拒绝等；原因逐条报告）。</summary>
    Failed,
}

/// <summary>
/// 调度提示应用用例（FEAT-31）：把策略 + 目标类别 + 已定位进程翻译成逐进程逐项的结构化结局。
/// 纯编排 —— 不读偏好（调用方先读）、不写日志（调用方留痕）、不改回调既有结局（建议性提示）。
/// 门控在调用方（Worker 回调按 <see cref="ProcessSchedulingPolicy.AppliesTo"/> 先判定，
/// 关闭时本用例不被调用 = 零调用）；本用例对空进程列表返回空结局、零调用。
/// 能力探测经控制器自带的缓存语义每回调至多一次（控制器实例的生命周期即回调）。
/// </summary>
public sealed class ProcessSchedulingHintService(
    IProcessPowerThrottlingController powerThrottling,
    IProcessMemoryPriorityController memoryPriority)
{
    /// <summary>
    /// 对 <paramref name="processIds"/> 逐个应用两项提示（每进程至多两条结局项：
    /// 电源节流 + 内存优先级；单项失败不影响另一项，也不中断其他进程）。
    /// 进程 ID 顺序即结局顺序（与回调的逐目标报告同序）。
    /// </summary>
    public IReadOnlyList<ProcessSchedulingHintItem> Apply(IReadOnlyList<int> processIds)
    {
        ArgumentNullException.ThrowIfNull(processIds);
        if (processIds.Count == 0)
        {
            return [];
        }

        var throttlingSupported = powerThrottling.IsSupported();
        var memorySupported = memoryPriority.IsSupported();
        var items = new List<ProcessSchedulingHintItem>(processIds.Count * 2);
        foreach (var processId in processIds)
        {
            var started = Stopwatch.GetTimestamp();
            if (throttlingSupported)
            {
                var throttling = powerThrottling.DisablePowerThrottling(processId);
                items.Add(throttling.Kind == ProcessThrottlingOutcomeKind.Disabled
                    ? new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.Applied)
                    : new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.Failed, throttling.Error));
            }
            else
            {
                items.Add(new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.SkippedUnsupported));
            }

            items[^1] = items[^1] with { DurationMs = OptimizationExplanation.ElapsedMilliseconds(started) };
            started = Stopwatch.GetTimestamp();
            if (memorySupported)
            {
                var memory = memoryPriority.RaiseToNormal(processId);
                items.Add(memory.Kind switch
                {
                    ProcessMemoryPriorityOutcomeKind.Raised => new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.Applied),
                    ProcessMemoryPriorityOutcomeKind.AlreadyNormal => new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal),
                    _ => new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.Failed, memory.Error),
                });
            }
            else
            {
                items.Add(new ProcessSchedulingHintItem(processId, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.SkippedUnsupported));
            }
            items[^1] = items[^1] with { DurationMs = OptimizationExplanation.ElapsedMilliseconds(started) };
        }

        return items;
    }
}
