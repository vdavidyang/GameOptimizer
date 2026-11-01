using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令行入口（计划 §3 P4）。按 LocalSystem/Session 0 非交互进程设计：
/// 不加载 WinUI、不显示窗口、不读取交互输入。七个固定命令（回调 / 维护）只接受命令本身；
/// 状态快照三命令（FEAT-06）接受路径与开关参数（export-state [路径]、
/// restore-state &lt;路径&gt; [--dry-run] [--include-foreign]、verify-state &lt;路径&gt;）。
/// 本入口只负责数据目录供应与日志建立；命令分发和退出码折算见
/// <see cref="CommandRouter"/>（约定见 <see cref="WorkerExitCodes"/>）。
/// WMI 回调命令（optimize-anticheat / optimize-game-affinity）对齐旧版 PowerShell 的
/// -Silent / -GameAffinity -Silent 行为：配置与日志均来自机器级数据目录（不依赖用户 profile）。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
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
            new WorkerUseCases(locations),
            new JsonOptimizationEventLog(locations.OptimizationEventsPath),
            fileLoggerProvider).Run(args);
    }
}
