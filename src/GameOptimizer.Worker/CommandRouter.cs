using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>Worker 的薄命令路由。命令族的参数、日志和结果折算分别由专用 handler 负责。</summary>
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

    private readonly ILogger _logger;
    private readonly JsonCliCommandHandler _json;
    private readonly Dictionary<string, Func<IReadOnlyList<string>, int>> _commands;

    public CommandRouter(
        ILogger logger,
        ProgramDataLocations locations,
        IWorkerUseCases useCases,
        IOptimizationEventLog events,
        FileLoggerProvider? fileLogger = null)
    {
        _logger = logger;
        var context = new WorkerCommandContext(
            logger,
            locations,
            useCases,
            events,
            fileLogger,
            UsageError);
        var callbacks = new CallbackCommandHandler(context);
        var maintenance = new MaintenanceCommandHandler(context);
        var broker = new BrokerCommandHandler(context);
        _json = new JsonCliCommandHandler(context);
        var snapshots = new StateSnapshotCommandRunner(logger, useCases, UsageError);

        _commands = new Dictionary<string, Func<IReadOnlyList<string>, int>>(StringComparer.Ordinal)
        {
            [WorkerCommands.Version] = args => RunFixedCommand(WorkerCommands.Version, args, RunVersion),
            [WorkerCommands.SelfCheck] = args => RunFixedCommand(WorkerCommands.SelfCheck, args, maintenance.RunSelfCheck),
            [KnownIdentifiers.WorkerCommandOptimizeAntiCheat] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandOptimizeAntiCheat, args, callbacks.RunAntiCheat),
            [KnownIdentifiers.WorkerCommandOptimizeGameAffinity] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandOptimizeGameAffinity, args, callbacks.RunGameAffinity),
            [KnownIdentifiers.WorkerCommandRestorePowerPlan] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandRestorePowerPlan, args, callbacks.RunRestorePowerPlan),
            [KnownIdentifiers.WorkerCommandActivatePowerPlan] = args => RunFixedCommand(
                KnownIdentifiers.WorkerCommandActivatePowerPlan, args, callbacks.RunActivatePowerPlan),
            [WorkerCommands.MigrateWmi] = args => RunFixedCommand(WorkerCommands.MigrateWmi, args, maintenance.RunMigrateWmi),
            [WorkerCommands.Uninstall] = args => RunFixedCommand(WorkerCommands.Uninstall, args, maintenance.RunUninstall),
            [WorkerCommands.ExportState] = snapshots.RunExport,
            [WorkerCommands.RestoreState] = snapshots.RunRestore,
            [WorkerCommands.VerifyState] = snapshots.RunVerify,
            [WorkerCommands.Broker] = broker.Run,
        };
    }

    public int Run(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return UsageError("缺少命令");
        }

        // 只有四个声明支持 JSON CLI 的命令在带 --json 时才进入 JSON 分支；位置无关的 Contains
        // 不得劫持固定命令或快照导出命令（如 optimize-anticheat --json 仍按普通命令参数约定判用法错误）。
        var isJsonCommand = args[0] is WorkerCommands.Status or WorkerCommands.Diagnose
            or WorkerCommands.Reconcile or WorkerCommands.VerifyState;
        if (isJsonCommand && args.Contains(WorkerCommands.JsonFlag, StringComparer.Ordinal))
        {
            return _json.Run(args);
        }

        try
        {
            if (!_commands.TryGetValue(args[0], out var handler))
            {
                return UsageError($"未知命令：{args[0]}");
            }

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

    private int RunFixedCommand(string command, IReadOnlyList<string> args, Func<int> handler) =>
        args.Count == 1 ? handler() : UsageError($"{command} 不接受额外参数");

    private int RunVersion()
    {
        Console.WriteLine(GetVersion());
        _logger.LogInformation("GameOptimizer.Worker 版本 {Version}", GetVersion());
        return WorkerExitCodes.Success;
    }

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

    private static string GetVersion() =>
        Core.ProductVersion.ResolveFor(typeof(CommandRouter).Assembly);
}
