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
/// powercfg 子进程运行器（PWR-02 / PWR-03）：
/// - **以固定全路径启动** <c>%WINDIR%\System32\powercfg.exe</c>，不按 PATH 解析 —— 维护 / 卸载以管理员或 SYSTEM
///   运行，工作目录与 PATH 均不可信，无路径的文件名可能被同名程序劫持；
/// - 参数经 <see cref="ProcessStartInfo.ArgumentList"/> 逐项传递，不做手工引号拼接 ——
///   方案名含 <c>"</c> 时不会被拆成多个参数或截断；
/// - stdout / stderr 双管道异步排空 —— 旧实现只读 stdout，stderr 只重定向不读取，撑满管道缓冲即死锁；
/// - 超时强制结束整个进程树、等待退出并**排空输出回调**后返回明确错误 —— 旧实现忽略 <c>WaitForExit</c> 返回值，
///   超时后读 <c>ExitCode</c> 抛异常、子进程残留，电源计划可能停在半创建状态；
/// - 输出按**系统** OEM 代码页解码（<c>GetOEMCP</c>，由"非 Unicode 程序的语言"决定），与用户文化无关 ——
///   旧实现按 <c>CurrentCulture</c> 取页，SYSTEM / 服务的当前文化常为 en-US（OEM 437），
///   解码中文方案名必然乱码；解码失败以替换字符兜底，绝不因个别字节抛异常。
/// </summary>
internal static partial class PowerCfgRunner
{
    /// <summary>单次 powercfg 的最长等待：超时即终止进程树（正常调用远低于该值）。</summary>
    public const int TimeoutMilliseconds = 30_000;

    /// <summary>
    /// powercfg 的固定全路径（<c>%WINDIR%\System32\powercfg.exe</c>，由 <see cref="Environment.SpecialFolder.System"/>
    /// 取得 System32 目录）：生产路径不依赖 PATH，也不依赖当前工作目录（PWR-03）。
    /// </summary>
    internal static string ExecutablePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "powercfg.exe");

    /// <summary>系统 OEM 代码页（GetOEMCP 的原始值；测试锁定"取系统页而非用户文化页"）。</summary>
    internal static uint OemCodePage { get; } = GetOemCodePageSafe();

    /// <summary>系统 OEM 代码页对应的编码（注册 CodePages provider + 替换兜底，首次访问时解析一次）。</summary>
    internal static Encoding ConsoleEncoding { get; } = ResolveConsoleEncoding();

    /// <summary>以固定全路径运行 powercfg（参数逐项传递）；进程无法启动时抛异常（与既有契约一致）。</summary>
    public static PowerCfgRunResult Run(IReadOnlyList<string> arguments) =>
        Run(ExecutablePath, arguments, TimeoutMilliseconds);

    /// <summary>
    /// powercfg 失败文本（null = 成功）：运行层失败（超时 / 无法启动 / 未退出）与退出码非 0 收敛为同一形态，
    /// stderr 非空时并入详情。适配器与状态检查器共用这一份判定（PWR-03），不再各自重复样板。
    /// </summary>
    internal static string? DescribeFailure(PowerCfgRunResult run, string command) =>
        run.Error is not null
            ? $"powercfg {command} 未能执行：{run.Error}"
            : run.ExitCode != 0
                ? $"powercfg {command} 退出码 {run.ExitCode}{StderrSuffix(run)}"
                : null;

    /// <summary>stderr 内容的失败详情片段（空 stderr 返回 null，避免在错误文本里留空片段）。</summary>
    internal static string? StderrDetail(PowerCfgRunResult run) =>
        string.IsNullOrWhiteSpace(run.StandardError) ? null : run.StandardError.TrimEnd();

    /// <summary>测试接缝：注入可执行文件与参数列表，用真实子进程确定性构造 stderr 洪水 / 超时场景（不触真实 powercfg）。</summary>
    internal static PowerCfgRunResult Run(string fileName, IReadOnlyList<string> arguments, int timeoutMilliseconds)
    {
        var startInfo = CreateStartInfo(fileName);
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return Execute(startInfo, fileName, timeoutMilliseconds);
    }

    /// <summary>
    /// 测试接缝：注入可执行文件与**原始命令行**（cmd.exe 的 <c>/c</c> 解析无法用 ArgumentList 稳定表达）。
    /// 生产代码只走 <see cref="Run(IReadOnlyList{string})"/> 的 ArgumentList 路径。
    /// </summary>
    internal static PowerCfgRunResult Run(string fileName, string arguments, int timeoutMilliseconds)
    {
        var startInfo = CreateStartInfo(fileName);
        startInfo.Arguments = arguments;
        return Execute(startInfo, fileName, timeoutMilliseconds);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName) =>
        new()
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = ConsoleEncoding,
            StandardErrorEncoding = ConsoleEncoding,
        };

    private static PowerCfgRunResult Execute(ProcessStartInfo startInfo, string fileName, int timeoutMilliseconds)
    {
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"无法启动 {fileName} 进程。");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        process.OutputDataReceived += (_, e) => AppendLine(stdout, e.Data);
        process.ErrorDataReceived += (_, e) => AppendLine(stderr, e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        if (!process.WaitForExit(timeoutMilliseconds))
        {
            // 终止后仍要排空回调（见 TerminateProcessTree），再读取已产生的尾部输出。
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

    private static string StderrSuffix(PowerCfgRunResult run) =>
        StderrDetail(run) is { } detail ? $"：{detail}" : string.Empty;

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
            // WaitForExit(int) 只等进程退出，不保证异步输出回调排空（PWR-03）。
            // 先有界等待终止生效，确认退出后再用无参 WaitForExit 排空回调，
            // 避免超时结果丢掉 kill 前已产生的尾部 stderr / stdout。
            if (process.WaitForExit(5_000))
            {
                process.WaitForExit();
            }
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

    /// <summary>系统 OEM 代码页（源生成封送 + 只从 System32 解析，SEC-04：本进程可能以 SYSTEM 运行）。</summary>
    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetOEMCP();
}
