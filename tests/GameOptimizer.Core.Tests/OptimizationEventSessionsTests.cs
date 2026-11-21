using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 优化事件会话分组（FEAT-09）：纯函数把已读尾部事件按时间窗 + 目标聚类归成会话。
/// 锁定四条判据 —— 空闲窗口边界（恰好等于窗口不切开）、空事件、交错会话（文件顺序与
/// 时间顺序不一致、同目标跨窗口重现）、回调整体行（目标为空）的归属。
/// </summary>
public sealed class OptimizationEventSessionsTests
{
    private static readonly DateTimeOffset Base = new(2026, 10, 8, 9, 0, 0, TimeSpan.FromHours(8));

    private static OptimizationEvent Entry(
        string target,
        int offsetSeconds,
        string operation = "optimize-anticheat",
        OperationStatus status = OperationStatus.Succeeded) =>
        new(Base.AddSeconds(offsetSeconds), operation, target, 0, status);

    [Fact]
    public void Group_EmptyEvents_ReturnsNoSessions()
    {
        Assert.Empty(OptimizationEventSessions.Group([]));
    }

    [Theory]
    [InlineData(OptimizationEventSessions.IdleWindowSeconds, 1)]
    [InlineData(OptimizationEventSessions.IdleWindowSeconds + 1, 2)]
    public void Group_SplitsOnlyWhenTheGapExceedsTheIdleWindow(int offsetSeconds, int expectedSessions)
    {
        var sessions = OptimizationEventSessions.Group([Entry("游戏一", 0), Entry("游戏一", offsetSeconds)]);

        // 边界口径：间隔恰好等于窗口仍属同一次启动（"约"的下沿），多一秒才切开。
        Assert.Equal(expectedSessions, sessions.Count);
    }

    [Fact]
    public void Group_ClustersInterleavedTargetsOfOneWindowIntoOneSession()
    {
        var sessions = OptimizationEventSessions.Group([
            Entry("游戏一", 0, "optimize-game-affinity"),
            Entry("SGuard", 10),
            Entry("游戏一", 20, "optimize-game-affinity", OperationStatus.Skipped),
        ]);

        var session = Assert.Single(sessions);
        Assert.Equal(["游戏一", "SGuard"], session.TargetGroups.Select(group => group.Target));
        Assert.Equal([0, 20], session.TargetGroups[0].Events.Select(entry => OffsetSeconds(entry)));
        Assert.Equal([10], session.TargetGroups[1].Events.Select(entry => OffsetSeconds(entry)));
        Assert.Equal(Base, session.StartedAt);
        Assert.Equal(Base.AddSeconds(20), session.EndedAt);
    }

    [Fact]
    public void Group_SameTargetRecurringBeyondTheWindow_StartsANewSession()
    {
        var sessions = OptimizationEventSessions.Group([
            Entry("游戏一", 0, "optimize-game-affinity"),
            Entry("SGuard", 200),
            Entry("游戏一", 400, "optimize-game-affinity"),
        ]);

        // 交错会话：目标在文件里交替出现，但跨出窗口的事件不能并回上一个会话。
        Assert.Equal(3, sessions.Count);
        Assert.Equal(["游戏一", "SGuard", "游戏一"], sessions.Select(s => s.TargetGroups.Single().Target));
        Assert.All(sessions, session => Assert.Single(session.TargetGroups));
    }

    [Fact]
    public void Group_OrdersByTimestampAndKeepsWriteOrderForTies()
    {
        var sessions = OptimizationEventSessions.Group([
            Entry("后写", 10),
            Entry("先写", 10),
            Entry("更早", 0),
        ]);

        // 并发写者可能让文件顺序与时间顺序交错；同刻事件保持写入顺序。
        var session = Assert.Single(sessions);
        Assert.Equal(["更早", "后写", "先写"], session.Events.Select(entry => entry.Target));
    }

    [Fact]
    public void Group_AttachesCallbackWideRowToTheSessionItFallsIn()
    {
        var sessions = OptimizationEventSessions.Group([
            Entry("游戏一", 0, "optimize-game-affinity"),
            Entry(string.Empty, 30, "restore-power-plan"),
        ]);

        // 回调整体行（目标为空）归属它落入的会话，并作为独立目标组呈现。
        var session = Assert.Single(sessions);
        Assert.Equal(["游戏一", string.Empty], session.TargetGroups.Select(group => group.Target));
        Assert.Equal(2, session.Events.Count());
        Assert.Equal(Base.AddSeconds(30), session.EndedAt);
    }

    [Fact]
    public void Group_CallbackWideRowBeyondTheWindow_StartsItsOwnSession()
    {
        var sessions = OptimizationEventSessions.Group([
            Entry("游戏一", 0, "optimize-game-affinity"),
            Entry(string.Empty, 600, "restore-power-plan", OperationStatus.Succeeded),
        ]);

        // 退出还原与启动相隔很远时不再"借"上一个会话，界面会把它呈现为一次独立的回调整体。
        Assert.Equal(2, sessions.Count);
        Assert.Equal(string.Empty, sessions[1].TargetGroups.Single().Target);
    }

    // ---- FEAT-28：会话覆盖时长（首末事件时间差）----

    [Fact]
    public void CoverageDuration_MultiEventSession_IsTheFirstLastDelta()
    {
        var session = Assert.Single(OptimizationEventSessions.Group([
            Entry("游戏一", 0, "optimize-game-affinity"),
            Entry("SGuard", 90),
        ]));

        Assert.Equal(TimeSpan.FromSeconds(90), session.CoverageDuration);
    }

    [Fact]
    public void CoverageDuration_SingleEvent_IsZero()
    {
        var session = Assert.Single(OptimizationEventSessions.Group([Entry("游戏一", 0)]));

        Assert.Equal(TimeSpan.Zero, session.CoverageDuration);
    }

    [Fact]
    public void Group_ClockRollback_SessionsAreInternallySortedAndDurationsStayNonNegative()
    {
        // 时钟回拨（回拨事件在写入顺序上最后、时刻上最早）：分组先按时刻排序，不崩溃；
        // 每个会话的首末有序，覆盖时长非负（呈现层不需要负差处理）。
        var sessions = OptimizationEventSessions.Group([
            Entry("游戏一", 200),
            Entry("游戏一", 210),
            Entry("游戏一", 0, status: OperationStatus.Skipped),
        ]);

        Assert.Equal(2, sessions.Count);
        Assert.All(sessions, session => Assert.True(session.CoverageDuration >= TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(0), sessions[0].CoverageDuration);
        Assert.Equal(TimeSpan.FromSeconds(10), sessions[1].CoverageDuration);
    }

    private static int OffsetSeconds(OptimizationEvent entry) =>
        (int)(entry.Timestamp - Base).TotalSeconds;
}
