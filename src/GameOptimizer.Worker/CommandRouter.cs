using System.Diagnostics;
using System.Security.Principal;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令分发与退出码折算（从 <c>Program.Main</c> 提取，WORKER-01；MAINT-04 收敛为
/// 命令名 → 处理器表）：固定命令（回调、维护和一次性 Broker 命令）由表统一校验“只接受命令本身”，
/// 快照三命令（FEAT-06）交给 <see cref="StateSnapshotCommandRunner"/> 按各自定义解析路径与开关参数，
/// 只读 JSON CLI（status / diagnose / reconcile / verify-state）在普通日志路由前截获。诊断报告渲染交给
/// <see cref="SelfCheckReportLogger"/>。
/// 多参 / 无参 / 未知命令 → <see cref="WorkerExitCodes.Usage"/>；命令语义经 Core 用例执行，
/// 用例如实失败 → <see cref="WorkerExitCodes.Failure"/>；流程完成 → <see cref="WorkerExitCodes.Success"/>。
    /// 四个 WMI 回调命令共用同一配置门禁（CFG-01 配置不可读 → 1，且不触碰系统），其中两个优化回调
    /// 共用同一结果折算（结构性拒绝 → 1；单进程失败逐条记录但流程完成 → 0，即回调与进程启动的天然竞态常态），
    /// 退出还原 / 启动激活回调按各自结果的 <c>Succeeded</c> 折算（跳过 = 确认无事可做 → 0）。
    /// JSON CLI 只读命令在此路由前截获：status / diagnose / reconcile --dry-run / verify-state
    /// 输出单个 JSON 信封；外部依赖不可用时返回 <see cref="WorkerExitCodes.ExternalDependencyUnavailable"/>。
    /// <c>verify-state</c> 是核对不是修复：发现差异退出 1（供脚本判定），用法错误仍是 2。
/// </summary>
internal sealed class CommandRouter
{
    private static readonly string[] AllowedCommands =
    [
        WorkerCommands.Version,
        WorkerCommands.SelfCheck,
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
        KnownIdentifiers.WorkerCommandRestorePowerPlan,
        KnownIdentifiers.WorkerCommandActivatePowerPlan,
        WorkerCommands.MigrateWmi,
        WorkerCommands.Uninstall,
        WorkerCommands.ExportState,
        WorkerCommands.RestoreState,
        WorkerCommands.VerifyState,
        WorkerCommands.Broker,
        WorkerCommands.Status,
        WorkerCommands.Diagnose,
        WorkerCommands.Reconcile,
    ];

    /// <summary>
    /// 一条回调命令的两种口径：`worker.log` 里的中文操作名（ERR-01 已锁定其呈现语义，一字不能改）
    /// 与优化事件记录里的命令名（字节稳定的 ASCII 标识，界面据此映射文案）。
    /// 两者成对出现，故绑成一个值传递，避免调用点把标签与命令名接反。
    /// </summary>
    private sealed record CallbackKind(string LogOperation, string EventOperation)
    {
        public static readonly CallbackKind AntiCheat =
            new("反作弊优化", KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

        public static readonly CallbackKind GameAffinity =
            new("游戏相关性", KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

        public static readonly CallbackKind RestorePowerPlan =
            new("游戏退出还原", KnownIdentifiers.WorkerCommandRestorePowerPlan);

        public static readonly CallbackKind ActivatePowerPlan =
            new("游戏启动激活", KnownIdentifiers.WorkerCommandActivatePowerPlan);
    }

    private readonly ILogger _logger;
    private readonly ProgramDataLocations _locations;
    private readonly IWorkerUseCases _useCases;
    private readonly IOptimizationEventLog _events;
    private readonly FileLoggerProvider? _fileLogger;
    private readonly SelfCheckReportLogger _selfCheckReport;
    private readonly Dictionary<string, Func<IReadOnlyList<string>, int>> _commands;

    public CommandRouter(
        ILogger logger,
        ProgramDataLocations locations,
        IWorkerUseCases useCases,
        IOptimizationEventLog events,
        FileLoggerProvider? fileLogger = null)
    {
        _logger = logger;
        _locations = locations;
        _useCases = useCases;
        _events = events;
        _fileLogger = fileLogger;
        _selfCheckReport = new SelfCheckReportLogger(logger);

        var snapshots = new StateSnapshotCommandRunner(logger, useCases, UsageError);
        _commands = new Dictionary<string, Func<IReadOnlyList<string>, int>>(StringComparer.Ordinal)
        {
            [WorkerCommands.Version] = args => RunFixedCommand(WorkerCommands.Version, args, RunVersion),
            [WorkerCommands.SelfCheck] = args => RunFixedCommand(WorkerCommands.SelfCheck, args, RunSelfCheck),
            [KnownIdentifiers.WorkerCommandOptimizeAntiCheat] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandOptimizeAntiCheat, args, () => RunCallback(CallbackKind.AntiCheat)),
            [KnownIdentifiers.WorkerCommandOptimizeGameAffinity] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandOptimizeGameAffinity, args, () => RunCallback(CallbackKind.GameAffinity)),
            [KnownIdentifiers.WorkerCommandRestorePowerPlan] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandRestorePowerPlan, args, () => RunCallback(CallbackKind.RestorePowerPlan)),
            [KnownIdentifiers.WorkerCommandActivatePowerPlan] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandActivatePowerPlan, args, () => RunCallback(CallbackKind.ActivatePowerPlan)),
            [WorkerCommands.MigrateWmi] = args => RunFixedCommand(WorkerCommands.MigrateWmi, args, RunMigrateWmi),
            [WorkerCommands.Uninstall] = args => RunFixedCommand(WorkerCommands.Uninstall, args, RunUninstall),
            [WorkerCommands.ExportState] = snapshots.RunExport,
            [WorkerCommands.RestoreState] = snapshots.RunRestore,
            [WorkerCommands.VerifyState] = snapshots.RunVerify,
            [WorkerCommands.Broker] = RunBroker,
        };
    }

    public int Run(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return UsageError("缺少命令");
        }

        // FEAT-43：JSON CLI 命令在旧日志路由之前截获，保证 stdout 只有一个 JSON 信封；
        // 不带 --json 的既有 Worker 命令保持原有中文日志和退出码。
        if (args.Contains(WorkerCommands.JsonFlag, StringComparer.Ordinal))
        {
            return RunJsonCommand(args);
        }

        if (!_commands.TryGetValue(args[0], out var handler))
        {
            return UsageError($"未知命令：{args[0]}");
        }

        // ERR-05：命令处理函数（含快照命令的参数解析与 Core 用例）统一兜底 —— 契约外异常
        // （COM / IO / Path.GetFullPath 等）必须折算为文档化的失败退出码并留痕，
        // 绝不以运行时崩溃码退出（Session 0 对用户与安装器均不可见）。
        // 日志区分"已折算的用例失败"（处理函数内部已按 LogError 记录并返回 1）与本条"未处理异常"。
        try
        {
            return handler(args);
        }
        catch (Exception ex)
        {
            _logger.LogCritical(
                ex,
                "命令 {Command} 未处理异常（已折算为退出码 {ExitCode}；非用例失败）：{ExceptionType}：{Message}",
                args[0],
                WorkerExitCodes.Failure,
                ex.GetType().Name,
                ex.Message);
            return WorkerExitCodes.Failure;
        }
    }

    private int RunJsonCommand(IReadOnlyList<string> args)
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

        var status = _useCases.GetStatus();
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

        var status = _useCases.GetStatus();
        var warnings = JsonCliOutput.StatusWarnings(status);
        if (status.SettingsOutcome is SettingsLoadOutcome.Corrupt or SettingsLoadOutcome.Transient)
        {
            JsonCliOutput.Write(WorkerCommands.Reconcile, "unavailable", "configuration-unavailable", warnings,
                JsonCliOutput.ProjectReconcilePreview(status));
            return WorkerExitCodes.ExternalDependencyUnavailable;
        }

        var unknown = new[] { status.AntiCheatWmi, status.GameAffinityWmi, status.GameLaunchWmi }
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

    /// <summary>固定命令的统一参数校验：只接受命令本身，多参一律折算为用法错误。</summary>
    private int RunFixedCommand(string command, IReadOnlyList<string> args, Func<int> handler) =>
        args.Count == 1 ? handler() : UsageError($"{command} 不接受额外参数");

    /// <summary>
    /// 统一用法错误出口：普通命令、快照命令和 JSON CLI 分组列出，避免把只能带
    /// <c>--json</c> 的命令误导为可直接执行的普通命令。
    /// </summary>
    private int UsageError(string problem)
    {
        _logger.LogError(
            "用法错误：{Problem}。普通命令：{FixedCommands}；快照命令的参数形态："
            + $"{WorkerCommands.ExportState} [路径]、{WorkerCommands.RestoreState} <路径> "
            + $"[{WorkerCommands.FlagDryRun}] [{WorkerCommands.FlagIncludeForeign}]、"
            + $"{WorkerCommands.VerifyState} <路径>；JSON CLI：{WorkerCommands.Status} --json、"
            + $"{WorkerCommands.Diagnose} --json、{WorkerCommands.Reconcile} {WorkerCommands.FlagDryRun} "
            + $"{WorkerCommands.JsonFlag}、{WorkerCommands.VerifyState} {WorkerCommands.JsonFlag} <路径>",
            problem,
            string.Join("、", AllowedCommands.Where(command => command is not WorkerCommands.ExportState
                and not WorkerCommands.RestoreState
                and not WorkerCommands.VerifyState
                and not WorkerCommands.Status
                and not WorkerCommands.Diagnose
                and not WorkerCommands.Reconcile)));
        return WorkerExitCodes.Usage;
    }

    private int RunVersion()
    {
        // REL-01：--version 的机器可读出口——发布链一致性断言（scripts/verify-release-version.ps1）
        // 以标准输出比对发布版本；WinExe 无控制台时写入空流，无害。worker.log 留痕与退出码契约不变。
        Console.WriteLine(GetVersion());
        _logger.LogInformation("GameOptimizer.Worker 版本 {Version}", GetVersion());
        return WorkerExitCodes.Success;
    }

    private int RunBroker(IReadOnlyList<string> args)
    {
        if (args.Count != 3
            || !BrokerProtocol.IsValidPipeName(args[1])
            || !IsValidSid(args[2]))
        {
            return UsageError("broker 需要一次性管道名和客户端 SID");
        }

        if (!IsElevated())
        {
            _logger.LogError("Broker 必须在提升权限下运行；请求未执行");
            return WorkerExitCodes.Failure;
        }

        _logger.LogInformation("Broker 一次性请求服务开始");
        var result = new NamedPipeBrokerServer(
            args[1],
            args[2],
            _useCases.ApplyBrokerIfeoPriority,
            _logger).RunAsync().GetAwaiter().GetResult();
        _logger.LogInformation("Broker 一次性请求服务结束：退出码 {ExitCode}", result);
        return result;
    }

    private static bool IsValidSid(string value)
    {
        try
        {
            _ = new SecurityIdentifier(value);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private int RunSelfCheck()
    {
        _logger.LogInformation("selfcheck 开始：进程 {ProcessId}，版本 {Version}，用户 {User}，是否提升 {Elevated}",
            Environment.ProcessId, GetVersion(), Environment.UserName, IsElevated());
        _selfCheckReport.Log(_useCases.SelfCheck());
        LogOwnLogWrites();
        _logger.LogInformation("selfcheck 完成：数据目录 {DataDir}，日志写入受 ACL 保护的 {LogPath}",
            _locations.DataDirectory, _locations.WorkerLogPath);
        return WorkerExitCodes.Success;
    }

    /// <summary>
    /// LOG-01 的诊断面：把本进程对 <c>worker.log</c> 的写入统计如实加入报告。
    /// 日志写入失败过去只存在于被吞掉的 catch 里；现在至少能在 selfcheck 输出里看到失败计数与最近原因
    /// （含共享冲突重试耗尽 / 轮转失败）。没有注入提供器（测试替身）时不输出该分节。
    /// </summary>
    private void LogOwnLogWrites()
    {
        if (_fileLogger is null)
        {
            return;
        }

        var statistics = _fileLogger.GetWriteStatistics();
        if (!statistics.HasFailures)
        {
            _logger.LogInformation("selfcheck[日志写入]：{Path}：本进程成功写入 {Succeeded} 次，无失败",
                _locations.WorkerLogPath, statistics.SucceededWrites);
            return;
        }

        _logger.LogWarning(
            "selfcheck[日志写入]：{Path}：本进程成功写入 {Succeeded} 次，失败 {Failed} 次，轮转失败 {Rotations} 次（最近失败：{Error}）",
            _locations.WorkerLogPath,
            statistics.SucceededWrites,
            statistics.FailedWrites,
            statistics.RotationFailures,
            statistics.LastFailureError ?? "未知原因");
    }

    /// <summary>
    /// 四个回调命令的共同入口（CFG-01）：先确认配置可以作为系统写入依据 —— 文件不存在时内置默认
    /// 就是本机基线；文件存在但读不到 / 损坏时本次回调不触碰任何系统状态，如实失败并留痕。
    /// 否则一次瞬时读取失败就会让用户已删除的游戏按内置默认重新被优化（或触发退出还原），界面上“删除”等于没生效。
    /// </summary>
    private int RunCallback(CallbackKind kind)
    {
        var batch = new OptimizationEventBatch(kind.EventOperation, OptimizationEventSource.Worker);
        var started = Stopwatch.GetTimestamp();
        var load = _useCases.LoadSettings();
        LogSettingsLoad(load);

        if (!load.CanApplyToSystem)
        {
            _logger.LogError(
                "{Operation}未执行：配置不可作为系统写入依据（{Outcome}：{Reason}）。本次回调未触碰任何系统状态；"
                + "请修复或恢复 {Path} 为有效配置；若文件暂时无法读取，请先排除占用或权限问题。下一次回调会重新收敛",
                kind.LogOperation, load.Outcome.Describe(), load.FallbackReason, _locations.GamesJsonPath);
            batch.Add(string.Empty, 0, OperationStatus.Failed,
                OptimizationExplanation.Measured(OptimizationAction.LoadConfiguration, OptimizationReason.ConfigUnavailable, started));
            AppendEvents(batch.Complete());
            return WorkerExitCodes.Failure;
        }

        if (kind == CallbackKind.AntiCheat)
        {
            return RunOptimization(kind, _useCases.OptimizeAntiCheat(load.Settings.AntiCheat), batch, started);
        }

        if (kind == CallbackKind.GameAffinity)
        {
            return RunOptimization(kind, _useCases.OptimizeGameAffinity(load.Settings.Games), batch, started);
        }

        return kind == CallbackKind.RestorePowerPlan
            ? RunPowerPlanRestore(kind, load.Settings.Games, batch)
            : RunPowerPlanActivation(kind, batch);
    }

    /// <summary>
    /// 游戏退出还原回调的结算（FEAT-08）：Core 用例已完成"全部游戏退出 + 当前是游戏方案"的安全判定，
    /// 这里只做留痕与退出码折算 —— 恢复成功 / 确认无需处理 → 0，安全检查或写入失败 → 1。
    /// 逐条警告（原方案记录不可用、回退“平衡”等）如实写入日志，事件记录只留结构化结局。
    /// </summary>
    private int RunPowerPlanRestore(CallbackKind kind, IReadOnlyList<GameDefinition> games, OptimizationEventBatch batch)
    {
        var started = Stopwatch.GetTimestamp();
        var result = _useCases.RestorePowerPlanOnGameExit(games);
        var duration = OptimizationExplanation.Measured(OptimizationAction.RestorePowerPlan, result.Reason, started);

        foreach (var warning in result.WarningList)
        {
            _logger.LogWarning("{Operation}警告：{Warning}", kind.LogOperation, warning);
        }

        if (result.Succeeded)
        {
            _logger.LogInformation("{Operation}完成[{Outcome}]：{Message}",
                kind.LogOperation, result.Outcome, result.Message);
        }
        else
        {
            _logger.LogError("{Operation}失败[{Outcome}]：{Message}",
                kind.LogOperation, result.Outcome, result.Message);
        }

        batch.Add(
            string.Empty,
            0,
            result.Outcome switch
            {
                GameExitPowerPlanOutcome.Failed => OperationStatus.Failed,
                GameExitPowerPlanOutcome.Restored or GameExitPowerPlanOutcome.RestoredBalanced
                    => OperationStatus.Succeeded,
                _ => OperationStatus.Skipped,
            }, duration);
        AppendEvents(batch.Complete());

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>
    /// 游戏启动激活回调的结算（FEAT-13）：Core 用例已完成"方案存在 + 当前不是游戏方案"的安全判定，
    /// 这里只做留痕与退出码折算 —— 激活成功 / 确认无需处理 → 0，查询失败或激活失败 → 1。
    /// 逐条警告（原方案记录失败等）如实写入日志，事件记录只留结构化结局。
    /// 激活失败不重试、不阻塞游戏：下一次启动事件重新收敛（FEAT-13 定案）。
    /// </summary>
    private int RunPowerPlanActivation(CallbackKind kind, OptimizationEventBatch batch)
    {
        var started = Stopwatch.GetTimestamp();
        var result = _useCases.ActivatePowerPlanOnGameLaunch();
        var duration = OptimizationExplanation.Measured(OptimizationAction.ActivatePowerPlan, result.Reason, started);

        foreach (var warning in result.WarningList)
        {
            _logger.LogWarning("{Operation}警告：{Warning}", kind.LogOperation, warning);
        }

        if (result.Succeeded)
        {
            _logger.LogInformation("{Operation}完成[{Outcome}]：{Message}",
                kind.LogOperation, result.Outcome, result.Message);
        }
        else
        {
            _logger.LogError("{Operation}失败[{Outcome}]：{Message}",
                kind.LogOperation, result.Outcome, result.Message);
        }

        batch.Add(
            string.Empty,
            0,
            result.Outcome switch
            {
                GameLaunchPowerPlanOutcome.Failed => OperationStatus.Failed,
                GameLaunchPowerPlanOutcome.Activated => OperationStatus.Succeeded,
                _ => OperationStatus.Skipped,
            }, duration);
        AppendEvents(batch.Complete());

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>
    /// 两个回调命令共用的结果折算（WORKER-01 对称化）：反作弊分支过去按
    /// <see cref="RuntimeOptimizationResult.EnvironmentSupported"/> 区分成功 / 失败，相关性分支恒返回 0；
    /// 现两分支同一路径——环境结构性拒绝即本次回调未完成任何优化 → 执行失败并记录原因。
    /// 结果同时写入优化事件记录（FEAT-01）供界面呈现。
    /// </summary>
    private int RunOptimization(CallbackKind kind, RuntimeOptimizationResult result, OptimizationEventBatch batch, long started)
    {
        var operation = kind.LogOperation;
        LogOptimizationItems(_logger, operation, result.Items);
        // FEAT-15：请求的混合架构感知策略回退现行规则时如实留痕（生效策略本身在逐条目消息里）。
        if (result.PolicyNote is { } policyNote)
        {
            _logger.LogWarning("{Operation}亲和性策略：{PolicyNote}", operation, policyNote);
        }

        // FEAT-31：调度提示（电源节流 / 内存优先级）的逐进程留痕 —— 建议性提示，不改回调结局、
        // 退出码与事件记录；失败逐条 Warning，能力不支持 / 已是默认按 Information 留痕。
        foreach (var hint in result.SchedulingHints)
        {
            var (outcome, detail) = hint.Outcome switch
            {
                ProcessSchedulingHintOutcomeKind.Applied => ("已应用", string.Empty),
                ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal => ("已是默认（零写入）", string.Empty),
                ProcessSchedulingHintOutcomeKind.SkippedUnsupported => ("不支持（跳过）", string.Empty),
                _ => ("失败", hint.Error ?? "未知原因"),
            };
            var hintName = hint.Hint == ProcessSchedulingHintKind.PowerThrottling ? "电源节流关断" : "内存优先级提升";
            _logger.Log(
                hint.Outcome == ProcessSchedulingHintOutcomeKind.Failed ? LogLevel.Warning : LogLevel.Information,
                "{Operation}调度提示[{Outcome}]：{Hint}（PID {ProcessId}）{Detail}",
                operation, outcome, hintName, hint.ProcessId, detail.Length == 0 ? string.Empty : $"：{detail}");
        }

        _logger.LogInformation(
            "{Operation}完成：环境支持={EnvironmentSupported}，成功 {Succeeded}，跳过 {Skipped}，失败 {Failed}",
            operation,
            result.EnvironmentSupported,
            result.AppliedCount,
            result.Items.Count(i => i.Status == OperationStatus.Skipped),
            result.Items.Count(i => i.Status.IsFailure()));

        RecordEvents(result, batch, started);

        if (!result.EnvironmentSupported)
        {
            _logger.LogError("{Operation}被结构性拒绝，本次回调未触碰任何进程：{Reason}",
                operation, result.UnsupportedReason);
            return WorkerExitCodes.Failure;
        }

        // 单个进程的退出 / 权限失败与进程枚举失败都已逐条留痕，回调流程本身完成 → 按成功退出。
        return WorkerExitCodes.Success;
    }

    /// <summary>
    /// 把回调结局写进机器级事件记录（FEAT-01 形态 B：字段取命令名、目标名与 <see cref="OperationStatus"/>，
    /// 不取上面的中文文案 —— 呈现文案留在界面侧）。结构性拒绝没有逐目标条目，记一条"回调整体"事件
    /// （目标为空），否则面板无法把"回调没跑"与"回调跑了但被环境拒绝"分开。
    /// 事件文件只是 <c>worker.log</c> 的镜像：写失败如实留痕，不改退出码。
    /// </summary>
    private void RecordEvents(RuntimeOptimizationResult result, OptimizationEventBatch batch, long started)
    {
        if (!result.EnvironmentSupported)
        {
            batch.Add(string.Empty, 0, OperationStatus.Failed,
                OptimizationExplanation.Measured(OptimizationAction.Callback, OptimizationReason.Unsupported, started));
        }
        else
        {
            foreach (var item in result.Items)
            {
                if (item.Actions.Count == 0)
                {
                    // A custom/older producer supplied only an outcome. Do not guess its reason.
                    batch.Add(item.Target, item.ProcessId, item.Status, new() { SchedulingPolicyReason = result.SchedulingPolicyReason });
                }
                foreach (var action in item.Actions)
                {
                    batch.Add(item.Target, item.ProcessId, action.Status,
                        action.Explanation with { SchedulingPolicyReason = result.SchedulingPolicyReason });
                }
            }
            foreach (var hint in result.SchedulingHints)
            {
                batch.Add(result.Items.FirstOrDefault(item => item.ProcessId == hint.ProcessId)?.Target ?? string.Empty, hint.ProcessId,
                    hint.Outcome == ProcessSchedulingHintOutcomeKind.Applied ? OperationStatus.Succeeded
                        : hint.Outcome == ProcessSchedulingHintOutcomeKind.Failed ? OperationStatus.Failed : OperationStatus.Skipped,
                    new()
                    {
                        Action = hint.Hint == ProcessSchedulingHintKind.PowerThrottling ? OptimizationAction.PowerThrottling : OptimizationAction.MemoryPriority,
                        Reason = hint.Outcome switch
                        {
                            ProcessSchedulingHintOutcomeKind.Applied => OptimizationReason.Applied,
                            ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal => OptimizationReason.AlreadyTarget,
                            ProcessSchedulingHintOutcomeKind.SkippedUnsupported => OptimizationReason.Unsupported,
                            _ => OptimizationReason.AccessFailed,
                        },
                        DurationMs = hint.DurationMs,
                        PolicySource = OptimizationPolicySource.Global,
                    });
            }
        }
        AppendEvents(batch.Complete());
    }

    private void AppendEvents(IReadOnlyList<OptimizationEvent> entries)
    {
        try
        {
            var append = _events.Append(entries);
            if (!append.Succeeded)
            {
                _logger.LogWarning("优化事件记录写入失败（不影响本次回调结局）：{Error}", append.Error);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "优化事件记录写入失败（不影响本次回调结局）");
        }
    }

    private int RunMigrateWmi()
    {
        var workerPath = _useCases.WorkerPath;
        if (string.IsNullOrWhiteSpace(workerPath))
        {
            _logger.LogError("无法确定 Worker 可执行文件路径（Environment.ProcessPath 为空），迁移中止，旧订阅保留");
            return WorkerExitCodes.Failure;
        }

        var result = _useCases.MigrateWmi(workerPath);

        foreach (var note in result.Notes)
        {
            _logger.LogWarning("迁移备注：{Note}", note);
        }

        foreach (var item in result.Items)
        {
            _logger.LogInformation("迁移[{Kind}]：{Outcome}{Detail}", item.Kind, item.Outcome, WorkerLogFormat.Detail(item.Detail));
        }

        if (result.StraysRemoved > 0)
        {
            _logger.LogInformation("已精确清理散落旧订阅 {Count} 条", result.StraysRemoved);
        }

        if (result.Succeeded)
        {
            _logger.LogInformation("旧 WMI 订阅迁移完成");
            return WorkerExitCodes.Success;
        }

        _logger.LogError("旧 WMI 订阅迁移失败：{Error}", result.Error);
        return WorkerExitCodes.Failure;
    }

    private int RunUninstall()
    {
        var result = _useCases.Uninstall();

        foreach (var step in result.Steps)
        {
            if (step.Succeeded)
            {
                _logger.LogInformation("卸载清理[{Step}]：完成{Detail}", step.Step, WorkerLogFormat.Detail(step.Detail));
            }
            else
            {
                _logger.LogError("卸载清理[{Step}]：失败{Detail}", step.Step, WorkerLogFormat.Detail(step.Detail));
            }
        }

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>
    /// 把配置回退与逐项警告如实写入日志（沿用原 <c>Program.LoadSettings</c> 语义）。
    /// "文件不存在 → 内置默认"按警告留痕；"存在但读不到 / 损坏"的结局由调用方的拒绝日志说明，
    /// 避免同一件事写成两条互相矛盾的结论。
    /// </summary>
    private void LogSettingsLoad(SettingsLoadResult load)
    {
        if (load.Outcome == SettingsLoadOutcome.Missing)
        {
            _logger.LogWarning("设置加载回退内置默认：{Reason}", load.FallbackReason);
            _logger.LogInformation("设置加载结果 code={ReasonCode}", load.EffectiveReasonCode);
        }

        foreach (var warning in load.Warnings)
        {
            _logger.LogWarning("设置警告：{Warning}", warning);
        }
    }

    private static void LogOptimizationItems(
        ILogger logger, string operation, IReadOnlyList<ProcessOptimizationResult> items)
    {
        foreach (var item in items)
        {
            // 枚举失败按失败留痕：它的"未找到"文案是错的，只有异常原因可信（ERR-01）。
            if (item.Status.IsFailure())
            {
                logger.LogWarning("{Operation}失败：{Target}（PID {ProcessId}）：{Message}",
                    operation, item.Target, item.ProcessId, item.Message);
            }
            else
            {
                logger.LogInformation("{Operation}[{Status}]：{Target}（PID {ProcessId}）：{Message}",
                    operation, item.Status, item.Target, item.ProcessId, item.Message);
            }
        }
    }

    private static string GetVersion() =>
        // MAINT-16：版本格式规则收敛到 ProductVersion 单源（ResolveFor 锁定 Worker 程序集语义，
        // 与 App / 更新检查 / 关于页共用同一实现）。
        Core.ProductVersion.ResolveFor(typeof(CommandRouter).Assembly);

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
