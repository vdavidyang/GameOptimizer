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

        if (request.ExpectedCrossPath is { } expectedCrossPath
            && !string.Equals(expectedCrossPath, crossPath, StringComparison.OrdinalIgnoreCase))
        {
            return CrossCleanResult.Fail("英雄联盟安装路径在预览后发生变化，请重新预览并确认清理目标");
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

    /// <summary>逐层建立后序计划；链接 / 不可读项及其父目录保留。</summary>
    private CrossCleanPlan BuildPlan(string crossPath)
    {
        var entries = new List<string>();
        var skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        var pending = new Stack<(string Path, bool Finish)>();
        if (TryInspect(crossPath, crossPath, skipped, unreadable, out _))
        {
            foreach (var entry in _fileSystem.EnumerateEntries(crossPath).OrderDescending(StringComparer.OrdinalIgnoreCase))
            {
                pending.Push((entry, false));
            }
        }

        while (pending.TryPop(out var item))
        {
            if (item.Finish)
            {
                if (!retained.Contains(item.Path))
                {
                    entries.Add(item.Path);
                }
                continue;
            }

            if (!TryInspect(item.Path, crossPath, skipped, unreadable, out var attributes))
            {
                PreserveParents(item.Path, crossPath, retained);
                continue;
            }

            try
            {
                if (attributes.HasFlag(FileAttributes.Directory))
                {
                    var children = _fileSystem.EnumerateEntries(item.Path);
                    pending.Push((item.Path, true));
                    foreach (var child in children.OrderDescending(StringComparer.OrdinalIgnoreCase))
                    {
                        pending.Push((child, false));
                    }
                }
                else
                {
                    totalBytes += _fileSystem.GetFileLength(item.Path);
                    entries.Add(item.Path);
                }
            }
            catch (Exception)
            {
                // 无法枚举或测量的项不删除；结果携带具体路径，与删除失败分列。
                unreadable.Add(item.Path);
                PreserveParents(item.Path, crossPath, retained);
            }
        }

        return new CrossCleanPlan(entries, [.. skipped], [.. unreadable], totalBytes);
    }

    /// <summary>从 Cross 根到条目逐层复查，避免父目录在扫描后变成链接时访问外部目标。</summary>
    private bool TryInspect(string path, string crossPath, HashSet<string> skipped, HashSet<string> unreadable,
        out FileAttributes attributes)
    {
        attributes = default;
        var chain = new Stack<string>();
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            chain.Push(current);
            if (string.Equals(current, crossPath, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        foreach (var current in chain)
        {
            try
            {
                attributes = _fileSystem.GetAttributes(current);
            }
            catch (Exception)
            {
                unreadable.Add(current);
                return false;
            }

            if (IsReparsePointAttribute(attributes))
            {
                skipped.Add(current);
                return false;
            }
        }

        return true;
    }

    private static void PreserveParents(string path, string crossPath, HashSet<string> retained)
    {
        for (var parent = Path.GetDirectoryName(path);
             parent is not null && !string.Equals(parent, crossPath, StringComparison.OrdinalIgnoreCase);
             parent = Path.GetDirectoryName(parent))
        {
            retained.Add(parent);
        }
    }

    /// <summary>后序逐项删除；父目录只用非递归删除，任何保留子项都使父目录保留。</summary>
    private CrossCleanResult Delete(string crossPath, CrossCleanPlan plan)
    {
        var failedItems = new List<string>();
        var skipped = new HashSet<string>(plan.SkippedEntries, StringComparer.OrdinalIgnoreCase);
        var unreadable = new HashSet<string>(plan.UnreadableEntries, StringComparer.OrdinalIgnoreCase);
        var retained = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deletedCount = 0;

        foreach (var entry in plan.Entries)
        {
            if (retained.Contains(entry))
            {
                continue;
            }

            if (!TryInspect(entry, crossPath, skipped, unreadable, out var attributes))
            {
                PreserveParents(entry, crossPath, retained);
                continue;
            }

            try
            {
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
                PreserveParents(entry, crossPath, retained);
            }
        }

        return new CrossCleanResult
        {
            Succeeded = failedItems.Count == 0,
            Error = failedItems.Count == 0 ? null : $"有 {failedItems.Count} 个项目删除失败（请以管理员身份运行，并确认游戏/客户端已完全关闭后重试）",
            CrossPath = crossPath,
            FailedItems = failedItems,
            EntryCount = plan.Entries.Count,
            TotalBytes = plan.TotalBytes,
            SkippedReparsePoints = [.. skipped],
            UnreadableItems = [.. unreadable],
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

    /// <summary>预览计划：可删条目、跳过的链接、属性不可读条目与总字节数（文件与空目录逐项计数，含深层项）。</summary>
    private sealed record CrossCleanPlan(
        IReadOnlyList<string> Entries,
        IReadOnlyList<string> SkippedEntries,
        IReadOnlyList<string> UnreadableEntries,
        long TotalBytes);
}
