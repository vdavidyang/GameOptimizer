using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 旧版用户配置探测（P6 升级迁移）：在合成的用户配置目录上验证枚举语义，
/// 不触碰真实用户目录（不传 includeCurrentUser），是可在任意机器运行的纯文件系统测试。
/// </summary>
public sealed class LegacyUserSettingsLocatorTests : IDisposable
{
    private readonly string _usersRoot;

    public LegacyUserSettingsLocatorTests()
    {
        _usersRoot = Path.Combine(Path.GetTempPath(), "go-win-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_usersRoot);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_usersRoot, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void FindCandidates_ReturnsOnlyExistingUserConfigs()
    {
        var expected = WriteUserConfig("alice", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        Directory.CreateDirectory(Path.Combine(_usersRoot, "bob", "AppData", "Local")); // 无 GameOptimizer 目录
        WriteUserConfig("carol", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");

        var candidates = new LegacyUserSettingsLocator(_usersRoot).FindCandidates(includeCurrentUser: false);

        Assert.Equal(2, candidates.Count);
        Assert.Contains(candidates, c => c.FilePath == expected && c.Owner == "alice");
        Assert.Contains(candidates, c => c.Owner == "carol");
        Assert.All(candidates, c => Assert.True(File.Exists(c.FilePath)));
    }

    [Fact]
    public void FindCandidates_EmptyUsersRoot_ReturnsNothing()
    {
        var candidates = new LegacyUserSettingsLocator(_usersRoot).FindCandidates(includeCurrentUser: false);

        Assert.Empty(candidates);
    }

    [Fact]
    public void FindCandidates_MissingUsersRoot_DoesNotThrow()
    {
        var missing = Path.Combine(_usersRoot, "does-not-exist");

        var candidates = new LegacyUserSettingsLocator(missing).FindCandidates(includeCurrentUser: false);

        Assert.Empty(candidates);
    }

    [Fact]
    public void FindCandidates_ReportsLastWriteTime()
    {
        var path = WriteUserConfig("dave", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        var stamp = new DateTime(2026, 8, 6, 12, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, stamp);

        var candidate = Assert.Single(
            new LegacyUserSettingsLocator(_usersRoot).FindCandidates(includeCurrentUser: false));

        Assert.Equal(stamp, candidate.LastWriteTime.UtcDateTime);
    }

    [Fact]
    public void FindCandidates_InstallDirectoryCopy_IsIncludedAsLowestPrioritySource()
    {
        var installDirectory = Path.Combine(_usersRoot, "install");
        Directory.CreateDirectory(installDirectory);
        var shippedCopy = Path.Combine(installDirectory, "games.json");
        File.WriteAllText(shippedCopy, """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");

        var candidates = new LegacyUserSettingsLocator(_usersRoot)
            .FindCandidates(includeCurrentUser: false, installDirectory: installDirectory);

        var candidate = Assert.Single(candidates);
        Assert.Equal(shippedCopy, candidate.FilePath);
        Assert.Equal("安装目录", candidate.Owner);
    }

    [Fact]
    public void FindCandidates_InstallDirectoryWithoutGamesJson_IsSkipped()
    {
        var installDirectory = Path.Combine(_usersRoot, "install");
        Directory.CreateDirectory(installDirectory);

        var candidates = new LegacyUserSettingsLocator(_usersRoot)
            .FindCandidates(includeCurrentUser: false, installDirectory: installDirectory);

        Assert.Empty(candidates);
    }

    private string WriteUserConfig(string owner, string content)
    {
        var configDirectory = Path.Combine(_usersRoot, owner, "AppData", "Local", "GameOptimizer");
        Directory.CreateDirectory(configDirectory);
        var path = Path.Combine(configDirectory, "games.json");
        File.WriteAllText(path, content);
        return path;
    }
}
