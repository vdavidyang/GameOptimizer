using GameOptimizer.Core.Status;
using GameOptimizer.Core.Events;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 即时优化的亲和性策略（FEAT-15，SYS-01 约束再评审定案）：
/// <list type="bullet">
/// <item><see cref="Standard"/>（默认）：现行冻结规则 —— 游戏只清进程当前掩码的 bit 0，
/// 反作弊按逻辑处理器总数构造末核掩码（&gt;64 保守拒绝）。与 FEAT-15 之前的行为逐字节一致。</item>
/// <item><see cref="HybridAware"/>（可选）：混合架构感知 —— 游戏限制到性能核（P 核）、
/// 反作弊限制到能效核（E 核）。掩码来自拓扑探针按核心报告的处理器组掩码，
/// **只在单处理器组内选核，不构造跨组掩码**；拓扑未知 / 非混合 / 多组时回退 <see cref="Standard"/> 并如实说明。</item>
/// </list>
/// </summary>
public enum AffinityPolicy
{
    /// <summary>现行冻结规则（默认）：游戏清 bit 0，反作弊绑末核。</summary>
    Standard = 0,

    /// <summary>混合架构感知（可选）：游戏限至 P 核，反作弊限至 E 核；不适用时回退现行规则。</summary>
    HybridAware = 1,
}

/// <summary>
/// 一次策略解析的结局：<see cref="Applied"/> 是实际生效的策略（请求混合策略但拓扑不满足时为
/// <see cref="AffinityPolicy.Standard"/>，<see cref="FallbackReason"/> 说明原因）；
/// P / E 掩码只在 <see cref="Applied"/> 为混合策略时有效（单个处理器组内的逻辑处理器位）。
/// </summary>
public sealed record AffinityPolicyResolution(
    AffinityPolicy Applied,
    string? FallbackReason,
    long PerformanceCoreMask,
    long EfficiencyCoreMask)
{
    public AffinityFallbackCode? FallbackCode { get; init; }

    /// <summary>FEAT-46：目标掩码按进程主组读取并写入，不能压成跨组单掩码。</summary>
    public bool ProcessorGroupAware { get; init; }

    /// <summary>本次解析使用的只读拓扑事实，供组内掩码选择复用。</summary>
    public ProcessorTopology? Topology { get; init; }
    /// <summary>按现行冻结规则执行（请求即标准，或混合策略回退后的共用结局）。</summary>
    public static AffinityPolicyResolution Standard { get; } = new(AffinityPolicy.Standard, null, 0, 0);
}

/// <summary>
/// 亲和性策略解析（纯函数，FEAT-15）：把"用户请求的策略 + 拓扑探针事实"折算为实际生效的策略与掩码。
/// 拓扑未知 / 查询失败 / 非混合架构 / 多处理器组 / P / E 掩码不可用时一律回退现行冻结规则 —— 绝不猜。
/// 掩码只取第一个处理器组（组 0）内的核心位：目标进程的掩码语义按其主组解释（SYS-01），
/// 只有单组机器上"拓扑报告的组 0"与"进程主组"才必然一致，多组机器因此整体回退。
/// </summary>
public static class AffinityPolicyResolver
{
    public static AffinityPolicyResolution Resolve(AffinityPolicy requested, ProcessorTopology? topology) =>
        requested switch
        {
            AffinityPolicy.Standard => AffinityPolicyResolution.Standard,
            _ => ResolveHybrid(topology),
        };

    private static AffinityPolicyResolution ResolveHybrid(ProcessorTopology? topology)
    {
        if (topology is null)
        {
            return new(AffinityPolicy.Standard, "处理器拓扑不可用", 0, 0) { FallbackCode = AffinityFallbackCode.TopologyUnavailable };
        }

        if (!topology.QuerySucceeded)
        {
            return new(AffinityPolicy.Standard, $"处理器拓扑查询失败（{topology.Error ?? "未知原因"}）", 0, 0) { FallbackCode = AffinityFallbackCode.TopologyReadFailed };
        }

        if (topology.PhysicalCoreCount <= 0)
        {
            return new(AffinityPolicy.Standard, "处理器拓扑不完整", 0, 0) { FallbackCode = AffinityFallbackCode.TopologyIncomplete };
        }

        if (!topology.IsHybrid)
        {
            return new(AffinityPolicy.Standard, "当前处理器为非混合架构", 0, 0) { FallbackCode = AffinityFallbackCode.NotHybrid };
        }

        if (topology.ProcessorGroupCount > 1)
        {
            return new(AffinityPolicy.Standard, "存在多个处理器组，混合策略只在单处理器组内可用", 0, 0) { FallbackCode = AffinityFallbackCode.MultipleGroups };
        }

        if (topology.PerformanceCoreGroupMask == 0 || topology.EfficiencyCoreGroupMask == 0)
        {
            return new(AffinityPolicy.Standard, "处理器组内的性能核 / 能效核掩码不可用", 0, 0) { FallbackCode = AffinityFallbackCode.EmptyMasks };
        }

        return new(
            AffinityPolicy.HybridAware,
            null,
            topology.PerformanceCoreGroupMask,
            topology.EfficiencyCoreGroupMask);
    }
}
