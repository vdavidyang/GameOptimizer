using System.Diagnostics;
using System.Runtime.InteropServices;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 运行中进程只读事实探针（FEAT-36）：以注入的 Win32 替身锁定打开权限（QUERY_LIMITED）、
/// 优先级类映射、亲和性掩码、内存优先级与电源节流三字段折算、逐字段失败原因与句柄关闭；
/// blittable 结构体按 SDK 布局独立校验。真实读取（自建子进程）由 <see cref="IntegrationFactAttribute"/>
/// 门控，不在默认确定性套件里执行。
/// </summary>
[Trait("Category", "Process")]
public sealed class WindowsRunningProcessInspectorTests
{
    private const int Pid = 42;
    private static readonly nint Handle = (nint)0x1234;

    [Fact]
    public void DefaultConstructor_WiresRealEntryPointsWithoutTouchingAnyProcess()
    {
        // 只构造、不调用：确认生产入口可实例化（真实读取由下方集成用例覆盖）。
        var inspector = new WindowsRunningProcessInspector();

        Assert.NotNull(inspector);
    }

    [Fact]
    public void InspectCurrentProcess_IsReadOnlyAndReturnsLiveFacts()
    {
        // 只读自身进程：不触碰其他进程、不写任何状态；供电节流状态按平台能力（Win10 22H2 不可读）。
        var facts = new WindowsRunningProcessInspector().Inspect(Environment.ProcessId);

        Assert.Equal(Environment.ProcessId, facts.ProcessId);
        Assert.Null(facts.PriorityError);
        Assert.NotNull(facts.PriorityClass);
        Assert.Null(facts.AffinityError);
        Assert.True(facts.AffinityMask > 0);
        Assert.Null(facts.MemoryPriorityError);
        Assert.InRange(facts.MemoryPriority!.Value, 1u, 5u);
    }

    [Fact]
    public void Inspect_Success_ReadsAllFieldsWithQueryLimitedAndClosesHandle()
    {
        var fake = new FakeWin32();
        var inspector = Create(fake);

        var facts = inspector.Inspect(Pid);

        Assert.Equal(Pid, facts.ProcessId);
        Assert.Equal(ProcessPriorityClass.High, facts.PriorityClass);
        Assert.Null(facts.PriorityError);
        Assert.Equal(0xFF, facts.AffinityMask);
        Assert.Null(facts.AffinityError);
        Assert.Equal(5u, facts.MemoryPriority);
        Assert.Null(facts.MemoryPriorityError);
        Assert.True(facts.PowerThrottlingDisabled);
        Assert.Null(facts.PowerThrottlingError);
        Assert.Equal(1, fake.OpenCalls);
        Assert.Equal((uint)0x1000, fake.OpenAccess);
        Assert.Equal(Pid, fake.OpenProcessId);
        Assert.Equal(1, fake.CloseCalls);
        Assert.Equal(Handle, fake.ClosedHandle);
    }

    [Theory]
    [InlineData(0x40u, ProcessPriorityClass.Idle)]
    [InlineData(0x4000u, ProcessPriorityClass.BelowNormal)]
    [InlineData(0x20u, ProcessPriorityClass.Normal)]
    [InlineData(0x8000u, ProcessPriorityClass.AboveNormal)]
    [InlineData(0x80u, ProcessPriorityClass.High)]
    [InlineData(0x100u, ProcessPriorityClass.RealTime)]
    public void Inspect_MapsEveryWin32PriorityClass(uint value, ProcessPriorityClass expected)
    {
        var fake = new FakeWin32 { PriorityResult = value };

        var facts = Create(fake).Inspect(Pid);

        Assert.Equal(expected, facts.PriorityClass);
        Assert.Null(facts.PriorityError);
    }

    [Fact]
    public void Inspect_UnknownPriorityClass_IsReportedAsReadError()
    {
        var fake = new FakeWin32 { PriorityResult = 0x999 };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.PriorityClass);
        Assert.Contains("未知优先级类 0x999", facts.PriorityError);
    }

    [Fact]
    public void Inspect_OpenProcessFailure_ReturnsSameErrorOnEveryFieldWithoutClosing()
    {
        var fake = new FakeWin32 { OpenFails = true };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.PriorityClass);
        Assert.Null(facts.AffinityMask);
        Assert.Null(facts.MemoryPriority);
        Assert.Null(facts.PowerThrottlingDisabled);
        Assert.Contains("OpenProcess(42)", facts.PriorityError);
        Assert.Equal(facts.PriorityError, facts.AffinityError);
        Assert.Equal(facts.PriorityError, facts.MemoryPriorityError);
        Assert.Equal(facts.PriorityError, facts.PowerThrottlingError);
        Assert.Equal(0, fake.CloseCalls);
        Assert.Equal(0, fake.PriorityCalls);
        Assert.Equal(0, fake.AffinityCalls);
        Assert.Equal(0, fake.MemoryCalls);
        Assert.Equal(0, fake.ThrottleCalls);
    }

    [Fact]
    public void Inspect_PriorityReadFailure_IsFieldLevelAndKeepsOtherFields()
    {
        var fake = new FakeWin32 { PriorityFails = true, AffinityMask = 0x0F, MemoryValue = 5 };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.PriorityClass);
        Assert.Contains("GetPriorityClass(42) 失败", facts.PriorityError);
        Assert.Equal(0x0F, facts.AffinityMask);
        Assert.Equal(5u, facts.MemoryPriority);
        Assert.Equal(1, fake.CloseCalls);
    }

    [Fact]
    public void Inspect_AffinityReadFailure_IsFieldLevelAndKeepsOtherFields()
    {
        var fake = new FakeWin32 { AffinityFails = true };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.AffinityMask);
        Assert.Contains("GetProcessAffinityMask(42) 失败", facts.AffinityError);
        Assert.Equal(ProcessPriorityClass.High, facts.PriorityClass);
        Assert.Equal(5u, facts.MemoryPriority);
    }

    [Fact]
    public void Inspect_MemoryPriorityReadFailure_IsFieldLevelAndKeepsOtherFields()
    {
        var fake = new FakeWin32 { MemoryFails = true };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.MemoryPriority);
        Assert.Contains("ProcessMemoryPriority", facts.MemoryPriorityError);
        Assert.Equal(ProcessPriorityClass.High, facts.PriorityClass);
        Assert.Equal(0xFF, facts.AffinityMask);
    }

    [Theory]
    [InlineData(1u, 1u, false)]
    [InlineData(1u, 0u, true)]
    [InlineData(0u, 0u, false)]
    [InlineData(0u, 1u, false)]
    public void Inspect_ThrottlingState_IsDisabledOnlyWhenControlSetAndStateClear(
        uint controlMask,
        uint stateMask,
        bool expected)
    {
        var fake = new FakeWin32 { ThrottleControl = controlMask, ThrottleState = stateMask };

        var facts = Create(fake).Inspect(Pid);

        Assert.Equal(expected, facts.PowerThrottlingDisabled);
        Assert.Null(facts.PowerThrottlingError);
    }

    [Fact]
    public void Inspect_ThrottlingInfoClassUnsupported_IsExplainedAsPlatformCapability()
    {
        var fake = new FakeWin32 { ThrottleFails = true, ThrottleErrorCode = 87 };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.PowerThrottlingDisabled);
        Assert.Contains("当前系统不支持读取电源节流状态", facts.PowerThrottlingError);
        Assert.Contains("87", facts.PowerThrottlingError);
    }

    [Fact]
    public void Inspect_ThrottlingReadFailureWithOtherCode_IsReportedAsWin32Failure()
    {
        var fake = new FakeWin32 { ThrottleFails = true, ThrottleErrorCode = 5 };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.PowerThrottlingDisabled);
        Assert.Contains("GetProcessInformation(42, ProcessPowerThrottling) 失败", facts.PowerThrottlingError);
        Assert.Contains("5", facts.PowerThrottlingError);
    }

    [Fact]
    public void Inspect_UnexpectedWin32Exception_IsCaughtAndHandleIsClosed()
    {
        var fake = new FakeWin32 { PriorityException = new InvalidOperationException("注入的读取异常") };

        var facts = Create(fake).Inspect(Pid);

        Assert.Null(facts.PriorityClass);
        Assert.Contains("注入的读取异常", facts.PriorityError);
        Assert.Equal(1, fake.CloseCalls);
        Assert.Equal(Handle, fake.ClosedHandle);
    }

    [Fact]
    public void ThrottlingStateLayout_MatchesSdkIndependentOfSourceGenerator()
    {
        Assert.Equal(12, Marshal.SizeOf<WindowsRunningProcessInspector.ProcessPowerThrottlingState>());
        Assert.Equal(
            (nint)0,
            Marshal.OffsetOf<WindowsRunningProcessInspector.ProcessPowerThrottlingState>("Version"));
        Assert.Equal(
            (nint)4,
            Marshal.OffsetOf<WindowsRunningProcessInspector.ProcessPowerThrottlingState>("ControlMask"));
        Assert.Equal(
            (nint)8,
            Marshal.OffsetOf<WindowsRunningProcessInspector.ProcessPowerThrottlingState>("StateMask"));
    }

    [IntegrationFact]
    public void RealChildProcess_ReadsBackPriorityAndAffinity()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = "/c ping -n 30 127.0.0.1 > nul",
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using var child = Process.Start(startInfo);
        Assert.NotNull(child);
        try
        {
            child.PriorityClass = ProcessPriorityClass.BelowNormal;
            var core = Environment.ProcessorCount >= 2 ? 0x2 : 0x1;
            child.ProcessorAffinity = (nint)core;

            var facts = new WindowsRunningProcessInspector().Inspect(child.Id);

            Assert.Equal(child.Id, facts.ProcessId);
            Assert.Null(facts.PriorityError);
            Assert.Equal(ProcessPriorityClass.BelowNormal, facts.PriorityClass);
            Assert.Equal(core, facts.AffinityMask);
            Assert.NotNull(facts.MemoryPriority);
            Assert.Null(facts.PriorityError);
            Assert.Null(facts.AffinityError);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill();
            }
        }
    }

    private static WindowsRunningProcessInspector Create(FakeWin32 fake) =>
        new(fake.Open, fake.GetPriority, fake.GetAffinity, fake.GetMemoryPriority, fake.GetThrottling, fake.Close);

    /// <summary>Win32 替身：记录调用与参数，按测试需要注入失败 / 异常 / 返回码。</summary>
    private sealed class FakeWin32
    {
        public nint HandleResult { get; init; } = Handle;

        public bool OpenFails { get; set; }

        public int OpenCalls { get; private set; }

        public uint OpenAccess { get; private set; }

        public int OpenProcessId { get; private set; }

        public uint PriorityResult { get; set; } = 0x80;

        public bool PriorityFails { get; set; }

        public Exception? PriorityException { get; set; }

        public int PriorityCalls { get; private set; }

        public long AffinityMask { get; set; } = 0xFF;

        public bool AffinityFails { get; set; }

        public int AffinityCalls { get; private set; }

        public uint MemoryValue { get; set; } = 5;

        public bool MemoryFails { get; set; }

        public int MemoryCalls { get; private set; }

        public uint ThrottleControl { get; set; } = 1;

        public uint ThrottleState { get; set; }

        public bool ThrottleFails { get; set; }

        public int ThrottleErrorCode { get; set; } = 87;

        public int ThrottleCalls { get; private set; }

        public int CloseCalls { get; private set; }

        public nint ClosedHandle { get; private set; }

        public nint Open(uint access, bool inherit, int processId)
        {
            OpenCalls++;
            OpenAccess = access;
            OpenProcessId = processId;
            if (OpenFails)
            {
                Marshal.SetLastPInvokeError(5);
                return nint.Zero;
            }

            return HandleResult;
        }

        public uint GetPriority(nint handle)
        {
            PriorityCalls++;
            if (PriorityException is { } exception)
            {
                throw exception;
            }

            if (PriorityFails)
            {
                Marshal.SetLastPInvokeError(6);
                return 0;
            }

            return PriorityResult;
        }

        public bool GetAffinity(nint handle, out nint processMask, out nint systemMask)
        {
            AffinityCalls++;
            if (AffinityFails)
            {
                Marshal.SetLastPInvokeError(5);
                processMask = nint.Zero;
                systemMask = nint.Zero;
                return false;
            }

            processMask = (nint)AffinityMask;
            systemMask = (nint)AffinityMask;
            return true;
        }

        public bool GetMemoryPriority(nint handle, uint informationClass, ref uint value, uint size)
        {
            MemoryCalls++;
            if (MemoryFails)
            {
                Marshal.SetLastPInvokeError(5);
                return false;
            }

            value = MemoryValue;
            return true;
        }

        public bool GetThrottling(
            nint handle,
            uint informationClass,
            ref WindowsRunningProcessInspector.ProcessPowerThrottlingState state,
            uint size)
        {
            ThrottleCalls++;
            if (ThrottleFails)
            {
                Marshal.SetLastPInvokeError(ThrottleErrorCode);
                return false;
            }

            state.ControlMask = ThrottleControl;
            state.StateMask = ThrottleState;
            return true;
        }

        public bool Close(nint handle)
        {
            CloseCalls++;
            ClosedHandle = handle;
            return true;
        }
    }
}
