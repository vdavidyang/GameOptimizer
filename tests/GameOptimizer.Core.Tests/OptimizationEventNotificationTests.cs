using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 优化事件新会话通知（FEAT-25）：水位线检测器与通知文案两个纯单元。
/// 检测器锁定判据 —— 基线只抬高水位线不通知、新会话首次出现即通知、同一会话追加不重复通知
/// （计划的去抖验收面，身份 = StartedAt）、水位线不回退（轮转 / 截断后旧会话不重放）；
/// 文案锁定判据 —— 只含"操作 / 结果"粒度（命令名映射 + 结局计数，ERR-02 口径），
/// 不含 PID 与目标名（FEAT-22 统计卡同型隐私口径）。
/// </summary>
public sealed class OptimizationEventNotificationTests
{
    // 文案里的"约 HH:mm"按本地时区呈现：基准时刻用本机偏移构造，断言与时区无关。
    private static readonly DateTimeOffset Base = new(2026, 11, 20, 14, 30, 0, DateTimeOffset.Now.Offset);

    private static OptimizationEvent Entry(string operation, OperationStatus status, DateTimeOffset at, string target = "SGuard") =>
        new(at, operation, target, 4242, status);

    private static OptimizationEventSession Session(params OptimizationEvent[] events) =>
        OptimizationEventSessions.Group(events).Single();

    // ---- 检测器：水位线状态机 ----

    [Fact]
    public void DetectNew_BaselineSessions_DoNotNotify()
    {
        var baseline = OptimizationEventSessions.Group(
        [
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base),
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base.AddMinutes(1)),
        ]);
        var tracker = new OptimizationEventNotificationTracker(baseline);

        Assert.Empty(tracker.DetectNew(baseline));
    }

    [Fact]
    public void DetectNew_NewSession_IsReportedOnce()
    {
        var tracker = new OptimizationEventNotificationTracker([]);
        var first = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base));

        var notified = tracker.DetectNew([first]);
        _ = Assert.Single(notified, session => session.StartedAt == first.StartedAt);

        // 同一读数再次到来（防抖后的重复读）不再通知。
        Assert.Empty(tracker.DetectNew([first]));
    }

    [Fact]
    public void DetectNew_SameSessionAppends_AreNotReNotified()
    {
        var tracker = new OptimizationEventNotificationTracker([]);
        var initial = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base));
        var grown = Session(
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base),
            Entry("optimize-game-affinity", OperationStatus.Succeeded, Base.AddSeconds(10)));

        _ = Assert.Single(tracker.DetectNew([initial]));
        // 同一会话的后续追加（StartedAt 不变）不重复提醒 —— 明细以事件页刷新为准。
        Assert.Empty(tracker.DetectNew([grown]));
    }

    [Fact]
    public void DetectNew_MultipleNewSessions_AreAllReportedInOneBatch()
    {
        var tracker = new OptimizationEventNotificationTracker([]);
        var first = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base));
        var second = Session(
            Entry("optimize-game-affinity", OperationStatus.Succeeded, Base.AddMinutes(10)));

        var notified = tracker.DetectNew([first, second]);

        Assert.Equal(2, notified.Count);
        Assert.Empty(tracker.DetectNew([first, second]));
    }

    [Fact]
    public void DetectNew_OlderSessionsAfterRotation_AreNotReplayed()
    {
        var tracker = new OptimizationEventNotificationTracker(
            [Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base))]);

        // 轮转 / 截断后尾部变旧（或空）—— 水位线不回退，历史不重放。
        var older = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base.AddMinutes(-30)));
        Assert.Empty(tracker.DetectNew([older]));
        Assert.Empty(tracker.DetectNew([]));
    }

    [Fact]
    public void DetectNew_WatermarkAdvancesOnlyForward()
    {
        var tracker = new OptimizationEventNotificationTracker([]);
        var later = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base.AddMinutes(5)));
        var earlier = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base));

        _ = Assert.Single(tracker.DetectNew([later]));
        Assert.Empty(tracker.DetectNew([earlier]));

        // 水位线之后的会话照常通知。
        var newest = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base.AddMinutes(10)));
        _ = Assert.Single(tracker.DetectNew([newest]));
    }

    // ---- 文案：只含"操作 / 结果"粒度 ----

    [Fact]
    public void DescribeSessions_SingleOperation_ShowsMappedCommandAndOutcomeCounts()
    {
        var session = Session(
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base),
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base.AddSeconds(5)));

        var text = OptimizationEventNotification.DescribeSessions([session]);

        // 会话是按空闲间隔的近似，时间与"约"一起如实标注；多次操作带次数。
        Assert.Equal("约 14:30：反作弊优化 2 次（成功 2）", text);
    }

    [Fact]
    public void DescribeSessions_MixedOperationsAndOutcomes_OmitsZeroCounts()
    {
        var session = Session(
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base),
            Entry("optimize-game-affinity", OperationStatus.Skipped, Base.AddSeconds(5)),
            Entry("optimize-anticheat", OperationStatus.EnumerationFailed, Base.AddSeconds(10)));

        var text = OptimizationEventNotification.DescribeSessions([session]);

        // 枚举失败与失败同口径计入失败（ERR-02）；跳过与失败非零才出现。
        Assert.Equal("约 14:30：反作弊优化 2 次、游戏相关性 1 次（成功 1 · 跳过 1 · 失败 1）", text);
    }

    [Fact]
    public void DescribeSessions_MultipleSessions_AreJoinedBySemicolon()
    {
        var first = Session(Entry("optimize-anticheat", OperationStatus.Succeeded, Base));
        var second = Session(
            Entry("restore-power-plan", OperationStatus.Succeeded, Base.AddMinutes(10).AddSeconds(30)));

        var text = OptimizationEventNotification.DescribeSessions([first, second]);

        Assert.Equal("约 14:30：反作弊优化 1 次（成功 1）；约 14:40：游戏退出还原 1 次（成功 1）", text);
    }

    [Fact]
    public void DescribeSessions_UnknownOperation_PassesThroughVerbatim()
    {
        var session = Session(Entry("future-command", OperationStatus.Succeeded, Base));

        var text = OptimizationEventNotification.DescribeSessions([session]);

        Assert.Equal("约 14:30：future-command 1 次（成功 1）", text);
    }

    [Fact]
    public void DescribeSessions_NeverContainsTargetsOrProcessIds()
    {
        var session = Session(
            Entry("optimize-anticheat", OperationStatus.Succeeded, Base, "SGuard"),
            Entry("optimize-game-affinity", OperationStatus.Succeeded, Base.AddSeconds(5), "英雄联盟"));

        var text = OptimizationEventNotification.DescribeSessions([session]);

        // 隐私口径：通知正文不含 PID 与目标名（FEAT-22 统计卡同型约束）。
        Assert.DoesNotContain("SGuard", text, StringComparison.Ordinal);
        Assert.DoesNotContain("英雄联盟", text, StringComparison.Ordinal);
        Assert.DoesNotContain("4242", text, StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeOperation_MapsKnownCommandsAndPassesThroughUnknown()
    {
        Assert.Equal("反作弊优化", OptimizationEventNotification.DescribeOperation("optimize-anticheat"));
        Assert.Equal("游戏相关性", OptimizationEventNotification.DescribeOperation("optimize-game-affinity"));
        Assert.Equal("游戏退出还原", OptimizationEventNotification.DescribeOperation("restore-power-plan"));
        Assert.Equal("游戏启动激活", OptimizationEventNotification.DescribeOperation("activate-power-plan"));
        Assert.Equal("unknown-command", OptimizationEventNotification.DescribeOperation("unknown-command"));
    }
}
