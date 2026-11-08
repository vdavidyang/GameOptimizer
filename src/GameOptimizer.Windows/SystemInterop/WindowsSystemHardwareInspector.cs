using System.ComponentModel;
using System.Runtime.InteropServices;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 供电状态与处理器拓扑的只读探针（PWR-04）：<c>GetSystemPowerStatus</c> 读交流 / 电池状态，
/// <c>GetLogicalProcessorInformationEx(RelationProcessorCore)</c> 读物理核心与 EfficiencyClass，
/// <c>GetActiveProcessorGroupCount</c> / <c>GetActiveProcessorCount</c> 读处理器组，
/// <c>GetProcessAffinityMask</c> 读当前进程（主处理器组）的相关性掩码。
/// 只报告现网事实：查询失败一律返回结构化失败（状态保持 Unknown），绝不猜成交流电或混合架构；
/// CCD 数量没有公开接口，不做推断。拓扑默认不参与核心选择 —— 反作弊末核绑定与游戏清 bit 0
/// 的冻结行为（SYS-01）保持不变；FEAT-15 唯一的例外是用户显式选用混合架构感知亲和性策略时，
/// 按核心报告的组掩码（单组内）成为选核依据，多组 / 未知 / 非混合一律回退现行规则。
/// 声明的 API 都只从 System32 解析（SEC-04）。
/// </summary>
public sealed partial class WindowsSystemHardwareInspector : ISystemHardwareInspector
{
    private const int RelationProcessorCore = 0;
    private const int ErrorInsufficientBuffer = 122;
    private const ushort AllProcessorGroups = 0xFFFF;
    private const byte AcLineStatusOnline = 1;
    private const byte AcLineStatusOffline = 0;
    private const byte BatteryFlagNoBattery = 128;
    private const byte BatteryFlagUnknown = 255;

    public PowerSupplyStatus GetPowerSupply()
    {
        try
        {
            if (!GetSystemPowerStatus(out var native))
            {
                return PowerSupplyStatus.Failed(
                    $"GetSystemPowerStatus 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
            }

            return MapPowerSupply(PowerStatusSnapshot.FromNative(native));
        }
        catch (Exception ex)
        {
            return PowerSupplyStatus.Failed(ex.Message);
        }
    }

    public ProcessorTopology GetProcessorTopology()
    {
        try
        {
            var buffer = QueryProcessorCoreInformation();
            var (physicalCoreCount, efficiencyClasses, cores) = ParseProcessorCores(buffer);
            var logicalProcessorCount = (int)GetActiveProcessorCount(AllProcessorGroups);
            if (logicalProcessorCount <= 0)
            {
                logicalProcessorCount = Environment.ProcessorCount;
            }

            var affinityKnown = GetProcessAffinityMask(GetCurrentProcess(), out var processMask, out _);
            var performanceCores = efficiencyClasses.Count == 0
                ? 0
                : CountCoresByEfficiencyClass(buffer, efficiencyClasses[0]);
            var (performanceCoreMask, efficiencyCoreMask) = SumCoreGroupMasks(efficiencyClasses, cores);

            return new ProcessorTopology
            {
                LogicalProcessorCount = logicalProcessorCount,
                PhysicalCoreCount = physicalCoreCount,
                EfficiencyClasses = efficiencyClasses,
                PerformanceCoreCount = performanceCores,
                EfficiencyCoreCount = physicalCoreCount - performanceCores,
                ProcessorGroupCount = GetActiveProcessorGroupCount(),
                MaxProcessorsPerGroup = 64,
                CurrentProcessAffinityMask = affinityKnown ? (long)processMask : 0,
                CurrentAffinityKnown = affinityKnown,
                PerformanceCoreGroupMask = performanceCoreMask,
                EfficiencyCoreGroupMask = efficiencyCoreMask,
            };
        }
        catch (Exception ex)
        {
            return ProcessorTopology.Failed(ex.Message);
        }
    }

    /// <summary>
    /// 交流 / 电池状态映射（纯逻辑，可单测）：255 / 其他未定义值都归为 <see cref="PowerSupplyState.Unknown"/>，
    /// 不得当作交流电。电池标志 128 = 无电池、255 = 未知（<see cref="PowerSupplyStatus.BatteryInfoKnown"/> 为 false）。
    /// </summary>
    internal static PowerSupplyStatus MapPowerSupply(PowerStatusSnapshot snapshot)
    {
        var state = snapshot.AcLineStatus switch
        {
            AcLineStatusOnline => PowerSupplyState.Ac,
            AcLineStatusOffline => PowerSupplyState.Battery,
            _ => PowerSupplyState.Unknown,
        };

        var batteryInfoKnown = snapshot.BatteryFlag != BatteryFlagUnknown;
        return new PowerSupplyStatus
        {
            State = state,
            BatteryInfoKnown = batteryInfoKnown,
            HasBattery = batteryInfoKnown && (snapshot.BatteryFlag & BatteryFlagNoBattery) == 0,
            BatteryPercent = snapshot.BatteryLifePercent <= 100 ? snapshot.BatteryLifePercent : null,
        };
    }

    /// <summary>
    /// 解析 <c>SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX</c> 序列：只统计 RelationProcessorCore 记录，
    /// 返回物理核心数、升序去重的 EfficiencyClass（0 = 最高性能，混合架构下 P 核为 0、E 核大于 0）
    /// 以及每个核心的 (EfficiencyClass, 处理器组, 组内掩码)（FEAT-15，混合亲和性策略的选核依据）。
    /// 结构非法（记录长度越界 / 核心记录过短）时抛异常，由调用方折算为拓扑查询失败。
    /// </summary>
    internal static (int PhysicalCoreCount, IReadOnlyList<int> EfficiencyClasses, IReadOnlyList<ProcessorCoreInfo> Cores)
        ParseProcessorCores(ReadOnlySpan<byte> buffer)
    {
        var coreCount = 0;
        var classes = new SortedSet<int>();
        var cores = new List<ProcessorCoreInfo>();
        var offset = 0;

        while (offset + 8 <= buffer.Length)
        {
            var relationship = BitConverter.ToInt32(buffer[offset..]);
            var size = BitConverter.ToInt32(buffer[(offset + 4)..]);
            if (size < 8 || offset + size > buffer.Length)
            {
                throw new InvalidOperationException($"处理器拓扑记录长度非法（偏移 {offset}，长度 {size}）");
            }

            if (relationship == RelationProcessorCore)
            {
                // PROCESSOR_RELATIONSHIP：Relationship/Size 之后是 Flags、EfficiencyClass、保留 20 字节、
                // GroupCount（WORD），随后是 GROUP_AFFINITY[0]（Mask 8 字节 + Group 2 字节 + 保留 6 字节）。
                if (size < 48)
                {
                    throw new InvalidOperationException($"处理器核心记录过短（偏移 {offset}，长度 {size}）");
                }

                coreCount++;
                var efficiencyClass = buffer[offset + 9];
                classes.Add(efficiencyClass);
                var groupCount = BitConverter.ToUInt16(buffer[(offset + 30)..]);
                if (groupCount < 1)
                {
                    throw new InvalidOperationException($"处理器核心记录缺少组掩码（偏移 {offset}）");
                }

                // 核心记录的组掩码恒为单组（Windows 文档口径）；即便出现异常的多组记录也只取第一组，
                // 决不把多个组的位并入同一个掩码（SYS-01：不构造跨组掩码）。
                var groupMask = BitConverter.ToUInt64(buffer[(offset + 32)..]);
                var group = BitConverter.ToUInt16(buffer[(offset + 40)..]);
                cores.Add(new ProcessorCoreInfo(efficiencyClass, group, unchecked((long)groupMask)));
            }

            offset += size;
        }

        return (coreCount, classes.ToList(), cores);
    }

    /// <summary>
    /// 汇总第一个处理器组（组 0）内的 P / E 核掩码（FEAT-15）：性能核 = 最低 EfficiencyClass，
    /// 能效核 = 其余类。只累计组 0 —— 混合亲和性策略只在单组内选核，多组机器整体回退现行规则。
    /// </summary>
    internal static (long PerformanceCoreMask, long EfficiencyCoreMask) SumCoreGroupMasks(
        IReadOnlyList<int> efficiencyClasses, IReadOnlyList<ProcessorCoreInfo> cores)
    {
        if (efficiencyClasses.Count == 0)
        {
            return (0, 0);
        }

        var performanceClass = efficiencyClasses[0];
        long performanceMask = 0;
        long efficiencyMask = 0;
        foreach (var core in cores)
        {
            if (core.Group != 0)
            {
                continue;
            }

            if (core.EfficiencyClass == performanceClass)
            {
                performanceMask |= core.GroupMask;
            }
            else
            {
                efficiencyMask |= core.GroupMask;
            }
        }

        return (performanceMask, efficiencyMask);
    }

    private static int CountCoresByEfficiencyClass(ReadOnlySpan<byte> buffer, int efficiencyClass)
    {
        var count = 0;
        var offset = 0;
        while (offset + 8 <= buffer.Length)
        {
            var relationship = BitConverter.ToInt32(buffer[offset..]);
            var size = BitConverter.ToInt32(buffer[(offset + 4)..]);
            if (relationship == RelationProcessorCore && buffer[offset + 9] == efficiencyClass)
            {
                count++;
            }

            offset += size;
        }

        return count;
    }

    /// <summary>
    /// 读取物理核心拓扑缓冲：先取所需长度，再按长度分配并重试（两次调用之间拓扑可能变化，
    /// 最多重试 3 次；非 ERROR_INSUFFICIENT_BUFFER 的错误立即失败，绝不返回半份拓扑）。
    /// </summary>
    private static unsafe byte[] QueryProcessorCoreInformation()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, null, ref length);
        if (length == 0)
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(), "GetLogicalProcessorInformationEx 未返回拓扑长度");
        }

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buffer = new byte[length];
            fixed (byte* pointer = buffer)
            {
                if (GetLogicalProcessorInformationEx(RelationProcessorCore, pointer, ref length))
                {
                    Array.Resize(ref buffer, (int)length);
                    return buffer;
                }
            }

            if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer || length == 0)
            {
                break;
            }
        }

        throw new Win32Exception(Marshal.GetLastWin32Error(), "GetLogicalProcessorInformationEx 读取处理器拓扑失败");
    }

    /// <summary>SYSTEM_POWER_STATUS 的可测快照（只保留判定所需字段）。</summary>
    internal readonly record struct PowerStatusSnapshot(byte AcLineStatus, byte BatteryFlag, byte BatteryLifePercent)
    {
        public static PowerStatusSnapshot FromNative(in SystemPowerStatus native) =>
            new(native.AcLineStatus, native.BatteryFlag, native.BatteryLifePercent);
    }

    /// <summary>单个物理核心的拓扑事实（FEAT-15）：能效等级、所属处理器组与组内逻辑处理器掩码。</summary>
    internal readonly record struct ProcessorCoreInfo(int EfficiencyClass, ushort Group, long GroupMask);

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetSystemPowerStatus(out SystemPowerStatus status);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetLogicalProcessorInformationEx(
        int relationshipType, byte* buffer, ref uint returnedLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessAffinityMask(
        nint process, out nuint processAffinityMask, out nuint systemAffinityMask);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetActiveProcessorCount(ushort groupNumber);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial ushort GetActiveProcessorGroupCount();
}
