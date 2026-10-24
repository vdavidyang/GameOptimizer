namespace GameOptimizer.Core.CrossClean;

/// <summary>
/// 英雄联盟 Cross 文件夹清理用例（P3-5，安全边界见 CROSS-01）。
/// 只允许清理同时通过四道校验的目标：绝对路径且叶子名为 "Cross"（不区分大小写）、目录存在、
/// 不是 reparse point（junction / symlink 会把递归删除引向别处）、父级是英雄联盟安装目录
/// （含 <c>LeagueClient.exe</c> 或 <c>Game\League of Legends.exe</c>）。
/// 删除是两阶段的：<see cref="CrossCleanRequest.Confirmed"/> 为 false 时只返回目标、条目数与大小，
/// 不删除任何文件；确认后重新解析、重新校验再删除，链接条目逐项跳过并如实上报。
/// 路径探测与进程扫描经由适配器接口（实现位于 GameOptimizer.Windows），删除为 BCL 文件操作（可离线测试）。
/// </summary>
public sealed class CrossCacheService : ICrossCacheCleaner
{
    /// <summary>检测游戏/客户端是否运行时关注的进程（沿用旧版实现；文件占用会导致删除失败）。</summary>
    public static readonly string[] LeagueProcessNames =
    [
        "LeagueClient",
        "LeagueClientUx",
        "LeagueClientUxRender",
        "League of Legends",
    ];

    /// <summary>安装目录标记（客户端根）——存在其一才认作英雄联盟安装目录。</summary>
    private const string LeagueClientFileName = "LeagueClient.exe";

    /// <summary>安装目录标记（游戏本体）——与客户端标记二选一。</summary>
    private static readonly string[] GameExecutableSegments = ["Game", "League of Legends.exe"];

    private readonly ILoLPathProber _prober;
    private readonly IRunningProcessScanner _scanner;
    private readonly ICrossFileSystem _fileSystem;

    public CrossCacheService(ILoLPathProber prober, IRunningProcessScanner scanner)
        : this(prober, scanner, PhysicalCrossFileSystem.Instance)
    {
    }

    /// <summary>测试接缝：文件系统访问可替换（reparse point / 不可读 / 删除失败注入）。</summary>
    internal CrossCacheService(ILoLPathProber prober, IRunningProcessScanner scanner, ICrossFileSystem fileSystem)
    {
        _prober = prober;
        _scanner = scanner;
        _fileSystem = fileSystem;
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
        if (ValidateTarget(installRoot, crossPath) is { } invalid)
        {
            return CrossCleanResult.Fail(invalid);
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

        CrossCleanPlan plan;
        try
        {
            plan = BuildPlan(crossPath);
        }
        catch (Exception ex)
        {
            return CrossCleanResult.Fail($"读取 Cross 目录失败：{ex.Message}");
        }

        if (plan.Entries.Count == 0 && plan.SkippedEntries.Count == 0 && plan.UnreadableEntries.Count == 0)
        {
            return new CrossCleanResult { Succeeded = true, CrossPath = crossPath, WasEmpty = true };
        }

        if (!request.Confirmed)
        {
            return new CrossCleanResult
            {
                Succeeded = true,
                RequiresConfirmation = true,
                CrossPath = crossPath,
                EntryCount = plan.Entries.Count,
                TotalBytes = plan.TotalBytes,
                SkippedReparsePoints = plan.SkippedEntries,
                UnreadableItems = plan.UnreadableEntries,
            };
        }

        return Delete(crossPath, plan);
    }

    /// <summary>预览：统计可删条目、跳过的链接与总字节数（不跟随 reparse point）。</summary>
    private CrossCleanPlan BuildPlan(string crossPath)
    {
        var entries = new List<string>();
        var skipped = new List<string>();
        var unreadable = new List<string>();
        long totalBytes = 0;

        // 枚举顺序由文件系统决定，排一次序让预览与删除顺序可复现。
        foreach (var entry in _fileSystem.EnumerateEntries(crossPath).OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
        {
            FileAttributes attributes;
            try
            {
                attributes = _fileSystem.GetAttributes(entry);
            }
            catch (Exception)
            {
                // 属性读不到就无法判断是不是链接：不删除，如实列出。
                unreadable.Add(entry);
                continue;
            }

            if (IsReparsePointAttribute(attributes))
            {
                skipped.Add(entry);
                continue;
            }

            entries.Add(entry);
            totalBytes += Measure(entry, attributes);
        }

        return new CrossCleanPlan(entries, skipped, unreadable, totalBytes);
    }

    /// <summary>递归求字节数：不跟随 reparse point，单条目读取失败只跳过（大小是最小上界，不阻断预览）。</summary>
    private long Measure(string path, FileAttributes attributes)
    {
        if (!attributes.HasFlag(FileAttributes.Directory))
        {
            return TryGetFileLength(path);
        }

        long total = 0;
        var pending = new Stack<string>();
        pending.Push(path);
        while (pending.Count > 0)
        {
            string[] children;
            try
            {
                children = [.. _fileSystem.EnumerateEntries(pending.Pop())];
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var child in children)
            {
                FileAttributes childAttributes;
                try
                {
                    childAttributes = _fileSystem.GetAttributes(child);
                }
                catch (Exception)
                {
                    continue;
                }

                if (IsReparsePointAttribute(childAttributes))
                {
                    continue;
                }

                if (childAttributes.HasFlag(FileAttributes.Directory))
                {
                    pending.Push(child);
                }
                else
                {
                    total += TryGetFileLength(child);
                }
            }
        }

        return total;
    }

    private long TryGetFileLength(string path)
    {
        try
        {
            return _fileSystem.GetFileLength(path);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>确认后的删除：逐项复核属性（预览到确认之间条目可能被换成链接），失败逐项上报。</summary>
    private CrossCleanResult Delete(string crossPath, CrossCleanPlan plan)
    {
        var failedItems = new List<string>();
        var skipped = new List<string>(plan.SkippedEntries);
        var deletedCount = 0;

        foreach (var entry in plan.Entries)
        {
            try
            {
                var attributes = _fileSystem.GetAttributes(entry);
                if (IsReparsePointAttribute(attributes))
                {
                    skipped.Add(entry);
                    continue;
                }

                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    _fileSystem.DeleteDirectory(entry);
                }
                else
                {
                    _fileSystem.DeleteFile(entry);
                }

                deletedCount++;
            }
            catch (Exception)
            {
                failedItems.Add(entry);
            }
        }

        if (failedItems.Count > 0)
        {
            return new CrossCleanResult
            {
                Succeeded = false,
                Error = $"有 {failedItems.Count} 个项目删除失败（请以管理员身份运行，并确认游戏/客户端已完全关闭后重试）",
                CrossPath = crossPath,
                FailedItems = failedItems,
                EntryCount = plan.Entries.Count,
                TotalBytes = plan.TotalBytes,
                SkippedReparsePoints = skipped,
                UnreadableItems = plan.UnreadableEntries,
                DeletedCount = deletedCount,
            };
        }

        return new CrossCleanResult
        {
            Succeeded = true,
            CrossPath = crossPath,
            EntryCount = plan.Entries.Count,
            TotalBytes = plan.TotalBytes,
            SkippedReparsePoints = skipped,
            UnreadableItems = plan.UnreadableEntries,
            DeletedCount = deletedCount,
        };
    }

    /// <summary>目标四道校验（结构 → 链接 → 父级标记）；通过返回 null，否则返回拒绝原因。</summary>
    private string? ValidateTarget(string installRoot, string crossPath)
    {
        if (!IsValidCrossDirectory(crossPath))
        {
            return $"目标路径不是有效的 Cross 目录：{crossPath}";
        }

        FileAttributes attributes;
        try
        {
            attributes = _fileSystem.GetAttributes(crossPath);
        }
        catch (Exception ex)
        {
            return $"无法读取目标 Cross 目录的属性：{ex.Message}";
        }

        if (IsReparsePointAttribute(attributes))
        {
            return $"目标 Cross 目录是链接（reparse point），可能指向其他位置，已拒绝清理：{crossPath}";
        }

        if (!HasLeagueInstallMarkers(installRoot))
        {
            return $"目标不是英雄联盟安装目录（缺少 {LeagueClientFileName} 或 "
                   + $"{string.Join(Path.DirectorySeparatorChar, GameExecutableSegments)}），已拒绝清理：{installRoot}";
        }

        return null;
    }

    /// <summary>父级结构校验：安装根必须含客户端或游戏本体可执行文件，否则不是英雄联盟目录。</summary>
    private bool HasLeagueInstallMarkers(string installRoot) =>
        File.Exists(Path.Combine(installRoot, LeagueClientFileName))
        || File.Exists(Path.Combine([installRoot, .. GameExecutableSegments]));

    /// <summary>reparse point 判别（纯函数，锁定"链接不跟随、不删除"的口径）。</summary>
    internal static bool IsReparsePointAttribute(FileAttributes attributes) =>
        attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>目标校验：路径非空、绝对、不是文件系统根、目录存在且叶子目录名为 "Cross"（不区分大小写）。</summary>
    internal static bool IsValidCrossDirectory(string? crossPath)
    {
        if (string.IsNullOrWhiteSpace(crossPath) || !Path.IsPathFullyQualified(crossPath))
        {
            return false;
        }

        if (IsFileSystemRoot(crossPath))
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

    /// <summary>盘符根 / UNC 共享根判别（拒绝在文件系统根上做递归删除，纵深防御）。</summary>
    internal static bool IsFileSystemRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(trimmed)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return !string.IsNullOrEmpty(root) && string.Equals(trimmed, root, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>预览计划：可删条目、跳过的链接、属性不可读条目与总字节数（均为顶层条目口径）。</summary>
    private sealed record CrossCleanPlan(
        IReadOnlyList<string> Entries,
        IReadOnlyList<string> SkippedEntries,
        IReadOnlyList<string> UnreadableEntries,
        long TotalBytes);
}
