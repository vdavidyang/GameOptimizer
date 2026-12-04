using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 旧版用户级配置导入（P6 升级迁移，P0 报告 §8.3 合并策略；SEC-02 信任边界）：
/// 仅机器级配置不存在时执行、多用户按修改时间合并去重、原文件改名备份、失败不破坏原文件；
/// 默认只导入当前用户与安装目录，其他用户的副本在未确认时连内容都不读取，关键系统进程一律拒绝。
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

        var result = importer.Import([CurrentUser(legacyPath, "alice")]);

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

        var result = importer.Import([CurrentUser(legacyPath, "alice")]);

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

        var result = importer.Import([CurrentUser(legacyPath, "bob")]);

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
            CurrentUser(older, "older"),
            CurrentUser(newer, "newer"),
        ]);

        Assert.True(result.Performed);
        Assert.Equal(1, result.GamesImported);
        Assert.Contains(result.Notes, n => n.Contains("条目冲突") && n.Contains("newer"));

        var saved = new JsonGameSettingsStore(targetPath).Load();
        var game = Assert.Single(saved.Settings.Games);
        Assert.Equal("新", game.Name);
        Assert.Equal(2, result.Backups.Count);

        // 冲突只留胜出来源一条记录（逐条来源可追溯）。
        var origin = Assert.Single(result.Origins);
        Assert.Equal("newer", origin.Owner);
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
            CurrentUser(first, "alice"),
            CurrentUser(second, "bob"),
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

        var result = importer.Import([CurrentUser(legacyPath, "carol")]);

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
            new LegacySettingsCandidate(
                Path.Combine(_directory, "nope", "games.json"), "ghost", DateTimeOffset.UtcNow,
                LegacySettingsSource.CurrentUser),
        ]);

        Assert.False(result.Performed);
        Assert.Contains("未发现旧版用户配置", result.Reason);
    }

    [Fact]
    public void Import_CurrentUserAndInstallDirectory_ImportWithoutConfirmation()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var userFile = WriteLegacyFile("me", """
            { "schemaVersion": 1, "games": [ { "Name": "本机用户", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var installDir = Path.Combine(_directory, "install");
        Directory.CreateDirectory(installDir);
        var shipped = Path.Combine(installDir, "games.json");
        File.WriteAllText(shipped, """
            { "schemaVersion": 1, "games": [ { "Name": "随包", "Process": "shipped.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([
            CurrentUser(userFile, "me"),
            new LegacySettingsCandidate(shipped, "安装目录", File.GetLastWriteTimeUtc(shipped), LegacySettingsSource.InstallDirectory),
        ]);

        Assert.True(result.Performed);
        Assert.Equal(2, result.GamesImported);
        Assert.Empty(result.PendingOtherUserProfiles);
        Assert.Equal(2, result.Origins.Count);
        Assert.Contains(result.Origins, o => o.Process == "mine.exe" && o.Source == LegacySettingsSource.CurrentUser);
        Assert.Contains(result.Origins, o => o.Process == "shipped.exe" && o.Source == LegacySettingsSource.InstallDirectory);
    }

    [Fact]
    public void Import_OtherUserProfileWithoutConsent_IsPendingAndNeverImported()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("other", """
            { "schemaVersion": 1, "games": [ { "Name": "注入", "Process": "injected.exe", "Cpu": 6, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([OtherUser(legacyPath, "other")]);

        Assert.False(result.Performed);
        Assert.Contains("跨用户", result.Reason);
        Assert.Contains(result.Notes, n => n.Contains("跨用户来源需显式确认"));
        var pending = Assert.Single(result.PendingOtherUserProfiles);
        Assert.Equal("other", pending.Owner);
        Assert.Equal(LegacySettingsSource.OtherUserProfile, pending.Source);

        // 未确认：不写机器级配置、不改名原文件、不记录任何条目来源。
        Assert.False(File.Exists(targetPath));
        Assert.True(File.Exists(legacyPath));
        Assert.Empty(result.Origins);
    }

    [Fact]
    public void Import_OtherUserProfileWithoutConsent_DoesNotReadFileContent()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("other", "{ \"schemaVersion\": 1, \"games\": [ BROKEN");
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([OtherUser(legacyPath, "other")]);

        // 若读取过内容，损坏文件会留下"跳过旧配置（…Corrupt…）"备注并生成 .Invalid 备份。
        Assert.DoesNotContain(result.Notes, n => n.StartsWith("跳过旧配置", StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(_directory, "*.Invalid-*.bak", SearchOption.AllDirectories));
        Assert.Single(result.PendingOtherUserProfiles);
    }

    [Fact]
    public void Import_OtherUserProfileWithConsent_ImportsAndRecordsSource()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("other", """
            { "schemaVersion": 1, "games": [ { "Name": "另一用户", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([OtherUser(legacyPath, "other")], allowOtherUserProfiles: true);

        Assert.True(result.Performed);
        Assert.Empty(result.PendingOtherUserProfiles);
        var origin = Assert.Single(result.Origins);
        Assert.Equal("other", origin.Owner);
        Assert.Equal(LegacySettingsSource.OtherUserProfile, origin.Source);
        Assert.Equal("mine.exe", Assert.Single(new JsonGameSettingsStore(targetPath).Load().Settings.Games).Process);
    }

    [Fact]
    public void Import_UndeclaredSource_RequiresConfirmation()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("ghost", """
            { "schemaVersion": 1, "games": [ { "Name": "未知来源", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([
            new LegacySettingsCandidate(legacyPath, "ghost", DateTimeOffset.UtcNow, LegacySettingsSource.Unknown),
        ]);

        Assert.False(result.Performed);
        Assert.Contains(result.Notes, n => n.Contains("来源未声明"));
        Assert.Single(result.PendingOtherUserProfiles);
        Assert.False(File.Exists(targetPath));
    }

    [Fact]
    public void Import_CriticalSystemProcesses_AreRejectedWithReasonAndSource()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("alice", """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "鉴权", "Process": "lsass.exe", "Cpu": 3, "Io": 3 },
                { "Name": "会话", "Process": "CSRSS.exe", "Cpu": 3, "Io": 3 },
                { "Name": "登录", "Process": "winlogon", "Cpu": 3, "Io": 3 },
                { "Name": "合法", "Process": "mine.exe", "Cpu": 3, "Io": 3 }
              ],
              "antiCheat": [ { "Name": "鉴权", "Process": "LSASS.EXE", "Priority": "Idle" } ]
            }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([CurrentUser(legacyPath, "alice")]);

        Assert.True(result.Performed);
        var saved = new JsonGameSettingsStore(targetPath).Load();
        Assert.Equal("mine.exe", Assert.Single(saved.Settings.Games).Process);
        Assert.Empty(saved.Settings.AntiCheat);

        Assert.Equal(3, result.RejectedProcesses.Count);
        Assert.Contains("lsass.exe", result.RejectedProcesses);
        Assert.Contains("CSRSS.exe", result.RejectedProcesses);
        Assert.Contains("winlogon", result.RejectedProcesses);
        Assert.Contains(result.Notes, n => n.Contains("拒绝关键系统进程") && n.Contains("来源 alice"));

        var origin = Assert.Single(result.Origins);
        Assert.Equal("mine.exe", origin.Process);
    }

    [Fact]
    public void Import_OnlyCriticalProcesses_DoesNotWriteOrConsumeOriginal()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("alice", """
            { "schemaVersion": 1, "games": [ { "Name": "鉴权", "Process": "lsass.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([CurrentUser(legacyPath, "alice")]);

        Assert.False(result.Performed);
        Assert.Contains("关键系统进程", result.Reason);
        Assert.False(File.Exists(targetPath));
        // 没有任何条目被并入 → 原文件保持原位（不改名、不删除）。
        Assert.True(File.Exists(legacyPath));
        Assert.Empty(result.Backups);
        Assert.Single(result.RejectedProcesses);
    }

    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(SettingsLoadOutcome.Transient, "配置读取失败")]
    public void Import_WhenTargetBecomesUnavailable_RefusesBeforeWritingOrConsumingLegacy(
        SettingsLoadOutcome outcome,
        string expected)
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("alice", """
            { "schemaVersion": 1, "games": [ { "Name": "自定义", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var targetStore = new UnavailableStore(outcome);
        var importer = new LegacyUserSettingsImporter(targetPath, targetStore);

        var result = importer.Import([CurrentUser(legacyPath, "alice")]);

        Assert.False(result.Performed);
        Assert.Contains(expected, result.Reason);
        Assert.Equal(0, targetStore.SaveCalls);
        Assert.True(File.Exists(legacyPath));
        Assert.False(File.Exists(targetPath));
        Assert.Empty(result.Backups);
    }

    [Fact]
    public void Import_PathLikeProcessName_IsRejectedAsInvalidEntry()
    {
        var targetPath = Path.Combine(_directory, "games.json");
        var legacyPath = WriteLegacyFile("alice", """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "路径形态", "Process": "..\\evil.exe", "Cpu": 3, "Io": 3 },
                { "Name": "合法", "Process": "mine.exe", "Cpu": 3, "Io": 3 }
              ],
              "antiCheat": []
            }
            """);
        var importer = new LegacyUserSettingsImporter(targetPath, new JsonGameSettingsStore(targetPath));

        var result = importer.Import([CurrentUser(legacyPath, "alice")]);

        Assert.True(result.Performed);
        Assert.Contains(result.Notes, n => n.Contains("进程名不合法"));
        var saved = new JsonGameSettingsStore(targetPath).Load();
        Assert.Equal("mine.exe", Assert.Single(saved.Settings.Games).Process);
        Assert.Empty(result.RejectedProcesses);
    }

    private static LegacySettingsCandidate CurrentUser(string path, string owner) =>
        new(path, owner, DateTimeOffset.UtcNow, LegacySettingsSource.CurrentUser);

    private static LegacySettingsCandidate OtherUser(string path, string owner) =>
        new(path, owner, DateTimeOffset.UtcNow, LegacySettingsSource.OtherUserProfile);

    private string WriteLegacyFile(string owner, string content)
    {
        var directory = Path.Combine(_directory, owner);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "games.json");
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class UnavailableStore(SettingsLoadOutcome outcome) : IGameSettingsStore
    {
        public int SaveCalls { get; private set; }

        public SettingsLoadResult Load() => new()
        {
            Settings = new OptimizerSettings(),
            Outcome = outcome,
            FallbackReason = "注入的目标配置不可用",
        };

        public SettingsSaveResult Save(OptimizerSettings settings)
        {
            SaveCalls++;
            return SettingsSaveResult.Ok;
        }

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
        {
            SaveCalls++;
            return SettingsSaveResult.Ok;
        }
    }
}
