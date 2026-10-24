using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// powercfg 单次运行的结果（PWR-02）：stdout / stderr 分开收集；
/// <see cref="Error"/> 非 null 表示运行层失败（如超时被终止），此时 <see cref="ExitCode"/> 无意义（恒为 -1）。
/// <see cref="ProcessId"/> 是子进程 PID，仅供诊断与测试核对进程树已被终止。
/// </summary>
internal sealed record PowerCfgRunResult(int ExitCode, string Output, string StandardError, string? Error = null, int ProcessId = 0);

/// <summary>
/// powercfg 子进程运行器（PWR-02）：
/// - stdout / stderr 双管道异步排空 —— 旧实现只读 stdout，stderr 只重定向不读取，撑满管道缓冲即死锁；
/// - 超时强制结束整个进程树并返回明确错误 —— 旧实现忽略 <c>WaitForExit</c> 返回值，
///   超时后读 <c>ExitCode</c> 抛异常、子进程残留，电源计划可能停在半创建状态；
/// - 输出按**系统** OEM 代码页解码（<c>GetOEMCP</c>，由"非 Unicode 程序的语言"决定），与用户文化无关 ——
///   旧实现按 <c>CurrentCulture</c> 取页，SYSTEM / 服务的当前文化常为 en-US（OEM 437），
///   解码中文方案名必然乱码；解码失败以替换字符兜底，绝不因个别字节抛异常。
/// </summary>
internal static class PowerCfgRunner
{
    /// <summary>单次 powercfg 的最长等待：超时即终止进程树（正常调用远低于该值）。</summary>
    public const int TimeoutMilliseconds = 30_000;

    /// <summary>系统 OEM 代码页（GetOEMCP 的原始值；测试锁定"取系统页而非用户文化页"）。</summary>
    internal static uint OemCodePage { get; } = GetOemCodePageSafe();

    /// <summary>系统 OEM 代码页对应的编码（注册 CodePages provider + 替换兜底，首次访问时解析一次）。</summary>
    internal static Encoding ConsoleEncoding { get; } = ResolveConsoleEncoding();

    /// <summary>运行 powercfg 并返回（退出码, stdout, stderr）；进程无法启动时抛异常（与既有契约一致）。</summary>
    public static PowerCfgRunResult Run(string arguments) =>
        Run(PowerCfgFileName, arguments, TimeoutMilliseconds);

    /// <summary>测试接缝：注入可执行文件与超时，用真实子进程确定性构造 stderr 洪水 / 超时场景（不触真实 powercfg）。</summary>
    internal static PowerCfgRunResult Run(string fileName, string arguments, int timeoutMilliseconds)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = ConsoleEncoding,
            StandardErrorEncoding = ConsoleEncoding,
        };

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"无法启动 {fileName} 进程。");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => AppendLine(stdout, e.Data);
        process.ErrorDataReceived += (_, e) => AppendLine(stderr, e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (!process.WaitForExit(timeoutMilliseconds))
        {
            TerminateProcessTree(process);
            return new PowerCfgRunResult(
                ExitCode: -1,
                Output: stdout.ToString(),
                StandardError: stderr.ToString(),
                Error: $"{fileName} 在 {timeoutMilliseconds / 1000.0:0.#} 秒内未退出，已终止进程树",
                ProcessId: process.Id);
        }

        // 事件模式下的收尾：无参 WaitForExit 等待异步读取回调排空（进程已退出，立即返回），
        // 保证 stdout / stderr 在读取 ExitCode 前已完整。
        process.WaitForExit();
        return new PowerCfgRunResult(process.ExitCode, stdout.ToString(), stderr.ToString(), ProcessId: process.Id);
    }

    /// <summary>stderr 内容的失败详情片段（空 stderr 返回 null，避免在错误文本里留空片段）。</summary>
    internal static string? StderrDetail(PowerCfgRunResult run) =>
        string.IsNullOrWhiteSpace(run.StandardError) ? null : run.StandardError.TrimEnd();

    private static void AppendLine(StringBuilder target, string? line)
    {
        if (line is null)
        {
            return; // 流结束标记
        }

        lock (target)
        {
            target.AppendLine(line);
        }
    }

    private static void TerminateProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // 进程在超时与终止之间自行退出：超时事实已由返回值承载，终止失败无需再报告。
        }

        try
        {
            process.WaitForExit(5_000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // 句柄失效不影响"已终止"结论。
        }
    }

    private static uint GetOemCodePageSafe()
    {
        try
        {
            return GetOEMCP();
        }
        catch (Exception)
        {
            // kernel32 恒在，理论上不可达；退回用户文化推算，至少不阻断电源计划操作。
            return (uint)CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
        }
    }

    private static Encoding ResolveConsoleEncoding()
    {
        TryRegisterCodePagesProvider();
        try
        {
            return Encoding.GetEncoding(
                (int)OemCodePage,
                EncoderFallback.ReplacementFallback,
                DecoderFallback.ReplacementFallback);
        }
        catch (Exception)
        {
            // 旧实现的后备：拿不到系统 OEM 页时退回控制台代码页。
            return Console.OutputEncoding;
        }
    }

    private static void TryRegisterCodePagesProvider()
    {
        try
        {
            // 936 / 437 等代码页在 .NET 上需要 CodePages provider；重复注册或宿主已注册时忽略。
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
        catch (Exception)
        {
            // provider 不可用时由 ResolveConsoleEncoding 的兜底承接。
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    private const string PowerCfgFileName = "powercfg";
}
