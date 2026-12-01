using System.Diagnostics;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 进程映像路径查询适配器（FEAT-18）的真实进程验证：启动 cmd.exe 子进程查询其映像路径
/// （路径形态合法且文件真实存在）；不存在的 PID 按结构化失败返回（不抛出、不猜测）。
/// </summary>
[Trait("Category", "Process")]
public sealed class WindowsProcessIdentityVerifierTests
{
    [Fact]
    public void GetImagePath_RealProcess_ReturnsExistingImagePath()
    {
        var startInfo = new ProcessStartInfo("cmd.exe", "/c echo ok")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(startInfo)!;
        try
        {
            // 查询必须在进程存活期内进行（退出后的句柄查询会失败）。
            var result = new WindowsProcessIdentityVerifier().GetImagePath(process.Id);

            Assert.True(result.Succeeded, result.Error);
            Assert.False(string.IsNullOrWhiteSpace(result.ImagePath));
            Assert.EndsWith("cmd.exe", result.ImagePath!, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(result.ImagePath), $"映像路径必须真实存在：{result.ImagePath}");

            process.WaitForExit(10_000);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
            }
        }
    }

    [Fact]
    public void GetImagePath_NonexistentProcess_StructuredFailureWithoutThrowing()
    {
        // 不断言具体错误码（PID 复用窗口不可控），只断言结构化失败且无路径。
        var result = new WindowsProcessIdentityVerifier().GetImagePath(-1);

        Assert.False(result.Succeeded);
        Assert.Null(result.ImagePath);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }
}
