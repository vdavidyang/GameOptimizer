using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Operations;

/// <summary>跨系统操作统一使用的结局严重度。它与人类可读消息和旧布尔字段并行存在。</summary>
public enum OperationOutcomeStatus
{
    Succeeded,
    Degraded,
    Failed,
    Unavailable,
    Skipped,
}

/// <summary>Stable machine values shared by App, Worker JSON and logs.</summary>
public static class OperationOutcomeCodes
{
    public const string Succeeded = "ok";
    public const string Degraded = "partial";
    public const string Failed = "failed";
    public const string Unavailable = "unavailable";
    public const string Skipped = "skipped";
}

public sealed record OperationOutcome(OperationOutcomeStatus Status, string? ReasonCode = null)
{
    /// <summary>Stable code for automation. Display text must be produced by the App resource layer.</summary>
    public string OutcomeCode => Status switch
    {
        OperationOutcomeStatus.Succeeded => OperationOutcomeCodes.Succeeded,
        OperationOutcomeStatus.Degraded => OperationOutcomeCodes.Degraded,
        OperationOutcomeStatus.Unavailable => OperationOutcomeCodes.Unavailable,
        OperationOutcomeStatus.Skipped => OperationOutcomeCodes.Skipped,
        _ => OperationOutcomeCodes.Failed,
    };

    /// <summary>Structured parameters for machine consumers. Human-readable messages stay outside Core.</summary>
    public IReadOnlyDictionary<string, string?> Parameters { get; init; } =
        new Dictionary<string, string?>(StringComparer.Ordinal);
}

public static class OperationOutcomeExtensions
{
    public static OperationOutcome ToOutcome(this OperationStatus status) => status switch
    {
        OperationStatus.Succeeded => new(OperationOutcomeStatus.Succeeded),
        OperationStatus.Skipped => new(OperationOutcomeStatus.Skipped),
        OperationStatus.EnumerationFailed => new(OperationOutcomeStatus.Unavailable, "enumeration-failed"),
        _ => new(OperationOutcomeStatus.Failed),
    };

    public static OperationOutcome ToOutcome(this PriorityRemovalResult result) => result.Status switch
    {
        PriorityRemovalStatus.Removed => new(OperationOutcomeStatus.Succeeded),
        PriorityRemovalStatus.NotOwned => new(OperationOutcomeStatus.Skipped, "not-owned"),
        _ => new(OperationOutcomeStatus.Failed, "ifeo-removal-failed"),
    };

    public static OperationOutcome ToOutcome(this OperationResult result) => result.Succeeded
        ? new(OperationOutcomeStatus.Succeeded)
        : new(OperationOutcomeStatus.Failed, "operation-failed");

    public static OperationOutcome ToOutcome(this BatchOperationResult result)
    {
        if (result.Items.Count == 0)
        {
            return new(OperationOutcomeStatus.Skipped, "no-items");
        }

        if (!result.HasFailures)
        {
            return result.SucceededCount > 0
                ? new(OperationOutcomeStatus.Succeeded)
                : new(OperationOutcomeStatus.Skipped);
        }

        if (result.SucceededCount > 0 || result.SkippedCount > 0)
        {
            return new(OperationOutcomeStatus.Degraded, "some-items-failed");
        }

        return result.EnumerationFailedCount > 0
            ? new(OperationOutcomeStatus.Unavailable, "process-enumeration-failed")
            : new(OperationOutcomeStatus.Failed, "all-items-failed");
    }

    public static OperationOutcome ToOutcome(this RuntimeOptimizationResult result)
    {
        if (!result.EnvironmentSupported)
        {
            return new(OperationOutcomeStatus.Unavailable, "environment-unsupported");
        }

        var failures = result.Items.Count(item => item.Status.IsFailure());
        if (failures == 0)
        {
            return result.AppliedCount > 0
                ? new(OperationOutcomeStatus.Succeeded)
                : new(OperationOutcomeStatus.Skipped);
        }

        if (result.AppliedCount > 0)
        {
            return new(OperationOutcomeStatus.Degraded, "some-processes-failed");
        }

        return result.Items.Any(item => item.Status == OperationStatus.EnumerationFailed)
            ? new(OperationOutcomeStatus.Unavailable, "process-enumeration-failed")
            : new(OperationOutcomeStatus.Failed, "processes-failed");
    }

    public static OperationOutcome ToOutcome(this WmiOperationResult result)
    {
        if (!result.Succeeded)
        {
            return result.RestoreOutcome is WmiSubscriptionRestoreOutcome.RestoreFailed
                    or WmiSubscriptionRestoreOutcome.VerifyMismatch
                || result.ReasonCode is WmiSubscriptionFailureReason.SnapshotReadFailed
                    or WmiSubscriptionFailureReason.VerificationReadFailed
                    or WmiSubscriptionFailureReason.SubscriptionStateQueryFailed
                ? new(OperationOutcomeStatus.Unavailable, result.ReasonCode?.ToString() ?? result.RestoreOutcome.ToString())
                : new(OperationOutcomeStatus.Failed, result.ReasonCode?.ToString());
        }

        return result.Warnings.Count > 0
            ? new(OperationOutcomeStatus.Degraded, "staging-cleanup-warning")
            : new(OperationOutcomeStatus.Succeeded);
    }

    public static OperationOutcome ToOutcome(this WmiSubscriptionEnableResult result) => result.Outcome switch
    {
        WmiSubscriptionEnableOutcome.Enabled when result.Warnings.Count > 0
            => new(OperationOutcomeStatus.Degraded, "staging-cleanup-warning"),
        WmiSubscriptionEnableOutcome.Enabled => new(OperationOutcomeStatus.Succeeded),
        WmiSubscriptionEnableOutcome.DisableRequired => new(OperationOutcomeStatus.Skipped, "disable-required"),
        _ => result.RestoreOutcome is WmiSubscriptionRestoreOutcome.RestoreFailed
                or WmiSubscriptionRestoreOutcome.VerifyMismatch
            || result.ReasonCode is WmiSubscriptionFailureReason.SnapshotReadFailed
                or WmiSubscriptionFailureReason.VerificationReadFailed
                or WmiSubscriptionFailureReason.SubscriptionStateQueryFailed
            ? new(OperationOutcomeStatus.Unavailable, result.ReasonCode?.ToString() ?? result.RestoreOutcome.ToString())
            : new(OperationOutcomeStatus.Failed, result.ReasonCode?.ToString()),
    };

    public static OperationOutcome ToOutcome(this WmiSubscriptionRefreshResult result) => result.Outcome switch
    {
        WmiSubscriptionRefreshOutcome.Unchanged or WmiSubscriptionRefreshOutcome.ForeignReported
            => new(OperationOutcomeStatus.Skipped, result.Outcome.ToString()),
        WmiSubscriptionRefreshOutcome.Failed when result.RestoreOutcome is WmiSubscriptionRestoreOutcome.RestoreFailed
            or WmiSubscriptionRestoreOutcome.VerifyMismatch
                || result.ReasonCode is WmiSubscriptionFailureReason.SnapshotReadFailed
                    or WmiSubscriptionFailureReason.VerificationReadFailed
                    or WmiSubscriptionFailureReason.SubscriptionStateQueryFailed
            => new(OperationOutcomeStatus.Unavailable, result.ReasonCode?.ToString() ?? result.RestoreOutcome.ToString()),
        WmiSubscriptionRefreshOutcome.Failed => new(OperationOutcomeStatus.Failed, result.ReasonCode?.ToString()),
        WmiSubscriptionRefreshOutcome.Repaired or WmiSubscriptionRefreshOutcome.Rebuilt or WmiSubscriptionRefreshOutcome.Disabled
            when result.Warnings.Count > 0 => new(OperationOutcomeStatus.Degraded, "staging-cleanup-warning"),
        WmiSubscriptionRefreshOutcome.Repaired or WmiSubscriptionRefreshOutcome.Rebuilt or WmiSubscriptionRefreshOutcome.Disabled
            => new(OperationOutcomeStatus.Succeeded, result.Outcome.ToString()),
        _ => new(OperationOutcomeStatus.Unavailable, "unknown-refresh-outcome"),
    };

    public static OperationOutcome ToOutcome(this PowerPlanOperationResult result) =>
        !result.Succeeded
            ? new(OperationOutcomeStatus.Failed, "power-plan-operation-failed")
            : result.Warnings.Count > 0
                ? new(OperationOutcomeStatus.Degraded, "power-plan-operation-warning")
                : new(OperationOutcomeStatus.Succeeded);

    public static OperationOutcome ToOutcome(this GameExitPowerPlanResult result) =>
        result.Outcome switch
        {
            GameExitPowerPlanOutcome.Failed when result.Reason is OptimizationReason.ReadFailed or OptimizationReason.EnumerationFailed
                => new(OperationOutcomeStatus.Unavailable, result.Reason.ToString()),
            GameExitPowerPlanOutcome.Failed => new(OperationOutcomeStatus.Failed, result.Reason.ToString()),
            GameExitPowerPlanOutcome.SkippedGameStillRunning
                or GameExitPowerPlanOutcome.SkippedPlanNotActive
                or GameExitPowerPlanOutcome.SkippedNoConfiguredGames
                => new(OperationOutcomeStatus.Skipped, result.Outcome.ToString()),
            GameExitPowerPlanOutcome.RestoredBalanced
                => new(OperationOutcomeStatus.Degraded, "balanced-fallback"),
            GameExitPowerPlanOutcome.Restored when result.WarningList.Count > 0
                => new(OperationOutcomeStatus.Degraded, "power-plan-restore-warning"),
            GameExitPowerPlanOutcome.Restored => new(OperationOutcomeStatus.Succeeded),
            _ => new(OperationOutcomeStatus.Unavailable, "unknown-power-plan-restore-outcome"),
        };

    public static OperationOutcome ToOutcome(this GameLaunchPowerPlanResult result) =>
        result.Scenario?.BlocksBasePowerPlanAction == true
            ? new(OperationOutcomeStatus.Unavailable, "scenario-switch-failed")
            : result.Outcome switch
        {
            GameLaunchPowerPlanOutcome.Failed when result.Reason is OptimizationReason.ReadFailed or OptimizationReason.EnumerationFailed
                => new(OperationOutcomeStatus.Unavailable, result.Reason.ToString()),
            GameLaunchPowerPlanOutcome.Failed => new(OperationOutcomeStatus.Failed, result.Reason.ToString()),
            GameLaunchPowerPlanOutcome.SkippedPlanMissing or GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive
                => new(OperationOutcomeStatus.Skipped, result.Outcome.ToString()),
            GameLaunchPowerPlanOutcome.Activated when result.WarningList.Count > 0
                => new(OperationOutcomeStatus.Degraded, "power-plan-activation-warning"),
            GameLaunchPowerPlanOutcome.Activated => new(OperationOutcomeStatus.Succeeded),
            _ => new(OperationOutcomeStatus.Unavailable, "unknown-power-plan-activation-outcome"),
        };

    public static OperationOutcome ToOutcome(this UninstallResult result) => result.Succeeded
        ? new(OperationOutcomeStatus.Succeeded)
        : result.Steps.Any(step => step.Succeeded)
            ? new(OperationOutcomeStatus.Degraded, "some-cleanup-steps-failed")
            : new(OperationOutcomeStatus.Failed, "cleanup-failed");

    public static OperationOutcome ToOutcome(this SystemRepairExecutionResult result) =>
        result.Items.Count == 0
            ? new(OperationOutcomeStatus.Skipped, "no-selected-items")
            : result.HasFailures && result.Items.Any(item => item.Succeeded)
                ? new(OperationOutcomeStatus.Degraded, "some-repairs-failed")
                : result.HasFailures && result.Items.Any(item =>
                    item.ReasonCode is WmiSubscriptionFailureReason.SnapshotReadFailed
                        or WmiSubscriptionFailureReason.VerificationReadFailed
                        or WmiSubscriptionFailureReason.SubscriptionStateQueryFailed)
                    ? new(OperationOutcomeStatus.Unavailable, "repair-state-unavailable")
                : result.HasFailures
                    ? new(OperationOutcomeStatus.Failed, "repairs-failed")
                    : new(OperationOutcomeStatus.Succeeded);

    public static OperationOutcome ToOutcome(this OneClickResult result)
    {
        if (result.Steps.Count == 0)
        {
            return new(OperationOutcomeStatus.Skipped, "no-steps");
        }

        var failures = result.Steps.Where(step => step.Status.IsFailure()).ToList();
        if (failures.Count == 0)
        {
            return result.Steps.Any(step => step.Status == OperationStatus.Succeeded)
                ? new(OperationOutcomeStatus.Succeeded)
                : new(OperationOutcomeStatus.Skipped);
        }

        if (result.Steps.Any(step => step.Status == OperationStatus.Succeeded))
        {
            return new(OperationOutcomeStatus.Degraded, "some-steps-failed");
        }

        return failures.All(step => step.Status == OperationStatus.EnumerationFailed)
            ? new(OperationOutcomeStatus.Unavailable, "process-enumeration-failed")
            : new(OperationOutcomeStatus.Failed, "steps-failed");
    }

    public static OperationOutcome ToOutcome(this DataDirectoryRepairResult result) =>
        !result.Succeeded
            ? new(OperationOutcomeStatus.Failed, "acl-repair-failed")
            : result.AclAfter is null || !result.AclAfter.QuerySucceeded
                ? new(OperationOutcomeStatus.Unavailable, "acl-status-unavailable")
                : result.AclAfter.Hardened == false
                ? new(OperationOutcomeStatus.Degraded, "acl-remains-drifted")
                : result.Warnings.Count > 0
                    ? new(OperationOutcomeStatus.Degraded, "acl-repair-warnings")
                    : new(OperationOutcomeStatus.Succeeded);

    public static OperationOutcome ToOutcome(this StateSnapshotRestoreOutcome result)
    {
        if (!result.SnapshotLoaded || result.Restore is null)
        {
            return new(OperationOutcomeStatus.Unavailable, "snapshot-unavailable");
        }

        if (result.Restore.FailedCount == 0)
        {
            if (result.Restore.DryRun && result.Restore.PlannedCount > 0)
            {
                return new(OperationOutcomeStatus.Succeeded, "restore-preview-ready");
            }

            if (result.Restore.SkippedCount == result.Restore.Items.Count && result.Restore.ExecutedCount == 0)
            {
                return new(OperationOutcomeStatus.Skipped, "no-write-required");
            }

            return result.Restore.ExecutedCount > 0
                ? new(OperationOutcomeStatus.Succeeded)
                : new(OperationOutcomeStatus.Skipped, "no-write-required");
        }

        return result.Restore.ExecutedCount > 0
            ? new(OperationOutcomeStatus.Degraded, "some-restore-items-failed")
            : new(OperationOutcomeStatus.Failed, "restore-failed");
    }

    public static OperationOutcomeStatus FromJsonOutcomeCode(string? outcomeCode) => outcomeCode switch
    {
        "ok" => OperationOutcomeStatus.Succeeded,
        "partial" => OperationOutcomeStatus.Degraded,
        "unavailable" => OperationOutcomeStatus.Unavailable,
        "skipped" => OperationOutcomeStatus.Skipped,
        _ => OperationOutcomeStatus.Failed,
    };

    public static OperationOutcome ToOutcome(this BrokerResponse response) => response.OutcomeCode switch
    {
        BrokerOutcomeCode.Applied when response.Baseline?.Failed == true
            => new(OperationOutcomeStatus.Degraded, "baseline-snapshot-failed"),
        BrokerOutcomeCode.Applied => new(OperationOutcomeStatus.Succeeded),
        BrokerOutcomeCode.Unavailable => new(OperationOutcomeStatus.Unavailable, "broker-unavailable"),
        BrokerOutcomeCode.InvalidRequest or BrokerOutcomeCode.ProtocolMismatch or BrokerOutcomeCode.ClientIdentityMismatch
            => new(OperationOutcomeStatus.Failed, response.OutcomeCode.ToString()),
        BrokerOutcomeCode.ReplayRejected => new(OperationOutcomeStatus.Failed, "replay-rejected"),
        _ => new(OperationOutcomeStatus.Failed, "broker-operation-failed"),
    };
}
