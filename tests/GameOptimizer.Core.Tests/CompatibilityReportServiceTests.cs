using GameOptimizer.Core.Compatibility;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class CompatibilityReportServiceTests
{
    [Fact]
    public void KnowledgeBaseHasStableVersionedEntries()
    {
        Assert.Equal(1, CompatibilityKnowledgeBase.CurrentSchemaVersion);
        Assert.Contains(CompatibilityKnowledgeBase.Entries, item => item.Id == "system-capacity");
        Assert.Contains(CompatibilityKnowledgeBase.Entries, item => item.Id == "wmi-anticheat");
    }

    [Fact]
    public void DiagnosticsExceptionProducesUnknownWithoutWriting()
    {
        var service = new CompatibilityReportService(new ThrowingDiagnostics());

        var report = service.Generate();

        Assert.False(report.DiagnosticsAvailable);
        var finding = Assert.Single(report.Findings);
        Assert.Equal("diagnostics", finding.Id);
        Assert.Equal("diagnostics", finding.KnowledgeBaseEntryId);
        Assert.Equal(CompatibilitySupportLevel.Unknown, finding.SupportLevel);
        Assert.Equal(CompatibilityReasonCode.DiagnosticsUnavailable, finding.ReasonCode);
        Assert.True(CompatibilityKnowledgeBase.Contains(finding.KnowledgeBaseEntryId));
    }

    [Fact]
    public void StructuredFactsMapToStableFindingsWithoutGuessing()
    {
        var service = new CompatibilityReportService(new FixedDiagnostics(BuildReport()));

        var report = service.Generate();

        Assert.True(report.DiagnosticsAvailable);
        Assert.Equal(13, report.Findings.Count);
        AssertFinding(report, "system-capacity", CompatibilitySupportLevel.Conditional, CompatibilityReasonCode.LogicalProcessorLimit);
        AssertFinding(report, "processor-topology", CompatibilitySupportLevel.Conditional, CompatibilityReasonCode.ProcessorGroupLimit);
        AssertFinding(report, "power-supply", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.PowerStateUnknown);
        AssertFinding(report, "wmi-anticheat", CompatibilitySupportLevel.Conditional, CompatibilityReasonCode.RequiresCompleteWmiChain);
        AssertFinding(report, "power-plan", CompatibilitySupportLevel.Conditional, CompatibilityReasonCode.PowerPlanUnavailable);
        AssertFinding(report, "worker-deployment", CompatibilitySupportLevel.Unsupported, CompatibilityReasonCode.WorkerMissing);
        AssertFinding(report, "data-directory-acl", CompatibilitySupportLevel.Conditional, CompatibilityReasonCode.AclDrift);
        AssertFinding(report, "configuration", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.ConfigurationUnavailable);
        AssertFinding(report, "system-health", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.HealthCheckUnknown);
    }

    [Fact]
    public void SupportedAndForeignFactsMapToTheirOwnOutcomes()
    {
        var service = new CompatibilityReportService(new FixedDiagnostics(BuildReport(ReportShape.Supported)));

        var report = service.Generate();

        AssertFinding(report, "system-capacity", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "processor-topology", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "power-supply", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "wmi-anticheat", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "wmi-game-affinity", CompatibilitySupportLevel.Conditional, CompatibilityReasonCode.RequiresCompleteWmiChain);
        AssertFinding(report, "power-plan", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "ifeo-ownership", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "worker-deployment", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "data-directory-acl", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "configuration", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
        AssertFinding(report, "system-health", CompatibilitySupportLevel.Supported, CompatibilityReasonCode.SupportedByObservedFacts);
    }

    [Fact]
    public void IndividualQueryFailuresRemainUnknown()
    {
        var service = new CompatibilityReportService(new FixedDiagnostics(BuildReport(ReportShape.Failures)));

        var report = service.Generate();

        AssertFinding(report, "system-capacity", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
        AssertFinding(report, "processor-topology", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.HardwareTopologyUnknown);
        AssertFinding(report, "power-supply", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.PowerStateUnknown);
        AssertFinding(report, "power-plan", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
        AssertFinding(report, "ifeo-ownership", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
        AssertFinding(report, "worker-deployment", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
        AssertFinding(report, "data-directory-acl", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
        AssertFinding(report, "configuration", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
        AssertFinding(report, "system-health", CompatibilitySupportLevel.Unknown, CompatibilityReasonCode.QueryFailed);
    }

    private static void AssertFinding(
        CompatibilityReport report,
        string id,
        CompatibilitySupportLevel level,
        CompatibilityReasonCode reasonCode)
    {
        var finding = Assert.Single(report.Findings, item => item.Id == id);
        Assert.Equal(level, finding.SupportLevel);
        Assert.Equal(reasonCode, finding.ReasonCode);
        Assert.True(CompatibilityKnowledgeBase.Contains(finding.KnowledgeBaseEntryId));
    }

    private enum ReportShape
    {
        Limited,
        Supported,
        Failures,
    }

    private static DiagnosticsReport BuildReport(ReportShape shape = ReportShape.Limited) => new()
    {
        Version = "1.2.3",
        GeneratedAt = DateTimeOffset.UtcNow,
        UserName = "test-user",
        IsElevated = false,
        DataDirectory = @"C:\ProgramData\GameOptimizer",
        System = shape == ReportShape.Failures
            ? DiagnosticsSection<SystemCapabilities>.Fail("system unavailable")
            : DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(shape == ReportShape.Supported ? 64 : 128)),
        PowerSupply = shape == ReportShape.Failures
            ? DiagnosticsSection<PowerSupplyStatus>.Fail("power unavailable")
            : DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus { State = shape == ReportShape.Supported ? PowerSupplyState.Ac : PowerSupplyState.Unknown }),
        ProcessorTopology = shape == ReportShape.Failures
            ? DiagnosticsSection<ProcessorTopology>.Fail("topology unavailable")
            : DiagnosticsSection<ProcessorTopology>.Ok(new ProcessorTopology
        {
            QuerySucceeded = true,
            LogicalProcessorCount = shape == ReportShape.Supported ? 64 : 128,
            PhysicalCoreCount = shape == ReportShape.Supported ? 64 : 64,
            ProcessorGroupCount = shape == ReportShape.Supported ? 1 : 2,
            EfficiencyClasses = shape == ReportShape.Supported ? [0] : [0, 1],
        }),
        AntiCheatWmi = shape == ReportShape.Failures
            ? WmiSubscriptionState.Failed("anti-filter", "anti-consumer", "query failed")
            : new WmiSubscriptionState
        {
            FilterName = "filter",
            ConsumerName = "consumer",
            FilterExists = shape == ReportShape.Supported,
            ConsumerExists = shape == ReportShape.Supported,
            BindingExists = shape == ReportShape.Supported,
            ContentCompleteness = shape == ReportShape.Supported ? WmiSubscriptionCompleteness.Complete : null,
        },
        GameAffinityWmi = shape == ReportShape.Failures
            ? WmiSubscriptionState.Failed("affinity-filter", "affinity-consumer", "query failed")
            : new WmiSubscriptionState
            {
                FilterName = "affinity-filter",
                ConsumerName = "affinity-consumer",
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                ContentCompleteness = WmiSubscriptionCompleteness.Foreign,
            },
        GameExitWmi = shape == ReportShape.Failures
            ? WmiSubscriptionState.Failed("exit-filter", "exit-consumer", "query failed")
            : new WmiSubscriptionState
            {
                FilterName = "exit-filter",
                ConsumerName = "exit-consumer",
                FilterExists = shape == ReportShape.Supported,
                ConsumerExists = shape == ReportShape.Supported,
                BindingExists = shape == ReportShape.Supported,
                ContentCompleteness = shape == ReportShape.Supported ? WmiSubscriptionCompleteness.Complete : null,
            },
        GameLaunchWmi = shape == ReportShape.Failures
            ? WmiSubscriptionState.Failed("launch-filter", "launch-consumer", "query failed")
            : new WmiSubscriptionState { FilterName = "launch-filter", ConsumerName = "launch-consumer" },
        PowerPlan = shape == ReportShape.Failures ? PowerPlanStatus.Failed("power plan unavailable") : new PowerPlanStatus { Exists = shape == ReportShape.Supported, IsActive = shape == ReportShape.Supported },
        IfeoBackups = shape == ReportShape.Failures
            ? DiagnosticsSection<IReadOnlyList<string>>.Fail("IFEO unavailable")
            : DiagnosticsSection<IReadOnlyList<string>>.Ok([]),
        IfeoOwnership = shape == ReportShape.Failures
            ? DiagnosticsSection<IfeoOwnershipDiagnostics>.Fail("ownership unavailable")
            : DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true }),
        Worker = shape == ReportShape.Failures
            ? DiagnosticsSection<WorkerDiagnostics>.Fail("worker unavailable")
            : DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(@"C:\Worker.exe", shape == ReportShape.Supported)),
        DataDirectoryAcl = shape == ReportShape.Failures
            ? DataDirectoryAclStatus.Failed("ACL unavailable")
            : new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = true,
                SystemFullControl = shape == ReportShape.Supported,
                AdministratorsFullControl = shape == ReportShape.Supported,
                UsersReadOnly = shape == ReportShape.Supported,
                GamesJson = new DataFileAclStatus { Exists = false },
            },
        Settings = shape == ReportShape.Failures
            ? DiagnosticsSection<SettingsDiagnostics>.Fail("settings unavailable")
            : DiagnosticsSection<SettingsDiagnostics>.Ok(new SettingsDiagnostics(SettingsSource.Defaults, shape == ReportShape.Supported ? null : "corrupt", [], 0, 0)
        {
            Outcome = shape == ReportShape.Supported ? SettingsLoadOutcome.Ok : SettingsLoadOutcome.Corrupt,
            ReasonCode = shape == ReportShape.Supported ? SettingsLoadReasonCode.None : SettingsLoadReasonCode.InvalidShape,
        }),
        SystemHealth = shape == ReportShape.Failures
            ? DiagnosticsSection<SystemHealthReport>.Fail("health unavailable")
            : DiagnosticsSection<SystemHealthReport>.Ok(new SystemHealthReport(
                shape == ReportShape.Supported
                    ? []
                    : [new SystemHealthCheckItem("unknown", SystemHealthCheckState.Unknown, "unavailable")])),
    };

    private sealed class ThrowingDiagnostics : IDiagnosticsService
    {
        public DiagnosticsReport GetReport() => throw new InvalidOperationException("injected diagnostics failure");
    }

    private sealed class FixedDiagnostics(DiagnosticsReport report) : IDiagnosticsService
    {
        public DiagnosticsReport GetReport() => report;
    }
}
