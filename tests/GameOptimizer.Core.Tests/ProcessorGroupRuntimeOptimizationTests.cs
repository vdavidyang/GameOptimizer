using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class ProcessorGroupRuntimeOptimizationTests
{
    [Fact]
    public void AntiCheat_HybridAware_UsesProcessPrimaryGroupOnLargeMachine()
    {
        var processes = new FakeProcessController().Add("ac", 10);
        var groups = new FakeGroupController
        {
            ReadResult = new ProcessorGroupAffinityResult(true, 1, 0b1111),
        };
        var service = new RuntimeOptimizationService(
            processes,
            new FixedSystemInformation(128),
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(MultiGroupHybridTopology()),
            processorGroups: groups);

        var result = service.OptimizeAntiCheat(
            [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.High }]);

        Assert.True(result.EnvironmentSupported);
        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Equal([(10, (ushort)1, 0b1010L)], groups.Writes);
        Assert.Empty(processes.AffinityWrites);
    }

    [Fact]
    public void Game_HybridAware_IntersectsCurrentMaskWithinPrimaryGroup()
    {
        var processes = new FakeProcessController().Add("game", 20, affinity: 0b0111);
        var groups = new FakeGroupController
        {
            ReadResult = new ProcessorGroupAffinityResult(true, 1, 0b0111),
        };
        var service = new GameAffinityService(
            processes,
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(MultiGroupHybridTopology()),
            processorGroups: groups);

        var result = service.OptimizeRunningGames(
            [new GameDefinition { Name = "游戏", Process = "game.exe" }]);

        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Equal([(20, (ushort)1, 0b0101L)], groups.Writes);
        Assert.Empty(processes.AffinityWrites);
    }

    [Fact]
    public void Game_HybridAware_EmptyIntersectionSkipsWithoutWriting()
    {
        var processes = new FakeProcessController().Add("game", 20, affinity: 0b1010);
        var groups = new FakeGroupController
        {
            ReadResult = new ProcessorGroupAffinityResult(true, 1, 0b1010),
        };
        var service = new GameAffinityService(
            processes,
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(MultiGroupHybridTopology()),
            processorGroups: groups);

        var result = service.OptimizeRunningGames(
            [new GameDefinition { Name = "游戏", Process = "game.exe" }]);

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Empty(groups.Writes);
        Assert.Empty(processes.AffinityWrites);
    }

    [Fact]
    public void GroupReadOrWriteFailure_IsReportedPerProcess()
    {
        var processes = new FakeProcessController().Add("ac", 10);
        var groups = new FakeGroupController
        {
            ReadResult = ProcessorGroupAffinityResult.Failed(
                ProcessorGroupAffinityFailureCode.AccessDenied, "读取失败"),
        };
        var service = new RuntimeOptimizationService(
            processes,
            new FixedSystemInformation(128),
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(MultiGroupHybridTopology()),
            processorGroups: groups);

        var readFailure = service.OptimizeAntiCheat(
            [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.High }]);

        Assert.Equal(OperationStatus.Failed, Assert.Single(readFailure.Items).Status);
        Assert.Empty(groups.Writes);

        groups.ReadResult = new ProcessorGroupAffinityResult(true, 1, 0b1111);
        groups.WriteResult = ProcessorGroupAffinityResult.Failed(
            ProcessorGroupAffinityFailureCode.AccessDenied, "写入失败");
        var writeFailure = service.OptimizeAntiCheat(
            [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.High }]);

        Assert.Equal(OperationStatus.Failed, Assert.Single(writeFailure.Items).Status);
    }

    [Fact]
    public void StandardPolicy_DoesNotQueryTopologyOrGroupController()
    {
        var processes = new FakeProcessController().Add("ac", 10, affinity: 0xFF);
        var hardware = new CountingHardware();
        var groups = new FakeGroupController();
        var service = new RuntimeOptimizationService(
            processes,
            new FixedSystemInformation(8),
            new FixedPolicyPreferences(AffinityPolicy.Standard),
            hardware,
            processorGroups: groups);

        var result = service.OptimizeAntiCheat(
            [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.High }]);

        Assert.True(result.AnyProcessOptimized);
        Assert.Equal(0, hardware.QueryCalls);
        Assert.Empty(groups.Writes);
        Assert.Contains(processes.AffinityWrites, write => write == (10, 128L));
    }

    private static ProcessorTopology MultiGroupHybridTopology() => new()
    {
        QuerySucceeded = true,
        PhysicalCoreCount = 8,
        LogicalProcessorCount = 128,
        EfficiencyClasses = [0, 1],
        PerformanceCoreCount = 4,
        EfficiencyCoreCount = 4,
        ProcessorGroupCount = 2,
        MaxProcessorsPerGroup = 64,
        ProcessorGroups =
        [
            new ProcessorGroupMask { Group = 0, PerformanceMask = 0b0011, EfficiencyMask = 0b1100 },
            new ProcessorGroupMask { Group = 1, PerformanceMask = 0b0101, EfficiencyMask = 0b1010 },
        ],
    };

    private sealed class FixedSystemInformation(int count) : ISystemInformation
    {
        public int GetLogicalProcessorCount() => count;
    }

    private sealed class FixedPolicyPreferences(AffinityPolicy policy) : IAffinityPolicyPreferences
    {
        public AffinityPolicy GetPolicy() => policy;

        public void SavePolicy(AffinityPolicy value) => throw new NotSupportedException();
    }

    private sealed class FixedHardware(ProcessorTopology topology) : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException();

        public ProcessorTopology GetProcessorTopology() => topology;
    }

    private sealed class CountingHardware : ISystemHardwareInspector
    {
        public int QueryCalls { get; private set; }

        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException();

        public ProcessorTopology GetProcessorTopology()
        {
            QueryCalls++;
            throw new InvalidOperationException("Standard 策略不应查询拓扑");
        }
    }

    private sealed class FakeProcessController : IProcessController
    {
        private readonly Dictionary<string, List<RunningProcess>> _processes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, long> _masks = [];
        public List<(int ProcessId, long Mask)> AffinityWrites { get; } = [];

        public FakeProcessController Add(string name, int processId, long affinity = 0xFFFF)
        {
            _processes[name] = [new RunningProcess(processId, name)];
            _masks[processId] = affinity;
            return this;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName) =>
            _processes.TryGetValue(processName, out var processes) ? processes : [];

        public void SetPriority(int processId, ProcessPriorityClass priority) { }

        public long GetAffinityMask(int processId) => _masks[processId];

        public void SetAffinityMask(int processId, long mask)
        {
            _masks[processId] = mask;
            AffinityWrites.Add((processId, mask));
        }
    }

    private sealed class FakeGroupController : IProcessorGroupAffinityController
    {
        public ProcessorGroupAffinityResult ReadResult { get; set; } = new(true, 0, 1);
        public ProcessorGroupAffinityResult WriteResult { get; set; } = new(true, 0, 1);
        public List<(int ProcessId, ushort Group, long Mask)> Writes { get; } = [];

        public ProcessorGroupAffinityResult Read(int processId) => ReadResult;

        public ProcessorGroupAffinityResult Write(int processId, ushort group, long mask)
        {
            Writes.Add((processId, group, mask));
            return WriteResult with { Group = group, Mask = mask };
        }
    }
}
