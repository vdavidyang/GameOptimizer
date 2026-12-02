using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// FEAT-37：事件详情 / 导出共用文本的"生效时延"呈现 —— 与动作耗时语义独立，
/// 缺失时如实显示未采集（旧记录 / 启动时间不可读），不伪造值。
/// </summary>
public sealed class OptimizationExplanationTextTests
{
    private static OptimizationEvent Entry(OptimizationExplanation explanation) =>
        new(DateTimeOffset.Now, "optimize-anticheat", "反作弊", 100, OperationStatus.Succeeded)
        {
            Version = 2,
            Source = OptimizationEventSource.Worker,
            CorrelationId = Guid.NewGuid(),
            Explanation = explanation,
        };

    [Fact]
    public void Build_WithStartupLatency_RendersLatencyAndActionDurationSeparately()
    {
        var text = OptimizationExplanationText.Build(Entry(new()
        {
            Action = OptimizationAction.Priority,
            Reason = OptimizationReason.Applied,
            DurationMs = 2.5,
            StartupToActionMs = 1234.5,
        }));

        Assert.Contains("生效时延：1234.5 ms（进程启动 → 动作写入）", text);
        Assert.Contains("动作耗时：2.5 ms", text);
    }

    [Fact]
    public void Build_WithoutStartupLatency_StatesNotCollected()
    {
        var text = OptimizationExplanationText.Build(Entry(new()
        {
            Action = OptimizationAction.Priority,
            Reason = OptimizationReason.Applied,
            DurationMs = 2.5,
        }));

        Assert.Contains("生效时延：未采集", text);
        Assert.Contains("动作耗时：2.5 ms", text);
    }
}
