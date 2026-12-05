using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Compatibility;

/// <summary>
/// Maps the existing structured diagnostics facts to compatibility findings.
/// A failed or missing fact remains Unknown; this service never guesses support and
/// exposes no write operation.
/// </summary>
public sealed class CompatibilityReportService : ICompatibilityReportService
{
    public const int CurrentSchemaVersion = CompatibilityKnowledgeBase.CurrentSchemaVersion;

    private readonly IDiagnosticsService _diagnostics;

    public CompatibilityReportService(IDiagnosticsService diagnostics) => _diagnostics = diagnostics;

    public CompatibilityReport Generate()
    {
        try
        {
            var report = _diagnostics.GetReport();
            return new CompatibilityReport(
                CurrentSchemaVersion,
                DateTimeOffset.UtcNow,
                report.Version,
                true,
                BuildFindings(report));
        }
        catch (Exception ex)
        {
            return new CompatibilityReport(
                CurrentSchemaVersion,
                DateTimeOffset.UtcNow,
                ProductVersion.Resolve(),
                false,
                [CompatibilityFinding.Unknown(
                    "diagnostics",
                    "diagnostics",
                    CompatibilityReasonCode.DiagnosticsUnavailable)])
            {
                DiagnosticsError = ex.Message,
            };
        }
    }

    private static IReadOnlyList<CompatibilityFinding> BuildFindings(DiagnosticsReport report)
    {
        var findings = new List<CompatibilityFinding>
        {
            BuildSystem(report.System),
            BuildTopology(report.ProcessorTopology),
            BuildPowerSupply(report.PowerSupply),
            BuildWmi("wmi-anticheat", report.AntiCheatWmi),
            BuildWmi("wmi-game-affinity", report.GameAffinityWmi),
            BuildWmi("wmi-game-exit", report.GameExitWmi),
            BuildWmi("wmi-game-launch", report.GameLaunchWmi),
            BuildPowerPlan(report.PowerPlan),
            BuildIfeo(report.IfeoOwnership),
            BuildWorker(report.Worker),
            BuildAcl(report.DataDirectoryAcl),
            BuildSettings(report.Settings),
            BuildHealth(report.SystemHealth),
        };
        return findings;
    }

    private static CompatibilityFinding BuildSystem(DiagnosticsSection<SystemCapabilities> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } value })
        {
            return CompatibilityFinding.Unknown("system-capacity", "system-capacity", CompatibilityReasonCode.QueryFailed);
        }

        var limited = value.Exceeds64LogicalProcessors;
        return new(
            "system-capacity",
            "system-capacity",
            limited ? CompatibilitySupportLevel.Conditional : CompatibilitySupportLevel.Supported,
            limited ? CompatibilityReasonCode.LogicalProcessorLimit : CompatibilityReasonCode.SupportedByObservedFacts,
            new Dictionary<string, string?> { ["logicalProcessorCount"] = value.LogicalProcessorCount.ToString(), ["exceeds64"] = limited.ToString() });
    }

    private static CompatibilityFinding BuildTopology(DiagnosticsSection<ProcessorTopology> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } value } || !value.QuerySucceeded)
        {
            return CompatibilityFinding.Unknown("processor-topology", "processor-topology", CompatibilityReasonCode.HardwareTopologyUnknown);
        }

        var multiGroup = value.ProcessorGroupCount > 1;
        var level = multiGroup ? CompatibilitySupportLevel.Conditional : CompatibilitySupportLevel.Supported;
        return new(
            "processor-topology",
            "processor-topology",
            level,
            multiGroup ? CompatibilityReasonCode.ProcessorGroupLimit : CompatibilityReasonCode.SupportedByObservedFacts,
            new Dictionary<string, string?>
            {
                ["logicalProcessorCount"] = value.LogicalProcessorCount.ToString(),
                ["physicalCoreCount"] = value.PhysicalCoreCount.ToString(),
                ["processorGroupCount"] = value.ProcessorGroupCount.ToString(),
                ["hybrid"] = value.IsHybrid.ToString(),
                ["efficiencyClasses"] = string.Join(",", value.EfficiencyClasses),
            });
    }

    private static CompatibilityFinding BuildPowerSupply(DiagnosticsSection<PowerSupplyStatus> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } value } || !value.QuerySucceeded || value.State == PowerSupplyState.Unknown)
        {
            return CompatibilityFinding.Unknown("power-supply", "power-supply", CompatibilityReasonCode.PowerStateUnknown);
        }

        return new(
            "power-supply",
            "power-supply",
            CompatibilitySupportLevel.Supported,
            CompatibilityReasonCode.SupportedByObservedFacts,
            new Dictionary<string, string?> { ["state"] = value.State.ToString(), ["batteryKnown"] = value.BatteryInfoKnown.ToString(), ["batteryPercent"] = value.BatteryPercent?.ToString() });
    }

    private static CompatibilityFinding BuildWmi(string id, WmiSubscriptionState state)
    {
        if (!state.QuerySucceeded)
        {
            return CompatibilityFinding.Unknown(id, id, CompatibilityReasonCode.QueryFailed, new Dictionary<string, string?> { ["error"] = state.Error });
        }

        var completeness = state.ContentCompleteness ?? state.Completeness;
        var complete = completeness == WmiSubscriptionCompleteness.Complete;
        return new(
            id,
            id,
            complete ? CompatibilitySupportLevel.Supported : CompatibilitySupportLevel.Conditional,
            complete ? CompatibilityReasonCode.SupportedByObservedFacts : CompatibilityReasonCode.RequiresCompleteWmiChain,
            new Dictionary<string, string?>
            {
                ["completeness"] = completeness.ToString(),
                ["filter"] = state.FilterExists.ToString(),
                ["consumer"] = state.ConsumerExists.ToString(),
                ["binding"] = state.BindingExists.ToString(),
            });
    }

    private static CompatibilityFinding BuildPowerPlan(PowerPlanStatus status) =>
        !status.QuerySucceeded
            ? CompatibilityFinding.Unknown("power-plan", "power-plan", CompatibilityReasonCode.QueryFailed)
            : new("power-plan", "power-plan", status.Exists ? CompatibilitySupportLevel.Supported : CompatibilitySupportLevel.Conditional,
                status.Exists ? CompatibilityReasonCode.SupportedByObservedFacts : CompatibilityReasonCode.PowerPlanUnavailable,
                new Dictionary<string, string?> { ["exists"] = status.Exists.ToString(), ["active"] = status.IsActive?.ToString(), ["guid"] = status.Guid });

    private static CompatibilityFinding BuildIfeo(DiagnosticsSection<IfeoOwnershipDiagnostics> section) =>
        section is not { QuerySucceeded: true, Value: { } value }
            ? CompatibilityFinding.Unknown("ifeo-ownership", "ifeo-ownership", CompatibilityReasonCode.QueryFailed)
            : new("ifeo-ownership", "ifeo-ownership", value.ConfigUsable ? CompatibilitySupportLevel.Supported : CompatibilitySupportLevel.Unknown,
                value.ConfigUsable ? CompatibilityReasonCode.SupportedByObservedFacts : CompatibilityReasonCode.ConfigurationUnavailable,
                new Dictionary<string, string?> { ["configUsable"] = value.ConfigUsable.ToString(), ["entries"] = value.Priorities.Count.ToString() });

    private static CompatibilityFinding BuildWorker(DiagnosticsSection<WorkerDiagnostics> section) =>
        section is not { QuerySucceeded: true, Value: { } value }
            ? CompatibilityFinding.Unknown("worker-deployment", "worker-deployment", CompatibilityReasonCode.QueryFailed)
            : new("worker-deployment", "worker-deployment", value.Exists ? CompatibilitySupportLevel.Supported : CompatibilitySupportLevel.Unsupported,
                value.Exists ? CompatibilityReasonCode.SupportedByObservedFacts : CompatibilityReasonCode.WorkerMissing,
                new Dictionary<string, string?> { ["exists"] = value.Exists.ToString(), ["version"] = value.FileVersion });

    private static CompatibilityFinding BuildAcl(DataDirectoryAclStatus status) =>
        !status.QuerySucceeded
            ? CompatibilityFinding.Unknown("data-directory-acl", "data-directory-acl", CompatibilityReasonCode.QueryFailed)
            : new("data-directory-acl", "data-directory-acl", status.Hardened ? CompatibilitySupportLevel.Supported : CompatibilitySupportLevel.Conditional,
                status.Hardened ? CompatibilityReasonCode.SupportedByObservedFacts : CompatibilityReasonCode.AclDrift,
                new Dictionary<string, string?> { ["directoryExists"] = status.DirectoryExists.ToString(), ["hardened"] = status.Hardened.ToString(), ["unexpectedGrants"] = status.UnexpectedGrants.Count.ToString() });

    private static CompatibilityFinding BuildSettings(DiagnosticsSection<SettingsDiagnostics> section) =>
        section is not { QuerySucceeded: true, Value: { } value }
            ? CompatibilityFinding.Unknown("configuration", "configuration", CompatibilityReasonCode.QueryFailed)
            : new("configuration", "configuration", value.Outcome.CanApplyToSystem() ? CompatibilitySupportLevel.Supported : CompatibilitySupportLevel.Unknown,
                value.Outcome.CanApplyToSystem() ? CompatibilityReasonCode.SupportedByObservedFacts : CompatibilityReasonCode.ConfigurationUnavailable,
                new Dictionary<string, string?> { ["outcome"] = value.Outcome.ToString(), ["reasonCode"] = value.ReasonCode.ToString(), ["games"] = value.GameCount.ToString(), ["antiCheat"] = value.AntiCheatCount.ToString() });

    private static CompatibilityFinding BuildHealth(DiagnosticsSection<SystemHealthReport> section)
    {
        if (section is not { QuerySucceeded: true, Value: { } value })
        {
            return CompatibilityFinding.Unknown("system-health", "system-health", CompatibilityReasonCode.QueryFailed);
        }

        var unknown = value.Items.Count(item => item.State == SystemHealthCheckState.Unknown);
        var attention = value.Items.Count(item => item.State == SystemHealthCheckState.Attention);
        return new("system-health", "system-health", unknown > 0 ? CompatibilitySupportLevel.Unknown : attention > 0 ? CompatibilitySupportLevel.Conditional : CompatibilitySupportLevel.Supported,
            unknown > 0 ? CompatibilityReasonCode.HealthCheckUnknown : attention > 0 ? CompatibilityReasonCode.HealthCheckAttention : CompatibilityReasonCode.SupportedByObservedFacts,
            new Dictionary<string, string?> { ["items"] = value.Items.Count.ToString(), ["unknown"] = unknown.ToString(), ["attention"] = attention.ToString() });
    }
}
