using System.Collections.Concurrent;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Windows.IO;
using GameOptimizer.Worker.Tests.TestInfrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.Worker.Tests;

public sealed class OptimizationTimelineTests
{
    // MAINT-19：数据目录按进程唯一（原实现直接用 GetTempPath()，会与其他进程 / 测试共享）。
    private static readonly string DataDirectory =
        Path.Combine(Path.GetTempPath(), "GameOptimizerWorkerTimelineTests", Guid.NewGuid().ToString("N"));

    private static CommandRouter Router(FakeWorkerUseCases cases, IOptimizationEventLog events) =>
        new(NullLogger.Instance, new ProgramDataLocations(DataDirectory), cases, events);

    [Fact]
    public async Task InterleavedCallbacksForSamePid_HaveSeparateIdsAndKeepTheirActions()
    {
        using var barrier = new Barrier(2);
        var events = new InterleavedLog(barrier);
        var result = FakeWorkerUseCases.OptimizationCompleted(new ProcessOptimizationResult("game", 123, OperationStatus.Succeeded)
        {
            Actions =
            [
                new(OperationStatus.Succeeded, new() { Action = OptimizationAction.Priority, Reason = OptimizationReason.Applied, DurationMs = 1 }),
                new(OperationStatus.Succeeded, new() { Action = OptimizationAction.Affinity, Reason = OptimizationReason.Applied, DurationMs = 2 }),
            ],
        });
        var tasks = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            Router(new() { AntiCheatResult = result }, events).Run(["optimize-anticheat"])));

        Assert.All(await Task.WhenAll(tasks), exit => Assert.Equal(0, exit));

        var rows = events.Rows.ToArray();
        Assert.Equal(4, rows.Length);
        Assert.NotEqual(rows[0].CorrelationId, rows[1].CorrelationId);
        Assert.All(rows.GroupBy(row => row.CorrelationId), group =>
        {
            Assert.NotNull(group.Key);
            Assert.Equal([OptimizationAction.Priority, OptimizationAction.Affinity], group.Select(row => row.Explanation!.Action));
        });
    }

    [Theory]
    [InlineData("restore-power-plan", GameExitPowerPlanOutcome.Restored, OptimizationReason.Applied)]
    [InlineData("restore-power-plan", GameExitPowerPlanOutcome.RestoredBalanced, OptimizationReason.BalancedFallback)]
    [InlineData("restore-power-plan", GameExitPowerPlanOutcome.SkippedGameStillRunning, OptimizationReason.GameStillRunning)]
    [InlineData("restore-power-plan", GameExitPowerPlanOutcome.SkippedPlanNotActive, OptimizationReason.PlanNotActive)]
    [InlineData("restore-power-plan", GameExitPowerPlanOutcome.SkippedNoConfiguredGames, OptimizationReason.NoEligibleTargets)]
    public void Restore_UsesStructuredDecision(string command, GameExitPowerPlanOutcome outcome, OptimizationReason reason)
    {
        var events = new FakeOptimizationEventLog();
        var cases = new FakeWorkerUseCases { RestorePowerPlanResult = new(outcome, "arbitrary localized text") };
        Assert.Equal(0, Router(cases, events).Run([command]));
        var row = Assert.Single(events.Appended);
        Assert.Equal(reason, row.Explanation?.Reason);
        Assert.Equal(OptimizationAction.RestorePowerPlan, row.Explanation?.Action);
        Assert.NotNull(row.Explanation?.DurationMs);
    }

    [Theory]
    [InlineData(GameLaunchPowerPlanOutcome.Activated, OptimizationReason.Applied, 0)]
    [InlineData(GameLaunchPowerPlanOutcome.SkippedPlanMissing, OptimizationReason.PlanMissing, 0)]
    [InlineData(GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive, OptimizationReason.AlreadyTarget, 0)]
    [InlineData(GameLaunchPowerPlanOutcome.Failed, OptimizationReason.ReadFailed, 1)]
    public void Activation_UsesDecisionWithoutChangingExitCode(GameLaunchPowerPlanOutcome outcome, OptimizationReason reason, int exit)
    {
        var events = new FakeOptimizationEventLog();
        var cases = new FakeWorkerUseCases
        {
            ActivatePowerPlanResult = new(outcome, "arbitrary text") { FailureReason = outcome == GameLaunchPowerPlanOutcome.Failed ? reason : null },
        };
        Assert.Equal(exit, Router(cases, events).Run(["activate-power-plan"]));
        Assert.Equal(reason, Assert.Single(events.Appended).Explanation?.Reason);
    }

    [Fact]
    public void ThrowingDiagnosticWriter_DoesNotChangeCallbackExitOrRepeatOptimization()
    {
        var cases = new FakeWorkerUseCases { AntiCheatResult = FakeWorkerUseCases.OptimizationCompleted(FakeWorkerUseCases.Item("game", OperationStatus.Succeeded)) };
        Assert.Equal(0, Router(cases, new ThrowingLog()).Run(["optimize-anticheat"]));
        Assert.Equal([nameof(FakeWorkerUseCases.LoadSettings), nameof(FakeWorkerUseCases.OptimizeAntiCheat)], cases.Calls);
    }

    private sealed class ThrowingLog : IOptimizationEventLog
    {
        public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events) => throw new IOException("disk failure");
        public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount) => [];
    }

    private sealed class InterleavedLog(Barrier barrier) : IOptimizationEventLog
    {
        public ConcurrentQueue<OptimizationEvent> Rows { get; } = new();
        public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
        {
            Rows.Enqueue(events[0]);
            Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(10)));
            Rows.Enqueue(events[1]);
            return OptimizationEventAppendResult.Ok;
        }
        public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount) => Rows.ToList();
    }
}
