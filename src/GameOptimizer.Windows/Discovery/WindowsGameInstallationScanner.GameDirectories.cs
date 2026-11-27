using System.Text.RegularExpressions;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// SCAN-02 分域：各目录来源共用的游戏目录扫描与噪音筛（partial
/// <see cref="WindowsGameInstallationScanner"/>）。递归深度 / 候选上限 / 重解析点不跟随 /
/// 噪音文件名筛在这里单点维护（SCAN-02：遍历响应取消，取消异常原样上抛）。
/// </summary>
public sealed partial class WindowsGameInstallationScanner
{
    /// <summary>
    /// 游戏根目录内的候选可执行文件：递归至 <see cref="MaxScanDepth"/>，跳过噪音名与重解析点，
    /// 按文件大小降序最多保留 <see cref="MaxCandidatesPerGameRoot"/> 个（主进程几乎总是最大的）。
    /// 返回 (可执行文件所在目录, 完整路径)，按大小降序。SCAN-02：可选取消令牌，目录遍历中响应取消
    /// （<see cref="OperationCanceledException"/> 原样上抛，不被"根目录不可读即无候选"吞掉）。
    /// </summary>
    internal static IReadOnlyList<(string Directory, string Executable)> CollectGameExecutables(
        string gameRoot, CancellationToken cancellationToken = default)
    {
        var found = new List<(string Directory, string Executable, long Size)>();
        try
        {
            CollectGameExecutablesRecursive(gameRoot, depth: 0, found, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 根目录不可读即无候选（取消除外，原样上抛）。
        }

        return found
            .OrderByDescending(entry => entry.Size)
            .ThenBy(entry => entry.Executable, StringComparer.OrdinalIgnoreCase)
            .Take(MaxCandidatesPerGameRoot)
            .Select(entry => (entry.Directory, entry.Executable))
            .ToList();
    }

    private static void CollectGameExecutablesRecursive(
        string directory, int depth, List<(string Directory, string Executable, long Size)> found,
        CancellationToken cancellationToken)
    {
        // SCAN-02：每进入一个目录先检查取消——目录遍历是扫描的主要耗时，取消在这里真实生效。
        cancellationToken.ThrowIfCancellationRequested();

        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*.exe");
        }
        catch (Exception)
        {
            return;
        }

        foreach (var file in files)
        {
            if (IsNoiseExecutable(Path.GetFileNameWithoutExtension(file)))
            {
                continue;
            }

            long size = 0;
            try
            {
                size = new FileInfo(file).Length;
            }
            catch (Exception)
            {
                // 大小不可得按 0 参与（排序时靠后）。
            }

            found.Add((directory, file, size));
        }

        if (depth >= MaxScanDepth)
        {
            return;
        }

        string[] children;
        try
        {
            children = Directory.GetDirectories(directory);
        }
        catch (Exception)
        {
            return;
        }

        foreach (var child in children)
        {
            try
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }
            }
            catch (Exception)
            {
                continue;
            }

            CollectGameExecutablesRecursive(child, depth + 1, found, cancellationToken);
        }
    }

    /// <summary>噪音可执行文件名（不含扩展名）：安装器 / 运行库 / 崩溃报告 / 反作弊服务等
    /// 从不作为游戏进程加入列表的条目。前缀匹配（大小写不敏感）外，带两段以上点分版本号的
    /// 文件名（如 <c>nba_0.98.243.3070_...exe</c>、<c>QT3.0.0.4.exe</c>）按安装包 / 补丁包过滤，
    /// 以"卸载"结尾的文件名按卸载器过滤。</summary>
    internal static bool IsNoiseExecutable(string executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
        {
            return true;
        }

        return NoiseExecutablePrefixes.Any(prefix =>
                   executableName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
               || executableName.EndsWith("卸载", StringComparison.Ordinal)
               || VersionedFileNamePattern.IsMatch(executableName);
    }

    /// <summary>"名字 + 两段以上点分版本号"形态：游戏主进程不用这种命名，安装包 / 补丁包常见。</summary>
    private static readonly Regex VersionedFileNamePattern =
        new(@"^[A-Za-z][A-Za-z0-9_ -]*\d+(\.\d+){2,}", RegexOptions.Compiled);

    private static readonly string[] NoiseExecutablePrefixes =
    [
        "unins", "setup", "install", "update", "patch", "crash", "debug", "bugreport", "report",
        "redist", "vcredist", "vc_redist", "dxsetup", "dxwebsetup", "directx", "dotnet", "prereq",
        "bootstrapper", "eula", "readme", "help", "7z", "winrar", "unrar",
        "easyanticheat", "eaceos", "beservice", "beclient", "sguard", "anticheat",
        "vgc", "vgtray", "riotclient", "unitycrashhandler", "launcher", "steamerror",
        // 实机扫描（FEAT-16）暴露的启动器运行库形态：依赖安装、修复工具、平台组件与反作弊辅助。
        "common", "dependencies", "dependency", "deploy", "diag", "dx_", "ndp", "kb",
        "microsoftedge", "tgp", "wegame", "zip", "ace-", "tguard", "tp3", "ffmpeg", "tinydl",
        "qqbrowser", "tphelper", "taslogin", "repair", "webhost",
    ];

    /// <summary>进程名归一化（预设匹配用）：去 <c>.exe</c> 后缀、去两端空白；大小写不敏感比较由调用方处理。</summary>
    internal static string GetExeBaseName(string process)
    {
        var trimmed = process.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }
}
