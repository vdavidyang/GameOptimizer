using System.Runtime.InteropServices;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 进程调度提示适配器（FEAT-31，实现 <see cref="IProcessPowerThrottlingController"/> 与
/// <see cref="IProcessMemoryPriorityController"/> 端口）：经 <c>SetProcessInformation</c> /
/// <c>GetProcessInformation</c> 改写目标进程的两类**建议性**调度提示 ——
/// <list type="bullet">
/// <item>电源节流关断（EcoQoS 规避）：<c>PROCESS_POWER_THROTTLING_STATE { Version=1,
/// ControlMask=EXECUTION_SPEED(0x1), StateMask=0 }</c>（StateMask 置位才是"节流"，控制位置位 +
/// StateMask 清零 = 明确 opt-out）。该信息类不支持 GetProcessInformation，"已关断"无法读取
/// 确认，每次应用都是一次写。</item>
/// <item>内存优先级提升到 Normal（4，系统默认值）：先读当前值，已是 4 则零写入跳过
/// （最小写入纪律），低于 4 才写。</item>
/// </list>
/// 能力探测以自身进程完成（节流 = 一次 opt-out 写、Worker 自身进程局部状态退出即消失；
/// 内存优先级 = 一次纯读）；探测结果按实例缓存（Worker 逐回调新建本类，缓存即"每回调一次"）。
/// 句柄按最小权限打开（QUERY_LIMITED | SET_INFORMATION），失败以结构化结局返回、不抛出 ——
/// 由用例层逐条报告。声明经源生成封送（<see cref="LibraryImportAttribute"/>）并只从 System32
/// 解析依赖（SEC-04，同 <see cref="WindowsProcessIdentityVerifier"/> 先例）。
/// </summary>
public sealed partial class WindowsProcessSchedulingController
    : IProcessPowerThrottlingController, IProcessMemoryPriorityController
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint ProcessSetInformation = 0x0200;

    // PROCESS_INFORMATION_CLASS（processthreadsapi.h，0 基枚举）：ProcessMemoryPriority = 0、
    // ProcessPowerThrottling = 4。注意与 NT 内核的 PROCESSINFOCLASS（ProcessIoPriority = 33 /
    // ProcessPowerThrottling = 45）不是同一套值 —— 传内核值只会得到 ERROR_INVALID_PARAMETER(87)
    //（真机取证 2026-11-28，Win10 22H2）。
    private const uint ProcessMemoryPriorityClass = 0;
    private const uint ProcessPowerThrottlingClass = 4;

    // PROCESS_POWER_THROTTLING_STATE：Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION(1)；
    // ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED(0x1)；StateMask = 0（opt-out）。
    internal const uint PowerThrottlingCurrentVersion = 1;
    internal const uint PowerThrottlingExecutionSpeed = 0x1;

    // MEMORY_PRIORITY 枚举：0 VeryLow / 1 Low / 2 Medium / 3 BelowNormal / 4 Normal（系统默认值）。
    internal const uint MemoryPriorityNormal = 4;

    // sizeof(非基元结构体) 需要 unsafe 上下文 —— 结构体是 blittable 的 uint × 3，大小恒为 12 字节
    //（布局测试锁定字段值与大小口径）。
    private const uint ThrottlingStateSize = 12;

    /// <summary>测试接缝形态：SetProcessInformation 按引用接收 blittable 载荷（节流结构体 / uint）。</summary>
    internal delegate bool TrySetThrottlingState(nint processHandle, uint informationClass, ref ProcessPowerThrottlingState state, uint size);
    internal delegate bool TryTransferUint(nint processHandle, uint informationClass, ref uint value, uint size);

    /// <summary>PROCESS_POWER_THROTTLING_STATE（blittable：uint × 3，LayoutKind.Sequential 对齐 Win32）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    private readonly Func<uint, bool, int, nint> _openProcess;
    private readonly TrySetThrottlingState _setThrottlingState;
    private readonly TryTransferUint _setUint;
    private readonly TryTransferUint _getUint;
    private readonly Func<nint, bool> _closeHandle;
    private bool? _throttlingSupported;
    private bool? _memoryPrioritySupported;

    public WindowsProcessSchedulingController()
        : this(
            (access, inherit, processId) => OpenProcessForScheduling(access, inherit, processId),
            SetProcessInformationState,
            SetProcessInformationUint,
            GetProcessInformationUint,
            CloseHandleValue)
    {
    }

    /// <summary>测试接缝：Win32 调用可替换（确定性测试捕获"传给 API 的字段值"、注入失败与能力缺失）。</summary>
    internal WindowsProcessSchedulingController(
        Func<uint, bool, int, nint> openProcess,
        TrySetThrottlingState setThrottlingState,
        TryTransferUint setUint,
        TryTransferUint getUint,
        Func<nint, bool> closeHandle)
    {
        _openProcess = openProcess;
        _setThrottlingState = setThrottlingState;
        _setUint = setUint;
        _getUint = getUint;
        _closeHandle = closeHandle;
    }

    public bool IsSupported() => ProbeThrottling();

    public ProcessThrottlingOutcome DisablePowerThrottling(int processId)
    {
        if (!ProbeThrottling())
        {
            return ProcessThrottlingOutcome.Failure("系统不支持电源节流控制（ProcessPowerThrottling 信息类不可用）");
        }

        var handle = _openProcess(ProcessQueryLimitedInformation | ProcessSetInformation, false, processId);
        if (handle == nint.Zero)
        {
            return ProcessThrottlingOutcome.Failure(
                $"OpenProcess({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
        }

        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = 0,
            };
            if (!_setThrottlingState(handle, ProcessPowerThrottlingClass, ref state, ThrottlingStateSize))
            {
                return ProcessThrottlingOutcome.Failure(
                    $"SetProcessInformation({processId}, ProcessPowerThrottling) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
            }

            return ProcessThrottlingOutcome.Disabled;
        }
        finally
        {
            _ = _closeHandle(handle);
        }
    }

    public ProcessMemoryPriorityOutcome RaiseToNormal(int processId)
    {
        if (!ProbeMemoryPriority())
        {
            return ProcessMemoryPriorityOutcome.Failure("系统不支持内存优先级控制（ProcessMemoryPriority 信息类不可用）");
        }

        var handle = _openProcess(ProcessQueryLimitedInformation | ProcessSetInformation, false, processId);
        if (handle == nint.Zero)
        {
            return ProcessMemoryPriorityOutcome.Failure(
                $"OpenProcess({processId}) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
        }

        try
        {
            var current = uint.MaxValue;
            if (!_getUint(handle, ProcessMemoryPriorityClass, ref current, sizeof(uint)))
            {
                return ProcessMemoryPriorityOutcome.Failure(
                    $"GetProcessInformation({processId}, ProcessMemoryPriority) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
            }

            if (current == MemoryPriorityNormal)
            {
                // 已是系统默认值：零写入跳过（最小写入纪律，FEAT-13 同型）。
                return ProcessMemoryPriorityOutcome.AlreadyNormal;
            }

            var target = MemoryPriorityNormal;
            if (!_setUint(handle, ProcessMemoryPriorityClass, ref target, sizeof(uint)))
            {
                return ProcessMemoryPriorityOutcome.Failure(
                    $"SetProcessInformation({processId}, ProcessMemoryPriority) 失败（Win32 错误码 {Marshal.GetLastWin32Error()}）");
            }

            return ProcessMemoryPriorityOutcome.Raised;
        }
        finally
        {
            _ = _closeHandle(handle);
        }
    }

    /// <summary>能力探测（每实例至多一次，结果缓存）：以自身进程的 opt-out 写探测（进程局部、退出即消失）。
    /// 探测失败一律按"不支持"折算 —— 保守方向是零调用，不是硬失败。</summary>
    private bool ProbeThrottling() => (_throttlingSupported ??= ProbeThrottlingCore());

    private bool ProbeThrottlingCore()
    {
        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = PowerThrottlingCurrentVersion,
                ControlMask = PowerThrottlingExecutionSpeed,
                StateMask = 0,
            };
            return _setThrottlingState(GetCurrentProcess(), ProcessPowerThrottlingClass, ref state, ThrottlingStateSize);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>能力探测（每实例至多一次）：以自身进程的一次纯读探测；失败按"不支持"折算。</summary>
    private bool ProbeMemoryPriority() => (_memoryPrioritySupported ??= ProbeMemoryPriorityCore());

    private bool ProbeMemoryPriorityCore()
    {
        try
        {
            var value = uint.MaxValue;
            return _getUint(GetCurrentProcess(), ProcessMemoryPriorityClass, ref value, sizeof(uint));
        }
        catch (Exception)
        {
            return false;
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint OpenProcessForScheduling(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessInformation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformationState(
        nint processHandle,
        uint processInformationClass,
        ref ProcessPowerThrottlingState processInformation,
        uint processInformationSize);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessInformation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetProcessInformationUint(
        nint processHandle,
        uint processInformationClass,
        ref uint processInformation,
        uint processInformationSize);

    [LibraryImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessInformation")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessInformationUint(
        nint processHandle,
        uint processInformationClass,
        ref uint processInformation,
        uint processInformationSize);

    [LibraryImport("kernel32.dll", EntryPoint = "CloseHandle")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandleValue(nint handle);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetCurrentProcess();
}
