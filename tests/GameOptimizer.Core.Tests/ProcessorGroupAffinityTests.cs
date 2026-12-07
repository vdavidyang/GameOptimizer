using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class ProcessorGroupAffinityTests
{
    private static ProcessorTopology Topology() => new()
    {
        QuerySucceeded = true,
        ProcessorGroupCount = 2,
        ProcessorGroups =
        [
            new ProcessorGroupMask { Group = 0, PerformanceMask = 0b0011, EfficiencyMask = 0b1100 },
            new ProcessorGroupMask { Group = 1, PerformanceMask = 0b0101, EfficiencyMask = 0b1010 },
        ],
    };

    [Fact]
    public void Select_ReturnsMaskForRequestedGroupOnly()
    {
        var result = ProcessorGroupAffinityResolver.Select(Topology(), 1, efficiencyCores: true);

        Assert.True(result.Succeeded);
        Assert.Equal((ushort)1, result.Group);
        Assert.Equal(0b1010, result.Mask);
    }

    [Fact]
    public void Select_RejectsUnknownGroupAndEmptyMasks()
    {
        var unknown = ProcessorGroupAffinityResolver.Select(Topology(), 2, efficiencyCores: false);
        var empty = ProcessorGroupAffinityResolver.Select(
            Topology() with { ProcessorGroups = [new ProcessorGroupMask { Group = 0 }] },
            0,
            efficiencyCores: true);

        Assert.Equal(ProcessorGroupAffinityFailureCode.GroupNotFound, unknown.FailureCode);
        Assert.Equal(ProcessorGroupAffinityFailureCode.EmptyMask, empty.FailureCode);
        Assert.False(unknown.Succeeded);
        Assert.False(empty.Succeeded);
    }

    [Fact]
    public void Select_DoesNotGuessWhenTopologyFailed()
    {
        var result = ProcessorGroupAffinityResolver.Select(ProcessorTopology.Failed("拒绝访问"), 0, false);

        Assert.False(result.Succeeded);
        Assert.Equal(ProcessorGroupAffinityFailureCode.TopologyUnavailable, result.FailureCode);
    }
}
