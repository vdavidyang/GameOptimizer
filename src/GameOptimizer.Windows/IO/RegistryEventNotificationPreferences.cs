using GameOptimizer.Core.Events;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 新会话通知偏好（FEAT-25）：HKLM\SOFTWARE\GameOptimizer\EventNotification\Enabled（DWORD）。
/// 默认关 —— 值缺失或读取失败都按关闭处理（关闭 = 零监视）；写入失败如实抛给调用方
/// （界面回退开关并说明）。卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryEventNotificationPreferences : IEventNotificationPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\EventNotification";
    private const string ValueName = "Enabled";

    // 非 0 即开启（未知非零值也按开启折算，RegistryUpdateCheckPreferences 同型）。
    public bool GetEnabled() => RegistryDwordPreference.Read(PreferencePath, ValueName) is int value && value != 0;

    public void Save(bool enabled) =>
        RegistryDwordPreference.Write(PreferencePath, ValueName, enabled ? 1 : 0);
}
