using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// FEAT-37 回调心跳聚合：纯函数（不读文件、不写盘、不改输入），验证三态判定、阈值边界、
/// 期望性过滤与有界尾部口径。命令按调用方给定顺序输出，未知命令的事件被忽略。
/// </summary>
public sealed class OptimizationHeartbeatTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));
    private static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);

    private static OptimizationEvent Event(DateTimeOffset at, string operation, OperationStatus status) =>
        new(at, operation, "目标", 1234, status) { Version = 2, Source = OptimizationEventSource.Worker };

    private static OptimizationEvent Success(DateTimeOffset at, string operation) =>
        Event(at, operation, OperationStatus.Succeeded);

    private static IReadOnlyList<HeartbeatCommandExpectation> Expectations(params (string Operation, bool Expected)[] items) =>
        items.Select(item => new HeartbeatCommandExpectation(item.Operation, item.Expected)).ToList();

    private static HeartbeatCommandStatus Find(OptimizationHeartbeatSummary summary, string operation) =>
        Assert.Single(summary.Commands, command => command.Operation == operation);

    [Fact]
    public void Summarize_FreshSuccess_IsNormal()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [Success(Now.AddHours(-1), KnownIdentifiers.WorkerCommandOptimizeAntiCheat)],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandOptimizeAntiCheat, true)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.Normal, command.State);
        Assert.Equal(Now.AddHours(-1), command.LastSuccessAt);
        Assert.Equal(Now.AddHours(-1), command.LastEventAt);
        Assert.Equal(1, command.Events);
        Assert.Equal(1, command.Succeeded);
        Assert.False(summary.NeedsAttention);
    }

    [Fact]
    public void Summarize_ExactlyAtThreshold_IsStillNormal()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [Success(Now - SevenDays, KnownIdentifiers.WorkerCommandOptimizeAntiCheat)],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandOptimizeAntiCheat, true)),
            SevenDays);

        Assert.Equal(HeartbeatCommandState.Normal, Find(summary, KnownIdentifiers.WorkerCommandOptimizeAntiCheat).State);
    }

    [Fact]
    public void Summarize_PastThreshold_IsStaleAndNeedsAttention()
    {
        var lastSuccess = Now - SevenDays - TimeSpan.FromMilliseconds(1);
        var summary = OptimizationHeartbeat.Summarize(
            [Success(lastSuccess, KnownIdentifiers.WorkerCommandOptimizeAntiCheat)],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandOptimizeAntiCheat, true)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.Stale, command.State);
        Assert.Equal(lastSuccess, command.LastSuccessAt);
        Assert.True(summary.NeedsAttention);
    }

    [Fact]
    public void Summarize_NoEvents_IsNeverSucceededWithoutAttention()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandOptimizeGameAffinity, true)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);
        Assert.Equal(HeartbeatCommandState.NeverSucceeded, command.State);
        Assert.Equal(0, command.Events);
        Assert.Null(command.LastEventAt);
        Assert.Null(command.LastSuccessAt);
        // 从未触发不提醒（新安装 / 尚未启动游戏时没有可修复对象）。
        Assert.False(summary.NeedsAttention);
    }

    [Fact]
    public void Summarize_FailuresOnly_IsNeverSucceededAndNeedsAttention()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [
                Event(Now.AddHours(-3), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.Failed),
                Event(Now.AddHours(-1), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.EnumerationFailed),
            ],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandOptimizeAntiCheat, true)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.NeverSucceeded, command.State);
        Assert.Equal(2, command.Events);
        Assert.Equal(0, command.Succeeded);
        Assert.Equal(Now.AddHours(-1), command.LastEventAt);
        Assert.True(summary.NeedsAttention);
    }

    [Fact]
    public void Summarize_LaterFailureKeepsEarlierSuccessAsLastSuccess()
    {
        var lastSuccess = Now.AddDays(-1);
        var summary = OptimizationHeartbeat.Summarize(
            [
                Success(lastSuccess, KnownIdentifiers.WorkerCommandOptimizeGameAffinity),
                Event(Now.AddMinutes(-5), KnownIdentifiers.WorkerCommandOptimizeGameAffinity, OperationStatus.Failed),
            ],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandOptimizeGameAffinity, true)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);
        Assert.Equal(HeartbeatCommandState.Normal, command.State);
        Assert.Equal(lastSuccess, command.LastSuccessAt);
        Assert.Equal(Now.AddMinutes(-5), command.LastEventAt);
        Assert.Equal(2, command.Events);
        Assert.Equal(1, command.Succeeded);
    }

    [Fact]
    public void Summarize_UnorderedInput_StillPicksLatestTimestamps()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [
                Success(Now.AddDays(-2), KnownIdentifiers.WorkerCommandActivatePowerPlan),
                Success(Now.AddHours(-2), KnownIdentifiers.WorkerCommandActivatePowerPlan),
                Success(Now.AddDays(-1), KnownIdentifiers.WorkerCommandActivatePowerPlan),
            ],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandActivatePowerPlan, true)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandActivatePowerPlan);
        Assert.Equal(Now.AddHours(-2), command.LastSuccessAt);
        Assert.Equal(3, command.Events);
        Assert.Equal(3, command.Succeeded);
    }

    [Fact]
    public void Summarize_NotExpectedCommand_ReportsFactsButNotUnhealthy()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [Success(Now.AddDays(-30), KnownIdentifiers.WorkerCommandRestorePowerPlan)],
            Now,
            Expectations((KnownIdentifiers.WorkerCommandRestorePowerPlan, false)),
            SevenDays);

        var command = Find(summary, KnownIdentifiers.WorkerCommandRestorePowerPlan);
        Assert.Equal(HeartbeatCommandState.NotExpected, command.State);
        Assert.Equal(1, command.Succeeded);
        Assert.False(summary.NeedsAttention);
    }

    [Fact]
    public void Summarize_IgnoresUnknownOperationsAndPreservesCommandOrder()
    {
        var summary = OptimizationHeartbeat.Summarize(
            [
                Success(Now.AddHours(-1), KnownIdentifiers.WorkerCommandSelfCheck),
                Success(Now.AddHours(-1), "future-command"),
            ],
            Now,
            Expectations(
                (KnownIdentifiers.WorkerCommandOptimizeGameAffinity, true),
                (KnownIdentifiers.WorkerCommandOptimizeAntiCheat, true)),
            SevenDays);

        Assert.Equal(
            [KnownIdentifiers.WorkerCommandOptimizeGameAffinity, KnownIdentifiers.WorkerCommandOptimizeAntiCheat],
            summary.Commands.Select(command => command.Operation));
        Assert.All(summary.Commands, command => Assert.Equal(0, command.Events));
    }

    [Fact]
    public void Summarize_NonPositiveThreshold_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => OptimizationHeartbeat.Summarize(
            [], Now, Expectations((KnownIdentifiers.WorkerCommandOptimizeAntiCheat, true)), TimeSpan.Zero));
    }
}
