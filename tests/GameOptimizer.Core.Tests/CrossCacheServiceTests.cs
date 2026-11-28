using GameOptimizer.Core.CrossClean;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// Cross 清理用例（P3-5 / CROSS-01）：四道目标校验（结构 / 链接 / 父级标记）、两阶段删除
/// （预览零删除 → 确认后删除）、链接跳过、条目数与大小、失败项、进程占用阻断。
/// </summary>
public sealed class CrossCacheServiceTests : IDisposable
{
    private readonly string _root;
    private readonly FakeProber _prober;
    private readonly FakeScanner _scanner;
    private readonly FakeCrossFileSystem _fileSystem;
    private readonly CrossCacheService _service;

    public CrossCacheServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _prober = new FakeProber();
        _scanner = new FakeScanner();
        _fileSystem = new FakeCrossFileSystem();
        _service = new CrossCacheService(_prober, _scanner, _fileSystem);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    /// <summary>探测/删除分离：跨目录内容删除是 BCL 文件操作，直接作用于临时目录。</summary>
    private string CreateCrossDirectory(string? installSubdir = null)
    {
        var install = Path.Combine(_root, installSubdir ?? "install");
        Directory.CreateDirectory(install);
        var cross = Path.Combine(install, "Cross");
        Directory.CreateDirectory(cross);
        _prober.InstallPath = install;
        return cross;
    }

    /// <summary>造一个结构完整的英雄联盟安装目录（Cross 非空 + 客户端可执行标记）。</summary>
    private string CreateLeagueInstall(bool withClientMarker = true, bool withGameMarker = false)
    {
        var cross = CreateCrossDirectory();
        File.WriteAllText(Path.Combine(cross, "cache.bin"), "x");
        if (withClientMarker)
        {
            File.WriteAllText(Path.Combine(_prober.InstallPath!, "LeagueClient.exe"), string.Empty);
        }

        if (withGameMarker)
        {
            var game = Path.Combine(_prober.InstallPath!, "Game");
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, "League of Legends.exe"), string.Empty);
        }

        return cross;
    }

    [Fact]
    public void Clean_NoInstallFound_ReportsError()
    {
        var result = _service.Clean(new CrossCleanRequest());

        Assert.False(result.Succeeded);
        Assert.Contains("未找到英雄联盟安装路径", result.Error);
    }

    [Fact]
    public void Clean_ManualPathWithoutCross_ReportsError()
    {
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(empty);

        var result = _service.Clean(new CrossCleanRequest { ManualInstallPath = empty });

        Assert.False(result.Succeeded);
        Assert.Contains("找不到 Cross 文件夹", result.Error);
    }

    // ---- 父级结构校验：只有含 LeagueClient.exe 或 Game\League of Legends.exe 的目录才算 LoL 安装目录 ----

    [Fact]
    public void Clean_CrossDirectoryWithoutLeagueMarkers_Rejected()
    {
        var cross = CreateCrossDirectory();
        File.WriteAllText(Path.Combine(cross, "cache.bin"), "x");

        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.False(result.Succeeded);
        Assert.Contains("不是英雄联盟安装目录", result.Error);
        Assert.Empty(_fileSystem.DeleteCalls);
        Assert.NotEmpty(Directory.GetFileSystemEntries(cross));
    }

    [Fact]
    public void Clean_LeagueClientMarkerAccepted_DeletesAfterConfirmation()
    {
        var cross = CreateLeagueInstall(withClientMarker: true);

        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(1, result.DeletedCount);
        Assert.Empty(Directory.GetFileSystemEntries(cross));
    }

    [Fact]
    public void Clean_GameExecutableMarkerAccepted_DeletesAfterConfirmation()
    {
        var cross = CreateLeagueInstall(withClientMarker: false, withGameMarker: true);

        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(cross));
    }

    // ---- 链接（reparse point）：目标本身拒绝，条目跳过且不跟随 ----

    [Fact]
    public void Clean_TargetCrossIsReparsePoint_RejectedWithoutDelete()
    {
        var cross = CreateLeagueInstall();
        _fileSystem.ReparsePoints.Add(cross);

        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.False(result.Succeeded);
        Assert.Contains("reparse point", result.Error);
        Assert.Empty(_fileSystem.DeleteCalls);
        Assert.NotEmpty(Directory.GetFileSystemEntries(cross));
    }

    [Fact]
    public void Clean_EmptyNestedDirectories_AreDeletedBottomUp()
    {
        var cross = CreateLeagueInstall();
        var nested = Path.Combine(cross, "nested");
        var empty = Path.Combine(nested, "empty");
        Directory.CreateDirectory(empty);
        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });
        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(3, result.DeletedCount);
        Assert.False(Directory.Exists(nested));
        Assert.True(_fileSystem.DeleteCalls.FindIndex(call => call.Path == empty)
            < _fileSystem.DeleteCalls.FindIndex(call => call.Path == nested));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Clean_UnreadableNestedContent_IsRetainedAndClassified(bool enumeration)
    {
        var cross = CreateLeagueInstall();
        var nested = Path.Combine(cross, "nested");
        Directory.CreateDirectory(nested);
        var file = Path.Combine(nested, "unreadable");
        File.WriteAllText(file, "keep");
        var blocked = enumeration ? nested : file;
        if (enumeration) _fileSystem.EnumerationDenied.Add(blocked);
        else _fileSystem.LengthDenied.Add(blocked);
        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });
        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(blocked, result.UnreadableItems);
        Assert.Empty(result.FailedItems);
        Assert.True(File.Exists(file));
        Assert.False(File.Exists(Path.Combine(cross, "cache.bin")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Clean_AttributesChangeAfterPlanning_RechecksParentsAndRetains(bool link)
    {
        var cross = CreateLeagueInstall();
        var nested = Path.Combine(cross, "nested");
        Directory.CreateDirectory(nested);
        var file = Path.Combine(nested, "sentinel");
        File.WriteAllText(file, "keep");
        _fileSystem.OnMeasured = path =>
        {
            if (path == file)
            {
                if (link) _fileSystem.ReparsePoints.Add(nested);
                else _fileSystem.Unreadable.Add(file);
            }
        };
        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });
        Assert.True(result.Succeeded, result.Error);
        Assert.True(File.Exists(file));
        Assert.Empty(result.FailedItems);
        if (link) Assert.Equal([nested], result.SkippedReparsePoints);
        else Assert.Equal([file], result.UnreadableItems);
    }

    [Fact]
    public void Clean_NestedReparsePointAndUnreadableFile_AreReportedAndRetained()
    {
        var cross = CreateLeagueInstall();
        var nested = Path.Combine(cross, "nested");
        var link = Path.Combine(nested, "link");
        Directory.CreateDirectory(link);
        File.WriteAllText(Path.Combine(link, "sentinel"), "keep");
        var denied = Path.Combine(nested, "denied");
        File.WriteAllText(denied, "keep");
        var normal = Path.Combine(nested, "normal");
        File.WriteAllText(normal, "remove");
        _fileSystem.ReparsePoints.Add(link);
        _fileSystem.Unreadable.Add(denied);

        var preview = _service.Clean(new CrossCleanRequest());
        Assert.Contains(link, preview.SkippedReparsePoints);
        Assert.Contains(denied, preview.UnreadableItems);
        Assert.Empty(_fileSystem.DeleteCalls);
        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });
        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(link, result.SkippedReparsePoints);
        Assert.Contains(denied, result.UnreadableItems);
        Assert.Empty(result.FailedItems);
        Assert.True(Directory.Exists(link));
        Assert.True(File.Exists(denied));
        Assert.False(File.Exists(normal));
        Assert.True(File.Exists(Path.Combine(link, "sentinel")));
    }

    [Fact]
    public void Clean_ReparsePointEntry_SkippedAndReported()
    {
        var cross = CreateLeagueInstall();
        var link = Path.Combine(cross, "linked-cache");
        Directory.CreateDirectory(link);
        File.WriteAllText(Path.Combine(link, "payload.bin"), "should-stay");
        _fileSystem.ReparsePoints.Add(link);

        var preview = _service.Clean(new CrossCleanRequest());

        Assert.True(preview.RequiresConfirmation, preview.Error);
        Assert.Equal(1, preview.EntryCount);
        Assert.Equal([link], preview.SkippedReparsePoints);
        Assert.Empty(_fileSystem.DeleteCalls);

        var confirmed = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.True(confirmed.Succeeded, confirmed.Error);
        Assert.Equal(1, confirmed.DeletedCount);
        Assert.Equal([link], confirmed.SkippedReparsePoints);
        Assert.DoesNotContain(_fileSystem.DeleteCalls, call => call.Path == link);
        Assert.True(Directory.Exists(link));
        Assert.True(File.Exists(Path.Combine(link, "payload.bin")));
        Assert.False(File.Exists(Path.Combine(cross, "cache.bin")));
    }

    [Fact]
    public void Clean_UnreadableEntry_NotDeletedAndReported()
    {
        var cross = CreateLeagueInstall();
        var unreadable = Path.Combine(cross, "denied.bin");
        File.WriteAllText(unreadable, "x");
        _fileSystem.Unreadable.Add(unreadable);

        var confirmed = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.True(confirmed.Succeeded, confirmed.Error);
        Assert.Equal([unreadable], confirmed.UnreadableItems);
        Assert.DoesNotContain(_fileSystem.DeleteCalls, call => call.Path == unreadable);
        Assert.True(File.Exists(unreadable));
    }

    // ---- 两阶段删除：预览零删除、确认后按计划删除 ----

    [Fact]
    public void Clean_PreviewReportsTargetCountAndSizeWithoutDeleting()
    {
        var cross = CreateLeagueInstall();
        File.WriteAllText(Path.Combine(cross, "second.txt"), "12345");
        var nested = Path.Combine(cross, "logs");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(nested, "nested.log"), "12345678");

        var result = _service.Clean(new CrossCleanRequest());

        Assert.True(result.Succeeded, result.Error);
        Assert.True(result.RequiresConfirmation);
        Assert.Equal(cross, result.CrossPath);
        Assert.Equal(4, result.EntryCount);
        Assert.Equal(1 + 5 + 8, result.TotalBytes);
        Assert.Equal(0, result.DeletedCount);
        Assert.Empty(_fileSystem.DeleteCalls);
        Assert.NotEmpty(Directory.GetFileSystemEntries(cross));

        var confirmed = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.True(confirmed.Succeeded, confirmed.Error);
        Assert.False(confirmed.RequiresConfirmation);
        Assert.Equal(4, confirmed.DeletedCount);
        Assert.Empty(Directory.GetFileSystemEntries(cross));
    }

    [Fact]
    public void Clean_EmptyCrossDirectory_ReportsWasEmpty()
    {
        var cross = CreateCrossDirectory();
        File.WriteAllText(Path.Combine(_prober.InstallPath!, "LeagueClient.exe"), string.Empty);

        var result = _service.Clean(new CrossCleanRequest());

        Assert.True(result.Succeeded, result.Error);
        Assert.True(result.WasEmpty);
        Assert.False(result.RequiresConfirmation);
        Assert.Empty(_fileSystem.DeleteCalls);
        Assert.Equal(cross, result.CrossPath);
    }

    [Fact]
    public void Clean_FilesAndDirectories_Deleted()
    {
        var cross = CreateLeagueInstall();
        Directory.CreateDirectory(Path.Combine(cross, "logs"));

        var result = _service.Clean(new CrossCleanRequest { Confirmed = true });

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(cross));
    }

    /// <summary>文件被占用（打开句柄）：该文件记入失败项，整体不谎报成功。</summary>
    [Fact]
    public void Clean_LockedFile_ReportsFailedItem()
    {
        var cross = CreateLeagueInstall();
        var lockedPath = Path.Combine(cross, "locked.bin");
        File.WriteAllText(lockedPath, "x");
        using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = _service.Clean(new CrossCleanRequest { Confirmed = true });

            Assert.False(result.Succeeded);
            Assert.Equal([lockedPath], result.FailedItems);
            Assert.Contains("删除失败", result.Error);
        }
    }

    [Fact]
    public void Clean_LeagueRunning_BlockedUntilConfirmed()
    {
        var cross = CreateLeagueInstall();
        _scanner.Running = ["LeagueClient", "LeagueClientUx"];

        var blocked = _service.Clean(new CrossCleanRequest());

        Assert.False(blocked.Succeeded);
        Assert.Equal(["LeagueClient", "LeagueClientUx"], blocked.RunningProcesses);
        Assert.NotEmpty(Directory.GetFileSystemEntries(cross));

        // 忽略占用仍先预览（不删除），确认后才删除。
        var preview = _service.Clean(new CrossCleanRequest { IgnoreRunningProcesses = true });

        Assert.True(preview.RequiresConfirmation, preview.Error);
        Assert.NotEmpty(Directory.GetFileSystemEntries(cross));

        var confirmed = _service.Clean(new CrossCleanRequest { IgnoreRunningProcesses = true, Confirmed = true });

        Assert.True(confirmed.Succeeded, confirmed.Error);
        Assert.Empty(Directory.GetFileSystemEntries(cross));
    }

    /// <summary>安全边界：最终目标必须是以 "Cross" 命名的已存在目录。</summary>
    [Fact]
    public void IsValidCrossDirectory_RejectsNonCrossTargets()
    {
        var cross = CreateCrossDirectory();
        Assert.True(CrossCacheService.IsValidCrossDirectory(cross));
        Assert.False(CrossCacheService.IsValidCrossDirectory(null));
        Assert.False(CrossCacheService.IsValidCrossDirectory(""));
        Assert.False(CrossCacheService.IsValidCrossDirectory("not-absolute"));
        Assert.False(CrossCacheService.IsValidCrossDirectory(Path.Combine(_root, "missing", "Cross")));

        var notCross = Path.Combine(_root, "other");
        Directory.CreateDirectory(notCross);
        Assert.False(CrossCacheService.IsValidCrossDirectory(notCross));

        // 纵深防御：文件系统根永远不是合法目标。
        Assert.False(CrossCacheService.IsValidCrossDirectory(@"C:\"));
    }

    [Fact]
    public void IsFileSystemRoot_RecognizesDriveAndShareRoots()
    {
        Assert.True(CrossCacheService.IsFileSystemRoot(@"C:\"));
        Assert.True(CrossCacheService.IsFileSystemRoot(@"c:/"));
        Assert.True(CrossCacheService.IsFileSystemRoot(@"\\server\share"));
        Assert.True(CrossCacheService.IsFileSystemRoot(@"\\server\share\"));
        Assert.False(CrossCacheService.IsFileSystemRoot(@"C:\Games"));
        Assert.False(CrossCacheService.IsFileSystemRoot(@"C:\Games\英雄联盟"));
        Assert.False(CrossCacheService.IsFileSystemRoot(@"\\server\share\Games"));
        Assert.False(CrossCacheService.IsFileSystemRoot(null));
        Assert.False(CrossCacheService.IsFileSystemRoot(""));
    }

    [Fact]
    public void IsReparsePointAttribute_OnlyMatchesReparseFlag()
    {
        Assert.True(CrossCacheService.IsReparsePointAttribute(FileAttributes.Directory | FileAttributes.ReparsePoint));
        Assert.True(CrossCacheService.IsReparsePointAttribute(FileAttributes.ReparsePoint));
        Assert.False(CrossCacheService.IsReparsePointAttribute(FileAttributes.Directory));
        Assert.False(CrossCacheService.IsReparsePointAttribute(FileAttributes.Normal));
    }

    private sealed class FakeProber : ILoLPathProber
    {
        public string? InstallPath { get; set; }

        public string? FindInstallPathWithCross() => InstallPath;

        public string? ResolveCrossFolderRoot(string? candidatePath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || !Directory.Exists(candidatePath))
            {
                return null;
            }

            if (Directory.Exists(Path.Combine(candidatePath, "Cross")))
            {
                return candidatePath;
            }

            var child = Path.Combine(candidatePath, "英雄联盟");
            return Directory.Exists(Path.Combine(child, "Cross")) ? child : null;
        }
    }

    private sealed class FakeScanner : IRunningProcessScanner
    {
        public List<string> Running { get; set; } = [];

        public IReadOnlyList<string> FindRunning(IEnumerable<string> processNames) =>
            Running.Where(r => processNames.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// 文件系统接缝替身：属性 / 删除全部转发给真实 BCL（临时目录），
    /// 只对注册过的路径谎报"是链接 / 属性不可读"，并记录每一次删除调用（锁定"确认前零删除"）。
    /// </summary>
    private sealed class FakeCrossFileSystem : ICrossFileSystem
    {
        public HashSet<string> ReparsePoints { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Unreadable { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> EnumerationDenied { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> LengthDenied { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Action<string>? OnMeasured { get; set; }

        public List<(string Path, bool Recursive)> DeleteCalls { get; } = [];

        public IReadOnlyList<string> EnumerateEntries(string directoryPath) => EnumerationDenied.Contains(directoryPath)
            ? throw new UnauthorizedAccessException("枚举被拒绝")
            : Directory.GetFileSystemEntries(directoryPath);

        public FileAttributes GetAttributes(string path)
        {
            if (Unreadable.Contains(path))
            {
                throw new UnauthorizedAccessException($"注入的不可读项：{path}");
            }

            var attributes = File.GetAttributes(path);
            return ReparsePoints.Contains(path) ? attributes | FileAttributes.ReparsePoint : attributes;
        }

        public long GetFileLength(string path)
        {
            if (LengthDenied.Contains(path)) throw new UnauthorizedAccessException("测量被拒绝");
            var length = new FileInfo(path).Length;
            OnMeasured?.Invoke(path);
            return length;
        }

        public void DeleteDirectory(string path)
        {
            DeleteCalls.Add((path, false));
            Directory.Delete(path, recursive: false);
        }

        public void DeleteFile(string path)
        {
            DeleteCalls.Add((path, false));
            File.Delete(path);
        }
    }
}
