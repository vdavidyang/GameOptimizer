using GameOptimizer.Core.CrossClean;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>Cross 清理用例（P3-5）：路径校验、空目录、失败项、进程占用阻断。</summary>
public sealed class CrossCacheServiceTests : IDisposable
{
    private readonly string _root;
    private readonly FakeProber _prober;
    private readonly FakeScanner _scanner;
    private readonly CrossCacheService _service;

    public CrossCacheServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _prober = new FakeProber();
        _scanner = new FakeScanner();
        _service = new CrossCacheService(_prober, _scanner);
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

    [Fact]
    public void Clean_EmptyCrossDirectory_ReportsWasEmpty()
    {
        var cross = CreateCrossDirectory();

        var result = _service.Clean(new CrossCleanRequest());

        Assert.True(result.Succeeded, result.Error);
        Assert.True(result.WasEmpty);
        Assert.Equal(cross, result.CrossPath);
    }

    [Fact]
    public void Clean_FilesAndDirectories_Deleted()
    {
        var cross = CreateCrossDirectory();
        Directory.CreateDirectory(Path.Combine(cross, "logs"));
        File.WriteAllText(Path.Combine(cross, "cache.bin"), "x");

        var result = _service.Clean(new CrossCleanRequest());

        Assert.True(result.Succeeded, result.Error);
        Assert.Empty(Directory.GetFileSystemEntries(cross));
    }

    /// <summary>文件被占用（打开句柄）：该文件记入失败项，整体不谎报成功。</summary>
    [Fact]
    public void Clean_LockedFile_ReportsFailedItem()
    {
        var cross = CreateCrossDirectory();
        var lockedPath = Path.Combine(cross, "locked.bin");
        File.WriteAllText(lockedPath, "x");
        using (new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = _service.Clean(new CrossCleanRequest());

            Assert.False(result.Succeeded);
            Assert.Equal([lockedPath], result.FailedItems);
            Assert.Contains("删除失败", result.Error);
        }
    }

    [Fact]
    public void Clean_LeagueRunning_BlockedUntilConfirmed()
    {
        var cross = CreateCrossDirectory();
        File.WriteAllText(Path.Combine(cross, "cache.bin"), "x");
        _scanner.Running = ["LeagueClient", "LeagueClientUx"];

        var blocked = _service.Clean(new CrossCleanRequest());

        Assert.False(blocked.Succeeded);
        Assert.Equal(["LeagueClient", "LeagueClientUx"], blocked.RunningProcesses);
        Assert.NotEmpty(Directory.GetFileSystemEntries(cross));

        var confirmed = _service.Clean(new CrossCleanRequest { IgnoreRunningProcesses = true });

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
}
