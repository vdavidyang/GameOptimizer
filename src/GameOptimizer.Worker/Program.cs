using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令行入口（计划 §3 P4）。按 LocalSystem/Session 0 非交互进程设计：
/// 不加载 WinUI、不显示窗口、不读取交互输入，只接受固定命令且不接受额外参数。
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
            return WorkerExitCodes.Failure;
        }

        return new CommandRouter(
            logger,
            locations,
            new WorkerUseCases(locations),
            new JsonOptimizationEventLog(locations.OptimizationEventsPath)).Run(args);
    }
}
