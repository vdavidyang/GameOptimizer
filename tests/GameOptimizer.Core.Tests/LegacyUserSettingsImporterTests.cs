using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 旧版用户级配置导入（P6 升级迁移，P0 报告 §8.3 合并策略）：
/// 仅机器级配置不存在时执行、多用户按修改时间合并去重、原文件改名备份、失败不破坏原文件。
/// </summary>
public sealed class LegacyUserSettingsImporterTests : IDisposable
{
    private readonly string _directory;

    public LegacyUserSettingsImporterTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void Import_MachineSettingsExist_SkipsWithoutTouchingLegacyFile()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        File.WriteAllText(targetPath, """
            { "schemaVersion": 1, "games": [], "antiCheat": [] }
            """);
        var legacyPath = WriteLegacyFile("alice", """
            { "schemaVersion": 1, "games": [ { "Name": "自定义", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([new LegacySettingsCandidate(legacyPath, "alice", DateTimeOffset.UtcNow)]);

        Assert.False(result.Performed);
        Assert.Contains("机器级配置已存在", result.Reason);
        Assert.True(File.Exists(legacyPath));
        Assert.Equal(0, result.GamesImported);
    }

    [Fact]
    public void Import_NoCandidates_SkipsAndLeavesDefaultsPath()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([]);

        Assert.False(result.Performed);
        Assert.Contains("未发现旧版用户配置", result.Reason);
        Assert.False(File.Exists(targetPath));
    }

    [Fact]
    public void Import_SingleLegacyFile_ImportsAndBacksUpOriginal()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("alice", """
            {
              "schemaVersion": 1,
              "games": [ { "Name": "自定义", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ],
              "antiCheat": [ { "Name": "自定反作弊", "Process": "MyAC", "Priority": "BelowNormal" } ]
            }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([new LegacySettingsCandidate(legacyPath, "alice", DateTimeOffset.UtcNow)]);

        Assert.True(result.Performed);
        Assert.Equal(1, result.GamesImported);
        Assert.Equal(1, result.AntiCheatImported);
        Assert.Single(result.Backups);

        var saved = new JsonGameSettingsStore(targetPath).Load();
        Assert.Equal(SettingsSource.File, saved.Source);
        Assert.Equal("mine.exe", Assert.Single(saved.Settings.Games).Process);
        Assert.Equal("MyAC", Assert.Single(saved.Settings.AntiCheat).Process);

        // 原文件改名保留（不删除）：*.migrated-<用户>-<时间戳>.bak
        Assert.False(File.Exists(legacyPath));
        Assert.Single(Directory.GetFiles(_directory, "games.json.migrated-alice-*.bak", SearchOption.AllDirectories));
    }

    [Fact]
    public void Import_LegacyArrayFormat_MigratesIntoMachineSettings()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("bob", """
            [
              { "Name": "英雄联盟", "Process": "League of Legends.exe", "Cpu": 3, "Io": 3 }
            ]
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([new LegacySettingsCandidate(legacyPath, "bob", DateTimeOffset.UtcNow)]);

        Assert.True(result.Performed);
        Assert.Equal(1, result.GamesImported);
        var saved = new JsonGameSettingsStore(targetPath).Load();
        Assert.Equal("League of Legends.exe", Assert.Single(saved.Settings.Games).Process);

        // 旧数组格式在加载时已备份为 .Legacy-*.bak，导入后又改名保留一份。
        Assert.NotEmpty(Directory.GetFiles(_directory, "games.json.Legacy-*.bak", SearchOption.AllDirectories));
        Assert.Single(Directory.GetFiles(_directory, "games.json.migrated-bob-*.bak", SearchOption.AllDirectories));
    }

    [Fact]
    public void Import_MultipleUsers_NewerFileWinsConflictingProcess()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var older = WriteLegacyFile("older", """
            { "schemaVersion": 1, "games": [ { "Name": "旧", "Process": "shared.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var newer = WriteLegacyFile("newer", """
            { "schemaVersion": 1, "games": [ { "Name": "新", "Process": "shared.exe", "Cpu": 5, "Io": 1 } ], "antiCheat": [] }
            """);
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(newer, DateTime.UtcNow);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([
            new LegacySettingsCandidate(older, "older", File.GetLastWriteTimeUtc(older)),
            new LegacySettingsCandidate(newer, "newer", File.GetLastWriteTimeUtc(newer)),
        ]);

        Assert.True(result.Performed);
        Assert.Equal(1, result.GamesImported);
        Assert.Contains(result.Notes, n => n.Contains("条目冲突") && n.Contains("newer"));

        var saved = new JsonGameSettingsStore(targetPath).Load();
        var game = Assert.Single(saved.Settings.Games);
        Assert.Equal("新", game.Name);
        Assert.Equal(2, result.Backups.Count);
    }

    [Fact]
    public void Import_MultipleUsers_MergesNonConflictingEntries()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var first = WriteLegacyFile("alice", """
            { "schemaVersion": 1, "games": [ { "Name": "A", "Process": "a.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var second = WriteLegacyFile("bob", """
            { "schemaVersion": 1, "games": [ { "Name": "B", "Process": "b.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([
            new LegacySettingsCandidate(first, "alice", File.GetLastWriteTimeUtc(first)),
            new LegacySettingsCandidate(second, "bob", File.GetLastWriteTimeUtc(second)),
        ]);

        Assert.True(result.Performed);
        Assert.Equal(2, result.GamesImported);
        Assert.Empty(result.Notes);
        var saved = new JsonGameSettingsStore(targetPath).Load();
        Assert.Equal(2, saved.Settings.Games.Count);
    }

    [Fact]
    public void Import_CorruptCandidateOnly_SkipsAndKeepsOriginalFile()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("carol", "{ \"schemaVersion\": 1, \"games\": [ BROKEN");
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([new LegacySettingsCandidate(legacyPath, "carol", DateTimeOffset.UtcNow)]);

        Assert.False(result.Performed);
        Assert.Contains(result.Notes, n => n.Contains("跳过旧配置"));
        // 损坏候选不会被改名（仍是原位文件），另有一份 .Invalid 备份。
        Assert.True(File.Exists(legacyPath));
        Assert.False(File.Exists(targetPath));
    }

    [Fact]
    public void Import_MissingCandidateFile_IsIgnored()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([
            new LegacySettingsCandidate(Path.Combine(_directory, "nope", "games.json"), "ghost", DateTimeOffset.UtcNow),
        ]);

        Assert.False(result.Performed);
        Assert.Contains("未发现旧版用户配置", result.Reason);
    }

    private string WriteLegacyFile(string owner, string content)
    {
        var directory = Path.Combine(_directory, owner);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "games.json");
        File.WriteAllText(path, content);
        return path;
    }
}
