using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 退出码（唯一的出口值集合，由 <see cref="CommandRouter"/> 折算；
/// 约定与实现由 <c>GameOptimizer.Worker.Tests</c> 的退出码矩阵锁定）。
/// </summary>
internal static class WorkerExitCodes
{
    /// <summary>成功。</summary>
    public const int Success = 0;

    /// <summary>执行失败（用例如实报告失败或结构性拒绝）。</summary>
    public const int Failure = 1;

    /// <summary>用法错误：未知命令，或参数不是恰好一个固定命令。</summary>
    public const int Usage = 2;
}

/// <summary>
/// 命令路由的可替换接缝（WORKER-01）。真实实现 <see cref="WorkerUseCases"/> 负责装配 Core 用例与
/// Windows 适配器；接缝只返回结果对象，日志与退出码折算留在 <see cref="CommandRouter"/>，
/// 使六命令的退出码矩阵可在测试中用假接缝锁定。
/// </summary>
internal interface IWorkerUseCases
{
    /// <summary>Worker 可执行文件绝对路径（<see cref="Environment.ProcessPath"/>；空表示无法确定）。</summary>
    string? WorkerPath { get; }

    /// <summary>加载机器级配置（回退与逐项警告由路由方如实记录）。</summary>
    SettingsLoadResult LoadSettings();

    /// <summary>反作弊进程即时优化。</summary>
    RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets);

    /// <summary>游戏进程 CPU 相关性即时优化。</summary>
    RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games);

    /// <summary>旧 PowerShell 订阅 → Worker 回调迁移。</summary>
    WmiMigrationResult MigrateWmi(string workerPath);

    /// <summary>卸载清理（订阅 / IFEO / 电源计划）。</summary>
    UninstallResult Uninstall();
}

/// <summary>
/// Worker 命令分发与退出码折算（从 <c>Program.Main</c> 提取，WORKER-01）。
/// 只接受恰好一个固定命令：多参 / 无参 / 未知命令 → <see cref="WorkerExitCodes.Usage"/>；
/// 命令语义经 Core 用例执行，用例如实失败 → <see cref="WorkerExitCodes.Failure"/>；流程完成 →
/// <see cref="WorkerExitCodes.Success"/>。两个 WMI 回调命令共用同一结果折算
/// （结构性拒绝 → 1；单进程失败逐条记录但流程完成 → 0，即回调与进程启动的天然竞态常态）。
/// </summary>
internal sealed class CommandRouter
{
    private const string CommandVersion = "--version";
    private const string CommandSelfCheck = "selfcheck";
    private const string CommandMigrateWmi = "migrate-wmi";
    private const string CommandUninstall = "uninstall";

    private static readonly string[] AllowedCommands =
    [
        CommandVersion,
        CommandSelfCheck,
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
        CommandMigrateWmi,
        CommandUninstall,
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
    }

    private readonly ILogger _logger;
    private readonly ProgramDataLocations _locations;
    private readonly IWorkerUseCases _useCases;
    private readonly IOptimizationEventLog _events;

    public CommandRouter(
        ILogger logger,
        ProgramDataLocations locations,
        IWorkerUseCases useCases,
        IOptimizationEventLog events)
    {
        _logger = logger;
        _locations = locations;
        _useCases = useCases;
        _events = events;
    }

    public int Run(IReadOnlyList<string> args)
    {
        if (args.Count != 1)
        {
            _logger.LogError(
                "用法错误：只接受一个固定命令，实际收到 {ArgumentCount} 个参数。允许的命令：{AllowedCommands}",
                args.Count, string.Join("、", AllowedCommands));
            return WorkerExitCodes.Usage;
        }

        switch (args[0])
        {
            case CommandVersion:
                _logger.LogInformation("GameOptimizer.Worker 版本 {Version}", GetVersion());
                return WorkerExitCodes.Success;

            case CommandSelfCheck:
                _logger.LogInformation("selfcheck 开始：进程 {ProcessId}，版本 {Version}，用户 {User}，是否提升 {Elevated}",
                    Environment.ProcessId, GetVersion(), Environment.UserName, IsElevated());
                _logger.LogInformation("selfcheck 完成：数据目录 {DataDir}，日志写入受 ACL 保护的 {LogPath}",
                    _locations.DataDirectory, _locations.WorkerLogPath);
                return WorkerExitCodes.Success;

            case KnownIdentifiers.WorkerCommandOptimizeAntiCheat:
                return RunOptimization(CallbackKind.AntiCheat,
                    _useCases.OptimizeAntiCheat(LoadSettingsAndLog().AntiCheat));

            case KnownIdentifiers.WorkerCommandOptimizeGameAffinity:
                return RunOptimization(CallbackKind.GameAffinity,
                    _useCases.OptimizeGameAffinity(LoadSettingsAndLog().Games));

            case CommandMigrateWmi:
                return RunMigrateWmi();

            case CommandUninstall:
                return RunUninstall();

            default:
                _logger.LogError("未知命令：{Command}。允许的命令：{AllowedCommands}",
                    args[0], string.Join("、", AllowedCommands));
                return WorkerExitCodes.Usage;
        }
    }

    /// <summary>
    /// 两个回调命令共用的结果折算（WORKER-01 对称化）：反作弊分支过去按
    /// <see cref="RuntimeOptimizationResult.EnvironmentSupported"/> 区分成功 / 失败，相关性分支恒返回 0；
    /// 现两分支同一路径——环境结构性拒绝即本次回调未完成任何优化 → 执行失败并记录原因。
    /// 结果同时写入优化事件记录（FEAT-01）供界面呈现。
    /// </summary>
    private int RunOptimization(CallbackKind kind, RuntimeOptimizationResult result)
    {
        var operation = kind.LogOperation;
        LogOptimizationItems(_logger, operation, result.Items);
        _logger.LogInformation(
            "{Operation}完成：环境支持={EnvironmentSupported}，成功 {Succeeded}，跳过 {Skipped}，失败 {Failed}",
            operation,
            result.EnvironmentSupported,
            result.AppliedCount,
            result.Items.Count(i => i.Status == OperationStatus.Skipped),
            result.Items.Count(i => i.Status.IsFailure()));

        RecordEvents(kind.EventOperation, result);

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
    private void RecordEvents(string callbackCommand, RuntimeOptimizationResult result)
    {
        var entries = new List<OptimizationEvent>(result.Items.Count);
        if (result.EnvironmentSupported)
        {
            entries.AddRange(result.Items.Select(item =>
                new OptimizationEvent(DateTimeOffset.Now, callbackCommand, item.Target, item.ProcessId, item.Status)));
        }
        else
        {
            entries.Add(new OptimizationEvent(DateTimeOffset.Now, callbackCommand, string.Empty, 0, OperationStatus.Failed));
        }

        var append = _events.Append(entries);
        if (!append.Succeeded)
        {
            _logger.LogWarning("优化事件记录写入失败（不影响本次回调结局）：{Error}", append.Error);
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
            _logger.LogInformation("迁移[{Kind}]：{Outcome}{Detail}", item.Kind, item.Outcome, FormatDetail(item.Detail));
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
                _logger.LogInformation("卸载清理[{Step}]：完成{Detail}", step.Step, FormatDetail(step.Detail));
            }
            else
            {
                _logger.LogError("卸载清理[{Step}]：失败{Detail}", step.Step, FormatDetail(step.Detail));
            }
        }

        return result.Succeeded ? WorkerExitCodes.Success : WorkerExitCodes.Failure;
    }

    /// <summary>加载配置并把回退与逐项警告如实写入日志（沿用原 <c>Program.LoadSettings</c> 语义）。</summary>
    private OptimizerSettings LoadSettingsAndLog()
    {
        var load = _useCases.LoadSettings();
        if (load.Source == SettingsSource.Defaults)
        {
            _logger.LogWarning("设置加载回退内置默认：{Reason}", load.FallbackReason);
        }

        foreach (var warning in load.Warnings)
        {
            _logger.LogWarning("设置警告：{Warning}", warning);
        }

        return load.Settings;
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

    private static string FormatDetail(string? detail) =>
        string.IsNullOrEmpty(detail) ? string.Empty : $" —— {detail}";

    private static string GetVersion() =>
        typeof(CommandRouter).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
