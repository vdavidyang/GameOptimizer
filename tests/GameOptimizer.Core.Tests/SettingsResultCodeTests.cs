using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class SettingsResultCodeTests
{
    [Fact]
    public void LoadCodesAreStableAndDoNotDependOnDisplayText()
    {
        var missingPath = Path.Combine(Path.GetTempPath(), $"GameOptimizer.codes.{Guid.NewGuid():N}", "games.json");
        Directory.CreateDirectory(Path.GetDirectoryName(missingPath)!);
        var missing = new JsonGameSettingsStore(missingPath, TimeSpan.Zero).Load();

        Assert.Equal(SettingsLoadOutcome.Missing, missing.Outcome);
        Assert.Equal(SettingsLoadReasonCode.FileMissing, missing.EffectiveReasonCode);

        File.WriteAllText(missingPath, "not json");
        try
        {
            var corrupt = new JsonGameSettingsStore(missingPath, TimeSpan.Zero).Load();
            Assert.Equal(SettingsLoadOutcome.Corrupt, corrupt.Outcome);
            Assert.Equal(SettingsLoadReasonCode.ParseFailed, corrupt.EffectiveReasonCode);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(missingPath)!, recursive: true);
        }
    }

    [Fact]
    public void SaveAndDiagnosticsFailuresCarryStableCodesAlongsideText()
    {
        var unavailable = SettingsSaveResult.Fail("任意展示文本", SettingsSaveReasonCode.ConfigurationUnavailable);
        Assert.False(unavailable.Succeeded);
        Assert.Equal(SettingsSaveReasonCode.ConfigurationUnavailable, unavailable.ReasonCode);
        Assert.Equal("任意展示文本", unavailable.Error);

        var diagnostics = DiagnosticsSection<SystemCapabilities>.Fail("本地化展示文本");
        Assert.False(diagnostics.QuerySucceeded);
        Assert.Equal(DiagnosticsReasonCode.QueryFailed, diagnostics.ReasonCode);
        Assert.Equal("本地化展示文本", diagnostics.Error);
    }
}
