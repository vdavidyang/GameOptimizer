using GameOptimizer.Core.Updates;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 启动时自动检查更新的偏好（FEAT-10）：HKLM\SOFTWARE\GameOptimizer\UpdateCheck\CheckOnStartup（DWORD）。
/// 默认关 —— 值缺失或读取失败都按关闭处理，检查更新不得影响启动；
/// 写入失败如实抛给调用方（界面回退开关并说明）。卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryUpdateCheckPreferences : IUpdateCheckPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\UpdateCheck";
    private const string ValueName = "CheckOnStartup";

    // 非 0 即开启（未知非零值也按开启折算，RegistryEventNotificationPreferences 同型）。
    public bool GetCheckOnStartup() =>
        RegistryDwordPreference.Read(PreferencePath, ValueName) is int value && value != 0;

    public void SaveCheckOnStartup(bool enabled) =>
        RegistryDwordPreference.Write(PreferencePath, ValueName, enabled ? 1 : 0);
}
