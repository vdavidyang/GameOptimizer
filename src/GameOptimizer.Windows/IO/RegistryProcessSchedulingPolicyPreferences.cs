using GameOptimizer.Core.Optimization;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 进程调度提示策略的机器级偏好（FEAT-31，FEAT-15 同型）：
/// <c>HKLM\SOFTWARE\GameOptimizer\ProcessSchedulingPolicy</c> 下两个 DWORD ——
/// <c>Enabled</c>（总开关，默认 0 = 关）与 <c>ApplyToAntiCheat</c>（反作弊子开关，默认 0）。
/// 默认关 —— 值缺失、读取失败或未知值都按 <see cref="ProcessSchedulingPolicy.Default"/>
/// 折算（保守方向：读不到偏好就零调用，绝不能把读取失败猜成"已开启"）；写入失败如实抛给
/// 调用方（界面回退选择并说明）。卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryProcessSchedulingPolicyPreferences : IProcessSchedulingPolicyPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\ProcessSchedulingPolicy";
    private const string EnabledValueName = "Enabled";
    private const string AntiCheatValueName = "ApplyToAntiCheat";

    private readonly Func<string, RegistryKey?> _openKey;
    private readonly Func<string, RegistryKey> _createKey;

    public RegistryProcessSchedulingPolicyPreferences()
        : this(path => Registry.LocalMachine.OpenSubKey(path), path => Registry.LocalMachine.CreateSubKey(path))
    {
    }

    /// <summary>测试接缝：键访问委托可替换（确定性测试注入 HKCU 临时键，不触碰真实 HKLM）。</summary>
    internal RegistryProcessSchedulingPolicyPreferences(
        Func<string, RegistryKey?> openKey,
        Func<string, RegistryKey> createKey)
    {
        _openKey = openKey;
        _createKey = createKey;
    }

    // 两个值都只有确切的 1 视为开启（未知值不猜成开启）。
    public ProcessSchedulingPolicy GetPolicy() =>
        new(
            Enabled: RegistryDwordPreference.Read(PreferencePath, EnabledValueName, _openKey) is 1,
            ApplyToAntiCheat: RegistryDwordPreference.Read(PreferencePath, AntiCheatValueName, _openKey) is 1);

    public void SavePolicy(ProcessSchedulingPolicy policy)
    {
        RegistryDwordPreference.Write(PreferencePath, EnabledValueName, policy.Enabled ? 1 : 0, _createKey);
        RegistryDwordPreference.Write(PreferencePath, AntiCheatValueName, policy.ApplyToAntiCheat ? 1 : 0, _createKey);
    }
}
