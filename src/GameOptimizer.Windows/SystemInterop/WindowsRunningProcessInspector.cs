using System.Diagnostics;
using System.Runtime.InteropServices;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 运行中进程的只读事实探针（FEAT-36，实现 <see cref="IRunningProcessInspector"/>）：
/// 一次 OpenProcess（QUERY_LIMITED）后读取优先级类、主处理器组亲和性掩码、内存优先级与电源节流状态。
/// 不读进程路径 / 命令行；每个字段独立失败并携带 Win32 错误码，适配器不抛出（进程退出 / 权限拒绝是常态）。
/// 电源节流的读取依赖 <c>GetProcessInformation(ProcessPowerThrottling)</c> 的平台支持（Win11 可用；
/// Win10 22H2 返回 ERROR_INVALID_PARAMETER），不支持时如实返回原因而不是猜“未关断”。
/// 声明经源生成封送（<see cref="LibraryImportAttribute"/>）并只从 System32 解析依赖（SEC-04）。
/// </summary>
public sealed partial class WindowsRunningProcessInspector : IRunningProcessInspector
{
    private const uint ProcessQueryLimitedInformation = 0x1000;

    // PROCESS_INFORMATION_CLASS（processthreadsapi.h，0 基）：ProcessMemoryPriority = 0、
    // ProcessPowerThrottling = 4（与 WindowsProcessSchedulingController 同口径）。
    private const uint ProcessMemoryPriorityClass = 0;
    private const uint ProcessPowerThrottlingClass = 4;

    // PROCESS_POWER_THROTTLING_STATE：Version=1，EXECUTION_SPEED 位；不可读时如实返回错误。
    internal const uint PowerThrottlingCurrentVersion = 1;
    internal const uint PowerThrottlingExecutionSpeed = 0x1;
    private const uint ThrottlingStateSize = 12;

    // GetPriorityClass 返回值（winbase.h）。
    private const uint IdlePriorityClass = 0x40;
    private const uint BelowNormalPriorityClass = 0x4000;
    private const uint NormalPriorityClass = 0x20;
    private const uint AboveNormalPriorityClass = 0x8000;
    private const uint HighPriorityClass = 0x80;
    private const uint RealtimePriorityClass = 0x100;

    /// <summary>PROCESS_POWER_THROTTLING_STATE（blittable：uint × 3）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    internal delegate bool TryGetAffinity(nint processHandle, out nint processMask, out nint systemMask);
    internal delegate bool TryGetUint(nint processHandle, uint informationClass, ref uint value, uint size);
    internal delegate bool TryGetThrottling(nint processHandle, uint informationClass, ref ProcessPowerThrottlingState state, uint size);

    private readonly Func<uint, bool, int, nint> _openProcess;
    private readonly Func<nint, uint> _getPriorityClass;
    private readonly TryGetAffinity _getAffinity;
    private readonly TryGetUint _getUint;
    private readonly TryGetThrottling _getThrottling;
    private readonly Func<nint, bool> _closeHandle;

    public WindowsRunningProcessInspector()
        : this(
            (access, inherit, processId) => OpenProcessForInspection(access, inherit, processId),
            GetPriorityClassValue,
            GetProcessAffinityMaskValue,
            GetProcessInformationUint,
            GetProcessInformationThrottling,
            CloseHandleValue)
    {
    }

    /// <summary>测试接缝：Win32 调用可替换（确定性测试注入失败与字段值，不触碰真实进程权限）。</summary>
    internal WindowsRunningProcessInspector(
        Func<uint, bool, int, nint> openProcess,
        Func<nint, uint> getPriorityClass,
        TryGetAffinity getAffinity,
        TryGetUint getUint,
        TryGetThrottling getThrottling,
        Func<nint, bool> closeHandle)
    {
        _openProcess = openProcess;
        _getPriorityClass = getPriorityClass;
        _getAffinity = getAffinity;
        _getUint = getUint;
        _getThrottling = getThrottling;
        _closeHandle = closeHandle;
    }

    public ProcessRuntimeFacts Inspect(int processId)
    {
        try
        {
            var handle = _openProcess(ProcessQueryLimitedInformation, false, processId);
            if (handle == nint.Zero)
            {
                var openError = $"OpenProcess({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）";
                return Failure(processId, openError);
            }

            try
            {
                return InspectCore(processId, handle);
            }
            finally
            {
                _ = _closeHandle(handle);
            }
        }
        catch (Exception ex)
        {
            return Failure(processId, $"读取进程状态失败：{ex.Message}");
        }
    }

    private ProcessRuntimeFacts InspectCore(int processId, nint handle)
    {
        // 优先级类。
        ProcessPriorityClass? priority = null;
        string? priorityError = null;
        var priorityValue = _getPriorityClass(handle);
        if (priorityValue == 0)
        {
            priorityError = $"GetPriorityClass({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）";
        }
        else
        {
            priority = FromPriorityClass(priorityValue);
            if (priority is null)
            {
                priorityError = $"GetPriorityClass({processId}) 返回未知优先级类 0x{priorityValue:X}";
            }
        }

        // 主处理器组亲和性掩码。
        long? affinity = null;
        string? affinityError = null;
        if (_getAffinity(handle, out var processMask, out _))
        {
            affinity = processMask.ToInt64();
        }
        else
        {
            affinityError = $"GetProcessAffinityMask({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）";
        }

        // 内存优先级（GetProcessInformation 纯读）。
        uint? memoryPriority = null;
        string? memoryError = null;
        var memory = uint.MaxValue;
        if (_getUint(handle, ProcessMemoryPriorityClass, ref memory, sizeof(uint)))
        {
            memoryPriority = memory;
        }
        else
        {
            memoryError = $"GetProcessInformation({processId}, ProcessMemoryPriority) 失败"
                + $"（Win32 错误码 {Marshal.GetLastWin32Error()}）";
        }

        // 电源节流状态：ControlMask 置 EXECUTION_SPEED 且 StateMask 清零 = 已显式关断；
        // 查询失败（信息类不可用 / 拒绝访问）如实返回原因，不猜。
        bool? throttlingDisabled = null;
        string? throttlingError = null;
        var state = new ProcessPowerThrottlingState { Version = PowerThrottlingCurrentVersion };
        if (_getThrottling(handle, ProcessPowerThrottlingClass, ref state, ThrottlingStateSize))
        {
            throttlingDisabled =
                (state.ControlMask & PowerThrottlingExecutionSpeed) != 0
                && (state.StateMask & PowerThrottlingExecutionSpeed) == 0;
        }
        else
        {
            // 真机取证（Win10 22H2）：ProcessPowerThrottling 信息类只支持 SetProcessInformation，
            // GetProcessInformation 返回 ERROR_INVALID_PARAMETER(87)。按平台能力如实标注，
            // 与真正的读取失败（权限 / 进程已退出）区分，不猜状态。
            var code = Marshal.GetLastWin32Error();
            throttlingError = code is 50 or 87
                ? $"当前系统不支持读取电源节流状态（GetProcessInformation 错误码 {code}）"
                : $"GetProcessInformation({processId}, ProcessPowerThrottling) 失败（Win32 错误码 {code}）";
        }

        return new ProcessRuntimeFacts(
            processId, priority, priorityError, affinity, affinityError,
            memoryPriority, memoryError, throttlingDisabled, throttlingError);
    }

    internal static ProcessPriorityClass? FromPriorityClass(uint value) => value switch
    {
        IdlePriorityClass => ProcessPriorityClass.Idle,
        BelowNormalPriorityClass => ProcessPriorityClass.BelowNormal,
        NormalPriorityClass => ProcessPriorityClass.Normal,
        AboveNormalPriorityClass => ProcessPriorityClass.AboveNormal,
        HighPriorityClass => ProcessPriorityClass.High,
        RealtimePriorityClass => ProcessPriorityClass.RealTime,
        _ => null,
    };

    private static ProcessRuntimeFacts Failure(int processId, string error) =>
        new(processId, null, error, null, error, null, error, null, error);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenProcessForInspection(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetPriorityClass")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetPriorityClassValue(nint processHandle);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessAffinityMask")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessAffinityMaskValue(
        nint processHandle, out nint processAffinityMask, out nint systemAffinityMask);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessInformation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessInformationUint(
        nint processHandle, uint processInformationClass, ref uint processInformation, uint processInformationSize);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessInformation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessInformationThrottling(
        nint processHandle,
        uint processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandleValue(nint handle);
}
