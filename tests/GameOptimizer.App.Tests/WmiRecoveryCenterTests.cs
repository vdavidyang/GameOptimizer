using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// FEAT-38：恢复中心只读证据、配置门禁、逐项修复 / 暂停以及 WMI-04 恢复结局。
/// 所有系统端口均由 AppTestHarness 内存替身提供，不触碰真实 WMI。
/// </summary>
public sealed class WmiRecoveryCenterTests
{
    [Fact]
    public void Inspect_ReportsAllFourAbsentWithoutWriting()
    {
        using var harness = new AppTestHarness();

        var report = harness.Recovery.Inspect();

        Assert.Equal(SettingsLoadOutcome.Ok, report.SettingsOutcome);
        Assert.Equal(4, report.Subscriptions.Count);
        Assert.All(report.Subscriptions, item =>
        {
            Assert.Equal(WmiSubscriptionCompleteness.Absent, item.ClassifiedCompleteness);
            Assert.True(item.IsExpectedToBeEnabled);
        });
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
    }

    [Fact]
    public void Inspect_PreservesStagingAndDanglingBindingEvidence()
    {
        using var harness = new AppTestHarness();
        harness.RecoveryInspector.Evidence = new WmiRecoveryEvidence(
            true,
            [new WmiRecoveryResidue("filter", "GameProcessCreated.staging")],
            [new WmiDanglingBinding("__EventFilter.Name=\"missing\"", "missing-consumer")]);

        var report = harness.Recovery.Inspect();

        Assert.Single(report.Evidence.StagingObjects);
        Assert.Equal("GameProcessCreated.staging", report.Evidence.StagingObjects[0].Name);
        Assert.Single(report.Evidence.DanglingBindings);
        Assert.Equal(1, harness.RecoveryInspector.Calls);
    }

    [Fact]
    public void Inspect_WmiQueryFailureClassifiesAllSubscriptionStatesAsUnknown()
    {
        using var harness = new AppTestHarness();
        harness.WmiManager.InspectError = "WinMgmt 不可用";

        var report = harness.Recovery.Inspect();

        Assert.All(report.Subscriptions, item =>
            Assert.Equal(WmiSubscriptionCompleteness.Unknown, item.ClassifiedCompleteness));
        Assert.All(report.Subscriptions, item => Assert.False(item.ContentMatchesCurrentConfiguration));
    }

    [Fact]
    public void Inspect_WorkerEventReadFailureIsStructuredAndVisible()
    {
        using var harness = new AppTestHarness();
        harness.Events.FailWith = new IOException("事件文件不可读");

        var report = harness.Recovery.Inspect();

        Assert.False(report.WorkerCallbacksQuerySucceeded);
        Assert.Empty(report.WorkerCallbacks);
        Assert.Contains("事件文件不可读", report.WorkerCallbacksError);
    }

    [Fact]
    public void Rebuild_RepairsPartialAndForeignSubscriptionsWithStructuredResults()
    {
        using var harness = new AppTestHarness();
        harness.WmiManager.Seed(
            KnownIdentifiers.AntiCheatWmiFilterName,
            KnownIdentifiers.AntiCheatWmiConsumerName,
            filterExists: true,
            consumerExists: false,
            bindingExists: false,
            query: string.Empty,
            commandLine: string.Empty);
        harness.WmiManager.Seed(new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
            FilterQuery = "SELECT * FROM __InstanceCreationEvent",
            ConsumerCommandLine = "foreign-worker.exe",
        });

        var before = harness.Recovery.Inspect();
        Assert.Equal(WmiSubscriptionCompleteness.Partial, before.Subscriptions.Single(item => item.Kind == WmiSubscriptionKind.AntiCheat).ClassifiedCompleteness);
        Assert.Equal(WmiSubscriptionCompleteness.Foreign, before.Subscriptions.Single(item => item.Kind == WmiSubscriptionKind.GameAffinity).ClassifiedCompleteness);

        var result = harness.Recovery.Rebuild();

        Assert.True(result.Succeeded);
        Assert.Equal(2, harness.WmiManager.CreateCalls.Count);
        Assert.Contains(result.Items, item => item.Kind == WmiSubscriptionKind.AntiCheat && item.ChangedSystem);
        Assert.Contains(result.Items, item => item.Kind == WmiSubscriptionKind.GameAffinity && item.ChangedSystem);
        Assert.All(result.Items, item => Assert.Equal(WmiSubscriptionRestoreOutcome.NotAttempted, item.RestoreOutcome));
    }

    [Fact]
    public void Rebuild_CorruptConfigurationIsFailClosedForAllSubscriptions()
    {
        using var harness = new AppTestHarness();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "games.json 缺少 antiCheat 段";
        harness.WmiManager.Seed(
            KnownIdentifiers.AntiCheatWmiFilterName,
            KnownIdentifiers.AntiCheatWmiConsumerName,
            filterExists: true,
            consumerExists: false,
            bindingExists: false,
            query: string.Empty,
            commandLine: string.Empty);

        var result = harness.Recovery.Rebuild();

        Assert.False(result.Succeeded);
        Assert.Equal(4, result.Items.Count);
        Assert.All(result.Items, item =>
        {
            Assert.False(item.ChangedSystem);
            Assert.Contains("配置不可作为系统写入依据", item.Error);
        });
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
    }

    [Fact]
    public void PauseAll_RemovesEverySubscriptionAndRechecksAbsence()
    {
        using var harness = new AppTestHarness();
        foreach (var (filter, consumer) in SubscriptionNames())
        {
            harness.WmiManager.Seed(filter, consumer, true, true, true, "query", "command");
        }

        var result = harness.Recovery.PauseAll();

        Assert.True(result.Succeeded);
        Assert.Equal(4, harness.WmiManager.RemoveCalls.Count);
        Assert.NotNull(result.Verification);
        Assert.All(result.Verification!.Subscriptions, item =>
            Assert.Equal(WmiSubscriptionCompleteness.Absent, item.ClassifiedCompleteness));
    }

    [Fact]
    public void Rebuild_PreservesWmiRestoreOutcomeWhenCreateFails()
    {
        using var harness = new AppTestHarness();
        harness.WmiManager.Seed(
            KnownIdentifiers.AntiCheatWmiFilterName,
            KnownIdentifiers.AntiCheatWmiConsumerName,
            filterExists: true,
            consumerExists: false,
            bindingExists: false,
            query: string.Empty,
            commandLine: string.Empty);
        harness.WmiManager.CreateError = "锁被占用";
        harness.WmiManager.CreateRestoreOutcome = WmiSubscriptionRestoreOutcome.RestoreFailed;
        harness.WmiManager.CreateReasonCode = WmiSubscriptionFailureReason.SystemLockUnavailable;

        var result = harness.Recovery.Rebuild();
        var antiCheat = result.Items.Single(item => item.Kind == WmiSubscriptionKind.AntiCheat);

        Assert.False(result.Succeeded);
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, antiCheat.RestoreOutcome);
        Assert.Equal(WmiSubscriptionFailureReason.SystemLockUnavailable, antiCheat.ReasonCode);
        Assert.Equal(WmiRecoveryItemOutcomeCode.Failed, antiCheat.OutcomeCode);
        Assert.True(result.HasRestoreUncertainty);
    }

    private static IReadOnlyList<(string Filter, string Consumer)> SubscriptionNames() =>
    [
        (KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        (KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        (KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
        (KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
    ];
}
