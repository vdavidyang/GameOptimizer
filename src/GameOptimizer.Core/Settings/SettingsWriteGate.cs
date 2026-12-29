using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// Shared admission point for ordinary <c>games.json</c> mutations (CFG-01 / CFG-04 / MAINT-25).
/// Recovery flows use <see cref="SaveRecovery"/> explicitly because their purpose is to repair an
/// unreadable current file; every other caller must present an <see cref="SettingsLoadResult"/> that
/// is <see cref="SettingsLoadResult.CanApplyToSystem"/> before the atomic store is entered.
/// </summary>
internal static class SettingsWriteGate
{
    public static SettingsSaveResult SaveAfterLoad(
        IGameSettingsStore store,
        SettingsLoadResult loaded,
        OptimizerSettings settings,
        SettingsWriteOptions? options = null) =>
        loaded.CanApplyToSystem
            ? store.Save(settings, (options ?? SettingsWriteOptions.None) with { ExpectedRevision = loaded.Revision })
            : SettingsSaveResult.Fail(loaded.DescribeUnavailable(), SettingsSaveReasonCode.ConfigurationUnavailable);

    /// <summary>Explicit repair-only escape hatch for backup / snapshot restoration.</summary>
    public static SettingsSaveResult SaveRecovery(
        IGameSettingsStore store,
        OptimizerSettings settings,
        SettingsWriteOptions options) =>
        store.Save(settings, options);
}
