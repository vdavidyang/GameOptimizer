using GameOptimizer.Core.Maintenance;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 部署体检首次运行提示的机器级偏好（FEAT-33）：HKLM\SOFTWARE\GameOptimizer\DeploymentWizard\PromptDismissed
/// （DWORD）。默认未关 —— 值缺失或读取失败都按"仍要提示"处理（提示是信息性入口，重复出现无副作用）；
/// 写入失败如实抛给调用方（界面回退并说明）。卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryDeploymentWizardPreferences : IDeploymentWizardPreferences
{
    public const string PreferencePath = @"SOFTWARE\GameOptimizer\DeploymentWizard";
    public const string ValueName = "PromptDismissed";

    private readonly Func<string, RegistryKey?> _openKey;
    private readonly Func<string, RegistryKey> _createKey;

    public RegistryDeploymentWizardPreferences()
        : this(path => Registry.LocalMachine.OpenSubKey(path), path => Registry.LocalMachine.CreateSubKey(path))
    {
    }

    /// <summary>测试接缝：把 HKLM 访问替换为 HKCU 临时键，确定性验证往返（不触真实机器级设置）。</summary>
    internal RegistryDeploymentWizardPreferences(Func<string, RegistryKey?> openKey, Func<string, RegistryKey> createKey)
    {
        _openKey = openKey;
        _createKey = createKey;
    }

    public bool GetPromptDismissed()
    {
        try
        {
            using var key = _openKey(PreferencePath);
            // 只有确切的 1 视为已关闭提示（未知值不猜成已关闭，RegistryIfeoDriftRepairPreferences 同型）。
            return key?.GetValue(ValueName) is 1;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void SavePromptDismissed()
    {
        using var key = _createKey(PreferencePath);
        key.SetValue(ValueName, 1, RegistryValueKind.DWord);
    }
}
