using GameOptimizer.Core.Events;
using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 亲和性策略解析与接入回归（FEAT-15，SYS-01 再评审定案）：
/// 混合 / 非混合 / 未知三态折算、回退原因、掩码只在单处理器组内、
/// 以及默认策略下的行为与 FEAT-15 之前逐字节一致（不查询拓扑）。
/// </summary>
public sealed class AffinityPolicyTests
{
    /// <summary>合成拓扑：8 性能核（class 0，位 0-15）+ 4 能效核（class 1，位 16-19），单组 —— 与 Intel 酷睿 Ultra 形态一致。</summary>
    private static ProcessorTopology HybridTopology(int groupCount = 1) => new()
    {
        LogicalProcessorCount = 20,
        PhysicalCoreCount = 12,
        EfficiencyClasses = [0, 1],
        PerformanceCoreCount = 8,
        EfficiencyCoreCount = 4,
        ProcessorGroupCount = groupCount,
        MaxProcessorsPerGroup = 64,
        CurrentProcessAffinityMask = 0xFFFFF,
        CurrentAffinityKnown = true,
        PerformanceCoreGroupMask = 0x0000_0000_0000_FFFF,
        EfficiencyCoreGroupMask = 0x0000_0000_000F_0000,
    };

    private static ProcessorTopology FailedTopology() => ProcessorTopology.Failed("拓扑查询被拒绝");

    // ---- 解析器：三态与边界 ----

    [Fact]
    public void Resolve_StandardRequest_PassesThroughWithoutTopology()
    {
        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.Standard, FailedTopology());

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.Null(resolution.FallbackReason);
        Assert.Equal(0, resolution.PerformanceCoreMask);
        Assert.Equal(0, resolution.EfficiencyCoreMask);
    }

    [Fact]
    public void Resolve_HybridTopology_AppliesHybridWithGroupMasks()
    {
        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, HybridTopology());

        Assert.Equal(AffinityPolicy.HybridAware, resolution.Applied);
        Assert.Null(resolution.FallbackReason);
        Assert.Equal(0xFFFF, resolution.PerformanceCoreMask);
        Assert.Equal(0xF_0000, resolution.EfficiencyCoreMask);
    }

    [Fact]
    public void Resolve_FailedTopology_FallsBackWithReason()
    {
        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, FailedTopology());

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.NotNull(resolution.FallbackReason);
        Assert.Contains("查询失败", resolution.FallbackReason);
        Assert.Equal(0, resolution.PerformanceCoreMask);
        Assert.Equal(0, resolution.EfficiencyCoreMask);
    }

    [Fact]
    public void Resolve_MissingTopology_FallsBackWithReason()
    {
        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, null);

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.Contains("不可用", resolution.FallbackReason);
    }

    [Fact]
    public void Resolve_IncompleteTopology_FallsBackWithReason()
    {
        // 核心记录缺失（PhysicalCoreCount=0）：呈现层本就把它当"拓扑未知"。
        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, new ProcessorTopology());

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.Contains("不完整", resolution.FallbackReason);
    }

    [Fact]
    public void Resolve_NonHybridTopology_FallsBackWithReason()
    {
        var topology = new ProcessorTopology
        {
            LogicalProcessorCount = 16,
            PhysicalCoreCount = 8,
            EfficiencyClasses = [0],
            PerformanceCoreCount = 8,
            EfficiencyCoreCount = 0,
            ProcessorGroupCount = 1,
            MaxProcessorsPerGroup = 64,
        };

        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, topology);

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.Contains("非混合架构", resolution.FallbackReason);
    }

    [Fact]
    public void Resolve_MultipleProcessorGroups_FallsBackWithoutConstructingCrossGroupMask()
    {
        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, HybridTopology(groupCount: 2));

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.Contains("处理器组", resolution.FallbackReason);
        Assert.Equal(0, resolution.PerformanceCoreMask);
        Assert.Equal(0, resolution.EfficiencyCoreMask);
    }

    [Fact]
    public void Resolve_EmptyClassMasks_FallsBackWithReason()
    {
        var topology = HybridTopology() with { PerformanceCoreGroupMask = 0, EfficiencyCoreGroupMask = 0 };

        var resolution = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, topology);

        Assert.Equal(AffinityPolicy.Standard, resolution.Applied);
        Assert.Contains("掩码不可用", resolution.FallbackReason);
    }

    [Fact]
    public void DescribeFallback_FellBack_ProducesSentence_Applied_ProducesNull()
    {
        var fellBack = AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, FailedTopology());
        Assert.StartsWith("已请求混合架构感知策略，但", RuntimeOptimizationService.DescribeFallback(fellBack));
        Assert.EndsWith("，已回退现行冻结规则。", RuntimeOptimizationService.DescribeFallback(fellBack));

        Assert.Null(RuntimeOptimizationService.DescribeFallback(AffinityPolicyResolution.Standard));
        Assert.Null(RuntimeOptimizationService.DescribeFallback(
            AffinityPolicyResolver.Resolve(AffinityPolicy.HybridAware, HybridTopology())));
    }

    // ---- 服务接入：反作弊分支 ----

    [Fact]
    public void OptimizeAntiCheat_HybridPolicy_BindsEfficiencyCoreMask()
    {
        var controller = new PolicyFakeController();
        controller.AddProcess("acA", 100, affinity: 0xFFFFF);
        var service = new RuntimeOptimizationService(
            controller, new FixedSystemInfo(20),
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(HybridTopology()));

        var result = service.OptimizeAntiCheat(
            [new AntiCheatDefinition { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle }]);

        Assert.True(result.EnvironmentSupported);
        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        // 能效核掩码按拓扑写入（0x F0000），而非按核心数构造的末核掩码。
        Assert.Contains("affinity:100:983040", controller.Log);
        Assert.Contains("能效核", Assert.Single(result.Items).Message);
    }

    [Fact]
    public void OptimizeAntiCheat_HybridPolicyTopologyFailed_FallsBackToLastCoreWithNote()
    {
        var controller = new PolicyFakeController();
        controller.AddProcess("acA", 100, affinity: 0xFF);
        var service = new RuntimeOptimizationService(
            controller, new FixedSystemInfo(8),
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(FailedTopology()));

        var result = service.OptimizeAntiCheat(
            [new AntiCheatDefinition { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle }]);

        Assert.True(result.EnvironmentSupported);
        Assert.Equal(AffinityPolicy.Standard, result.AppliedPolicy);
        // 回退现行规则：8 核的末核掩码 0b10000000，逐条消息不再提混合策略。
        Assert.Contains("affinity:100:128", controller.Log);
        Assert.DoesNotContain("能效核", Assert.Single(result.Items).Message);
        Assert.NotNull(result.PolicyNote);
        Assert.Contains("查询失败", result.PolicyNote);
    }

    /// <summary>>64 逻辑处理器的保守拒绝零修改：即使请求了混合策略（拓扑也失败了），同样结构性拒绝且不触碰进程。</summary>
    [Fact]
    public void OptimizeAntiCheat_MoreThan64LogicalProcessors_StillRefusedUnderHybridPolicy()
    {
        var controller = new PolicyFakeController();
        var service = new RuntimeOptimizationService(
            controller, new FixedSystemInfo(128),
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(FailedTopology()));

        var result = service.OptimizeAntiCheat(AntiCheatList());

        Assert.False(result.EnvironmentSupported);
        Assert.Empty(result.Items);
        Assert.Empty(controller.Log);
        Assert.Contains("128", result.UnsupportedReason);
        Assert.NotNull(result.PolicyNote);
    }

    /// <summary>
    /// 默认策略下拓扑探针绝不被查询（呈现不参与选核，SYS-01 原口径不变）：
    /// 探针注入抛异常也不能影响现行规则的行为。
    /// </summary>
    [Fact]
    public void OptimizeAntiCheat_StandardPolicy_NeverQueriesTopology()
    {
        var controller = new PolicyFakeController();
        controller.AddProcess("acA", 100, affinity: 0xFF);
        var throwingHardware = new ThrowingHardware();
        var service = new RuntimeOptimizationService(
            controller, new FixedSystemInfo(8),
            new FixedPolicyPreferences(AffinityPolicy.Standard),
            throwingHardware);

        var result = service.OptimizeAntiCheat(AntiCheatList());

        Assert.True(result.EnvironmentSupported);
        Assert.Equal(AffinityPolicy.Standard, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        Assert.Contains("affinity:100:128", controller.Log);
        Assert.Equal(0, throwingHardware.QueryCalls);
    }

    // ---- 服务接入：游戏相关性分支 ----

    [Fact]
    public void OptimizeRunningGames_HybridPolicy_RestrictsToPerformanceCoreIntersection()
    {
        var controller = new PolicyFakeController();
        // 当前掩码含 P 核（0xFFFF）与 E 核（0xF0000）：交集应只剩 P 核位。
        controller.AddProcess("game1", 200, affinity: 0xF_FFFF);
        var service = new GameAffinityService(
            controller,
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(HybridTopology()));

        var result = service.OptimizeRunningGames(GamesList());

        Assert.True(result.EnvironmentSupported);
        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        Assert.Contains("affinity:200:65535", controller.Log);
        Assert.Contains("性能核", Assert.Single(result.Items).Message);
    }

    /// <summary>交集为空时跳过且零写入：绝不把进程掩码写成 0，也绝不授予原掩码之外的核心。</summary>
    [Fact]
    public void OptimizeRunningGames_HybridPolicyEmptyIntersection_SkipsWithoutWrite()
    {
        var controller = new PolicyFakeController();
        controller.AddProcess("game1", 200, affinity: 0xF_0000);
        var service = new GameAffinityService(
            controller,
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(HybridTopology()));

        var result = service.OptimizeRunningGames(GamesList());

        var item = Assert.Single(result.Items);
        Assert.Equal(OperationStatus.Skipped, item.Status);
        Assert.Contains("无交集", item.Message);
        Assert.Empty(controller.Log);
    }

    [Fact]
    public void OptimizeRunningGames_HybridPolicyNonHybridMachine_FallsBackToClearBit0()
    {
        var controller = new PolicyFakeController();
        controller.AddProcess("game1", 200, affinity: 0b11111111);
        var service = new GameAffinityService(
            controller,
            new FixedPolicyPreferences(AffinityPolicy.HybridAware),
            new FixedHardware(FailedTopology()));

        var result = service.OptimizeRunningGames(GamesList());

        Assert.Equal(AffinityPolicy.Standard, result.AppliedPolicy);
        // 回退现行冻结规则：只清 bit 0。
        Assert.Contains("affinity:200:254", controller.Log);
        Assert.NotNull(result.PolicyNote);
    }

    [Theory]
    [InlineData(GameAffinityPolicyOverride.Inherit, OptimizationPolicySource.Inherited)]
    [InlineData(GameAffinityPolicyOverride.HybridAware, OptimizationPolicySource.Override)]
    public void Timeline_RecordsPolicyOriginAndFallbackWithoutErrorText(
        GameAffinityPolicyOverride policy, OptimizationPolicySource expectedSource)
    {
        var controller = new PolicyFakeController();
        controller.AddProcess("game1", 200, 255);
        var service = new GameAffinityService(controller,
            new FixedPolicyPreferences(AffinityPolicy.HybridAware), new FixedHardware(FailedTopology()));
        var game = new GameDefinition { Name = "游戏一", Process = "game1.exe", AffinityPolicyOverride = policy };

        var result = service.OptimizeRunningGames([game]);

        var detail = Assert.Single(Assert.Single(result.Items).Actions).Explanation;
        Assert.Equal(expectedSource, detail.PolicySource);
        Assert.Equal(AffinityPolicy.HybridAware, detail.RequestedPolicy);
        Assert.Equal(AffinityPolicy.Standard, detail.AppliedPolicy);
        Assert.Equal(AffinityFallbackCode.TopologyReadFailed, detail.Fallback);
        Assert.Equal(OptimizationReason.AffinityFallback, detail.Reason);
        Assert.Contains("affinity:200:254", controller.Log);
    }

    // ---- 假件 ----

    private static AntiCheatDefinition[] AntiCheatList() =>
    [
        new() { Name = "反作弊A", Process = "acA.exe", Priority = AntiCheatPriority.Idle },
    ];

    private static GameDefinition[] GamesList() =>
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
    ];

    private sealed class FixedSystemInfo(int cpuCount) : ISystemInformation
    {
        public int GetLogicalProcessorCount() => cpuCount;
    }

    private sealed class FixedPolicyPreferences(AffinityPolicy policy) : IAffinityPolicyPreferences
    {
        public AffinityPolicy GetPolicy() => policy;

        public void SavePolicy(AffinityPolicy value) => throw new NotSupportedException("用例测试不写偏好");
    }

    private sealed class FixedHardware(ProcessorTopology topology) : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException("用例测试不查询供电");

        public ProcessorTopology GetProcessorTopology() => topology;
    }

    private sealed class ThrowingHardware : ISystemHardwareInspector
    {
        public int QueryCalls { get; private set; }

        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException("用例测试不查询供电");

        public ProcessorTopology GetProcessorTopology()
        {
            QueryCalls++;
            throw new InvalidOperationException("默认策略不得查询拓扑");
        }
    }

    /// <summary>与 RuntimeOptimizationServiceTests 的 FakeController 同构的最小进程假件（带掩码日志）。</summary>
    private sealed class PolicyFakeController : IProcessController
    {
        private readonly Dictionary<string, List<RunningProcess>> _processes = [];
        private readonly Dictionary<int, long> _affinity = [];

        public List<string> Log { get; } = [];

        public void AddProcess(string name, int id, long affinity)
        {
            if (!_processes.TryGetValue(name, out var list))
            {
                _processes[name] = list = [];
            }

            list.Add(new RunningProcess(id, name));
            _affinity[id] = affinity;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName) =>
            _processes.TryGetValue(processName, out var list) ? list : [];

        public void SetPriority(int processId, ProcessPriorityClass priority) => Log.Add($"priority:{processId}:{priority}");

        public long GetAffinityMask(int processId) => _affinity.GetValueOrDefault(processId);

        public void SetAffinityMask(int processId, long mask)
        {
            _affinity[processId] = mask;
            Log.Add($"affinity:{processId}:{mask}");
        }
    }
}
