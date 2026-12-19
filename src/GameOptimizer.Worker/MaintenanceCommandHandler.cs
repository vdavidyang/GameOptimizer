using System.Security.Principal;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

internal sealed class MaintenanceCommandHandler
{
    private readonly ILogger _logger;
    private readonly ProgramDataLocations _locations;
    private readonly IWorkerUseCases _useCases;
    private readonly FileLoggerProvider? _fileLogger;
    private readonly SelfCheckReportLogger _selfCheckReport;

    public MaintenanceCommandHandler(WorkerCommandContext context)
    {
        _logger = context.Logger;
        _locations = context.Locations;
        _useCases = context.UseCases;
        _fileLogger = context.FileLogger;
        _selfCheckReport = new SelfCheckReportLogger(context.Logger);
    }

    public int RunSelfCheck()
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
    public int RunMigrateWmi()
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

    public int RunUninstall()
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
