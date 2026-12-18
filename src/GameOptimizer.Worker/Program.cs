using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令行入口（计划 §3 P4）。按 LocalSystem/Session 0 非交互进程设计：
/// 不加载 WinUI、不显示窗口、不读取交互输入。固定命令（回调、维护和一次性 Broker 命令）只接受命令本身；
/// 状态快照三命令（FEAT-06）接受路径与开关参数（export-state [路径]、
/// restore-state &lt;路径&gt; [--dry-run] [--include-foreign]、verify-state &lt;路径&gt;）。
/// 只读 JSON CLI 另有 status --json、diagnose --json、reconcile --dry-run --json 和
/// verify-state --json &lt;路径&gt; 四种入口。
/// 本入口只负责数据目录供应与日志建立；命令分发和退出码折算见
/// <see cref="CommandRouter"/>（约定见 <see cref="WorkerExitCodes"/>）。
/// WMI 回调命令（optimize-anticheat / optimize-game-affinity）对齐旧版 PowerShell 的
/// -Silent / -GameAffinity -Silent 行为：配置与日志均来自机器级数据目录（不依赖用户 profile）。
/// <para>ERR-05：顶层兜底 —— 任何未处理异常折算为 <see cref="WorkerExitCodes.Failure"/> 并尽力写入
/// <c>worker.log</c>。Session 0 崩溃对用户与安装器都不可见，且运行时崩溃码不在退出码矩阵内。</para>
/// </summary>
internal static class Program
{
    private static int Main(string[] args) =>
        GuardedRun(() => Run(args), TryLogFatal);

    /// <summary>
    /// 顶层异常兜底（ERR-05）：动作抛出的未处理异常按文档化的失败退出码折算，并调用留痕动作。
    /// 进程级致命异常（栈溢出、CLR 终止）不可捕获，不在此列；可捕获的异常绝不以运行时崩溃码退出。
    /// </summary>
    internal static int GuardedRun(Func<int> body, Action<Exception> logFatal)
    {
        try
        {
            return body();
        }
        catch (Exception ex)
        {
            logFatal(ex);
            return WorkerExitCodes.Failure;
        }
    }

    /// <summary>尽力把未处理异常写进 <c>worker.log</c>；日志设施本身不可用时退回标准错误，绝不再抛。</summary>
    private static void TryLogFatal(Exception exception)
    {
        try
        {
            var locations = new ProgramDataLocations();
            var provider = new FileLoggerProvider(new FileLoggerOptions { FilePath = locations.WorkerLogPath });
            using var loggerFactory = LoggerFactory.Create(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Information);
                builder.AddProvider(provider);
            });
            loggerFactory.CreateLogger("GameOptimizer.Worker").LogCritical(
                exception,
                "未处理异常（已折算为退出码 {ExitCode}）：{ExceptionType}：{Message}",
                WorkerExitCodes.Failure,
                exception.GetType().Name,
                exception.Message);
        }
        catch (Exception loggingFailure)
        {
            // 数据目录尚未建立 / 磁盘错误：日志写不进去就退回标准错误（Session 0 无宿主时同为空操作）。
            // 不改变退出码，也不把日志失败伪装成处理成功（ERR-05）。
            try
            {
                Console.Error.WriteLine(
                    $"GameOptimizer.Worker 未处理异常（无法写入 worker.log：{loggingFailure.Message}）：{exception}");
            }
            catch (Exception)
            {
                // 控制台不可用（无宿主进程）：兜底报告到此为止，退出码契约不受影响。
            }
        }
    }

    private static int Run(string[] args)
    {
        var locations = new ProgramDataLocations();

        // 先供应数据目录（受 ACL 保护，ACL-01：每次都校验并修复），日志才能写入受保护位置。
        var provisioning = new DataDirectoryProvisioner().EnsureDataDirectory(locations);

        // LOG-01：日志写入失败要有可见面 —— 保留提供器实例，供 selfcheck 报告本进程的写入统计。
        var fileLoggerProvider = new FileLoggerProvider(new FileLoggerOptions { FilePath = locations.WorkerLogPath });
        using var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddProvider(fileLoggerProvider);
        });
        var logger = loggerFactory.CreateLogger("GameOptimizer.Worker");

        // 修复动作与"修完仍不达标"都在这里留痕；ACL 未达标不阻断命令（回调仍按配置执行），
        // 但绝不静默 —— 目录不可用才失败退出。
        DataDirectoryProvisioner.LogResult(logger, provisioning, locations);
        if (!provisioning.Succeeded)
        {
            // 数据目录创建失败时日志多半也写不进去；如实记录并失败退出。
            return WorkerExitCodes.Failure;
        }

        return new CommandRouter(
            logger,
            locations,
            WorkerComposition.CreateProduction(locations).CreateUseCases(),
            new JsonOptimizationEventLog(locations.OptimizationEventsPath),
            fileLoggerProvider).Run(args);
    }
}
