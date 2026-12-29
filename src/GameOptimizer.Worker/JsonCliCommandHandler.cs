using GameOptimizer.Core.Settings;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

internal sealed class JsonCliCommandHandler
{
    private readonly ILogger _logger;
    private readonly IWorkerUseCases _useCases;

    public JsonCliCommandHandler(WorkerCommandContext context)
    {
        _logger = context.Logger;
        _useCases = context.UseCases;
    }

    public int Run(IReadOnlyList<string> args)
    {
        var command = args[0];
        try
        {
            return command switch
            {
                WorkerCommands.Status => RunJsonStatus(args),
                WorkerCommands.Diagnose => RunJsonDiagnose(args),
                WorkerCommands.Reconcile => RunJsonReconcile(args),
                WorkerCommands.VerifyState => RunJsonVerifyState(args),
                _ => JsonUsage(command, "unknown JSON command"),
            };
        }
        catch (UnauthorizedAccessException ex)
        {
            return JsonFailure(command, "external-dependency-unavailable", "permission-denied", ex.Message, WorkerExitCodes.ExternalDependencyUnavailable);
        }
        catch (IOException ex)
        {
            return JsonFailure(command, "external-dependency-unavailable", "io-failed", ex.Message, WorkerExitCodes.ExternalDependencyUnavailable);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "JSON CLI 命令失败：{Command}", command);
            return JsonFailure(command, "failed", "unexpected-error", "command failed; see worker.log", WorkerExitCodes.Failure);
        }
    }

    private int RunJsonStatus(IReadOnlyList<string> args)
    {
        if (args.Count != 2 || args[1] != WorkerCommands.JsonFlag)
        {
            return JsonUsage(WorkerCommands.Status, "expected: status --json");
        }

        var status = _useCases.GetStatusReadOnly();
        var warnings = JsonCliOutput.StatusWarnings(status);
        var hasUnavailable = !status.Topology.QuerySucceeded || !status.PowerPlan.QuerySucceeded
            || status.SettingsOutcome is SettingsLoadOutcome.Corrupt or SettingsLoadOutcome.Transient;
        JsonCliOutput.Write(WorkerCommands.Status,
            hasUnavailable ? "partial" : "ok",
            hasUnavailable ? "observed-facts-unavailable" : "none",
            warnings,
            JsonCliOutput.ProjectStatus(status));
        return hasUnavailable ? WorkerExitCodes.Failure : WorkerExitCodes.Success;
    }

    private int RunJsonDiagnose(IReadOnlyList<string> args)
    {
        if (args.Count != 2 || args[1] != WorkerCommands.JsonFlag)
        {
            return JsonUsage(WorkerCommands.Diagnose, "expected: diagnose --json");
        }

        var report = _useCases.SelfCheck();
        var details = JsonCliOutput.ProjectDiagnostics(report, out var warnings);
        JsonCliOutput.Write(WorkerCommands.Diagnose,
            warnings.Count == 0 ? "ok" : "partial",
            warnings.Count == 0 ? "none" : "diagnostic-sections-unavailable",
            warnings,
            details);
        return warnings.Count == 0 ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    private int RunJsonReconcile(IReadOnlyList<string> args)
    {
        if (args.Count != 3
            || !args.Contains(WorkerCommands.JsonFlag, StringComparer.Ordinal)
            || !args.Contains(WorkerCommands.FlagDryRun, StringComparer.Ordinal))
        {
            return JsonUsage(WorkerCommands.Reconcile, "expected: reconcile --dry-run --json");
        }

        var status = _useCases.GetStatusReadOnly();
        var warnings = JsonCliOutput.StatusWarnings(status);
        if (status.SettingsOutcome is SettingsLoadOutcome.Corrupt or SettingsLoadOutcome.Transient)
        {
            JsonCliOutput.Write(WorkerCommands.Reconcile, "unavailable", "configuration-unavailable", warnings,
                JsonCliOutput.ProjectReconcilePreview(status));
            return WorkerExitCodes.ExternalDependencyUnavailable;
        }

        var unknown = new[] { status.AntiCheatWmi, status.GameAffinityWmi, status.GameExitWmi, status.GameLaunchWmi }
            .Any(state => !state.QuerySucceeded);
        JsonCliOutput.Write(WorkerCommands.Reconcile,
            unknown ? "unavailable" : "ok",
            unknown ? "wmi-query-failed" : "dry-run",
            warnings,
            JsonCliOutput.ProjectReconcilePreview(status));
        return unknown ? WorkerExitCodes.ExternalDependencyUnavailable : WorkerExitCodes.Success;
    }

    private int RunJsonVerifyState(IReadOnlyList<string> args)
    {
        if (args.Count != 3 || args[1] != WorkerCommands.JsonFlag)
        {
            return JsonUsage(WorkerCommands.VerifyState, "expected: verify-state --json <snapshot-path>");
        }

        var path = args[2];
        var outcome = _useCases.VerifyState(path);
        if (!outcome.SnapshotLoaded)
        {
            JsonCliOutput.Write(WorkerCommands.VerifyState, "unavailable", "snapshot-unavailable", ["snapshot could not be loaded"],
                JsonCliOutput.ProjectVerification(path, outcome));
            return WorkerExitCodes.ExternalDependencyUnavailable;
        }

        var verification = outcome.Verification!;
        var consistent = verification.IsConsistent;
        JsonCliOutput.Write(WorkerCommands.VerifyState,
            consistent ? "ok" : "failed",
            consistent ? "none" : "state-differs",
            consistent ? [] : ["live state differs from snapshot"],
            JsonCliOutput.ProjectVerification(path, outcome));
        return consistent ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    private int JsonUsage(string command, string reason)
    {
        JsonCliOutput.Write(command, "invalid-arguments", "invalid-arguments", [reason], new { });
        return WorkerExitCodes.Usage;
    }

    private int JsonFailure(string command, string outcome, string reason, string warning, int exitCode)
    {
        JsonCliOutput.Write(command, outcome, reason, [warning], new { });
        return exitCode;
    }

}
