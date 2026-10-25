using GameOptimizer.Core.Updates;
using Microsoft.Win32;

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

    public bool GetCheckOnStartup()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PreferencePath);
            return key?.GetValue(ValueName) is int value && value != 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void SaveCheckOnStartup(bool enabled)
    {
        using var key = Registry.LocalMachine.CreateSubKey(PreferencePath);
        key.SetValue(ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
