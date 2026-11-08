namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 亲和性策略的机器级偏好端口（FEAT-15）：只影响即时优化的掩码选择逻辑，本身不是系统调度写入。
/// 实现位于 GameOptimizer.Windows（注册表）；读取失败按默认 <see cref="AffinityPolicy.Standard"/> 处理
/// （保守方向：读不到偏好就回退冻结规则），写入失败如实抛给调用方（界面回退选择并说明）。
/// </summary>
public interface IAffinityPolicyPreferences
{
    /// <summary>读取当前策略偏好（缺失 / 读取失败 / 未知值都折算为 <see cref="AffinityPolicy.Standard"/>）。</summary>
    AffinityPolicy GetPolicy();

    /// <summary>保存策略偏好；失败以异常表达，由调用方决定呈现与回退。</summary>
    void SavePolicy(AffinityPolicy policy);
}
