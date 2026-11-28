using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class SettingsJsonShapeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "GameOptimizerJsonShape", Guid.NewGuid().ToString("N"));
    private const string ValidGame = """{"Name":"game","Process":"game.exe","Cpu":3,"Io":2}""";

    public SettingsJsonShapeTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Theory]
    [InlineData("null")]
    [InlineData("42")]
    [InlineData("\"text\"")]
    [InlineData("[]")]
    public void NonObjectEntries_AreSkippedByEverySharedMapper(string invalid)
    {
        using var document = JsonDocument.Parse(invalid);
        Assert.Null(GameSettingsJsonCodec.MapGame(document.RootElement));
        Assert.Null(GameSettingsJsonCodec.MapAntiCheat(document.RootElement));

        var json = $$"""{"schemaVersion":1,"games":[{{invalid}},{{ValidGame}}],"antiCheat":[{{invalid}}]}""";
        var file = Path.Combine(_directory, "games.json");
        File.WriteAllText(file, json);
        var loaded = new JsonGameSettingsStore(file).Load();
        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        Assert.Single(loaded.Settings.Games);
        Assert.Equal(2, loaded.Warnings.Count);

        var snapshot = SnapshotSettingsContent.Parse(json);
        Assert.Null(snapshot.Error);
        Assert.Single(snapshot.Settings!.Games);
        Assert.Equal(2, snapshot.InvalidCount);

        var profiles = Path.Combine(_directory, "profiles.json");
        File.WriteAllText(profiles, $$"""{"schemaVersion":1,"profiles":[{"id":"one","name":"One","settings":{{json}}}]}""");
        var profileResult = new JsonScenarioProfileStore(profiles).Load();
        Assert.Single(Assert.Single(profileResult.Catalog.Profiles).Settings.Games);
        Assert.Equal(2, profileResult.Warnings.Count);

        File.WriteAllText(file, $$"""{"schemaVersion":1,"games":[{{invalid}}],"antiCheat":[{{invalid}}]}""");
        Assert.Equal(SettingsLoadOutcome.Corrupt, new JsonGameSettingsStore(file).Load().Outcome);
        Assert.NotNull(SnapshotSettingsContent.Parse(File.ReadAllText(file)).Error);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("true")]
    [InlineData("\"3\"")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("1.5")]
    [InlineData("999999999999999999999")]
    public void InvalidPriorityTypes_AreRejectedWithoutThrowing(string value)
    {
        foreach (var field in new[] { "Cpu", "Io" })
        {
            var json = field == "Cpu"
                ? $$"""{"Name":"game","Process":"game.exe","Cpu":{{value}},"Io":2}"""
                : $$"""{"Name":"game","Process":"game.exe","Cpu":3,"Io":{{value}}}""";
            using var game = JsonDocument.Parse(json);
            Assert.Null(GameSettingsJsonCodec.MapGame(game.RootElement));
        }

        // 反作弊有独立的字符串名称兼容规则；字符串数值用例只断言游戏数值字段。
        if (value != "\"3\"")
        {
            using var antiCheat = JsonDocument.Parse($$"""{"Name":"ac","Process":"ac.exe","Priority":{{value}}}""");
            Assert.Null(GameSettingsJsonCodec.MapAntiCheat(antiCheat.RootElement));
        }
    }

    [Fact]
    public void Profile_AllMalformedSettings_DoesNotBecomeAnEmptyApplicableProfile()
    {
        var path = Path.Combine(_directory, "profiles.json");
        File.WriteAllText(path, """{"schemaVersion":1,"profiles":[{"id":"one","name":"One","settings":{"schemaVersion":1,"games":[42],"antiCheat":[null]}}]}""");
        var result = new JsonScenarioProfileStore(path).Load();
        Assert.Empty(result.Catalog.Profiles);
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void LegacyAntiCheat_NonObjectAndWrongPriority_AreSkipped()
    {
        var path = Path.Combine(_directory, "games.json");
        File.WriteAllText(path, $$"""[{{ValidGame}},{"AntiCheat":[null,42,[],{"Process":"ac.exe","Priority":false}]}]""");
        var result = new JsonGameSettingsStore(path).Load();
        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        Assert.Single(result.Settings.Games);
        Assert.Empty(result.Settings.AntiCheat);
        Assert.Equal(5, result.Warnings.Count);
    }
}
