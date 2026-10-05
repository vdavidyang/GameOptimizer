using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>WMI 回调命令行构造（P4）：Worker 绝对路径引号包裹 + 明确工作目录，不依赖 PATH。</summary>
public sealed class WorkerCallbackCommandTests
{
    [Fact]
    public void Create_PathWithSpaces_QuotedAndWorkingDirectorySet()
    {
        var callback = WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

        Assert.Equal(
            "\"C:\\Program Files\\GameOptimizer\\Worker\\GameOptimizer.Worker.exe\" optimize-anticheat",
            callback.CommandLine);
        Assert.Equal(@"C:\Program Files\GameOptimizer\Worker", callback.WorkingDirectory);
    }

    [Fact]
    public void Create_PathWithoutSpaces_StillQuoted()
    {
        var callback = WorkerCallbackCommand.Create(@"C:\GO\Worker.exe", "selfcheck");

        Assert.Equal("\"C:\\GO\\Worker.exe\" selfcheck", callback.CommandLine);
        Assert.Equal(@"C:\GO", callback.WorkingDirectory);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_EmptyPath_Throws(string? workerExePath) =>
        Assert.Throws<ArgumentException>(() => WorkerCallbackCommand.Create(workerExePath!, "cmd"));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_EmptyCommand_Throws(string? command) =>
        Assert.Throws<ArgumentException>(() => WorkerCallbackCommand.Create(@"C:\GO\Worker.exe", command!));
}
