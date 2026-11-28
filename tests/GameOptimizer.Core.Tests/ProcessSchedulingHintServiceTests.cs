using GameOptimizer.Core.Optimization;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 进程调度提示用例矩阵（FEAT-31）：策略门（默认关 / 反作弊子开关）与逐进程逐项结局 ——
/// 能力不支持是结构化跳过（不是失败）、内存优先级已是 Normal 是零写入跳过、单项失败不传染
/// 另一项也不中断其他进程。控制器为内存假件（计数调用、可注入失败与能力缺失）。
/// </summary>
public sealed class ProcessSchedulingHintServiceTests
{
    // —— 策略门（AppliesTo）——

    [Fact]
    public void Policy_DefaultOff_AppliesToNothing()
    {
        var policy = ProcessSchedulingPolicy.Default;

        Assert.False(policy.AppliesTo(ProcessSchedulingHintTarget.Game));
        Assert.False(policy.AppliesTo(ProcessSchedulingHintTarget.AntiCheat));
    }

    [Fact]
    public void Policy_Enabled_GatesAntiCheatByTheExplicitSubSwitch()
    {
        var gamesOnly = new ProcessSchedulingPolicy(Enabled: true, ApplyToAntiCheat: false);

        Assert.True(gamesOnly.AppliesTo(ProcessSchedulingHintTarget.Game));
        Assert.False(gamesOnly.AppliesTo(ProcessSchedulingHintTarget.AntiCheat));

        var both = new ProcessSchedulingPolicy(Enabled: true, ApplyToAntiCheat: true);

        Assert.True(both.AppliesTo(ProcessSchedulingHintTarget.Game));
        Assert.True(both.AppliesTo(ProcessSchedulingHintTarget.AntiCheat));
    }

    // —— 应用矩阵 ——

    [Fact]
    public void Apply_HappyPath_DisablesThrottlingAndRaisesMemoryPriorityPerProcess()
    {
        var throttling = new FakeThrottlingController(supported: true);
        var memory = new FakeMemoryController(supported: true, currentPriorities: []);
        var service = new ProcessSchedulingHintService(throttling, memory);

        var items = service.Apply([100, 200]);

        Assert.Equal(
        [
            new ProcessSchedulingHintItem(100, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.Applied),
            new ProcessSchedulingHintItem(100, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.Applied),
            new ProcessSchedulingHintItem(200, ProcessSchedulingHintKind.PowerThrottling, ProcessSchedulingHintOutcomeKind.Applied),
            new ProcessSchedulingHintItem(200, ProcessSchedulingHintKind.MemoryPriority, ProcessSchedulingHintOutcomeKind.Applied),
        ], items.Select(item => item with { DurationMs = null }));
        Assert.All(items, item => Assert.InRange(item.DurationMs!.Value, 0, 86_400_000));
        Assert.Equal([100, 200], throttling.DisabledProcessIds);
        Assert.Equal([100, 200], memory.RaisedProcessIds);
    }

    [Fact]
    public void Apply_MemoryAlreadyNormal_IsZeroWriteSkip()
    {
        var memory = new FakeMemoryController(supported: true, currentPriorities: [100]);
        var service = new ProcessSchedulingHintService(
            new FakeThrottlingController(supported: true), memory);

        var items = service.Apply([100]);

        Assert.Equal(
            ProcessSchedulingHintOutcomeKind.SkippedAlreadyNormal,
            Assert.Single(items, item => item.Hint == ProcessSchedulingHintKind.MemoryPriority).Outcome);
        Assert.Empty(memory.RaisedProcessIds);
        // 已是 Normal 时不发生写调用（读之后直接跳过）。
        Assert.Equal(0, memory.SetCalls);
    }

    [Fact]
    public void Apply_UnsupportedCapability_IsStructuredSkipWithoutTargetCalls()
    {
        var throttling = new FakeThrottlingController(supported: false);
        var memory = new FakeMemoryController(supported: false, currentPriorities: []);
        var service = new ProcessSchedulingHintService(throttling, memory);

        var items = service.Apply([100]);

        Assert.All(items, item => Assert.Equal(ProcessSchedulingHintOutcomeKind.SkippedUnsupported, item.Outcome));
        Assert.Equal(2, items.Count);
        Assert.Empty(throttling.DisabledProcessIds);
        Assert.Empty(memory.RaisedProcessIds);
    }

    [Fact]
    public void Apply_SingleFailure_IsIsolatedFromTheOtherHintAndOtherProcesses()
    {
        var throttling = new FakeThrottlingController(supported: true);
        throttling.FailOn.Add(100);
        var memory = new FakeMemoryController(supported: true, currentPriorities: [200]); // 200 已是 Normal
        var service = new ProcessSchedulingHintService(throttling, memory);

        var items = service.Apply([100, 200]);

        var throttling100 = Assert.Single(items, item => item.ProcessId == 100 && item.Hint == ProcessSchedulingHintKind.PowerThrottling);
        Assert.Equal(ProcessSchedulingHintOutcomeKind.Failed, throttling100.Outcome);
        Assert.Contains("权限拒绝", throttling100.Error);
        // 同一进程的另一项照常应用；另一进程的节流关断照常应用。
        Assert.Equal(
            ProcessSchedulingHintOutcomeKind.Applied,
            Assert.Single(items, item => item.ProcessId == 100 && item.Hint == ProcessSchedulingHintKind.MemoryPriority).Outcome);
        Assert.Equal(
            ProcessSchedulingHintOutcomeKind.Applied,
            Assert.Single(items, item => item.ProcessId == 200 && item.Hint == ProcessSchedulingHintKind.PowerThrottling).Outcome);
    }

    [Fact]
    public void Apply_EmptyProcessList_MakesZeroCalls()
    {
        var throttling = new FakeThrottlingController(supported: true);
        var memory = new FakeMemoryController(supported: true, currentPriorities: []);
        var service = new ProcessSchedulingHintService(throttling, memory);

        Assert.Empty(service.Apply([]));
        Assert.Empty(throttling.ProbeCalls);
        Assert.Empty(memory.ProbeCalls);
    }

    [Fact]
    public void Apply_ProbesOncePerApply_NotPerProcess()
    {
        var throttling = new FakeThrottlingController(supported: true);
        var memory = new FakeMemoryController(supported: true, currentPriorities: []);
        var service = new ProcessSchedulingHintService(throttling, memory);

        _ = service.Apply([1]);
        _ = service.Apply([2, 3]);

        // 每次应用至多一次能力探测（与进程数无关）；跨调用的"每回调至多探测一次"
        // 由控制器实例的缓存语义保证（Windows.Tests 锁定），Worker 逐回调新建实例。
        Assert.Equal(2, throttling.ProbeCalls.Count);
        Assert.Equal(2, memory.ProbeCalls.Count);
    }

    [Fact]
    public void Apply_NullProcessList_Throws()
    {
        var service = new ProcessSchedulingHintService(
            new FakeThrottlingController(supported: true), new FakeMemoryController(supported: true, currentPriorities: []));

        Assert.Throws<ArgumentNullException>(() => service.Apply(null!));
    }

    private sealed class FakeThrottlingController(bool supported) : IProcessPowerThrottlingController
    {
        public readonly List<int> ProbeCalls = [];
        public readonly List<int> DisabledProcessIds = [];
        public readonly HashSet<int> FailOn = [];

        public bool IsSupported()
        {
            ProbeCalls.Add(0);
            return supported;
        }

        public ProcessThrottlingOutcome DisablePowerThrottling(int processId)
        {
            if (FailOn.Contains(processId))
            {
                return ProcessThrottlingOutcome.Failure($"SetProcessInformation({processId}, ProcessPowerThrottling) 失败（Win32 错误码 5：权限拒绝）");
            }

            DisabledProcessIds.Add(processId);
            return ProcessThrottlingOutcome.Disabled;
        }
    }

    private sealed class FakeMemoryController(bool supported, IReadOnlyList<int> currentPriorities) : IProcessMemoryPriorityController
    {
        public readonly List<int> ProbeCalls = [];
        public readonly List<int> RaisedProcessIds = [];
        public int SetCalls { get; private set; }

        public bool IsSupported()
        {
            ProbeCalls.Add(0);
            return supported;
        }

        public ProcessMemoryPriorityOutcome RaiseToNormal(int processId) =>
            currentPriorities.Contains(processId)
                ? ProcessMemoryPriorityOutcome.AlreadyNormal
                : Raised(processId);

        private ProcessMemoryPriorityOutcome Raised(int processId)
        {
            SetCalls++;
            RaisedProcessIds.Add(processId);
            return ProcessMemoryPriorityOutcome.Raised;
        }
    }
}
