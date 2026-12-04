using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using GameOptimizer.Core.Maintenance;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// powercfg 单次运行的结果（PWR-02）：stdout / stderr 分开收集；
/// <see cref="Error"/> 非 null 表示运行层失败（如超时被终止），此时 <see cref="ExitCode"/> 无意义（恒为 -1）。
/// <see cref="ProcessId"/> 是子进程 PID，仅供诊断与测试核对进程树已被终止。
/// </summary>
internal sealed record PowerCfgRunResult(
    int ExitCode,
    string Output,
    string StandardError,
    string? Error = null,
    int ProcessId = 0,
    ProcessTerminationOutcome? TerminationOutcome = null);

internal sealed record PowerCfgEncodingResolution(uint OemCodePage, Encoding? Encoding, string? Error)
{
    internal bool Succeeded => Encoding is not null && Error is null;
}

/// <summary>
/// powercfg 子进程运行器（PWR-02 / PWR-03）：
/// - **以固定全路径启动** <c>%WINDIR%\System32\powercfg.exe</c>，不按 PATH 解析 —— 维护 / 卸载以管理员或 SYSTEM
///   运行，工作目录与 PATH 均不可信，无路径的文件名可能被同名程序劫持；
/// - 参数经 <see cref="ProcessStartInfo.ArgumentList"/> 逐项传递，不做手工引号拼接 ——
///   方案名含 <c>"</c> 时不会被拆成多个参数或截断；
/// - stdout / stderr 双管道异步排空 —— 旧实现只读 stdout，stderr 只重定向不读取，撑满管道缓冲即死锁；
    /// - 超时强制结束整个进程树、等待退出并**排空输出回调**后返回明确错误 —— 终止结局必须可确认，
    ///   不把杀树失败或状态未知报告成成功清理；
    /// - 输出按**系统** OEM 代码页解码（<c>GetOEMCP</c>，由"非 Unicode 程序的语言"决定），与用户文化无关；
    ///   无法确认系统代码页或对应编码时，运行层 fail-closed，不猜用户文化 / 控制台编码。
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

    private static readonly PowerCfgEncodingResolution EncodingResolution = ResolveEncoding(
        GetOEMCP,
        () => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance),
        codePage => Encoding.GetEncoding(
            codePage,
            EncoderFallback.ReplacementFallback,
            DecoderFallback.ReplacementFallback));

    /// <summary>系统 OEM 代码页（GetOEMCP 的原始值；失败时为 0，不使用用户文化猜测）。</summary>
    internal static uint OemCodePage => EncodingResolution.OemCodePage;

    /// <summary>系统 OEM 代码页对应的编码；不可确认时为 null，所有生产运行在此之前失败。</summary>
    internal static Encoding? ConsoleEncoding => EncodingResolution.Encoding;

    internal static string? EncodingError => EncodingResolution.Error;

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
        => RunWithEncoding(fileName, arguments, timeoutMilliseconds, ConsoleEncoding, EncodingError);

    internal static PowerCfgRunResult RunWithEncodingForTest(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMilliseconds,
        PowerCfgEncodingResolution encoding)
        => RunWithEncoding(fileName, arguments, timeoutMilliseconds, encoding.Encoding, encoding.Error);

    private static PowerCfgRunResult RunWithEncoding(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMilliseconds,
        Encoding? encoding,
        string? encodingError)
    {
        if (encoding is null)
        {
            return new PowerCfgRunResult(-1, string.Empty, string.Empty, encodingError ?? "系统 OEM 编码不可用");
        }

        var startInfo = CreateStartInfo(fileName, encoding);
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
        => RunWithEncoding(fileName, arguments, timeoutMilliseconds, ConsoleEncoding, EncodingError);

    internal static PowerCfgRunResult RunWithEncodingForTest(
        string fileName,
        string arguments,
        int timeoutMilliseconds,
        PowerCfgEncodingResolution encoding)
        => RunWithEncoding(fileName, arguments, timeoutMilliseconds, encoding.Encoding, encoding.Error);

    private static PowerCfgRunResult RunWithEncoding(
        string fileName,
        string arguments,
        int timeoutMilliseconds,
        Encoding? encoding,
        string? encodingError)
    {
        if (encoding is null)
        {
            return new PowerCfgRunResult(-1, string.Empty, string.Empty, encodingError ?? "系统 OEM 编码不可用");
        }

        var startInfo = CreateStartInfo(fileName, encoding);
        startInfo.Arguments = arguments;
        return Execute(startInfo, fileName, timeoutMilliseconds);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, Encoding encoding) =>
        new()
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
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
            var termination = TerminateProcessTree(process);
            return new PowerCfgRunResult(
                ExitCode: -1,
                Output: stdout.ToString(),
                StandardError: stderr.ToString(),
                Error: $"{fileName} 在 {timeoutMilliseconds / 1000.0:0.#} 秒内未退出（{DescribeTermination(termination)}）",
                ProcessId: process.Id,
                TerminationOutcome: termination);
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

    internal static ProcessTerminationOutcome TerminateProcessTree(Process process)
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

    internal static PowerCfgEncodingResolution ResolveEncodingForTest(
        Func<uint> getOemCodePage,
        Action registerProvider,
        Func<int, Encoding> getEncoding) => ResolveEncoding(getOemCodePage, registerProvider, getEncoding);

    private static PowerCfgEncodingResolution ResolveEncoding(
        Func<uint> getOemCodePage,
        Action registerProvider,
        Func<int, Encoding> getEncoding)
    {
        try
        {
            var codePage = getOemCodePage();
            if (codePage == 0)
            {
                return new(0, null, "GetOEMCP 返回 0，无法确认系统 OEM 代码页");
            }

            try
            {
                registerProvider();
            }
            catch (Exception ex)
            {
                return new(codePage, null, $"注册系统 OEM 代码页 provider 失败：{ex.Message}");
            }

            try
            {
                var encoding = getEncoding((int)codePage);
                return new(codePage, encoding, null);
            }
            catch (Exception ex)
            {
                return new(codePage, null, $"解析系统 OEM 代码页 {codePage} 失败：{ex.Message}");
            }
        }
        catch (Exception ex)
        {
            return new(0, null, $"读取系统 OEM 代码页失败：{ex.Message}");
        }
    }

    /// <summary>系统 OEM 代码页（源生成封送 + 只从 System32 解析，SEC-04：本进程可能以 SYSTEM 运行）。</summary>
    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetOEMCP();
}
