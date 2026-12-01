using Microsoft.Win32;
using System.Runtime.InteropServices;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 进程调度提示适配器回归（FEAT-31）：以注入的 Win32 替身锁定"传给 API 的字段值与顺序" ——
/// 打开句柄的访问掩码（QUERY_LIMITED | SET_INFORMATION）、节流结构体的三字段值
///（Version=1 / ControlMask=EXECUTION_SPEED / StateMask=0）、内存优先级写目标值（Normal=4）、
/// 能力探测缓存与失败折算（不支持 → 结构化失败、不是异常）、"已是 Normal 零写入"。
/// blittable 结构体的实际封送为标准源生成语义；字段值在这里逐项捕获锁定。
/// </summary>
[Trait("Category", "Process")]
public sealed class WindowsProcessSchedulingControllerTests
{
    [Fact]
    public void Win32ThrottlingPayload_MatchesSdkLayoutIndependently()
    {
        // processthreadsapi.h: three ULONG fields, sequential offsets 0 / 4 / 8, size 12.
        Assert.Equal(12, Marshal.SizeOf<WindowsProcessSchedulingController.ProcessPowerThrottlingState>());
        Assert.Equal((nint)0, Marshal.OffsetOf<WindowsProcessSchedulingController.ProcessPowerThrottlingState>("Version"));
        Assert.Equal((nint)4, Marshal.OffsetOf<WindowsProcessSchedulingController.ProcessPowerThrottlingState>("ControlMask"));
        Assert.Equal((nint)8, Marshal.OffsetOf<WindowsProcessSchedulingController.ProcessPowerThrottlingState>("StateMask"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Interfaces_ProbeTheirOwnCapabilitiesAndCacheIndependently(bool throttling, bool memory)
    {
        var (controller, fake) = Create(new Win32Fake { ThrottlingSupported = throttling, MemorySupported = memory });
        var power = (IProcessPowerThrottlingController)controller;
        var ram = (IProcessMemoryPriorityController)controller;
        Assert.Equal(memory, ram.IsSupported());
        Assert.Empty(fake.ThrottlingProbeHandles);
        Assert.Equal(throttling, power.IsSupported());
        Assert.Equal(memory, ram.IsSupported());
        Assert.Equal(throttling, power.IsSupported());
        var results = new ProcessSchedulingHintService(controller, controller).Apply([7, 8]);
        Assert.Single(fake.MemoryProbeHandles);
        Assert.Single(fake.ThrottlingProbeHandles);
        Assert.All(results.Where(item => item.Hint == ProcessSchedulingHintKind.MemoryPriority),
            item => Assert.Equal(memory ? ProcessSchedulingHintOutcomeKind.Applied : ProcessSchedulingHintOutcomeKind.SkippedUnsupported, item.Outcome));
        Assert.All(results.Where(item => item.Hint == ProcessSchedulingHintKind.PowerThrottling),
            item => Assert.Equal(throttling ? ProcessSchedulingHintOutcomeKind.Applied : ProcessSchedulingHintOutcomeKind.SkippedUnsupported, item.Outcome));
    }

    private const uint QueryLimited = 0x1000;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void ProbeFailure_IsReportedSeparatelyAndDoesNotBlockOtherCapability(bool powerFails, bool throws)
    {
        var fake = new Win32Fake { ProbeFailureCode = 5 };
        if (powerFails)
        {
            fake.ThrottlingSupported = false;
            if (throws) fake.ThrottlingProbeException = new UnauthorizedAccessException("denied");
        }
        else
        {
            fake.MemorySupported = false;
            if (throws) fake.MemoryProbeException = new UnauthorizedAccessException("denied");
        }
        var (controller, _) = Create(fake);
        var results = new ProcessSchedulingHintService(controller, controller).Apply([7, 8]);
        var failedHint = powerFails ? ProcessSchedulingHintKind.PowerThrottling : ProcessSchedulingHintKind.MemoryPriority;
        Assert.All(results.Where(item => item.Hint == failedHint), item =>
        {
            Assert.Equal(ProcessSchedulingHintOutcomeKind.Failed, item.Outcome);
            Assert.Contains("探测失败", item.Error);
        });
        Assert.All(results.Where(item => item.Hint != failedHint), item => Assert.Equal(ProcessSchedulingHintOutcomeKind.Applied, item.Outcome));
        Assert.Single(fake.ThrottlingProbeHandles);
        Assert.Single(fake.MemoryProbeHandles);
    }

    [Fact]
    public void MissingApi_IsUnsupportedAndEmptyApplyDoesNotProbe()
    {
        var (controller, fake) = Create(new Win32Fake
        {
            ThrottlingProbeException = new EntryPointNotFoundException(),
            MemoryProbeException = new EntryPointNotFoundException(),
        });
        var service = new ProcessSchedulingHintService(controller, controller);
        Assert.Empty(service.Apply([]));
        Assert.Empty(fake.ThrottlingProbeHandles);
        Assert.Empty(fake.MemoryProbeHandles);
        Assert.All(service.Apply([7]), item => Assert.Equal(ProcessSchedulingHintOutcomeKind.SkippedUnsupported, item.Outcome));
        Assert.Empty(fake.OpenCalls);
    }
    private const uint SetInformation = 0x0200;
    private const uint ProcessPowerThrottlingClass = 4;
    private const uint ProcessMemoryPriorityClass = 0;

    private sealed class Win32Fake
    {
        public readonly List<(uint Access, bool InheritHandle, int ProcessId)> OpenCalls = [];
        public readonly List<(nint Handle, uint Class, uint Version, uint ControlMask, uint StateMask, uint Size)> ThrottlingSetCalls = [];
        public readonly List<(nint Handle, uint Class, uint Value, uint Size)> UintSetCalls = [];
        public readonly List<(nint Handle, uint Class)> GetCalls = [];
        public readonly List<nint> ClosedHandles = [];
        public readonly List<nint> ThrottlingProbeHandles = [];
        public readonly List<nint> MemoryProbeHandles = [];

        public bool ThrottlingSupported = true;
        public bool MemorySupported = true;
        public bool OpenFails;
        public bool ThrottlingSetFails;
        public bool MemoryGetFails;
        public bool MemorySetFails;
        public int ProbeFailureCode = 87;
        public Exception? ThrottlingProbeException;
        public Exception? MemoryProbeException;
        public uint CurrentMemoryPriority = 2;

        public nint Open(uint access, bool inheritHandle, int processId)
        {
            OpenCalls.Add((access, inheritHandle, processId));
            return OpenFails ? nint.Zero : (nint)(1000 + processId);
        }

        public bool SetThrottling(nint handle, uint infoClass, ref WindowsProcessSchedulingController.ProcessPowerThrottlingState state, uint size)
        {
            if (infoClass != ProcessPowerThrottlingClass)
            {
                return false;
            }

            ThrottlingSetCalls.Add((handle, infoClass, state.Version, state.ControlMask, state.StateMask, size));
            if (handle == (nint)(-1))
            {
                // 自身进程的探测调用：能力支持与否只由 ThrottlingSupported 决定（SetFails 只作用于目标）。
                ThrottlingProbeHandles.Add(handle);
                if (ThrottlingProbeException is { } error) throw error;
                if (!ThrottlingSupported) Marshal.SetLastPInvokeError(ProbeFailureCode);
                return ThrottlingSupported;
            }

            return !ThrottlingSetFails;
        }

        public bool SetUint(nint handle, uint infoClass, ref uint value, uint size)
        {
            UintSetCalls.Add((handle, infoClass, value, size));
            return !MemorySetFails;
        }

        public bool GetUint(nint handle, uint infoClass, ref uint value, uint size)
        {
            GetCalls.Add((handle, infoClass));
            if (handle == (nint)(-1))
            {
                MemoryProbeHandles.Add(handle);
                if (MemoryProbeException is { } error) throw error;
            }

            if (!MemorySupported || (MemoryGetFails && handle != (nint)(-1)))
            {
                Marshal.SetLastPInvokeError(ProbeFailureCode);
                return false;
            }

            value = handle == (nint)(-1) ? 0 : CurrentMemoryPriority;
            return true;
        }

        public bool Close(nint handle)
        {
            ClosedHandles.Add(handle);
            return true;
        }
    }

    private static (WindowsProcessSchedulingController Controller, Win32Fake Fake) Create(Win32Fake? fake = null)
    {
        var f = fake ?? new Win32Fake();
        return (new WindowsProcessSchedulingController(f.Open, f.SetThrottling, f.SetUint, f.GetUint, f.Close), f);
    }

    [Fact]
    public void DisablePowerThrottling_OpensWithMinimalRightsAndWritesTheOptOutState()
    {
        var (controller, fake) = Create();

        var outcome = controller.DisablePowerThrottling(42);

        Assert.Equal(ProcessThrottlingOutcomeKind.Disabled, outcome.Kind);
        var (access, inheritHandle, processId) = Assert.Single(fake.OpenCalls);
        Assert.Equal(QueryLimited | SetInformation, access);
        Assert.False(inheritHandle);
        Assert.Equal(42, processId);
        var call = Assert.Single(fake.ThrottlingSetCalls, entry => entry.Handle != (nint)(-1));
        Assert.Equal(ProcessPowerThrottlingClass, call.Class);
        // 结构体字段逐项锁定：Version=1、ControlMask=EXECUTION_SPEED(0x1)、StateMask=0（opt-out）。
        Assert.Equal(1u, call.Version);
        Assert.Equal(0x1u, call.ControlMask);
        Assert.Equal(0u, call.StateMask);
        Assert.Equal(12u, call.Size);
        Assert.Contains((nint)1042, fake.ClosedHandles);
    }

    [Fact]
    public void DisablePowerThrottling_OpenFailure_IsStructuredFailureWithWin32Error()
    {
        var (controller, fake) = Create();
        fake.OpenFails = true;

        var outcome = controller.DisablePowerThrottling(42);

        Assert.Equal(ProcessThrottlingOutcomeKind.Failed, outcome.Kind);
        Assert.Contains("OpenProcess(42) 失败", outcome.Error);
    }

    [Fact]
    public void DisablePowerThrottling_SetFailure_IsStructuredFailureWithWin32Error()
    {
        var (controller, fake) = Create();
        fake.ThrottlingSetFails = true;

        var outcome = controller.DisablePowerThrottling(42);

        Assert.Equal(ProcessThrottlingOutcomeKind.Failed, outcome.Kind);
        Assert.Contains("SetProcessInformation(42, ProcessPowerThrottling) 失败", outcome.Error);
        // 失败路径同样关闭句柄，不留泄漏。
        Assert.Contains((nint)1042, fake.ClosedHandles);
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void RaiseToNormal_LowerPriority_IsWrittenToWin32NormalFive(uint current)
    {
        var (controller, fake) = Create();
        fake.CurrentMemoryPriority = current;

        var outcome = controller.RaiseToNormal(7);

        Assert.Equal(ProcessMemoryPriorityOutcomeKind.Raised, outcome.Kind);
        var (access, _, processId) = Assert.Single(fake.OpenCalls);
        Assert.Equal(QueryLimited | SetInformation, access);
        Assert.Equal(7, processId);
        Assert.Contains(fake.GetCalls, call => call.Class == ProcessMemoryPriorityClass);
        var call = Assert.Single(fake.UintSetCalls);
        Assert.Equal(ProcessMemoryPriorityClass, call.Class);
        // 独立于产品常量：processthreadsapi.h 的 MEMORY_PRIORITY_NORMAL = 5。
        Assert.Equal(5u, call.Value);
        Assert.Equal(4u, call.Size);
    }

    [Fact]
    public void RaiseToNormal_AlreadyNormal_IsZeroWriteSkip()
    {
        var (controller, fake) = Create();
        fake.CurrentMemoryPriority = 5;

        var outcome = controller.RaiseToNormal(7);

        Assert.Equal(ProcessMemoryPriorityOutcomeKind.AlreadyNormal, outcome.Kind);
        Assert.Empty(fake.UintSetCalls);
        Assert.Contains((nint)1007, fake.ClosedHandles);
    }

    [Fact]
    public void RaiseToNormal_GetFailure_IsStructuredFailure()
    {
        var (controller, fake) = Create();
        fake.MemoryGetFails = true;

        var outcome = controller.RaiseToNormal(7);

        Assert.Equal(ProcessMemoryPriorityOutcomeKind.Failed, outcome.Kind);
        Assert.Contains("GetProcessInformation(7, ProcessMemoryPriority) 失败", outcome.Error);
        Assert.Empty(fake.UintSetCalls);
    }

    [Fact]
    public void RaiseToNormal_SetFailure_IsStructuredFailureAndClosesHandle()
    {
        var (controller, fake) = Create(new Win32Fake { MemorySetFails = true });
        var outcome = controller.RaiseToNormal(7);
        Assert.Equal(ProcessMemoryPriorityOutcomeKind.Failed, outcome.Kind);
        Assert.Contains("SetProcessInformation", outcome.Error);
        Assert.Contains((nint)1007, fake.ClosedHandles);
    }

    [Fact]
    public void RaiseToNormal_Unsupported_IsStructuredFailureWithoutTargetCalls()
    {
        var (controller, fake) = Create();
        fake.MemorySupported = false;

        var outcome = controller.RaiseToNormal(7);

        Assert.Equal(ProcessMemoryPriorityOutcomeKind.Failed, outcome.Kind);
        Assert.Contains("不支持", outcome.Error);
        Assert.Empty(fake.OpenCalls);
    }

    [Fact]
    public void Probes_AreCachedPerInstanceAndRunOnTheOwnProcess()
    {
        var (controller, fake) = Create();

        Assert.True(((IProcessPowerThrottlingController)controller).IsSupported());
        Assert.True(((IProcessPowerThrottlingController)controller).IsSupported());
        _ = controller.RaiseToNormal(1);

        // 探测各一次（缓存），都落在自身进程的伪句柄上（-1）。
        var throttlingProbe = Assert.Single(fake.ThrottlingProbeHandles);
        Assert.Equal((nint)(-1), throttlingProbe);
        var memoryProbe = Assert.Single(fake.MemoryProbeHandles);
        Assert.Equal((nint)(-1), memoryProbe);
    }
}

/// <summary>
/// 调度提示策略偏好的注册表适配器回归（FEAT-31）：以 HKCU 临时键替换真实 HKLM 访问（测试接缝），
/// 锁定默认双关折算（值缺失 / 非 1 都按关）、未知值不猜成开启、保存往返与写失败上抛；键为测试
/// 专用路径，Dispose 精确清理。
/// </summary>
[Trait("Category", "Process")]
public sealed class RegistryProcessSchedulingPolicyPreferencesTests : IDisposable
{
    // 唯一子键且只删自己的子树：并行测试类不共享根键、互不拆除（FEAT-32 全量跑实测翻红一次后
    // 与 IfeoDriftRepair 偏好测试同批消除共享根 + 整树删除的并行竞态）。
    private readonly string _keyPath = $@"Software\GameOptimizerTests\Scheduling_{Guid.NewGuid():N}";

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false);
        }
        catch (ArgumentException)
        {
            // 键不存在：清理目标本就是"恢复到不存在"。
        }
    }

    private RegistryProcessSchedulingPolicyPreferences Create() =>
        new(
            path => Registry.CurrentUser.OpenSubKey(path.Replace(@"SOFTWARE\GameOptimizer\ProcessSchedulingPolicy", _keyPath)),
            path => Registry.CurrentUser.CreateSubKey(path.Replace(@"SOFTWARE\GameOptimizer\ProcessSchedulingPolicy", _keyPath)));

    [Fact]
    public void GetPolicy_MissingKey_FoldsToDefaultOff()
    {
        Assert.Equal(ProcessSchedulingPolicy.Default, Create().GetPolicy());
    }

    [Fact]
    public void GetPolicy_NonOneValues_FoldToOff()
    {
        using (var key = Registry.CurrentUser.CreateSubKey(_keyPath))
        {
            key.SetValue("Enabled", 2, RegistryValueKind.DWord);
            key.SetValue("ApplyToAntiCheat", 1, RegistryValueKind.DWord);
        }

        // 非 1 的值不猜成开启（未知值按默认关折算）；子开关的 1 不越过总开关的关。
        Assert.Equal(new ProcessSchedulingPolicy(false, true), Create().GetPolicy());
    }

    [Fact]
    public void SaveThenGet_RoundTripsBothSwitches()
    {
        var preferences = Create();

        preferences.SavePolicy(new ProcessSchedulingPolicy(true, true));
        Assert.Equal(new ProcessSchedulingPolicy(true, true), preferences.GetPolicy());

        preferences.SavePolicy(new ProcessSchedulingPolicy(true, false));
        Assert.Equal(new ProcessSchedulingPolicy(true, false), preferences.GetPolicy());
    }

    [Fact]
    public void SavePolicy_CreateFailure_PropagatesToCaller()
    {
        var preferences = new RegistryProcessSchedulingPolicyPreferences(
            _ => throw new UnauthorizedAccessException("拒绝访问"),
            _ => throw new UnauthorizedAccessException("拒绝访问"));

        Assert.Throws<UnauthorizedAccessException>(() => preferences.SavePolicy(ProcessSchedulingPolicy.Default));
    }
}
