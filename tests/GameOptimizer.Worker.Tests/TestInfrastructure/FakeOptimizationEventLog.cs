using GameOptimizer.Core.Events;

namespace GameOptimizer.Worker.Tests.TestInfrastructure;

/// <summary>
/// 事件记录替身：按批次记下 <see cref="Append"/> 收到的条目（FEAT-01 用它锁定"回调结局 → 事件字段"的折算），
/// 真实实现写的机器级文件在测试里一概不碰；<see cref="NextResult"/> 用于设定写失败路径。
/// </summary>
internal sealed class FakeOptimizationEventLog : IOptimizationEventLog
{
    /// <summary>每次 Append 收到的批次（顺序即调用顺序）。</summary>
    public List<IReadOnlyList<OptimizationEvent>> Batches { get; } = [];

    /// <summary>跨批次汇总的全部事件（多数用例只发起一次回调，读这里最直白）。</summary>
    public List<OptimizationEvent> Appended => [.. Batches.SelectMany(b => b)];

    public OptimizationEventAppendResult NextResult { get; set; } = OptimizationEventAppendResult.Ok;

    public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
    {
        Batches.Add(events);
        return NextResult;
    }

    public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount) => [];
}
