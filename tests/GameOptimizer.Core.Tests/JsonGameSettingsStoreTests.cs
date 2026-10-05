using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class JsonGameSettingsStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _filePath;

    public JsonGameSettingsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, "games.json");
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
    public void Load_MissingFile_FallsBackToDefaults()
    {
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.NotNull(result.FallbackReason);
        Assert.Equal(12, result.Settings.Games.Count);
        Assert.Equal(3, result.Settings.AntiCheat.Count);
    }

    [Fact]
    public void Load_ValidRootObject_ParsesGamesAndAntiCheat()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "英雄联盟", "Process": "League of Legends.exe", "Cpu": 3, "Io": 3 },
                { "Name": "CSGO2", "Process": "cs2.exe", "Cpu": 1, "Io": 0 }
              ],
              "antiCheat": [
                { "Name": "TX反作弊-SGuard", "Process": "SGuard", "Priority": "Idle" }
              ]
            }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Null(result.FallbackReason);
        Assert.Equal(2, result.Settings.Games.Count);
        var lol = result.Settings.Games[0];
        Assert.Equal(CpuPriority.High, lol.Cpu);
        Assert.Equal(IoPriority.High, lol.Io);
        var cs2 = result.Settings.Games[1];
        Assert.Equal(CpuPriority.Idle, cs2.Cpu);
        Assert.Equal(IoPriority.VeryLow, cs2.Io);
        var entry = Assert.Single(result.Settings.AntiCheat);
        Assert.Equal("SGuard", entry.Process);
        Assert.Equal(AntiCheatPriority.Idle, entry.Priority);
    }

    /// <summary>P1 缺陷回归：AntiCheat 段在末位/任意位置都能读到，且字符串优先级名（"Idle"）正确解析。</summary>
    [Fact]
    public void Load_CustomAntiCheatEntries_Preserved()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [ { "Name": "守望先锋", "Process": "Overwatch.exe", "Cpu": 3, "Io": 3 } ],
              "antiCheat": [
                { "Name": "自定义反作弊", "Process": "MyAntiCheat.exe", "Priority": "BelowNormal" },
                { "Name": "ACE-BASE", "Process": "ACE-BASE.sys", "Priority": "Normal" }
              ]
            }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Equal(2, result.Settings.AntiCheat.Count);
        Assert.Equal(AntiCheatPriority.BelowNormal, result.Settings.AntiCheat[0].Priority);
        Assert.Equal(AntiCheatPriority.Normal, result.Settings.AntiCheat[1].Priority);
    }

    [Fact]
    public void Load_CorruptJson_FallsBackWithoutThrowing()
    {
        File.WriteAllText(_filePath, "{ not valid json !!!");
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.NotNull(result.FallbackReason);
        Assert.Contains("解析失败", result.FallbackReason);
        Assert.Equal(12, result.Settings.Games.Count);
    }

    /// <summary>旧数组格式：P2 阶段明确报告“旧格式”并回退默认（迁移器在 P3 落地），不得静默按对象解析。</summary>
    [Fact]
    public void Load_LegacyArrayFormat_FallsBackWithExplicitReason()
    {
        File.WriteAllText(_filePath, """
            [
              { "Name": "英雄联盟", "Process": "League of Legends.exe", "Cpu": 3, "Io": 3 }
            ]
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.NotNull(result.FallbackReason);
        Assert.Contains("旧数组格式", result.FallbackReason);
    }

    /// <summary>条目级失败跳过、其余保留（对齐 PS 版 Import-GameList 语义），并产生警告。</summary>
    [Fact]
    public void Load_InvalidEntries_SkippedWithWarnings()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "", "Process": "bad1.exe", "Cpu": 3, "Io": 3 },
                { "Name": "越界Cpu", "Process": "bad2.exe", "Cpu": 9, "Io": 3 },
                { "Name": "越界Io", "Process": "bad3.exe", "Cpu": 3, "Io": 7 },
                { "Name": "合法项", "Process": "good.exe", "Cpu": 2, "Io": 1 }
              ],
              "antiCheat": []
            }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        var game = Assert.Single(result.Settings.Games);
        Assert.Equal("good.exe", game.Process);
        Assert.Equal(CpuPriority.Normal, game.Cpu);
        Assert.Equal(IoPriority.Low, game.Io);
        Assert.Equal(3, result.Warnings.Count);
    }

    [Fact]
    public void Load_EmptyArrays_FallsBackToDefaults()
    {
        File.WriteAllText(_filePath, """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.NotNull(result.FallbackReason);
    }
}

public class DefaultSettingsTests
{
    /// <summary>兜底列表必须与 PowerShell 版 Config.ps1 的 $script:GameListDefault 一致（12 游戏 + 3 反作弊）。</summary>
    [Fact]
    public void Defaults_MatchPowerShellBaseline()
    {
        var settings = DefaultSettings.Create();

        Assert.Equal(OptimizerSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(12, settings.Games.Count);
        Assert.All(settings.Games, g => Assert.True(GameSettingsValidator.IsValid(g)));
        Assert.Equal(3, settings.AntiCheat.Count);
        Assert.All(settings.AntiCheat, a => Assert.True(GameSettingsValidator.IsValid(a)));

        Assert.Contains(settings.Games, g => g.Process == "League of Legends.exe" && g.Cpu == CpuPriority.High && g.Io == IoPriority.High);
        Assert.All(settings.AntiCheat, a => Assert.Equal(AntiCheatPriority.Idle, a.Priority));
    }
}
