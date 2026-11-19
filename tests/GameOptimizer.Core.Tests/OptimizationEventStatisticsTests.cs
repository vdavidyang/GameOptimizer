using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 优化事件时间窗统计（FEAT-22）：纯函数把已读尾部事件聚合成近 7 / 30 天窗口与最近一次会话。
/// 锁定判据 —— 空输入零计数、窗口边界（恰好等于边界计入）、结局计数口径（ERR-02：枚举失败
/// 计入失败）、按回调命令分列（首次出现顺序）、最近一次会话取分组的最新段（复用 FEAT-09 分组）。
/// 统计只覆盖传入的事件（面板传已读尾部，不回填历史），由"更早事件不进入窗口"用例共同钉住。
/// </summary>
public sealed class OptimizationEventStatisticsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private static OptimizationEvent Entry(
        string operation,
        OperationStatus status,
        TimeSpan beforeNow,
        string target = "游戏一") =>
        new(Now - beforeNow, operation, target, 0, status);

    [Fact]
    public void Summarize_EmptyInput_ZeroWindowsAndNoLastSession()
    {
        var summary = OptimizationEventStatistics.Summarize([], Now);

        Assert.Equal(0, summary.Last7Days.Events);
        Assert.Empty(summary.Last7Days.Commands);
        Assert.Equal(0, summary.Last30Days.Events);
        Assert.Empty(summary.Last30Days.Commands);
        Assert.Null(summary.LastSession);
    }

    [Fact]
    public void Summarize_WindowBoundaries_InclusiveAtTheCutoff()
    {
        var events = new[]
        {
            // 恰好等于 7 天边界 → 计入近 7 天（也落在近 30 天内）；恰好等于 30 天边界 → 只计入近 30 天；
            // 比 30 天边界早一秒 → 两个窗口都不计入（统计只覆盖传入尾部里的窗口内事件）。
            Entry("optimize-anticheat", OperationStatus.Succeeded, OptimizationEventStatistics.SevenDays),
            Entry("optimize-anticheat", OperationStatus.Succeeded, OptimizationEventStatistics.ThirtyDays),
            Entry("optimize-anticheat", OperationStatus.Succeeded, OptimizationEventStatistics.ThirtyDays.Add(TimeSpan.FromSeconds(1))),
        };

        var summary = OptimizationEventStatistics.Summarize(events, Now);

        Assert.Equal(1, summary.Last7Days.Events);
        Assert.Equal(2, summary.Last30Days.Events);
    }

    [Fact]
    public void Summarize_CountsStatusesByCommand_InFirstAppearanceOrder()
    {
        var events = new[]
        {
            // 枚举失败与失败同口径计入失败（ERR-02）；跳过单独计；命令按首次出现顺序排列。
            Entry("optimize-game-affinity", OperationStatus.Succeeded, TimeSpan.FromHours(1)),
            Entry("optimize-anticheat", OperationStatus.Failed, TimeSpan.FromHours(2)),
            Entry("optimize-anticheat", OperationStatus.EnumerationFailed, TimeSpan.FromHours(3)),
            Entry("optimize-anticheat", OperationStatus.Skipped, TimeSpan.FromHours(4)),
            Entry("optimize-anticheat", OperationStatus.Succeeded, TimeSpan.FromHours(5)),
            Entry("restore-power-plan", OperationStatus.Succeeded, TimeSpan.FromHours(6)),
        };

        var summary = OptimizationEventStatistics.Summarize(events, Now);

        Assert.Equal(6, summary.Last7Days.Events);
        Assert.Equal(3, summary.Last7Days.Succeeded);
        Assert.Equal(1, summary.Last7Days.Skipped);
        Assert.Equal(2, summary.Last7Days.Failed);
        Assert.Equal(
            [
                new OptimizationEventCommandStats("optimize-game-affinity", 1, 1, 0, 0),
                new OptimizationEventCommandStats("optimize-anticheat", 4, 1, 1, 2),
                new OptimizationEventCommandStats("restore-power-plan", 1, 1, 0, 0),
            ],
            summary.Last7Days.Commands);
    }

    [Fact]
    public void Summarize_LastSession_IsTheNewestSegmentOfTheSharedGrouping()
    {
        // 同一空闲窗口内的两条（较早）+ 超过窗口、更接近当前的一条：最近一次会话取分组的最新段
        // （复用 FEAT-09 分组；"beforeNow"越大事件越早）。
        var events = new[]
        {
            Entry("optimize-anticheat", OperationStatus.Succeeded, TimeSpan.FromHours(5).Add(TimeSpan.FromSeconds(200))),
            Entry("optimize-game-affinity", OperationStatus.Succeeded, TimeSpan.FromHours(5).Add(TimeSpan.FromSeconds(170))),
            // 距上一条 170 秒 > 空闲窗口 → 切开新会话；"最近一次"是这个更接近当前的新会话。
            Entry("optimize-anticheat", OperationStatus.Succeeded, TimeSpan.FromHours(5)),
        };

        var summary = OptimizationEventStatistics.Summarize(events, Now);

        Assert.NotNull(summary.LastSession);
        Assert.Equal(events[2].Timestamp, summary.LastSession.StartedAt);
        Assert.Equal(events[2].Timestamp, summary.LastSession.EndedAt);
        Assert.Equal(
            [events[2].Timestamp],
            summary.LastSession.Events.Select(entry => entry.Timestamp).ToList());
        // 最近一次会话不受窗口过滤：三条都在近 7 天内，但会话取的是"分组的最新段"这一事实本身。
        Assert.Equal(3, summary.Last7Days.Events);
    }

    [Fact]
    public void Summarize_UnsortedInput_SameCountsAsSortedInput()
    {
        // 文件尾部读出的顺序可能因并发写者与时间顺序交错；计数与会话内容不得依赖输入顺序。
        // 命令分列的"首次出现顺序"按输入顺序（呈现选择，已在分列用例锁定），这里按命令名归一后比较。
        var newestToOldest = new[]
        {
            Entry("optimize-anticheat", OperationStatus.Succeeded, TimeSpan.FromHours(1)),
            Entry("optimize-anticheat", OperationStatus.Succeeded, TimeSpan.FromHours(2)),
            Entry("optimize-game-affinity", OperationStatus.Skipped, TimeSpan.FromHours(3)),
        };

        var summary = OptimizationEventStatistics.Summarize(newestToOldest.Reverse().ToArray(), Now);
        var sorted = OptimizationEventStatistics.Summarize(newestToOldest, Now);

        Assert.Equal(sorted.Last7Days.Events, summary.Last7Days.Events);
        Assert.Equal(sorted.Last7Days.Succeeded, summary.Last7Days.Succeeded);
        Assert.Equal(sorted.Last7Days.Skipped, summary.Last7Days.Skipped);
        Assert.Equal(sorted.Last7Days.Failed, summary.Last7Days.Failed);
        Assert.Equal(
            sorted.Last7Days.Commands.OrderBy(command => command.Operation, StringComparer.Ordinal).ToList(),
            summary.Last7Days.Commands.OrderBy(command => command.Operation, StringComparer.Ordinal).ToList());
        Assert.Equal(sorted.Last30Days.Events, summary.Last30Days.Events);
        Assert.Equal(sorted.LastSession!.StartedAt, summary.LastSession!.StartedAt);
        Assert.Equal(sorted.LastSession.Events.Count(), summary.LastSession.Events.Count());
    }
}
