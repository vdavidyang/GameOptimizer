using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Updates;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class OperationOutcomeTests
{
    [Fact]
    public void MapsSuccessDegradationFailureUnavailableAndSkip()
    {
        var succeeded = new BatchOperationResult([OperationItemResult.Success("game.exe")]).ToOutcome();
        var degraded = new BatchOperationResult(
        [
            OperationItemResult.Success("game.exe"),
            OperationItemResult.Failure("other.exe", "access denied"),
        ]).ToOutcome();
        var failed = WmiOperationResult.Fail("replace failed").ToOutcome();
        var unavailable = OperationStatus.EnumerationFailed.ToOutcome();
        var skipped = WmiSubscriptionEnableResult.DisableRequired("no targets").ToOutcome();
        var notOwned = PriorityRemovalResult.NotOwned.ToOutcome();
        var partialOneClick = new OneClickResult(
        [
            new OneClickStepResult("first", "first", OperationStatus.Succeeded),
            new OneClickStepResult("second", "second", OperationStatus.Failed),
        ]).ToOutcome();

        Assert.Equal(OperationOutcomeStatus.Succeeded, succeeded.Status);
        Assert.Equal(OperationOutcomeStatus.Degraded, degraded.Status);
        Assert.Equal(OperationOutcomeStatus.Failed, failed.Status);
        Assert.Equal(OperationOutcomeStatus.Unavailable, unavailable.Status);
        Assert.Equal(OperationOutcomeStatus.Skipped, skipped.Status);
        Assert.Equal(OperationOutcomeStatus.Skipped, notOwned.Status);
        Assert.Equal(OperationOutcomeStatus.Degraded, partialOneClick.Status);
    }

    [Fact]
    public void WarningsAndUnverifiableRestoreAreNotReportedAsPlainSuccess()
    {
        var plan = PowerPlanOperationResult.Ok("plan created", warnings: ["one setting was unavailable"]);
        var wmi = WmiOperationResult.Ok with
        {
            Warnings = [new WmiStagingCleanupWarning(
                WmiStagingCleanupPart.Filter, "temporary-filter", "delete", "access denied", true)],
        };
        var restoreUnknown = WmiOperationResult.Fail(
            "replacement failed", WmiSubscriptionRestoreOutcome.RestoreFailed);

        Assert.Equal(OperationOutcomeStatus.Degraded, plan.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Degraded, wmi.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Unavailable, restoreUnknown.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.RestoredBalanced, "balanced fallback").ToOutcome().Status);
    }

    [Fact]
    public void UnknownAndUnverifiableOutcomesAreUnavailable()
    {
        var acl = new DataDirectoryRepairResult(
            true, false, false, false, [], [], new DataDirectoryAclStatus { QuerySucceeded = false }, null);
        var oneClick = new OneClickResult(
        [
            new OneClickStepResult("enumeration", "enumeration", OperationStatus.EnumerationFailed),
        ]);

        Assert.Equal(OperationOutcomeStatus.Unavailable, acl.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Unavailable, oneClick.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new GameExitPowerPlanResult((GameExitPowerPlanOutcome)999, "unknown").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new GameLaunchPowerPlanResult((GameLaunchPowerPlanOutcome)999, "unknown").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new WmiSubscriptionRefreshResult((WmiSubscriptionRefreshOutcome)999).ToOutcome().Status);
    }

    [Fact]
    public void SnapshotPreviewAndBrokerBaselineFailureKeepTheirStructuredMeaning()
    {
        var preview = new StateSnapshotRestoreOutcome(true, null, new StateRestoreResult
        {
            DryRun = true,
            Items = [StateRestoreItemResult.Planned("games.json")],
        });
        var broker = new BrokerResponse(
            BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied)
        {
            Baseline = BaselineSnapshotEnsureResult.FailedResult("snapshot write failed"),
        };

        Assert.Equal(OperationOutcomeStatus.Succeeded, preview.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Degraded, broker.ToOutcome().Status);
    }

    [Theory]
    [InlineData("ok", OperationOutcomeStatus.Succeeded)]
    [InlineData("partial", OperationOutcomeStatus.Degraded)]
    [InlineData("unavailable", OperationOutcomeStatus.Unavailable)]
    [InlineData("skipped", OperationOutcomeStatus.Skipped)]
    [InlineData("failed", OperationOutcomeStatus.Failed)]
    public void JsonOutcomeCodeMapsToStableStatus(string outcomeCode, OperationOutcomeStatus expected) =>
        Assert.Equal(expected, OperationOutcomeExtensions.FromJsonOutcomeCode(outcomeCode));

    [Fact]
    public void BasicOperationResultsMapEverySimpleStatus()
    {
        Assert.Equal(OperationOutcomeStatus.Succeeded, OperationStatus.Succeeded.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Skipped, OperationStatus.Skipped.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Failed, OperationStatus.Failed.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Unavailable, OperationStatus.EnumerationFailed.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Succeeded, PriorityRemovalResult.Removed.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Failed, PriorityRemovalResult.Fail("failed").ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Succeeded, OperationResult.Ok.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Failed, OperationResult.Fail("failed").ToOutcome().Status);

        Assert.Equal(OperationOutcomeStatus.Skipped, new BatchOperationResult([]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new BatchOperationResult([OperationItemResult.Skipped("game.exe")]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new BatchOperationResult([OperationItemResult.Failure("game.exe", "failed")]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new BatchOperationResult([new OperationItemResult("game.exe", OperationStatus.EnumerationFailed)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new BatchOperationResult([
                OperationItemResult.Skipped("first.exe"),
                OperationItemResult.Failure("second.exe", "failed"),
            ]).ToOutcome().Status);
    }

    [Fact]
    public void RuntimeOptimizationOutcomesReflectApplicationCoverage()
    {
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new RuntimeOptimizationResult(false, "unsupported", []).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new RuntimeOptimizationResult(true, null, []).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new RuntimeOptimizationResult(true, null, [
                new ProcessOptimizationResult("game.exe", 1, OperationStatus.Succeeded),
            ]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new RuntimeOptimizationResult(true, null, [
                new ProcessOptimizationResult("game.exe", 1, OperationStatus.Skipped),
            ]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new RuntimeOptimizationResult(true, null, [
                new ProcessOptimizationResult("game.exe", 1, OperationStatus.Failed),
            ]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new RuntimeOptimizationResult(true, null, [
                new ProcessOptimizationResult("game.exe", 1, OperationStatus.EnumerationFailed),
            ]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new RuntimeOptimizationResult(true, null, [
                new ProcessOptimizationResult("game.exe", 1, OperationStatus.Succeeded),
                new ProcessOptimizationResult("other.exe", 2, OperationStatus.Failed),
            ]).ToOutcome().Status);
    }

    [Fact]
    public void WmiResultFamiliesMapWarningsFailuresAndUnknownFacts()
    {
        var warning = new WmiStagingCleanupWarning(
            WmiStagingCleanupPart.Filter, "temporary-filter", "delete", "access denied", true);
        var unavailableReasons = new[]
        {
            WmiSubscriptionFailureReason.SnapshotReadFailed,
            WmiSubscriptionFailureReason.VerificationReadFailed,
            WmiSubscriptionFailureReason.SubscriptionStateQueryFailed,
        };
        var unverifiableRestores = new[]
        {
            WmiSubscriptionRestoreOutcome.RestoreFailed,
            WmiSubscriptionRestoreOutcome.VerifyMismatch,
        };

        Assert.Equal(OperationOutcomeStatus.Succeeded, WmiOperationResult.Ok.ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Failed, WmiOperationResult.Fail("failed").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            (WmiOperationResult.Ok with { Warnings = [warning] }).ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Succeeded, WmiSubscriptionEnableResult.Success().ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Skipped, WmiSubscriptionEnableResult.DisableRequired("empty").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            (WmiSubscriptionEnableResult.Success() with { Warnings = [warning] }).ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Skipped, WmiSubscriptionRefreshResult.Unchanged("same").ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Skipped, WmiSubscriptionRefreshResult.ForeignReported("foreign").ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Failed, WmiSubscriptionRefreshResult.Fail("failed").ToOutcome().Status);

        foreach (var reason in unavailableReasons)
        {
            Assert.Equal(OperationOutcomeStatus.Unavailable, WmiOperationResult.Fail("unknown", reason).ToOutcome().Status);
            Assert.Equal(OperationOutcomeStatus.Unavailable, WmiSubscriptionEnableResult.Fail("unknown", reason).ToOutcome().Status);
            Assert.Equal(OperationOutcomeStatus.Unavailable, WmiSubscriptionRefreshResult.Fail("unknown", reason).ToOutcome().Status);
        }

        foreach (var restore in unverifiableRestores)
        {
            Assert.Equal(OperationOutcomeStatus.Unavailable, WmiOperationResult.Fail("unknown", restore).ToOutcome().Status);
            Assert.Equal(OperationOutcomeStatus.Unavailable, WmiSubscriptionEnableResult.Fail("unknown", restore).ToOutcome().Status);
            Assert.Equal(OperationOutcomeStatus.Unavailable, WmiSubscriptionRefreshResult.Fail("unknown", restore).ToOutcome().Status);
        }

        Assert.Equal(OperationOutcomeStatus.Succeeded, WmiSubscriptionRefreshResult.Repaired("repaired").ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Succeeded, WmiSubscriptionRefreshResult.Rebuilt("rebuilt").ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Succeeded, WmiSubscriptionRefreshResult.Disabled("disabled").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            (WmiSubscriptionRefreshResult.Disabled("disabled") with { Warnings = [warning] }).ToOutcome().Status);
    }

    [Fact]
    public void PowerPlanOutcomesKeepFallbackAndUnavailableStatesDistinct()
    {
        Assert.Equal(OperationOutcomeStatus.Succeeded, PowerPlanOperationResult.Ok("created").ToOutcome().Status);
        Assert.Equal(OperationOutcomeStatus.Failed, PowerPlanOperationResult.Fail("failed").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            PowerPlanOperationResult.Ok("created", warnings: ["setting unavailable"]).ToOutcome().Status);

        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.Failed, "read failed")
            { FailureReason = OptimizationReason.ReadFailed }.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.Failed, "enumeration failed")
            { FailureReason = OptimizationReason.EnumerationFailed }.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.Failed, "write failed")
            { FailureReason = OptimizationReason.WriteFailed }.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.SkippedGameStillRunning, "running").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.SkippedPlanNotActive, "inactive").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.SkippedNoConfiguredGames, "empty").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.Restored, "restored").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new GameExitPowerPlanResult(GameExitPowerPlanOutcome.Restored, "restored", Warnings: ["warning"]).ToOutcome().Status);

        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new GameLaunchPowerPlanResult(GameLaunchPowerPlanOutcome.Failed, "read failed")
            { FailureReason = OptimizationReason.ReadFailed }.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new GameLaunchPowerPlanResult(GameLaunchPowerPlanOutcome.Failed, "activation failed")
            { FailureReason = OptimizationReason.WriteFailed }.ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new GameLaunchPowerPlanResult(GameLaunchPowerPlanOutcome.SkippedPlanMissing, "missing").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new GameLaunchPowerPlanResult(GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive, "active").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new GameLaunchPowerPlanResult(GameLaunchPowerPlanOutcome.Activated, "activated").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new GameLaunchPowerPlanResult(GameLaunchPowerPlanOutcome.Activated, "activated", Warnings: ["warning"]).ToOutcome().Status);
    }

    [Fact]
    public void CleanupAndRepairResultsDistinguishPartialFailure()
    {
        var kind = SystemChangeKind.RepairDataDirectoryAcl;
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new UninstallResult(true, [new UninstallStepResult("remove", true)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new UninstallResult(false, [
                new UninstallStepResult("remove", true),
                new UninstallStepResult("verify", false),
            ]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new UninstallResult(false, [new UninstallStepResult("remove", false)]).ToOutcome().Status);

        Assert.Equal(OperationOutcomeStatus.Skipped, new SystemRepairExecutionResult([]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new SystemRepairExecutionResult([SystemRepairItemResult.Success("acl", kind)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new SystemRepairExecutionResult([
                SystemRepairItemResult.Success("acl", kind),
                SystemRepairItemResult.Fail("wmi", SystemChangeKind.RepairAntiCheatSubscription, "failed"),
            ]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new SystemRepairExecutionResult([SystemRepairItemResult.Fail(
                "wmi", SystemChangeKind.RepairAntiCheatSubscription, "unknown",
                reasonCode: WmiSubscriptionFailureReason.SubscriptionStateQueryFailed)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new SystemRepairExecutionResult([SystemRepairItemResult.Fail(
                "wmi", SystemChangeKind.RepairAntiCheatSubscription, "failed",
                reasonCode: WmiSubscriptionFailureReason.ReplacementFailed)]).ToOutcome().Status);
    }

    [Fact]
    public void OneClickAclSnapshotAndBrokerOutcomesKeepFailureSemantics()
    {
        Assert.Equal(OperationOutcomeStatus.Skipped, new OneClickResult([]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new OneClickResult([new OneClickStepResult("step", "step", OperationStatus.Succeeded)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new OneClickResult([new OneClickStepResult("step", "step", OperationStatus.Skipped)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new OneClickResult([new OneClickStepResult("step", "step", OperationStatus.Failed)]).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new OneClickResult([
                new OneClickStepResult("first", "first", OperationStatus.EnumerationFailed),
                new OneClickStepResult("second", "second", OperationStatus.Failed),
            ]).ToOutcome().Status);

        var hardenedAcl = new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        };
        Assert.Equal(OperationOutcomeStatus.Failed, DataDirectoryRepairResult.Fail("failed").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new DataDirectoryRepairResult(true, false, false, false, [], [], null, null).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new DataDirectoryRepairResult(true, false, false, false, [], [], hardenedAcl with { UsersReadOnly = false }, null).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new DataDirectoryRepairResult(true, false, false, false, [], ["warning"], hardenedAcl, null).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new DataDirectoryRepairResult(true, false, false, false, [], [], hardenedAcl, null).ToOutcome().Status);

        Assert.Equal(OperationOutcomeStatus.Unavailable, StateSnapshotRestoreOutcome.LoadFailed("bad file").ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new StateSnapshotRestoreOutcome(true, null, null).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new StateSnapshotRestoreOutcome(true, null, new StateRestoreResult()).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Skipped,
            new StateSnapshotRestoreOutcome(true, null, new StateRestoreResult
            { Items = [StateRestoreItemResult.Skipped("games.json")] }).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new StateSnapshotRestoreOutcome(true, null, new StateRestoreResult
            { Items = [StateRestoreItemResult.Executed("games.json")] }).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new StateSnapshotRestoreOutcome(true, null, new StateRestoreResult
            { Items = [StateRestoreItemResult.Fail("games.json", "failed")] }).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Degraded,
            new StateSnapshotRestoreOutcome(true, null, new StateRestoreResult
            { Items = [StateRestoreItemResult.Executed("games.json"), StateRestoreItemResult.Fail("wmi", "failed")] }).ToOutcome().Status);

        Assert.Equal(
            OperationOutcomeStatus.Succeeded,
            new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Applied).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Unavailable,
            new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Unavailable).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.InvalidRequest).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.ReplayRejected).ToOutcome().Status);
        Assert.Equal(
            OperationOutcomeStatus.Failed,
            new BrokerResponse(BrokerProtocol.CurrentVersion, Guid.NewGuid(), BrokerOutcomeCode.Failed).ToOutcome().Status);
    }

    [Fact]
    public void OutcomeCarriesStableCodeAndParametersSeparatelyFromDisplayText()
    {
        var outcome = new OperationOutcome(OperationOutcomeStatus.Degraded, "some-items-failed")
        {
            Parameters = new Dictionary<string, string?> { ["failedCount"] = "2" },
        };

        Assert.Equal("partial", outcome.OutcomeCode);
        Assert.Equal("some-items-failed", outcome.ReasonCode);
        Assert.Equal("2", outcome.Parameters["failedCount"]);
    }

    [Fact]
    public void ExplicitUpdateReasonCodeDoesNotExposeDisplayText()
    {
        var result = new ExplicitUpdateResult(
            ExplicitUpdateOutcome.SignatureInvalid,
            "签名无效",
            Error: "provider-specific error text");

        Assert.Equal("signature-invalid", result.ReasonCode);
        Assert.Equal("provider-specific error text", result.Parameters["error"]);
    }
}
