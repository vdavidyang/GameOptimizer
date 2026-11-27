using GameOptimizer.Core.Maintenance;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// IFEO 漂移自愈偏好（FEAT-32）：HKLM\SOFTWARE\GameOptimizer\IfeoDriftRepair\Enabled（DWORD）。
/// 默认关 —— 值缺失或读取失败都按关闭处理（关闭 = 启动维护零查询零写入）；写入失败如实抛给
/// 调用方（界面回退开关并说明）。卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryIfeoDriftRepairPreferences : IIfeoDriftRepairPreferences
{
    public const string PreferencePath = @"SOFTWARE\GameOptimizer\IfeoDriftRepair";
    public const string ValueName = "Enabled";

    private readonly Func<string, RegistryKey?> _openKey;
    private readonly Func<string, RegistryKey> _createKey;

    public RegistryIfeoDriftRepairPreferences()
        : this(path => Registry.LocalMachine.OpenSubKey(path), path => Registry.LocalMachine.CreateSubKey(path))
    {
    }

    /// <summary>测试接缝：把 HKLM 访问替换为 HKCU 临时键，确定性验证往返（不触真实机器级设置）。</summary>
    internal RegistryIfeoDriftRepairPreferences(Func<string, RegistryKey?> openKey, Func<string, RegistryKey> createKey)
    {
        _openKey = openKey;
        _createKey = createKey;
    }

    public bool GetEnabled()
    {
        try
        {
            using var key = _openKey(PreferencePath);
            // 只有确切的 1 视为开启（未知值不猜成开启，RegistryProcessSchedulingPolicyPreferences 同型）。
            return key?.GetValue(ValueName) is 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Save(bool enabled)
    {
        using var key = _createKey(PreferencePath);
        key.SetValue(ValueName, enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
