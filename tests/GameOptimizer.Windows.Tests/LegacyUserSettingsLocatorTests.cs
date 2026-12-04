using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 旧版用户配置探测（P6 升级迁移；SEC-02 信任边界）：在合成的用户配置目录上验证枚举语义与来源判定，
/// 不触碰真实用户目录（不传 includeCurrentUser），是可在任意机器运行的纯文件系统测试。
/// 默认只返回当前用户与安装目录；其他用户的副本需要显式开启，且只会被标记为不可信来源。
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

        var candidates = new LegacyUserSettingsLocator(_usersRoot)
            .FindCandidates(includeCurrentUser: false, includeOtherUserProfiles: true);

        Assert.Equal(2, candidates.Count);
        Assert.Contains(candidates, c => c.FilePath == expected && c.Owner == "alice");
        Assert.Contains(candidates, c => c.Owner == "carol");
        Assert.All(candidates, c => Assert.True(File.Exists(c.FilePath)));
        Assert.All(candidates, c => Assert.Equal(LegacySettingsSource.OtherUserProfile, c.Source));
    }

    [Fact]
    public void FindCandidates_OtherUserProfilesAreOptIn()
    {
        WriteUserConfig("alice", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        WriteUserConfig("bob", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");

        // 默认（未显式开启）：不返回其他用户的副本 —— 它们是低权限用户可放置的不可信来源。
        Assert.Empty(new LegacyUserSettingsLocator(_usersRoot).FindCandidates(includeCurrentUser: false));

        // 显式开启：只做元数据探测（路径 / 属主 / 时间），供调用方列出"待确认来源"。
        var discovered = new LegacyUserSettingsLocator(_usersRoot)
            .FindCandidates(includeCurrentUser: false, includeOtherUserProfiles: true);
        Assert.Equal(2, discovered.Count);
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
            new LegacyUserSettingsLocator(_usersRoot)
                .FindCandidates(includeCurrentUser: false, includeOtherUserProfiles: true));

        Assert.Equal(stamp, candidate.LastWriteTime.UtcDateTime);
    }

    [Fact]
    public void FindCandidates_CurrentUserProfile_IsTrustedAndIncludedWithoutOptIn()
    {
        var currentUserConfig = WriteUserConfig("me", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        WriteUserConfig("other", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");

        var candidates = new LegacyUserSettingsLocator(_usersRoot, currentUserConfig)
            .FindCandidates(includeCurrentUser: false);

        // 当前用户即使由 Users 根枚举发现，也属于可信来源；其他用户仍被排除。
        var candidate = Assert.Single(candidates);
        Assert.Equal("me", candidate.Owner);
        Assert.Equal(LegacySettingsSource.CurrentUser, candidate.Source);
    }

    [Fact]
    public void FindCandidates_ExplicitCurrentUserConfigOutsideUsersRoot_IsTrusted()
    {
        var outsideProfile = Path.Combine(_usersRoot, "roaming-profile", "GameOptimizer");
        Directory.CreateDirectory(outsideProfile);
        var currentUserConfig = Path.Combine(outsideProfile, "games.json");
        File.WriteAllText(currentUserConfig, """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");

        var candidates = new LegacyUserSettingsLocator(Path.Combine(_usersRoot, "no-profiles"), currentUserConfig)
            .FindCandidates();

        var candidate = Assert.Single(candidates);
        Assert.Equal(LegacySettingsSource.CurrentUser, candidate.Source);
    }

    [Fact]
    public void FindCandidates_InstallDirectoryCopy_IsIncludedAsTrustedSource()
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
        Assert.Equal(LegacySettingsSource.InstallDirectory, candidate.Source);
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

    [Fact]
    public void FindCandidates_IsReadOnlyAndDoesNotCreateImportLocks()
    {
        var path = WriteUserConfig("alice", """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        var before = File.ReadAllText(path);

        _ = new LegacyUserSettingsLocator(_usersRoot)
            .FindCandidates(includeCurrentUser: false, includeOtherUserProfiles: true);

        Assert.Equal(before, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".lock"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.bak", SearchOption.TopDirectoryOnly));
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
