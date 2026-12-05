using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Compatibility;

/// <summary>Read-only support level for a compatibility finding.</summary>
public enum CompatibilitySupportLevel
{
    Supported,
    Conditional,
    Unsupported,
    Unknown,
}

/// <summary>Stable reason code consumed by automation and support exports.</summary>
public enum CompatibilityReasonCode
{
    None,
    DiagnosticsUnavailable,
    QueryFailed,
    SupportedByObservedFacts,
    RequiresCompleteWmiChain,
    PowerPlanUnavailable,
    ProcessorGroupLimit,
    LogicalProcessorLimit,
    HardwareTopologyUnknown,
    PowerStateUnknown,
    ConfigurationUnavailable,
    WorkerMissing,
    AclDrift,
    HealthCheckAttention,
    HealthCheckUnknown,
}

/// <summary>One versioned knowledge-base finding; it carries facts, never UI prose.</summary>
public sealed record CompatibilityFinding(
    string Id,
    string KnowledgeBaseEntryId,
    CompatibilitySupportLevel SupportLevel,
    CompatibilityReasonCode ReasonCode,
    IReadOnlyDictionary<string, string?> Evidence)
{
    public static CompatibilityFinding Unknown(
        string id,
        string entryId,
        CompatibilityReasonCode reasonCode,
        IReadOnlyDictionary<string, string?>? evidence = null) =>
        new(id, entryId, CompatibilitySupportLevel.Unknown, reasonCode, evidence ?? new Dictionary<string, string?>());
}

/// <summary>Immutable compatibility report; generation is entirely read-only.</summary>
public sealed record CompatibilityReport(
    int SchemaVersion,
    DateTimeOffset GeneratedAt,
    string ProductVersion,
    bool DiagnosticsAvailable,
    IReadOnlyList<CompatibilityFinding> Findings)
{
    public string? DiagnosticsError { get; init; }
}

public interface ICompatibilityReportService
{
    CompatibilityReport Generate();
}
