using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 命令行入口。退出码约定（计划 §4“命令参数边界”）：
/// 0 = 成功；1 = 执行失败；2 = 用法错误（未知命令或参数）。
/// </summary>
internal static class Program
{
    private const int ExitSuccess = 0;
    private const int ExitFailure = 1;
    private const int ExitUsage = 2;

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

        var command = args.Length == 1 ? args[0] : null;
        switch (command)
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

            default:
                logger.LogError("未知或缺失命令：{Args}。允许的命令：selfcheck、--version", args.Length == 0 ? "<无>" : string.Join(' ', args));
                return ExitUsage;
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
