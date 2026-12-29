namespace GameOptimizer.Core.Settings;

/// <summary>Stable machine-readable configuration load facts.</summary>
public enum SettingsLoadReasonCode
{
    None,
    FileMissing,
    ParseFailed,
    InvalidShape,
    NoValidEntries,
    UnsupportedSchema,
    ReadFailed,
}

/// <summary>Stable machine-readable configuration write facts.</summary>
public enum SettingsSaveReasonCode
{
    Success,
    InvalidInput,
    ConfigurationUnavailable,
    BackupFailed,
    LockUnavailable,
    WriteFailed,
    ConfigurationChanged,
}

internal static class SettingsResultCodeDefaults
{
    public static SettingsLoadReasonCode For(SettingsLoadOutcome outcome) => outcome switch
    {
        SettingsLoadOutcome.Missing => SettingsLoadReasonCode.FileMissing,
        SettingsLoadOutcome.Corrupt => SettingsLoadReasonCode.InvalidShape,
        SettingsLoadOutcome.Transient => SettingsLoadReasonCode.ReadFailed,
        _ => SettingsLoadReasonCode.None,
    };
}
