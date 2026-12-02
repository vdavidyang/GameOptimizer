using GameOptimizer.Core.Status;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 回调心跳偏好（FEAT-37）：<c>HKLM\SOFTWARE\GameOptimizer\Heartbeat</c> 下的
/// <c>Enabled</c>（DWORD，默认开）与 <c>StaleAfterDays</c>（DWORD，默认 7 天、折算到 1–30）。
/// 与既有 Registry*Preferences 同形态：读取失败按默认值折算（心跳是只读派生事实，默认开启不会写盘），
/// 写入失败如实抛给调用方（界面回退开关并说明）。卸载器整体删除 <c>Software\GameOptimizer</c>，无需单独清理。
/// </summary>
public sealed class RegistryHeartbeatPreferences : IHeartbeatPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\Heartbeat";
    private const string EnabledValueName = "Enabled";
    private const string StaleAfterDaysValueName = "StaleAfterDays";

    private readonly Func<string, RegistryKey?> _openKey;
    private readonly Func<string, RegistryKey> _createKey;

    public RegistryHeartbeatPreferences()
        : this(path => Registry.LocalMachine.OpenSubKey(path), path => Registry.LocalMachine.CreateSubKey(path, writable: true))
    {
    }

    /// <summary>测试接缝：以临时键替换 HKLM 访问（FEAT-32 偏好适配器同形态）。</summary>
    internal RegistryHeartbeatPreferences(Func<string, RegistryKey?> openKey, Func<string, RegistryKey> createKey)
    {
        _openKey = openKey;
        _createKey = createKey;
    }

    // 值缺失 / 读取失败 = 默认开（关闭 = 零查询）；未知非零值按开启折算（既有 DWORD 偏好同型）。
    public bool GetEnabled() =>
        RegistryDwordPreference.Read(PreferencePath, EnabledValueName, _openKey) is not int value || value != 0;

    public int GetStaleAfterDays() =>
        RegistryDwordPreference.Read(PreferencePath, StaleAfterDaysValueName, _openKey) is >= IHeartbeatPreferences.MinStaleAfterDays
            and <= IHeartbeatPreferences.MaxStaleAfterDays and int days
            ? days
            : IHeartbeatPreferences.DefaultStaleAfterDays;

    public void SaveEnabled(bool enabled) =>
        RegistryDwordPreference.Write(PreferencePath, EnabledValueName, enabled ? 1 : 0, _createKey);
}
