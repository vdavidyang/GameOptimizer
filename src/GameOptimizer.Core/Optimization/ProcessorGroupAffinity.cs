using GameOptimizer.Core.Status;
using GameOptimizer.Core.Events;

namespace GameOptimizer.Core.Optimization;

/// <summary>单组亲和性读写结果；失败时保留稳定原因，不要求调用方解析系统文案。</summary>
public sealed record ProcessorGroupAffinityResult(
    bool Succeeded,
    ushort Group,
    long Mask,
    string? Error = null,
    ProcessorGroupAffinityFailureCode? FailureCode = null)
{
    public static ProcessorGroupAffinityResult Failed(ProcessorGroupAffinityFailureCode code, string error) =>
        new(false, 0, 0, error, code);
}

public enum ProcessorGroupAffinityFailureCode
{
    Unknown,
    TopologyUnavailable,
    GroupNotFound,
    MultipleGroups,
    EmptyMask,
    ProcessUnavailable,
    AccessDenied,
}

/// <summary>
/// 处理器组亲和性适配器端口（FEAT-42）。实现只能读写一个明确的组，
/// 因而不会把多个组拼成一个 Int64 掩码。
/// </summary>
public interface IProcessorGroupAffinityController
{
    ProcessorGroupAffinityResult Read(int processId);

    ProcessorGroupAffinityResult Write(int processId, ushort group, long mask);
}

/// <summary>把拓扑事实折算成一个组内的目标掩码，纯函数且拒绝跨组 / 空掩码。</summary>
public static class ProcessorGroupAffinityResolver
{
    public static AffinityPolicyResolution ResolvePolicy(ProcessorTopology? topology)
    {
        if (topology is null || !topology.QuerySucceeded)
        {
            return new AffinityPolicyResolution(
                AffinityPolicy.Standard,
                topology is null
                    ? "处理器组拓扑不可用"
                    : $"处理器拓扑查询失败（{topology.Error ?? "未知原因"}）",
                0,
                0)
            {
                FallbackCode = topology is null
                    ? AffinityFallbackCode.TopologyUnavailable
                    : AffinityFallbackCode.TopologyReadFailed,
            };
        }

        if (!topology.IsHybrid || topology.ProcessorGroups.Count == 0)
        {
            return AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, topology);
        }

        if (topology.ProcessorGroups.Any(group => group.PerformanceMask == 0 || group.EfficiencyMask == 0))
        {
            return new AffinityPolicyResolution(AffinityPolicy.Standard, "至少一个处理器组缺少性能核或能效核掩码", 0, 0)
            {
                FallbackCode = AffinityFallbackCode.EmptyMasks,
            };
        }

        return new AffinityPolicyResolution(AffinityPolicy.HybridAware, null, 0, 0)
        {
            ProcessorGroupAware = true,
            Topology = topology,
        };
    }

    public static ProcessorGroupAffinityResult Select(
        ProcessorTopology? topology,
        ushort processGroup,
        bool efficiencyCores)
    {
        if (topology is null || !topology.QuerySucceeded)
        {
            return ProcessorGroupAffinityResult.Failed(
                ProcessorGroupAffinityFailureCode.TopologyUnavailable,
                "处理器组拓扑不可用");
        }

        var group = topology.ProcessorGroups.FirstOrDefault(item => item.Group == processGroup);
        if (group is null)
        {
            return ProcessorGroupAffinityResult.Failed(
                ProcessorGroupAffinityFailureCode.GroupNotFound,
                $"处理器组 {processGroup} 不在拓扑快照中");
        }

        var mask = efficiencyCores ? group.EfficiencyMask : group.PerformanceMask;
        if (mask == 0)
        {
            return ProcessorGroupAffinityResult.Failed(
                ProcessorGroupAffinityFailureCode.EmptyMask,
                "目标处理器组没有可用的核心掩码");
        }

        return new ProcessorGroupAffinityResult(true, processGroup, mask);
    }
}
