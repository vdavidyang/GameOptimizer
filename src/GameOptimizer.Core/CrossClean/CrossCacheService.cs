namespace GameOptimizer.Core.CrossClean;

/// <summary>
/// 英雄联盟 Cross 文件夹清理用例（P3-5）。
/// 安全边界：只允许清理经过校验的目标 Cross 目录——必须以 "Cross" 命名（不区分大小写）、
/// 必须已存在；路径探测与进程扫描经由适配器接口（实现位于 GameOptimizer.Windows），
/// 删除为 BCL 文件操作（可离线测试）。进程占用与逐项失败如实报告。
/// </summary>
public sealed class CrossCacheService : ICrossCacheCleaner
{
    /// <summary>检测游戏/客户端是否运行时关注的进程（与 PS 版一致；文件占用会导致删除失败）。</summary>
    public static readonly string[] LeagueProcessNames =
    [
        "LeagueClient",
        "LeagueClientUx",
        "LeagueClientUxRender",
        "League of Legends",
    ];

    private readonly ILoLPathProber _prober;
    private readonly IRunningProcessScanner _scanner;

    public CrossCacheService(ILoLPathProber prober, IRunningProcessScanner scanner)
    {
        _prober = prober;
        _scanner = scanner;
    }

    public CrossCleanResult Clean(CrossCleanRequest request)
    {
        string? installRoot;
        if (!string.IsNullOrWhiteSpace(request.ManualInstallPath))
        {
            installRoot = _prober.ResolveCrossFolderRoot(request.ManualInstallPath);
            if (installRoot is null)
            {
                return CrossCleanResult.Fail("该目录下找不到 Cross 文件夹，请检查路径是否正确");
            }
        }
        else
        {
            installRoot = _prober.FindInstallPathWithCross();
            if (installRoot is null)
            {
                return CrossCleanResult.Fail("未找到英雄联盟安装路径");
            }
        }

        var crossPath = Path.Combine(installRoot, "Cross");
        if (!IsValidCrossDirectory(crossPath))
        {
            return CrossCleanResult.Fail($"目标路径不是有效的 Cross 目录：{crossPath}");
        }

        var running = _scanner.FindRunning(LeagueProcessNames);
        if (running.Count > 0 && !request.IgnoreRunningProcesses)
        {
            return new CrossCleanResult
            {
                Succeeded = false,
                Error = "检测到英雄联盟相关进程正在运行，文件可能被占用；请先关闭游戏/客户端，或在确认后重试",
                CrossPath = crossPath,
                RunningProcesses = running,
            };
        }

        string[] entries;
        try
        {
            entries = Directory.GetFileSystemEntries(crossPath);
        }
        catch (Exception ex)
        {
            return CrossCleanResult.Fail($"读取 Cross 目录失败：{ex.Message}");
        }

        if (entries.Length == 0)
        {
            return new CrossCleanResult { Succeeded = true, CrossPath = crossPath, WasEmpty = true };
        }

        var failedItems = new List<string>();
        foreach (var entry in entries)
        {
            try
            {
                if (Directory.Exists(entry))
                {
                    Directory.Delete(entry, recursive: true);
                }
                else
                {
                    File.Delete(entry);
                }
            }
            catch (Exception)
            {
                failedItems.Add(entry);
            }
        }

        return failedItems.Count == 0
            ? new CrossCleanResult { Succeeded = true, CrossPath = crossPath }
            : new CrossCleanResult
            {
                Succeeded = false,
                Error = $"有 {failedItems.Count} 个项目删除失败（请以管理员身份运行，并确认游戏/客户端已完全关闭后重试）",
                CrossPath = crossPath,
                FailedItems = failedItems,
            };
    }

    /// <summary>目标校验：路径非空、绝对、目录存在且叶子目录名为 "Cross"（不区分大小写）。</summary>
    internal static bool IsValidCrossDirectory(string? crossPath)
    {
        if (string.IsNullOrWhiteSpace(crossPath) || !Path.IsPathFullyQualified(crossPath))
        {
            return false;
        }

        var leaf = Path.GetFileName(crossPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (!string.Equals(leaf, "Cross", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return Directory.Exists(crossPath);
    }
}
