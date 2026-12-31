using System.Diagnostics;
using System.Text;
using GameOptimizer.Windows.SystemInterop;
using GameOptimizer.Core.Maintenance;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// Worker 试运行适配器（FEAT-33）的真实进程回归：以 <c>cmd.exe</c> 作为可控替身，锁定
/// "退出码透传、启动失败折算结构化失败、超时杀树不挂起"三个行为；全部只读、零系统写入面。
/// </summary>
public sealed class WorkerProcessRunnerTests
{
    private const string Cmd = "cmd.exe";

    [Fact]
    public void Run_NormalExit_TransfersExitCode()
    {
        var result = new WorkerProcessRunner().Run(Cmd, "/c exit 5");

        Assert.True(result.Succeeded);
        Assert.Equal(5, result.ExitCode);
        Assert.Null(result.Error);
    }

    [Fact]
    public void Run_MissingExecutable_StructuredFailureWithoutThrow()
    {
        var result = new WorkerProcessRunner().Run(@"C:\GameOptimizerTests\definitely-missing.exe", "selfcheck");

        Assert.False(result.Succeeded);
        Assert.Null(result.ExitCode);
        Assert.NotEmpty(result.Error!);
    }

    [Fact]
    public void Run_NoExitWithinTimeout_KillsTreeAndReportsFailure()
    {
        // ping 拖满 3 秒，超时窗压到 1 秒 → 等待超时、杀树、结构化失败（用例总时长约 1 秒，确定性）。
        var runner = new WorkerProcessRunner(TimeSpan.FromSeconds(1));

        var result = runner.Run(Cmd, "/c ping -n 3 127.0.0.1 > nul");

        Assert.False(result.Succeeded);
        Assert.Null(result.ExitCode);
        Assert.Contains("未退出", result.Error!);
        Assert.Equal(GameOptimizer.Core.Maintenance.ProcessTerminationOutcome.TreeKilled, result.TerminationOutcome);
        Assert.True(result.ProcessId > 0);
    }

    /// <summary>
    /// 孙进程继承并持有 stdout/stderr 管道句柄 8 秒，直接子进程约 0.5 秒退出（退出码 7）：
    /// Run 必须在有界排空宽限期后返回（远早于 8 秒管道 EOF），绝不因 <c>.Result</c> 无限阻塞，
    /// 且已输出的 stdout / stderr 尾部已捕获。
    /// </summary>
    [Fact]
    public void Run_GrandchildHoldsPipeAfterChildExit_BoundedDrainGraceReturnsWithoutHang()
    {
        const string script =
            "$psi = [System.Diagnostics.ProcessStartInfo]::new('powershell.exe', '-NoProfile -Command Start-Sleep -Seconds 8'); " +
            "$psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; " +
            "[void][System.Diagnostics.Process]::Start($psi); " +
            "[Console]::Out.Write('grandchild-test-out-marker'); [Console]::Out.Flush(); " +
            "[Console]::Error.Write('grandchild-test-err-marker'); [Console]::Error.Flush(); " +
            "exit 7";
        var runner = new WorkerProcessRunner(TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();

        var result = runner.Run("powershell.exe", PowerShellEncodedArgs(script));
        sw.Stop();

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(7, result.ExitCode);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(6), $"子进程退出后不得等待孙进程持有的管道 EOF（实际耗时 {sw.Elapsed.TotalSeconds:0.##} 秒）");
        Assert.Contains("grandchild-test-out-marker", result.StandardOutput);
        Assert.Contains("grandchild-test-err-marker", result.StandardError);
    }

    /// <summary>
    /// 超时杀树：子进程派生同样继承管道的孙进程后自身也长睡（两者共同撑住 15 秒）。
    /// 必须在超时窗口内有界终止进程树并返回，已捕获的 stdout/stderr 尾部同时出现在字段与 Error 说明中。
    /// </summary>
    [Fact]
    public void Run_TimeoutWithInheritedPipeGrandchild_KillsTreeAndReturnsCapturedTails()
    {
        const string script =
            "$psi = [System.Diagnostics.ProcessStartInfo]::new('powershell.exe', '-NoProfile -Command Start-Sleep -Seconds 15'); " +
            "$psi.UseShellExecute = $false; $psi.CreateNoWindow = $true; " +
            "[void][System.Diagnostics.Process]::Start($psi); " +
            "[Console]::Out.Write('timeout-stdout-tail-marker'); [Console]::Out.Flush(); " +
            "[Console]::Error.Write('timeout-stderr-tail-marker'); [Console]::Error.Flush(); " +
            "Start-Sleep -Seconds 15";
        var runner = new WorkerProcessRunner(TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();

        var result = runner.Run("powershell.exe", PowerShellEncodedArgs(script));
        sw.Stop();

        Assert.False(result.Succeeded);
        Assert.Null(result.ExitCode);
        Assert.Equal(ProcessTerminationOutcome.TreeKilled, result.TerminationOutcome);
        Assert.NotNull(result.ProcessId);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"超时后不得在孙进程管道上挂起（实际耗时 {sw.Elapsed.TotalSeconds:0.##} 秒）");
        Assert.Contains("未退出", result.Error);
        Assert.Contains("timeout-stdout-tail-marker", result.StandardOutput);
        Assert.Contains("timeout-stderr-tail-marker", result.StandardError);
        Assert.Contains("timeout-stdout-tail-marker", result.Error);
        Assert.Contains("timeout-stderr-tail-marker", result.Error);
    }

    [Fact]
    public void Run_PreCanceledToken_ReturnsStructuredFailureWithoutStartingProcess()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var runner = new WorkerProcessRunner(TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(200));

        var result = runner.Run("powershell.exe", "-NoProfile -Command exit 0", cts.Token);

        Assert.False(result.Succeeded);
        Assert.Null(result.ProcessId);
        Assert.Contains("未启动进程", result.Error);
    }

    /// <summary>取消令牌（经 IWorkerProcessRunner 接口带令牌重载调用）：压过 30 秒超时窗口在取消时立即杀树并返回已捕获尾部。</summary>
    [Fact]
    public void Run_CancellationMidRun_KillsTreeAndReturnsCapturedTailsViaInterfaceOverload()
    {
        const string script =
            "[Console]::Out.Write('cancel-stdout-marker'); [Console]::Out.Flush(); " +
            "[Console]::Error.Write('cancel-stderr-marker'); [Console]::Error.Flush(); " +
            "Start-Sleep -Seconds 30";
        IWorkerProcessRunner runner = new WorkerProcessRunner(TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(300));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(900));
        var sw = Stopwatch.StartNew();

        var result = runner.Run("powershell.exe", PowerShellEncodedArgs(script), cts.Token);
        sw.Stop();

        Assert.False(result.Succeeded);
        Assert.Equal(ProcessTerminationOutcome.TreeKilled, result.TerminationOutcome);
        Assert.Contains("取消", result.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"取消后应有界返回（实际耗时 {sw.Elapsed.TotalSeconds:0.##} 秒）");
        Assert.Contains("cancel-stdout-marker", result.StandardOutput);
        Assert.Contains("cancel-stderr-marker", result.StandardError);
    }

    private static string PowerShellEncodedArgs(string script) =>
        "-NoLogo -NoProfile -NonInteractive -EncodedCommand "
        + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    [Theory]
    [InlineData(ProcessTerminationOutcome.ExitedBeforeKill, "进程在终止前自行退出")]
    [InlineData(ProcessTerminationOutcome.TreeKilled, "已终止进程树（已确认）")]
    [InlineData(ProcessTerminationOutcome.KillFailed, "终止进程树失败")]
    [InlineData(ProcessTerminationOutcome.ExitUnknown, "无法确认进程树是否退出")]
    public void DescribeTermination_ReportsEveryStructuredOutcome(
        ProcessTerminationOutcome outcome,
        string expected)
    {
        Assert.Equal(expected, WorkerProcessRunner.DescribeTerminationForTest(outcome));
    }
}
