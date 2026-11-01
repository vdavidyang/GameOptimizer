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
        var (coreCount, classes) = WindowsSystemHardwareInspector.ParseProcessorCores(
            BuildBuffer(0, 0, 0, 0, 0, 0, 0, 0));

        Assert.Equal(8, coreCount);
        Assert.Equal([0], classes);
    }

    [Fact]
    public void ParseProcessorCores_MixedEfficiencyClasses_ExposeHybrid()
    {
        var (coreCount, classes) = WindowsSystemHardwareInspector.ParseProcessorCores(
            BuildBuffer(0, 0, 1, 1, 1, 1));

        Assert.Equal(6, coreCount);
        Assert.Equal([0, 1], classes);
    }

    [Fact]
    public void ParseProcessorCores_MalformedRecord_Throws()
    {
        var buffer = BuildBuffer(0, 0);
        BitConverter.GetBytes(4096).CopyTo(buffer, 4);

        Assert.Throws<InvalidOperationException>(
            () => WindowsSystemHardwareInspector.ParseProcessorCores(buffer));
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
