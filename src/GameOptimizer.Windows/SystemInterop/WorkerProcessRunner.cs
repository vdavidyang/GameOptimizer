using System.Diagnostics;
using System.Text;
using GameOptimizer.Core.Maintenance;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 演练的 Worker 进程启动适配器（FEAT-33 实现 Core 端口）：以只读 <c>selfcheck</c> 命令**真实启动
/// 一次 Worker** 并等待退出，验证"这台机器能执行它"（被 Defender 隔离 / 损坏的安装会在这里失败）。
/// 等待上限与 powercfg 处理（PWR-02）同口径的 30 秒；超时或取消按整棵进程树终止并折算为结构化失败
/// （不抛出、不谎报成功）。stdout / stderr 两侧同时分块异步排空并保留有界尾部；子进程退出后只给管道
/// 有界排空宽限期（孙进程继承句柄不关闭 EOF 时绝不无限等待，绝不使用无界 <c>.Result</c> / 无参 <c>WaitForExit</c>）。
/// </summary>
public sealed class WorkerProcessRunner : IWorkerProcessRunner
{
    /// <summary>单次等待上限：Worker 只跑一个只读命令就退出，正常秒级；超时按失败处理（PWR-02 同值）。</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>进程退出 / 杀树后等待管道 EOF 的默认有界宽限期（覆盖正常落盘尾字节，短于任何挂死管道）。</summary>
    internal static readonly TimeSpan DefaultDrainGracePeriod = TimeSpan.FromSeconds(3);

    /// <summary>单路管道保留的最大字符尾部（防止子进程洪水输出撑大内存）。</summary>
    private const int MaxCapturedChars = 64 * 1024;

    /// <summary>写入 Error 文本的单路尾部摘录长度上限（完整有界尾部同时放在 StandardOutput / StandardError 字段）。</summary>
    private const int MaxErrorTailChars = 512;

    private readonly TimeSpan _timeout;
    private readonly TimeSpan _drainGracePeriod;

    public WorkerProcessRunner() : this(DefaultTimeout)
    {
    }

    /// <summary>测试接缝：注入压短的超时窗口，超时杀树用例不必等满 30 秒。</summary>
    internal WorkerProcessRunner(TimeSpan timeout) : this(timeout, DefaultDrainGracePeriod)
    {
    }

    /// <summary>测试接缝：同时注入压短的管道排空宽限期（验证孙进程持有句柄时仍能快速返回）。</summary>
    internal WorkerProcessRunner(TimeSpan timeout, TimeSpan drainGracePeriod)
    {
        _timeout = timeout;
        _drainGracePeriod = drainGracePeriod;
    }

    public WorkerProcessRunResult Run(string exePath, string arguments) =>
        Run(exePath, arguments, CancellationToken.None);

    public WorkerProcessRunResult Run(string exePath, string arguments, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return WorkerProcessRunResult.Fail("进程运行已取消（启动前取消，未启动进程）");
        }

        Process? process = null;
        var pid = 0;
        BoundedTailBuffer? stdout = null;
        BoundedTailBuffer? stderr = null;
        try
        {
            process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = arguments ?? string.Empty,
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

            pid = process.Id;
            stdout = new BoundedTailBuffer(MaxCapturedChars);
            stderr = new BoundedTailBuffer(MaxCapturedChars);

            // 分块读取并即时累积到尾部缓冲：即使孙进程持有管道导致 EOF 不到来，子进程已输出的尾部也已捕获。
            var stdoutPump = PumpAsync(process.StandardOutput, stdout);
            var stderrPump = PumpAsync(process.StandardError, stderr);

            var stopwatch = Stopwatch.StartNew();
            var cancelled = false;
            var exited = false;
            while (true)
            {
                if (process.HasExited)
                {
                    exited = true;
                    break;
                }

                if (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                var remainingMs = (_timeout - stopwatch.Elapsed).TotalMilliseconds;
                if (remainingMs <= 0)
                {
                    break;
                }

                // 有界轮询切片：取消响应与超时上界都不依赖管道 EOF。
                Thread.Sleep((int)Math.Min(50, Math.Max(1, remainingMs)));
            }

            if (!exited)
            {
                var termination = TryKillTree(process);
                DrainBounded(stdoutPump, stderrPump);
                var outText = stdout.Snapshot();
                var errText = stderr.Snapshot();
                var reason = cancelled
                    ? $"进程运行已取消，已执行进程树终止（{DescribeTermination(termination)}）"
                    : $"进程在 {_timeout.TotalSeconds:0} 秒内未退出（{DescribeTermination(termination)}）";
                return WorkerProcessRunResult.Fail(
                    reason + FormatTailSnippet(outText, errText),
                    termination,
                    pid) with
                {
                    StandardOutput = outText,
                    StandardError = errText,
                };
            }

            // 子进程已退出：只给管道一个有界排空宽限期（孙进程继承句柄未释放时到期即返回已捕获尾部）。
            DrainBounded(stdoutPump, stderrPump);
            var exitCode = process.ExitCode;
            return WorkerProcessRunResult.Ok(exitCode) with
            {
                StandardOutput = stdout.Snapshot(),
                StandardError = stderr.Snapshot(),
            };
        }
        catch (Exception ex)
        {
            ProcessTerminationOutcome? termination = null;
            if (process is not null)
            {
                try
                {
                    termination = TryKillTree(process);
                }
                catch (Exception)
                {
                    // 清理失败不掩盖原始异常原因。
                }
            }

            var outText = stdout?.Snapshot();
            var errText = stderr?.Snapshot();
            return WorkerProcessRunResult.Fail(
                $"启动或等待进程失败：{ex.Message}{FormatTailSnippet(outText, errText)}",
                termination) with
            {
                StandardOutput = outText,
                StandardError = errText,
            };
        }
        finally
        {
            process?.Dispose();
        }
    }

    /// <summary>
    /// 超时 / 取消清理：整棵树终止并做有界退出确认（最长 <see cref="ProcessTreeTermination.ConfirmationTimeoutMilliseconds"/>）。
    /// 排空回调刻意置为空：无参 <c>process.WaitForExit</c> 会等异步读取 EOF，孙进程持有管道句柄时会无限挂起；
    /// 尾部读取由调用方随后的有界宽限期完成。
    /// </summary>
    internal static ProcessTerminationOutcome TryKillTree(Process process)
    {
        return ProcessTreeTermination.Terminate(
            () => process.HasExited,
            () => process.Kill(entireProcessTree: true),
            ms => WaitForExitBounded(process, ms),
            static () => { });
    }

    private static bool WaitForExitBounded(Process process, int milliseconds)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited)
            {
                return true;
            }

            if (sw.ElapsedMilliseconds >= milliseconds)
            {
                return process.HasExited;
            }

            Thread.Sleep(20);
        }
    }

    private void DrainBounded(Task stdoutPump, Task stderrPump)
    {
        var graceMs = (int)Math.Clamp(_drainGracePeriod.TotalMilliseconds, 0, int.MaxValue);
        if (graceMs <= 0)
        {
            return;
        }

        try
        {
            _ = Task.WhenAll(stdoutPump, stderrPump).Wait(graceMs);
        }
        catch (Exception)
        {
            // 到期未排空（或管道在关闭中）：直接返回已捕获尾部，泵任务自行在流关闭后退出。
        }
    }

    private static async Task PumpAsync(StreamReader reader, BoundedTailBuffer target)
    {
        var buffer = new char[4096];
        try
        {
            while (true)
            {
                var read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                target.Append(buffer, read);
            }
        }
        catch (Exception)
        {
            // 句柄释放 / 外部关管道引起的读取异常不向外传播；已追加的尾部内容保留在 target。
        }
    }

    private static string FormatTailSnippet(string? stdout, string? stderr)
    {
        var builder = new StringBuilder();
        AppendSnippet(builder, "stdout 尾部", stdout);
        AppendSnippet(builder, "stderr 尾部", stderr);
        return builder.ToString();
    }

    private static void AppendSnippet(StringBuilder builder, string label, string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var trimmed = content.TrimEnd('\r', '\n', ' ');
        if (trimmed.Length == 0)
        {
            return;
        }

        var tail = trimmed.Length <= MaxErrorTailChars ? trimmed : trimmed[^MaxErrorTailChars..];
        builder.Append('；').Append(label).Append('：').Append(tail);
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

    /// <summary>有界尾部缓冲（只保留最近 N 字符，超限时从头丢弃，线程安全）。</summary>
    private sealed class BoundedTailBuffer(int maxChars)
    {
        private readonly object _sync = new();
        private readonly StringBuilder _builder = new();

        public void Append(char[] buffer, int count)
        {
            lock (_sync)
            {
                _builder.Append(buffer, 0, count);
                var excess = _builder.Length - maxChars;
                if (excess > 0)
                {
                    _builder.Remove(0, excess);
                }
            }
        }

        public string Snapshot()
        {
            lock (_sync)
            {
                return _builder.ToString();
            }
        }
    }
}
