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
