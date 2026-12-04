using System.Diagnostics;
using GameOptimizer.Core.Maintenance;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 演练的 Worker 进程启动适配器（FEAT-33 实现 Core 端口）：以只读 <c>selfcheck</c> 命令**真实启动
/// 一次 Worker** 并等待退出，验证"这台机器能执行它"（被 Defender 隔离 / 损坏的安装会在这里失败）。
/// 等待上限与 powercfg 处理（PWR-02）同口径的 30 秒；超时按整棵进程树终止并折算为结构化失败
/// （不抛出、不谎报成功）。stdout / stderr 两侧同时排空（异步读取互不阻塞），满管道永远不会挂起
/// 子进程；输出只用于排空，不解析（Worker 的权威输出是 worker.log）。
/// </summary>
public sealed class WorkerProcessRunner : IWorkerProcessRunner
{
    /// <summary>单次等待上限：Worker 只跑一个只读命令就退出，正常秒级；超时按失败处理（PWR-02 同值）。</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private readonly TimeSpan _timeout;

    public WorkerProcessRunner() : this(DefaultTimeout)
    {
    }

    /// <summary>测试接缝：注入压短的超时窗口，超时杀树用例不必等满 30 秒。</summary>
    internal WorkerProcessRunner(TimeSpan timeout) => _timeout = timeout;

    public WorkerProcessRunResult Run(string exePath, string arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = arguments,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
                EnableRaisingEvents = false,
            };

            if (!process.Start())
            {
                return WorkerProcessRunResult.Fail("进程启动失败（Start 返回 false）");
            }

            // 两侧异步排空到文件尾（互不阻塞）；再等退出，超时杀整棵树。
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(_timeout))
            {
                var termination = TryKillTree(process);
                return WorkerProcessRunResult.Fail(
                    $"进程在 {_timeout.TotalSeconds:0} 秒内未退出（{DescribeTermination(termination)}）",
                    termination,
                    process.Id);
            }

            _ = stdout.Result; // 进程已退出后再取排空结果不会阻塞；内容不解析。
            _ = stderr.Result;
            return WorkerProcessRunResult.Ok(process.ExitCode);
        }
        catch (Exception ex)
        {
            return WorkerProcessRunResult.Fail($"启动或等待进程失败：{ex.Message}");
        }
    }

    /// <summary>超时清理：整棵树终止；终止失败不掩盖主失败原因（进程可能恰在超时窗口内自行退出）。</summary>
    internal static ProcessTerminationOutcome TryKillTree(Process process)
    {
        return ProcessTreeTermination.Terminate(
            () => process.HasExited,
            () => process.Kill(entireProcessTree: true),
            process.WaitForExit,
            process.WaitForExit);
    }

    private static string DescribeTermination(ProcessTerminationOutcome outcome) => outcome switch
    {
        ProcessTerminationOutcome.ExitedBeforeKill => "进程在终止前自行退出",
        ProcessTerminationOutcome.TreeKilled => "已终止进程树（已确认）",
        ProcessTerminationOutcome.KillFailed => "终止进程树失败",
        _ => "无法确认进程树是否退出",
    };

    internal static string DescribeTerminationForTest(ProcessTerminationOutcome outcome) =>
        DescribeTermination(outcome);
}
