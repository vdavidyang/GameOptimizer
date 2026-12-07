using System.ComponentModel;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 供电状态与处理器拓扑探针的纯逻辑回归（PWR-04）：<c>GetSystemPowerStatus</c> 的
/// 交流 / 电池 / 未知映射，以及 <c>SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX</c> 序列的
/// 物理核心与 EfficiencyClass 解析（合成缓冲区，不依赖本机硬件）。
/// </summary>
public sealed class WindowsSystemHardwareInspectorTests
{
    [Fact]
    public void MapPowerSupply_AcOnline_ReportsAcAndBatteryLevel()
    {
        var status = WindowsSystemHardwareInspector.MapPowerSupply(new WindowsSystemHardwareInspector.PowerStatusSnapshot(AcLineStatus: 1, BatteryFlag: 2, BatteryLifePercent: 80));

        Assert.True(status.QuerySucceeded);
        Assert.Equal(PowerSupplyState.Ac, status.State);
        Assert.True(status.BatteryInfoKnown);
        Assert.True(status.HasBattery);
        Assert.Equal(80, status.BatteryPercent);
    }

    [Fact]
    public void MapPowerSupply_AcOffline_ReportsBattery()
    {
        var status = WindowsSystemHardwareInspector.MapPowerSupply(new WindowsSystemHardwareInspector.PowerStatusSnapshot(AcLineStatus: 0, BatteryFlag: 1, BatteryLifePercent: 42));

        Assert.Equal(PowerSupplyState.Battery, status.State);
        Assert.Equal(42, status.BatteryPercent);
    }

    [Fact]
    public void MapPowerSupply_DesktopWithoutBattery_ReportsAcWithoutBattery()
    {
        var status = WindowsSystemHardwareInspector.MapPowerSupply(new WindowsSystemHardwareInspector.PowerStatusSnapshot(AcLineStatus: 1, BatteryFlag: 128, BatteryLifePercent: 255));

        Assert.Equal(PowerSupplyState.Ac, status.State);
        Assert.True(status.BatteryInfoKnown);
        Assert.False(status.HasBattery);
        Assert.Null(status.BatteryPercent);
    }

    [Fact]
    public void MapPowerSupply_UnknownAcLineStatus_StaysUnknown()
    {
        var status = WindowsSystemHardwareInspector.MapPowerSupply(new WindowsSystemHardwareInspector.PowerStatusSnapshot(AcLineStatus: 255, BatteryFlag: 2, BatteryLifePercent: 60));

        // 查询成功但值未知：绝不猜成交流电（PWR-04 未知即未知）。
        Assert.True(status.QuerySucceeded);
        Assert.Equal(PowerSupplyState.Unknown, status.State);
        Assert.Null(status.Error);
    }

    [Fact]
    public void MapPowerSupply_UnknownBatteryFlag_MarksBatteryInfoUnknown()
    {
        var status = WindowsSystemHardwareInspector.MapPowerSupply(new WindowsSystemHardwareInspector.PowerStatusSnapshot(AcLineStatus: 1, BatteryFlag: 255, BatteryLifePercent: 255));

        Assert.Equal(PowerSupplyState.Ac, status.State);
        Assert.False(status.BatteryInfoKnown);
        Assert.False(status.HasBattery);
        Assert.Null(status.BatteryPercent);
    }

    [Fact]
    public void ParseProcessorCores_UniformEfficiencyClass_IsNotHybrid()
    {
        var (coreCount, classes, cores) = WindowsSystemHardwareInspector.ParseProcessorCores(
            BuildBuffer(0, 0, 0, 0, 0, 0, 0, 0));

        Assert.Equal(8, coreCount);
        Assert.Equal([0], classes);
        // FEAT-15：每个核心的组内掩码与所属组一并报告（合成记录的 GroupMask[0].Mask = 0b11）。
        Assert.Equal(8, cores.Count);
        Assert.All(cores, core =>
        {
            Assert.Equal(0, core.EfficiencyClass);
            Assert.Equal(0, core.Group);
            Assert.Equal(3, core.GroupMask);
        });
    }

    [Fact]
    public void ParseProcessorCores_MixedEfficiencyClasses_ExposeHybrid()
    {
        var (coreCount, classes, cores) = WindowsSystemHardwareInspector.ParseProcessorCores(
            BuildBuffer(0, 0, 1, 1, 1, 1));

        Assert.Equal(6, coreCount);
        Assert.Equal([0, 1], classes);
        Assert.Equal(2, cores.Count(c => c.EfficiencyClass == 0));
        Assert.Equal(4, cores.Count(c => c.EfficiencyClass == 1));
    }

    [Fact]
    public void ParseProcessorCores_MalformedRecord_Throws()
    {
        var buffer = BuildBuffer(0, 0);
        BitConverter.GetBytes(4096).CopyTo(buffer, 4);

        Assert.Throws<InvalidOperationException>(
            () => WindowsSystemHardwareInspector.ParseProcessorCores(buffer));
    }

    /// <summary>组 0 内的 P / E 掩码汇总（FEAT-15）：P = 最低 EfficiencyClass，E = 其余类。</summary>
    [Fact]
    public void SumCoreGroupMasks_HybridSingleGroup_SplitsByClass()
    {
        var cores = new[]
        {
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(0, 0, 0b0000_1111),
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(1, 0, 0b1111_0000),
        };

        var (performanceMask, efficiencyMask) = WindowsSystemHardwareInspector.SumCoreGroupMasks([0, 1], cores);

        Assert.Equal(0b1111, performanceMask);
        Assert.Equal(0b1111_0000, efficiencyMask);
    }

    /// <summary>多组机器只累计组 0 的位：其余组的位绝不并入同一掩码（不构造跨组掩码，SYS-01）。</summary>
    [Fact]
    public void SumCoreGroupMasks_MultiGroupEntries_OnlyFirstGroupCounted()
    {
        var cores = new[]
        {
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(0, 0, 0b0011),
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(1, 1, 0b1100),
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(1, 0, 0b0100_0000),
        };

        var (performanceMask, efficiencyMask) = WindowsSystemHardwareInspector.SumCoreGroupMasks([0, 1], cores);

        Assert.Equal(0b0011, performanceMask);
        Assert.Equal(0b0100_0000, efficiencyMask);
    }

    [Fact]
    public void SumCoreGroupMasks_NoCoreRecords_ReturnsZeroMasks()
    {
        var (performanceMask, efficiencyMask) = WindowsSystemHardwareInspector.SumCoreGroupMasks([], []);

        Assert.Equal(0, performanceMask);
        Assert.Equal(0, efficiencyMask);
    }

    [Fact]
    public void BuildProcessorGroupMasks_KeepsGroupsSeparate()
    {
        var cores = new[]
        {
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(0, 0, 0b0011),
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(1, 0, 0b1100),
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(0, 1, 0b0101),
            new WindowsSystemHardwareInspector.ProcessorCoreInfo(1, 1, 0b1010),
        };

        var groups = WindowsSystemHardwareInspector.BuildProcessorGroupMasks([0, 1], cores);

        Assert.Equal(2, groups.Count);
        Assert.Equal((ushort)0, groups[0].Group);
        Assert.Equal(0b0011, groups[0].PerformanceMask);
        Assert.Equal(0b1100, groups[0].EfficiencyMask);
        Assert.Equal((ushort)1, groups[1].Group);
        Assert.Equal(0b0101, groups[1].PerformanceMask);
        Assert.Equal(0b1010, groups[1].EfficiencyMask);
    }

    // ---- 尺寸探测守卫与失败折算（MAINT-13） ----

    /// <summary>尺寸探测守卫（纯函数）：假想的 TRUE（null 缓冲区本应失败）按结构化失败拒绝，绝不带陈旧长度继续。</summary>
    [Fact]
    public void RequireProbeLength_UnexpectedSuccess_Throws()
    {
        Assert.Throws<InvalidOperationException>(
            () => WindowsSystemHardwareInspector.RequireProbeLength(
                probeSucceeded: true, reportedLength: 128, lastError: 0));
    }

    /// <summary>尺寸探测失败且未报告长度：按 Win32 失败折算，不得以长度 0 继续。</summary>
    [Fact]
    public void RequireProbeLength_ZeroReportedLength_Throws()
    {
        Assert.Throws<Win32Exception>(
            () => WindowsSystemHardwareInspector.RequireProbeLength(
                probeSucceeded: false, reportedLength: 0, lastError: 122));
    }

    /// <summary>FALSE + 非零长度是唯一成功形态：原样放行所需长度。</summary>
    [Fact]
    public void RequireProbeLength_FalseWithReportedLength_ReturnsLength()
    {
        Assert.Equal(128u, WindowsSystemHardwareInspector.RequireProbeLength(
            probeSucceeded: false, reportedLength: 128, lastError: 122));
    }

    /// <summary>尺寸探测失败 → 拓扑结构化未知（PWR-04：查询失败如实未知；经注入接缝端到端验证）。</summary>
    [Fact]
    public void GetProcessorTopology_SizeProbeFails_ReportsStructuredUnknown()
    {
        var inspector = new WindowsSystemHardwareInspector(() =>
            throw new InvalidOperationException("尺寸探测意外成功（注入）"));

        var topology = inspector.GetProcessorTopology();

        Assert.False(topology.QuerySucceeded);
        Assert.Contains("尺寸探测意外成功（注入）", topology.Error);
    }

    /// <summary>按 PROCESSOR_RELATIONSHIP（单组，56 字节）拼出核心记录，再附加一条 NUMA 记录验证跳过。</summary>
    private static byte[] BuildBuffer(params int[] efficiencyClasses)
    {
        const int coreRecordSize = 56;
        var buffer = new byte[(efficiencyClasses.Length * coreRecordSize) + 8];
        for (var i = 0; i < efficiencyClasses.Length; i++)
        {
            var offset = i * coreRecordSize;
            BitConverter.GetBytes(0).CopyTo(buffer, offset);                  // RelationProcessorCore
            BitConverter.GetBytes(coreRecordSize).CopyTo(buffer, offset + 4); // Size
            buffer[offset + 8] = 1;                                           // Flags
            buffer[offset + 9] = (byte)efficiencyClasses[i];                  // EfficiencyClass
            BitConverter.GetBytes((ushort)1).CopyTo(buffer, offset + 30);     // GroupCount
            BitConverter.GetBytes(3UL).CopyTo(buffer, offset + 32);           // GroupMask[0].Mask
        }

        // 末尾一条 RelationNumaNode：解析必须跳过非核心记录。
        var tail = efficiencyClasses.Length * coreRecordSize;
        BitConverter.GetBytes(1).CopyTo(buffer, tail);
        BitConverter.GetBytes(8).CopyTo(buffer, tail + 4);
        return buffer;
    }
}
