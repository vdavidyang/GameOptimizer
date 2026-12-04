using System.Diagnostics;
using System.Text;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// PowerCfgRunner 的子进程行为回归（PWR-02）。旧实现的三个缺陷在这里各有确定性用例：
/// - stderr 只重定向不读取 → 撑满管道缓冲即死锁（stderr 洪水用例：旧实现下该用例永远等不到进程退出）；
/// - WaitForExit 返回值被忽略 → 超时后读 ExitCode 抛异常且子进程残留（超时用例断言返回明确错误、PID 已退出）；
/// - 编码按用户文化取页 → SYSTEM 上下文解码中文方案名乱码（编码用例锁定"系统 OEM 页"来源）。
/// 全部经测试接缝注入 cmd.exe / ping 构造，不触真实 powercfg、不做任何系统写入。
/// </summary>
public sealed class PowerCfgRunnerTests
{
    [Fact]
    public void Run_StderrFlood_CompletesAndCollectsStderr()
    {
        // 4000 行 ≈ 100 KB，远超管道缓冲：旧实现（从不读 stderr）在此死锁。
        var run = PowerCfgRunner.Run(
            "cmd.exe",
            "/c \"for /l %i in (1,1,4000) do @echo pipe-flood-payload 1>&2\"",
            PowerCfgRunner.TimeoutMilliseconds);

        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("pipe-flood-payload", run.StandardError);
        Assert.True(run.ProcessId > 0);
    }

    [Fact]
    public void Run_BothPipesFlood_DrainsBothAndKeepsThemSeparate()
    {
        var run = PowerCfgRunner.Run(
            "cmd.exe",
            "/c \"(for /l %i in (1,1,2000) do @echo stdout-flood) & (for /l %j in (1,1,2000) do @echo stderr-flood 1>&2)\"",
            PowerCfgRunner.TimeoutMilliseconds);

        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("stdout-flood", run.Output);
        Assert.Contains("stderr-flood", run.StandardError);
        Assert.DoesNotContain("stderr-flood", run.Output);
        Assert.DoesNotContain("stdout-flood", run.StandardError);
    }

    [Fact]
    public void Run_PreservesExitCode_KeepsStdoutAndStderrSeparate()
    {
        var run = PowerCfgRunner.Run(
            "cmd.exe",
            "/c \"echo on-stdout & echo on-stderr 1>&2 & exit /b 7\"",
            PowerCfgRunner.TimeoutMilliseconds);

        Assert.Null(run.Error);
        Assert.Equal(7, run.ExitCode);
        Assert.Contains("on-stdout", run.Output);
        Assert.DoesNotContain("on-stdout", run.StandardError);
        Assert.Contains("on-stderr", run.StandardError);
        Assert.DoesNotContain("on-stderr", run.Output);
    }

    [Fact]
    public void Run_Timeout_TerminatesProcessTreeAndReturnsError()
    {
        var run = PowerCfgRunner.Run("ping", "-n 60 127.0.0.1", timeoutMilliseconds: 1_000);

        Assert.NotNull(run.Error);
        Assert.Contains("已终止进程树", run.Error);
        Assert.Equal(-1, run.ExitCode);
        Assert.Equal(GameOptimizer.Core.Maintenance.ProcessTerminationOutcome.TreeKilled, run.TerminationOutcome);

        // 超时的子进程必须真的被终止（无残留）：PID 已退出或已不存在。
        Process? leftover;
        try
        {
            leftover = Process.GetProcessById(run.ProcessId);
        }
        catch (ArgumentException)
        {
            leftover = null; // 进程已退出并回收
        }

        Assert.True(leftover is null || leftover.WaitForExit(5_000), "超时的子进程仍在运行，进程树未被终止");
    }

    [Fact]
    public void Run_Timeout_DrainsOutputProducedBeforeKill()
    {
        // 先写 stderr 标记再挂起：超时杀树后仍须把已产生的尾部输出带回（PWR-03 排空收尾）。
        var run = PowerCfgRunner.Run(
            "cmd.exe",
            "/c \"echo timeout-tail 1>&2 & ping -n 60 127.0.0.1 >nul\"",
            timeoutMilliseconds: 1_500);

        Assert.NotNull(run.Error);
        Assert.Contains("已终止进程树", run.Error);
        Assert.Contains("timeout-tail", run.StandardError);
        Assert.Equal(GameOptimizer.Core.Maintenance.ProcessTerminationOutcome.TreeKilled, run.TerminationOutcome);
    }

    [Fact]
    public void ExecutablePath_IsRootedSystem32PowerCfg()
    {
        var path = PowerCfgRunner.ExecutablePath;

        Assert.True(Path.IsPathRooted(path), path);
        Assert.Equal("powercfg.exe", Path.GetFileName(path), ignoreCase: true);
        Assert.Equal("System32", Path.GetFileName(Path.GetDirectoryName(path)), ignoreCase: true);
        Assert.True(File.Exists(path), path);
    }

    [Fact]
    public void Run_ArgumentListOverload_PassesArgumentsAndReturnsOutput()
    {
        var run = PowerCfgRunner.Run("cmd.exe", ["/c", "echo arg-list-ok"], PowerCfgRunner.TimeoutMilliseconds);

        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("arg-list-ok", run.Output);
    }

    [Fact]
    public void Run_MissingExecutable_Throws()
    {
        // 启动失败保持既有契约：异常上抛，由调用方折算为失败（电源计划用例的补偿路径依赖它）。
        Assert.ThrowsAny<Exception>(() =>
            PowerCfgRunner.Run("definitely-not-a-real-pwr02-exe.exe", "/noop", 1_000));
    }

    [Fact]
    public void ConsoleEncoding_FollowsSystemOemCodePage_NotUserCulture()
    {
        Assert.Equal((int)PowerCfgRunner.OemCodePage, PowerCfgRunner.ConsoleEncoding!.CodePage);
        Assert.InRange(PowerCfgRunner.OemCodePage, 1u, uint.MaxValue - 1);
    }

    [Fact]
    public void ConsoleEncoding_DecodesSystemOemOutput()
    {
        var run = PowerCfgRunner.Run("cmd.exe", "/c \"echo 游戏专用高性能\"", PowerCfgRunner.TimeoutMilliseconds);

        Assert.Null(run.Error);
        Assert.Equal(0, run.ExitCode);
        if (PowerCfgRunner.OemCodePage == 936)
        {
            // 中文系统区域：cmd 按 OEM 936 输出，解码必须还原中文方案名
            // （旧实现按用户文化取页，SYSTEM / en-US 文化上下文下会是乱码）。
            Assert.Contains("游戏专用高性能", run.Output);
        }
        else
        {
            // 非 936 区域：系统 OEM 页无法表示中文，只要求解码不产生替换字符、ASCII 部分原样。
            Assert.DoesNotContain("\uFFFD", run.Output);
        }
    }

    [Fact]
    public void ConsoleEncoding_DecodeFallback_NeverThrowsOnArbitraryBytes()
    {
        // 锁定替换兜底配置：个别非法字节绝不把一次电源计划查询变成异常。
        var decoded = PowerCfgRunner.ConsoleEncoding!.GetString([0x81, 0xFF, 0xFE, 0x40]);
        Assert.NotNull(decoded);
    }

    [Fact]
    public void EncodingResolution_GetOemCodePageFailure_IsStructuredAndFailClosed()
    {
        var result = PowerCfgRunner.ResolveEncodingForTest(
            () => throw new InvalidOperationException("oem unavailable"),
            () => { },
            _ => Encoding.UTF8);

        Assert.False(result.Succeeded);
        Assert.Null(result.Encoding);
        Assert.Contains("读取系统 OEM 代码页失败", result.Error);
    }

    [Fact]
    public void EncodingResolution_ProviderFailure_IsStructuredAndFailClosed()
    {
        var result = PowerCfgRunner.ResolveEncodingForTest(
            () => 936,
            () => throw new InvalidOperationException("provider unavailable"),
            _ => Encoding.UTF8);

        Assert.False(result.Succeeded);
        Assert.Null(result.Encoding);
        Assert.Contains("注册系统 OEM 代码页 provider 失败", result.Error);
    }

    [Fact]
    public void EncodingResolution_EncodingFailure_IsStructuredAndFailClosed()
    {
        var result = PowerCfgRunner.ResolveEncodingForTest(
            () => 936,
            () => { },
            _ => throw new NotSupportedException("encoding unavailable"));

        Assert.False(result.Succeeded);
        Assert.Null(result.Encoding);
        Assert.Contains("解析系统 OEM 代码页 936 失败", result.Error);
    }

    [Fact]
    public void EncodingResolution_ValidSystemCodePage_Succeeds()
    {
        var result = PowerCfgRunner.ResolveEncodingForTest(
            () => 65001,
            () => { },
            codePage => Encoding.GetEncoding(codePage));

        Assert.True(result.Succeeded);
        Assert.Equal(65001u, result.OemCodePage);
        Assert.Equal(65001, result.Encoding!.CodePage);
    }

    [Fact]
    public void Run_WhenEncodingIsUnavailable_FailsBeforeStartingProcess()
    {
        var resolution = new PowerCfgEncodingResolution(936, null, "encoding unavailable");

        var listResult = PowerCfgRunner.RunWithEncodingForTest(
            "definitely-not-started.exe", ["/noop"], 1_000, resolution);
        var commandLineResult = PowerCfgRunner.RunWithEncodingForTest(
            "definitely-not-started.exe", "/noop", 1_000, resolution);

        Assert.Contains("encoding unavailable", listResult.Error);
        Assert.Contains("encoding unavailable", commandLineResult.Error);
        Assert.Equal(-1, listResult.ExitCode);
        Assert.Equal(-1, commandLineResult.ExitCode);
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
        Assert.Equal(expected, PowerCfgRunner.DescribeTerminationForTest(outcome));
    }
}
