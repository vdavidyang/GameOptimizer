using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// FEAT-06 的三个状态快照命令（export-state / restore-state / verify-state）的处理器（MAINT-04
/// 从 <see cref="CommandRouter"/> 外提）：负责快照命令自己的参数形态、逐项留痕与退出码折算，
/// 与其余命令的固定参数约定互不干扰；用法错误仍经路由方的统一出口（<c>usageError</c>）记录，
/// 保证"允许的命令清单"只有一份。
/// 退出码沿用 <see cref="WorkerExitCodes"/>：流程完成 → 0；读取失败 / 恢复失败 / 核对发现差异 → 1；
/// 参数形态不合约定 → 2。
/// </summary>
internal sealed class StateSnapshotCommandRunner
{
    private readonly ILogger _logger;
    private readonly IWorkerUseCases _useCases;
    private readonly Func<string, int> _usageError;

    public StateSnapshotCommandRunner(ILogger logger, IWorkerUseCases useCases, Func<string, int> usageError)
    {
        _logger = logger;
        _useCases = useCases;
        _usageError = usageError;
    }

    /// <summary><c>export-state [路径]</c>。</summary>
    public int RunExport(IReadOnlyList<string> args) => args.Count switch
    {
        1 => RunExportTo(null),
        2 => RunExportTo(args[1]),
        _ => _usageError($"{WorkerCommands.ExportState} 只接受一个可选的快照文件路径参数"),
    };

    private int RunExportTo(string? path)
    {
        _logger.LogInformation("状态快照导出开始：目标 {Target}", path is null ? "默认路径（数据目录 snapshots）" : path);
        var result = _useCases.ExportState(path);
        if (!result.Succeeded)
        {
            _logger.LogError("状态快照导出失败：{Error}", result.Error);
            return WorkerExitCodes.Failure;
        }

        LogSnapshotCapture(result.Snapshot!);
        // 保留策略的删除同样留痕（FEAT-12：托管目录只保留最近若干份，删除失败不推翻本次导出）。
        foreach (var pruned in result.PrunedPaths ?? [])
        {
            _logger.LogInformation("快照保留策略：已删除最旧快照 {Path}", pruned);
        }

        foreach (var failure in result.RetentionFailures ?? [])
        {
            _logger.LogWarning("快照保留策略：删除最旧快照失败 {Failure}", failure);
        }

        _logger.LogInformation("状态快照导出完成：{Path}", result.Path);
        return WorkerExitCodes.Success;
    }

    /// <summary><c>restore-state &lt;路径&gt; [--dry-run] [--include-foreign]</c>。</summary>
    public int RunRestore(IReadOnlyList<string> args)
    {
        if (args.Count < 2)
        {
            return _usageError($"{WorkerCommands.RestoreState} 需要一个快照文件路径参数");
        }

        var dryRun = false;
        var includeForeign = false;
        foreach (var flag in args.Skip(2))
        {
            if (flag == WorkerCommands.FlagDryRun && !dryRun)
            {
                dryRun = true;
            }
            else if (flag == WorkerCommands.FlagIncludeForeign && !includeForeign)
            {
                includeForeign = true;
            }
            else
            {
                return _usageError($"无法识别或重复的参数：{flag}");
            }
        }

        var outcome = _useCases.RestoreState(args[1], new StateRestoreOptions(dryRun, includeForeign));
        if (!outcome.SnapshotLoaded)
        {
            _logger.LogError("读取状态快照失败：{Path}：{Error}", args[1], outcome.LoadError);
            return WorkerExitCodes.Failure;
        }

        var result = outcome.Restore!;
        _logger.LogInformation(
            "状态快照恢复开始：{Path}（dry-run={DryRun}，含外部对象={IncludeForeign}）",
            args[1], dryRun, includeForeign);
        foreach (var item in result.Items)
        {
            var level = item.Status == StateRestoreItemStatus.Failed ? LogLevel.Error : LogLevel.Information;
            _logger.Log(
                level, "恢复[{Target}]：{Status}{Detail}",
                item.Target, DescribeRestoreStatus(item.Status), WorkerLogFormat.Detail(item.Detail));
        }

        if (result.DryRun)
        {
            _logger.LogInformation("状态快照恢复预览完成：{Count} 项待执行（dry-run 未写系统）", result.PlannedCount);
            return WorkerExitCodes.Success;
        }

        _logger.LogInformation(
            "状态快照恢复完成：执行 {Executed} 项，跳过 {Skipped} 项，失败 {Failed} 项",
            result.ExecutedCount, result.SkippedCount, result.FailedCount);
        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary><c>verify-state &lt;路径&gt;</c>：核对不是修复，发现差异退出 1（供脚本判定）。</summary>
    public int RunVerify(IReadOnlyList<string> args)
    {
        if (args.Count != 2)
        {
            return _usageError($"{WorkerCommands.VerifyState} 需要恰好一个快照文件路径参数");
        }

        var path = args[1];
        var outcome = _useCases.VerifyState(path);
        if (!outcome.SnapshotLoaded)
        {
            _logger.LogError("读取状态快照失败：{Path}：{Error}", path, outcome.LoadError);
            return WorkerExitCodes.Failure;
        }

        var verification = outcome.Verification!;
        _logger.LogInformation("状态快照核对开始：{Path}", path);
        _logger.LogInformation("状态核对[配置]：{Status}", DescribeVerification(verification.Settings));
        foreach (var entry in verification.Ifeo)
        {
            _logger.LogInformation("状态核对[IFEO {Process}]：{Status}", entry.Process, DescribeVerification(entry.Status));
        }

        foreach (var subscription in verification.Wmi)
        {
            _logger.LogInformation("状态核对[订阅 {Filter}]：{Status}", subscription.FilterName, DescribeVerification(subscription.Status));
        }

        _logger.LogInformation("状态核对[电源计划]：{Status}", DescribeVerification(verification.PowerPlan));

        // verify-state 是核对不是修复：发现差异退出 1，脚本据此判定"现网是否回到了快照状态"。
        if (verification.IsConsistent)
        {
            _logger.LogInformation("状态快照核对完成：现网与快照一致");
            return WorkerExitCodes.Success;
        }

        _logger.LogWarning(
            "状态快照核对完成：发现 {Differs} 处差异，{Unverifiable} 处无法核对",
            verification.DifferCount, verification.UnverifiableCount);
        return WorkerExitCodes.Failure;
    }

    private void LogSnapshotCapture(StateSnapshot snapshot)
    {
        var settings = snapshot.Settings.Outcome == SettingsLoadOutcome.Ok
            ? "已捕获（games.json 内容内嵌）"
            : $"未捕获内容（{snapshot.Settings.Outcome.Describe()}：{snapshot.Settings.FallbackReason}）";
        _logger.LogInformation("快照[配置]：{Settings}", settings);
        _logger.LogInformation("快照[IFEO]：{Count} 个进程", snapshot.Ifeo.Count);
        foreach (var subscription in snapshot.WmiSubscriptions)
        {
            _logger.LogInformation("快照[订阅 {Filter}]：{Completeness}", subscription.FilterName, subscription.Completeness);
        }

        _logger.LogInformation("快照[电源计划]：{Power}", snapshot.PowerPlan.QuerySucceeded
            ? snapshot.PowerPlan.Exists ? "已创建" : "未创建"
            : $"查询失败：{snapshot.PowerPlan.Error}");
    }

    private static string DescribeRestoreStatus(StateRestoreItemStatus status) => status switch
    {
        StateRestoreItemStatus.Planned => "计划",
        StateRestoreItemStatus.Executed => "完成",
        StateRestoreItemStatus.Skipped => "跳过",
        StateRestoreItemStatus.Failed => "失败",
        _ => status.ToString(),
    };

    private static string DescribeVerification(StateVerificationStatus status) => status switch
    {
        StateVerificationStatus.Match => "一致",
        StateVerificationStatus.Differs => "不一致",
        StateVerificationStatus.SnapshotUnknown => "快照未捕获（无法核对）",
        StateVerificationStatus.LiveQueryFailed => "现网查询失败（无法核对）",
        _ => status.ToString(),
    };
}
