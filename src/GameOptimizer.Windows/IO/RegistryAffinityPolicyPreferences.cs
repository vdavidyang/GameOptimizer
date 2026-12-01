using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 亲和性策略的机器级偏好（FEAT-15）：HKLM\SOFTWARE\GameOptimizer\AffinityPolicy\Policy（DWORD，
/// 0 = 现行冻结规则，1 = 混合架构感知）。默认现行规则 —— 值缺失、读取失败或未知值都按
/// <see cref="AffinityPolicy.Standard"/> 处理（保守方向：偏好只影响优化掩码的选择逻辑，
/// 读不到就回退冻结行为，绝不能把读取失败猜成混合策略）；写入失败如实抛给调用方（界面回退选择并说明）。
/// 卸载器整体删除 Software\GameOptimizer，无需单独清理。
/// </summary>
public sealed class RegistryAffinityPolicyPreferences : IAffinityPolicyPreferences
{
    private const string PreferencePath = @"SOFTWARE\GameOptimizer\AffinityPolicy";
    private const string ValueName = "Policy";

    public AffinityPolicy GetPolicy() =>
        RegistryDwordPreference.Read(PreferencePath, ValueName) == (int)AffinityPolicy.HybridAware
            ? AffinityPolicy.HybridAware
            : AffinityPolicy.Standard;

    public void SavePolicy(AffinityPolicy policy) =>
        RegistryDwordPreference.Write(PreferencePath, ValueName, (int)policy);
}
