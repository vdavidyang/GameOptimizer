using System.Text.Json;
using System.Text.Json.Serialization;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Worker;

/// <summary>
/// FEAT-43 的稳定 JSON 输出。机器字段只使用固定英文代码；用户可见中文日志仍由现有
/// Worker 日志路径负责，绝不混入 stdout。详情投影刻意省略用户名、绝对路径和 PID。
/// </summary>
internal static class JsonCliOutput
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static void Write(
        string command,
        string outcomeCode,
        string? reasonCode,
        IReadOnlyList<string> warnings,
        object details)
    {
        var envelope = new
        {
            SchemaVersion = 1,
            Command = command,
            OutcomeCode = outcomeCode,
            OutcomeStatus = OperationOutcomeExtensions.FromJsonOutcomeCode(outcomeCode).ToString(),
            ReasonCode = reasonCode,
            Warnings = warnings,
            Details = details,
            GeneratedAt = DateTimeOffset.UtcNow,
        };
        Console.Out.WriteLine(JsonSerializer.Serialize(envelope, Options));
    }

    public static IReadOnlyList<string> StatusWarnings(OptimizerStatus status)
    {
        var warnings = new List<string>();
        if (!status.AntiCheatWmi.QuerySucceeded) warnings.Add("anti-cheat subscription query failed");
        if (!status.GameAffinityWmi.QuerySucceeded) warnings.Add("game-affinity subscription query failed");
        if (!status.GameExitWmi.QuerySucceeded) warnings.Add("game-exit subscription query failed");
        if (!status.GameLaunchWmi.QuerySucceeded) warnings.Add("game-launch subscription query failed");
        if (!status.PowerPlan.QuerySucceeded) warnings.Add("power-plan query failed");
        if (!status.PowerSupply.QuerySucceeded) warnings.Add("power-supply query failed");
        if (!status.Topology.QuerySucceeded) warnings.Add("processor-topology query failed");
        if (status.SettingsOutcome is SettingsLoadOutcome.Corrupt or SettingsLoadOutcome.Transient)
        {
            warnings.Add("configuration is unavailable; system writes are paused");
        }

        return warnings;
    }

    public static object ProjectStatus(OptimizerStatus status) => new
    {
        settings = new
        {
            outcome = status.SettingsOutcome.ToString(),
            source = status.SettingsSource.ToString(),
            gameCount = status.GameListCount,
        },
        subscriptions = new[]
        {
            ProjectWmi("anti-cheat", status.AntiCheatWmi),
            ProjectWmi("game-affinity", status.GameAffinityWmi),
            ProjectWmi("game-launch", status.GameLaunchWmi),
        },
        powerPlan = new
        {
            querySucceeded = status.PowerPlan.QuerySucceeded,
            exists = status.PowerPlan.Exists,
            isActive = status.PowerPlan.IsActive,
        },
        hardware = new
        {
            powerSupply = status.PowerSupply.State.ToString(),
            logicalProcessorCount = status.Topology.LogicalProcessorCount,
            physicalCoreCount = status.Topology.PhysicalCoreCount,
            processorGroupCount = status.Topology.ProcessorGroupCount,
            isHybrid = status.Topology.IsHybrid,
            topologyQuerySucceeded = status.Topology.QuerySucceeded,
        },
    };

    public static object ProjectDiagnostics(DiagnosticsReport report, out List<string> warnings)
    {
        warnings = [];
        AddSectionWarning(warnings, "system", report.System);
        AddSectionWarning(warnings, "power-supply", report.PowerSupply);
        AddSectionWarning(warnings, "processor-topology", report.ProcessorTopology);
        AddSectionWarning(warnings, "ifeo", report.IfeoBackups);
        AddSectionWarning(warnings, "worker", report.Worker);
        AddSectionWarning(warnings, "settings", report.Settings);
        AddSectionWarning(warnings, "system-health", report.SystemHealth);
        if (!report.AntiCheatWmi.QuerySucceeded) warnings.Add("anti-cheat subscription query failed");
        if (!report.GameAffinityWmi.QuerySucceeded) warnings.Add("game-affinity subscription query failed");
        if (!report.GameExitWmi.QuerySucceeded) warnings.Add("game-exit subscription query failed");
        if (!report.GameLaunchWmi.QuerySucceeded) warnings.Add("game-launch subscription query failed");
        if (!report.PowerPlan.QuerySucceeded) warnings.Add("power-plan query failed");
        if (!report.DataDirectoryAcl.QuerySucceeded) warnings.Add("data-directory ACL query failed");

        return new
        {
            version = report.Version,
            isElevated = report.IsElevated,
            settings = new
            {
                outcome = report.Settings.Value?.Outcome.ToString(),
                reasonCode = report.Settings.Value?.ReasonCode.ToString(),
                source = report.Settings.Value?.Source.ToString(),
                gameCount = report.Settings.Value?.GameCount,
                antiCheatCount = report.Settings.Value?.AntiCheatCount,
            },
            subscriptions = new[]
            {
                ProjectWmi("anti-cheat", report.AntiCheatWmi),
                ProjectWmi("game-affinity", report.GameAffinityWmi),
                ProjectWmi("game-exit", report.GameExitWmi),
                ProjectWmi("game-launch", report.GameLaunchWmi),
            },
            powerPlan = new
            {
                querySucceeded = report.PowerPlan.QuerySucceeded,
                exists = report.PowerPlan.Exists,
                isActive = report.PowerPlan.IsActive,
            },
            worker = new
            {
                querySucceeded = report.Worker.QuerySucceeded,
                exists = report.Worker.Value?.Exists,
                version = report.Worker.Value?.FileVersion,
            },
            dataDirectoryAcl = new
            {
                querySucceeded = report.DataDirectoryAcl.QuerySucceeded,
                hardened = report.DataDirectoryAcl.Hardened,
            },
        };
    }

    public static object ProjectReconcilePreview(OptimizerStatus status) => new
    {
        writePerformed = false,
        settingsOutcome = status.SettingsOutcome.ToString(),
        subscriptions = new[]
        {
            PreviewWmi("anti-cheat", status.AntiCheatWmi),
            PreviewWmi("game-affinity", status.GameAffinityWmi),
            PreviewWmi("game-exit", status.GameExitWmi),
            PreviewWmi("game-launch", status.GameLaunchWmi),
        },
    };

    public static object ProjectVerification(string path, StateSnapshotVerifyOutcome outcome)
    {
        if (!outcome.SnapshotLoaded || outcome.Verification is null)
        {
            return new { snapshotFile = Path.GetFileName(path), snapshotLoaded = false };
        }

        var verification = outcome.Verification;
        return new
        {
            snapshotFile = Path.GetFileName(path),
            snapshotLoaded = true,
            consistent = verification.IsConsistent,
            differs = verification.DifferCount,
            unverifiable = verification.UnverifiableCount,
        };
    }

    private static object ProjectWmi(string name, WmiSubscriptionState state) => new
    {
        name,
        querySucceeded = state.QuerySucceeded,
        completeness = state.Completeness.ToString(),
        contentCompleteness = state.ContentCompleteness?.ToString(),
    };

    private static object PreviewWmi(string name, WmiSubscriptionState state) => new
    {
        name,
        current = (state.ContentCompleteness ?? state.Completeness).ToString(),
        action = (state.ContentCompleteness ?? state.Completeness) switch
        {
            WmiSubscriptionCompleteness.Partial or WmiSubscriptionCompleteness.Foreign => "would-reconcile",
            WmiSubscriptionCompleteness.Complete or WmiSubscriptionCompleteness.Absent => "no-write",
            _ => "unknown",
        },
    };

    private static void AddSectionWarning<T>(List<string> warnings, string name, DiagnosticsSection<T> section)
        where T : class
    {
        if (!section.QuerySucceeded)
        {
            warnings.Add($"{name} query failed");
        }
    }
}
