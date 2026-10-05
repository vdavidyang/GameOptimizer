using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>powercfg 子进程运行器（输出按 OEM 代码页解码；powercfg 重定向输出不使用 UTF-8）。</summary>
internal static class PowerCfgRunner
{
    /// <summary>运行 powercfg 并返回（退出码, 输出）；进程无法启动时抛异常。</summary>
    public static (int ExitCode, string Output) Run(string arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "powercfg",
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = GetConsoleEncoding(),
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 powercfg 进程。");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(30_000);
        return (process.ExitCode, output);
    }

    private static Encoding GetConsoleEncoding()
    {
        try
        {
            return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch (Exception)
        {
            return Console.OutputEncoding;
        }
    }
}
