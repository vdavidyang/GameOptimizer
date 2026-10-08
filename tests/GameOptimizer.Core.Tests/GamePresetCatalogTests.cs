using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 内置预设库（FEAT-02）的数据自洽锁定：条目必须通过统一校验、同列表内进程名不得重复。
/// 预设是"可维护数据"，此处钉住的是加入新预设时必须守住的不变量，而不是具体条目的清单。
/// </summary>
public sealed class GamePresetCatalogTests
{
    [Fact]
    public void Games_AllEntriesPassTheSharedValidator()
    {
        Assert.NotEmpty(GamePresetCatalog.Games);
        Assert.All(GamePresetCatalog.Games, game => Assert.True(
            GameSettingsValidator.IsValid(game),
            $"预设游戏条目未通过校验：{game.Name} / {game.Process}"));
    }

    [Fact]
    public void Games_ProcessNamesAreUniqueWithinTheCatalog()
    {
        var duplicates = GamePresetCatalog.Games
            .GroupBy(g => g.Process, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void Games_ProcessNamesCarryTheExeSuffix()
    {
        // 游戏进程名即 IFEO 键名，必须带 .exe（与 DefaultSettings / games.json 条目同形）。
        Assert.All(GamePresetCatalog.Games, game =>
            Assert.EndsWith(".exe", game.Process, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AntiCheat_AllEntriesPassTheSharedValidatorAndAreUnique()
    {
        Assert.NotEmpty(GamePresetCatalog.AntiCheat);

        var duplicates = GamePresetCatalog.AntiCheat
            .GroupBy(a => a.Process, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToList();
        Assert.Empty(duplicates);

        Assert.All(GamePresetCatalog.AntiCheat, entry => Assert.True(
            GameSettingsValidator.IsValid(entry),
            $"预设反作弊条目未通过校验：{entry.Name} / {entry.Process}"));
    }

    [Fact]
    public void AntiCheat_ProcessNamesHaveNoExtensionSoTheQueryBuilderAppendsExe()
    {
        // 反作弊进程名与既有条目同形（不含 .exe），WQL 构造器负责补后缀；
        // 含其它扩展名的名字（如 GameMon.des）会被补成错误后缀，故目录内不允许出现点号。
        Assert.All(GamePresetCatalog.AntiCheat, entry =>
        {
            Assert.DoesNotContain('.', entry.Process);
            Assert.Equal(entry.Process + ".exe", WmiQueryBuilder.NormalizeProcessName(entry.Process));
        });
    }

    [Fact]
    public void Catalog_CoversEveryBuiltInFallbackEntry()
    {
        // 兜底列表是"缺 games.json 时的回退"，预设库是"用户可选的候选项"——两者独立维护，
        // 但兜底条目必须都能在预设里重新加回（用户删掉默认条目后仍可恢复）。
        var defaults = DefaultSettings.Create();

        Assert.All(defaults.Games, game =>
            Assert.Contains(GamePresetCatalog.Games, preset => string.Equals(preset.Process, game.Process, StringComparison.OrdinalIgnoreCase)));
        Assert.All(defaults.AntiCheat, entry =>
            Assert.Contains(GamePresetCatalog.AntiCheat, preset => string.Equals(preset.Process, entry.Process, StringComparison.OrdinalIgnoreCase)));
    }
}
