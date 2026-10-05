using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令行入口（计划 §3 P4）。按 LocalSystem/Session 0 非交互进程设计：
/// 不加载 WinUI、不显示窗口、不读取交互输入，只接受固定命令且不接受额外参数。
/// 退出码约定（计划 §4"命令参数边界"）：0 = 成功；1 = 执行失败；2 = 用法错误（未知命令或参数）。
/// WMI 回调命令（optimize-anticheat / optimize-game-affinity）对齐旧版 PowerShell 的
/// -Silent / -GameAffinity -Silent 行为：配置与日志均来自机器级数据目录（不依赖用户 profile）。
/// </summary>
internal static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;

    private static readonly string[] AllowedCommands =
    [
        "--version",
        "selfcheck",
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
        "migrate-wmi",
        "uninstall",
    ];

    private static int Main(string[] args)
    {
        var locations = new ProgramDataLocations();

        // 先供应数据目录（受 ACL 保护），日志才能写入受保护位置。
        var provisioning = new DataDirectoryProvisioner().EnsureDataDirectory(locations);

        using var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddFileLogger(new FileLoggerOptions { FilePath = locations.WorkerLogPath });
        });
        var logger = loggerFactory.CreateLogger("GameOptimizer.Worker");

        if (!provisioning.Succeeded)
        {
            // 数据目录创建失败时日志多半也写不进去；如实记录并失败退出。
            logger.LogError("数据目录供应失败：{Error}", provisioning.Error);
            return ExitFailure;
        }

        if (args.Length != 1)
        {
            logger.LogError(
                "用法错误：只接受一个固定命令，实际收到 {ArgumentCount} 个参数。允许的命令：{AllowedCommands}",
                args.Length, string.Join("、", AllowedCommands));
            return ExitUsage;
        }

        switch (args[0])
        {
            case "--version":
                logger.LogInformation("GameOptimizer.Worker 版本 {Version}", GetVersion());
                return ExitSuccess;

            case "selfcheck":
                logger.LogInformation("selfcheck 开始：进程 {ProcessId}，版本 {Version}，用户 {User}，是否提升 {Elevated}",
                    Environment.ProcessId, GetVersion(), Environment.UserName, IsElevated());
                logger.LogInformation("selfcheck 完成：数据目录 {DataDir}，日志写入受 ACL 保护的 {LogPath}",
                    locations.DataDirectory, locations.WorkerLogPath);
                return ExitSuccess;

            case KnownIdentifiers.WorkerCommandOptimizeAntiCheat:
                return RunOptimizeAntiCheat(logger, locations);

            case KnownIdentifiers.WorkerCommandOptimizeGameAffinity:
                return RunOptimizeGameAffinity(logger, locations);

            case "migrate-wmi":
                return RunMigrateWmi(logger, locations);

            case "uninstall":
                return RunUninstall(logger);

            default:
                logger.LogError("未知命令：{Command}。允许的命令：{AllowedCommands}", args[0], string.Join("、", AllowedCommands));
                return ExitUsage;
        }
    }

    /// <summary>反作弊进程即时优化（WMI 回调目标）：优先级 + 绑定最后一个 CPU 核心。</summary>
    private static int RunOptimizeAntiCheat(ILogger logger, ProgramDataLocations locations)
    {
        var settings = LoadSettings(logger, locations);
        var service = new RuntimeOptimizationService(new WindowsProcessController(), new WindowsSystemInformation());
        var result = service.OptimizeAntiCheat(settings.AntiCheat);

        LogOptimizationItems(logger, "反作弊优化", result.Items);
        logger.LogInformation(
            "反作弊进程优化完成：环境支持={EnvironmentSupported}，成功 {Succeeded}，跳过 {Skipped}，失败 {Failed}",
            result.EnvironmentSupported,
            result.AppliedCount,
            result.Items.Count(i => i.Status == OperationStatus.Skipped),
            result.Items.Count(i => i.Status == OperationStatus.Failed));

        // 环境不支持（如超过 64 逻辑核心）时本次回调未能完成任何优化 → 执行失败；
        // 单个进程的退出/权限失败已逐条记录，回调流程本身完成 → 按成功退出。
        return result.EnvironmentSupported ? ExitSuccess : ExitFailure;
    }

    /// <summary>游戏进程 CPU 相关性优化（WMI 回调目标）：仅清除核心 0 绑定，其余核心不动。</summary>
    private static int RunOptimizeGameAffinity(ILogger logger, ProgramDataLocations locations)
    {
        var settings = LoadSettings(logger, locations);
        var service = new GameAffinityService(new WindowsProcessController());
        var result = service.OptimizeRunningGames(settings.Games);

        LogOptimizationItems(logger, "游戏相关性", result.Items);
        logger.LogInformation(
            "游戏进程相关性优化完成：成功 {Succeeded}，跳过 {Skipped}，失败 {Failed}",
            result.AppliedCount,
            result.Items.Count(i => i.Status == OperationStatus.Skipped),
            result.Items.Count(i => i.Status == OperationStatus.Failed));

        return ExitSuccess;
    }

    /// <summary>
    /// 旧 PowerShell 订阅迁移（P4，安装时由 NSIS 调用）：识别指向 SetAntiCheatOptimizer.ps1
    /// 的订阅并以 Worker 回调替换；Worker 自身即回调目标，以本进程绝对路径登记，不依赖环境变量。
    /// </summary>
    private static int RunMigrateWmi(ILogger logger, ProgramDataLocations locations)
    {
        var workerPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(workerPath))
        {
            logger.LogError("无法确定 Worker 可执行文件路径（Environment.ProcessPath 为空），迁移中止，旧订阅保留");
            return ExitFailure;
        }

        var finder = new LegacyWmiSubscriptionFinder();
        var migrator = new WmiLegacySubscriptionMigrator(
            new WmiSubscriptionManager(),
            finder,
            finder,
            new JsonGameSettingsStore(locations.GamesJsonPath));
        var result = migrator.Migrate(new WorkerInstallation(workerPath));

        foreach (var note in result.Notes)
        {
            logger.LogWarning("迁移备注：{Note}", note);
        }

        foreach (var item in result.Items)
        {
            logger.LogInformation("迁移[{Kind}]：{Outcome}{Detail}",
                item.Kind, item.Outcome, FormatDetail(item.Detail));
        }

        if (result.StraysRemoved > 0)
        {
            logger.LogInformation("已精确清理散落旧订阅 {Count} 条", result.StraysRemoved);
        }

        if (result.Succeeded)
        {
            logger.LogInformation("旧 WMI 订阅迁移完成");
            return ExitSuccess;
        }

        logger.LogError("旧 WMI 订阅迁移失败：{Error}", result.Error);
        return ExitFailure;
    }

    /// <summary>
    /// 卸载清理（P4，卸载时由 NSIS 在删除文件前调用）：移除本工具 WMI 订阅、恢复 IFEO 优先级、
    /// 删除游戏电源计划；用户数据（games.json、日志）不动，由安装程序按用户选择保留或删除。
    /// </summary>
    private static int RunUninstall(ILogger logger)
    {
        var cleanup = new UninstallCleanupService(
            new WmiSubscriptionManager(),
            new IfeoPriorityStore(),
            new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()));
        var result = cleanup.Run();

        foreach (var step in result.Steps)
        {
            if (step.Succeeded)
            {
                logger.LogInformation("卸载清理[{Step}]：完成{Detail}", step.Step, FormatDetail(step.Detail));
            }
            else
            {
                logger.LogError("卸载清理[{Step}]：失败{Detail}", step.Step, FormatDetail(step.Detail));
            }
        }

        return result.Succeeded ? ExitSuccess : ExitFailure;
    }

    private static string FormatDetail(string? detail) =>
        string.IsNullOrEmpty(detail) ? string.Empty : $" —— {detail}";

    private static OptimizerSettings LoadSettings(ILogger logger, ProgramDataLocations locations)
    {
        var load = new JsonGameSettingsStore(locations.GamesJsonPath).Load();
        if (load.Source == SettingsSource.Defaults)
        {
            logger.LogWarning("设置加载回退内置默认：{Reason}", load.FallbackReason);
        }

        foreach (var warning in load.Warnings)
        {
            logger.LogWarning("设置警告：{Warning}", warning);
        }

        return load.Settings;
    }

    private static void LogOptimizationItems(
        ILogger logger, string operation, IReadOnlyList<ProcessOptimizationResult> items)
    {
        foreach (var item in items)
        {
            if (item.Status == OperationStatus.Failed)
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
        typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    private static bool IsElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        return new System.Security.Principal.WindowsPrincipal(identity)
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }
}
