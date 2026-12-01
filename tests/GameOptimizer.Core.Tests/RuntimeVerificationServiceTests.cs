using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 运行态生效核对用例（FEAT-36）：期望口径必须与运行时优化一致（游戏 = IFEO 优先级 + 标准 / 混合亲和性，
/// 反作弊 = 精确优先级 + 末核 / 能效核掩码），读不到与未生效分列，调度提示关闭时对应行记“未请求”，
/// 配置门禁（CFG-01）与身份约束（FEAT-18）按运行时优化的同一口径保守跳过。全程零写入 —— 用例只读端口。
/// </summary>
public sealed class RuntimeVerificationServiceTests
{
    private static readonly OptimizerSettings OneGameOneAntiCheat = new()
    {
        Games =
        [
            new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        AntiCheat =
        [
            new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle },
        ],
    };

    // ---- 配置门禁与枚举边界 ----

    [Fact]
    public void Inspect_ConfigurationUnreadable_ReturnsNoteOnlyWithoutEnumerating()
    {
        var processes = new FakeProcessController();
        var hardware = new FakeHardware();
        var service = Create(
            new SettingsLoadResult
            {
                Settings = OneGameOneAntiCheat,
                Outcome = SettingsLoadOutcome.Corrupt,
                FallbackReason = "根节点不是对象",
            },
            processes,
            hardware: hardware);

        var report = service.Inspect();

        Assert.Empty(report.Items);
        Assert.NotNull(report.Note);
        Assert.Contains("配置不可读", report.Note);
        Assert.Contains("配置损坏", report.Note);
        Assert.Equal(0, processes.FindCalls);
        Assert.Equal(0, hardware.TopologyCalls);
    }

    [Fact]
    public void Inspect_EmptyConfiguration_ReturnsEmptyReportWithoutNote()
    {
        var service = Create(Settings(new OptimizerSettings()));

        var report = service.Inspect();

        Assert.Empty(report.Items);
        Assert.Null(report.Note);
        Assert.Equal(0, report.AppliedCount + report.NotAppliedCount + report.NotRunningCount);
    }

    [Fact]
    public void Inspect_NotRunning_ReportsNotRunningWithoutInspecting()
    {
        var inspector = new FakeInspector();
        var service = Create(processes: new FakeProcessController(), inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationKind.Game, item.Kind);
        Assert.Equal(RuntimeVerificationOutcome.NotRunning, item.Outcome);
        Assert.Equal(0, item.ProcessId);
        Assert.Empty(item.Checks);
        Assert.Contains("game1", item.Detail);
        Assert.Equal(0, inspector.Calls);
    }

    [Fact]
    public void Inspect_InvalidTargetName_IsUnsupportedWithoutEnumeration()
    {
        var settings = Settings(new OptimizerSettings
        {
            Games = [new() { Name = "坏路径", Process = @"C:\Games\game.exe", Cpu = CpuPriority.High }],
        });
        var processes = new FakeProcessController();
        var service = Create(settings, processes);

        var item = Assert.Single(service.Inspect(settings.Settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Unsupported, item.Outcome);
        Assert.Contains("进程名不合法", item.Detail);
        Assert.Equal(0, processes.FindCalls);
        Assert.Empty(item.Checks);
    }

    [Fact]
    public void Inspect_EmptyTargetName_IsUnsupportedWithExplicitReason()
    {
        var settings = new OptimizerSettings
        {
            Games = [new() { Name = "空进程", Process = "   ", Cpu = CpuPriority.High }],
        };
        var service = Create();

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Unsupported, item.Outcome);
        Assert.Contains("不得为空", item.Detail);
    }

    [Fact]
    public void Inspect_ProcessEnumerationFailure_IsReadFailedNotAbsent()
    {
        var processes = new FakeProcessController { OnFindFailure = new InvalidOperationException("枚举注入失败") };
        var service = Create(processes: processes);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.ReadFailed, item.Outcome);
        Assert.Contains("进程枚举失败", item.Detail);
        Assert.Contains("枚举注入失败", item.Detail);
    }

    [Fact]
    public void Inspect_InspectorThrows_ReportsReadFailedAndKeepsOtherRows()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector { Throw = new InvalidOperationException("句柄注入失败") };
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.ReadFailed, item.Outcome);
        Assert.Contains("无法读取：优先级 / 亲和性", item.Detail);
        Assert.Equal(4, item.Checks.Count);
        Assert.Equal(RuntimeCheckOutcome.Unknown, item.Checks[0].Outcome);
        Assert.Contains("句柄注入失败", item.Checks[0].Actual);
        Assert.Equal(RuntimeCheckOutcome.NotRequested, item.Checks[2].Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotRequested, item.Checks[3].Outcome);
    }

    [Fact]
    public void Inspect_MultipleInstancesOfSameProcess_AreReportedPerInstance()
    {
        var processes = new FakeProcessController().Add("game1", 100).Add("game1", 200);
        var inspector = new FakeInspector()
            .Set(100, AppliedGameFacts(100, 0xFE))
            .Set(200, AppliedGameFacts(200, 0xFE));
        var service = Create(processes: processes, inspector: inspector);

        var report = service.Inspect(new OptimizerSettings
        {
            Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High }],
        });

        Assert.Equal(2, report.Items.Count);
        Assert.All(report.Items, item => Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome));
        Assert.Equal([100, 200], report.Items.Select(item => item.ProcessId));
    }

    // ---- 游戏：标准策略 ----

    [Fact]
    public void Inspect_StandardGameWithExpectedState_IsAppliedAndHintsAreNotRequested()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.High, null, 0xFE, null, 5, null, true, null));
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(new OptimizerSettings
        {
            Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High }],
        }).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal("期望项均已生效", item.Detail);
        Assert.Equal(["优先级", "亲和性", "内存优先级", "电源节流"], item.Checks.Select(check => check.Aspect));
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[0].Outcome);
        Assert.Contains("IFEO", item.Checks[0].Expected);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[1].Outcome);
        Assert.Contains("首核", item.Checks[1].Expected);
        Assert.Contains("0xFE", item.Checks[1].Actual);
        Assert.All(item.Checks.Skip(2), check => Assert.Equal(RuntimeCheckOutcome.NotRequested, check.Outcome));
    }

    [Fact]
    public void Inspect_GameAffinityStillContainsCoreZero_IsNotApplied()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFF));
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.NotApplied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotApplied, item.Checks[1].Outcome);
        Assert.Contains("未生效：亲和性", item.Detail);
    }

    [Fact]
    public void Inspect_GameBoundOnlyToFirstCore_IsSkippedNotFailed()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0x1));
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Skipped, item.Checks[1].Outcome);
        Assert.Contains("跳过：亲和性", item.Detail);
    }

    [Fact]
    public void Inspect_GamePriorityMismatch_IsNotApplied()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.Normal, null, 0xFE, null, 5, null, true, null));
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.NotApplied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotApplied, item.Checks[0].Outcome);
        Assert.Equal(ProcessPriorityClass.Normal.ToString(), item.Checks[0].Actual);
    }

    [Fact]
    public void Inspect_AffinityReadFailure_IsUnknownAndOutcomeReadFailed()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.High, null, null, "拒绝访问", 5, null, true, null));
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.ReadFailed, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Unknown, item.Checks[1].Outcome);
        Assert.Contains("拒绝访问", item.Checks[1].Actual);
        Assert.Contains("无法读取：亲和性", item.Detail);
    }

    [Fact]
    public void Inspect_HintsDisabled_ShowsUnreadableHintValuesAsNotRequested()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.High, null, 0xFE, null, null, "读不到", null, "读不到"));
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal("未请求", item.Checks[2].Actual);
        Assert.Equal("未请求", item.Checks[3].Actual);
        Assert.DoesNotContain("无法读取", item.Detail);
    }

    // ---- 游戏：混合策略（FEAT-15 / FEAT-19） ----

    [Fact]
    public void Inspect_HybridPolicyWithHybridTopology_ChecksStandardGameMaskWithinPerformanceCores()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0x0F));
        var service = Create(
            processes: processes,
            inspector: inspector,
            affinity: new FakeAffinityPolicyPreferences(AffinityPolicy.HybridAware),
            hardware: new FakeHardware { Topology = HybridTopology() });

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Contains("性能核", item.Checks[1].Expected);
        Assert.Contains("0xF", item.Checks[1].Expected);
    }

    [Fact]
    public void Inspect_HybridGameWithoutPerformanceCoreIntersection_IsSkipped()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xF0));
        var service = Create(
            processes: processes,
            inspector: inspector,
            affinity: new FakeAffinityPolicyPreferences(AffinityPolicy.HybridAware),
            hardware: new FakeHardware { Topology = HybridTopology() });

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Skipped, item.Checks[1].Outcome);
        Assert.Contains("跳过：亲和性", item.Detail);
    }

    [Fact]
    public void Inspect_HybridGameMaskSpanningEfficiencyCores_IsNotApplied()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFF));
        var service = Create(
            processes: processes,
            inspector: inspector,
            affinity: new FakeAffinityPolicyPreferences(AffinityPolicy.HybridAware),
            hardware: new FakeHardware { Topology = HybridTopology() });

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.NotApplied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotApplied, item.Checks[1].Outcome);
    }

    [Fact]
    public void Inspect_HybridRequestedButTopologyNotHybrid_FallsBackToStandardRules()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFE));
        var service = Create(
            processes: processes,
            inspector: inspector,
            affinity: new FakeAffinityPolicyPreferences(AffinityPolicy.HybridAware),
            hardware: new FakeHardware
            {
                Topology = new ProcessorTopology
                {
                    LogicalProcessorCount = 8,
                    PhysicalCoreCount = 8,
                    EfficiencyClasses = [0],
                    PerformanceCoreCount = 8,
                    ProcessorGroupCount = 1,
                    MaxProcessorsPerGroup = 64,
                    PerformanceCoreGroupMask = 0xFF,
                    EfficiencyCoreGroupMask = 0,
                },
            });

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Contains("首核", item.Checks[1].Expected);
    }

    [Fact]
    public void Inspect_PerGameOverrideWinsOverGlobalStandardPolicy()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0x0F));
        var settings = new OptimizerSettings
        {
            Games =
            [
                new()
                {
                    Name = "游戏一",
                    Process = "game1.exe",
                    Cpu = CpuPriority.High,
                    AffinityPolicyOverride = GameAffinityPolicyOverride.HybridAware,
                },
            ],
        };
        var service = Create(
            processes: processes,
            inspector: inspector,
            hardware: new FakeHardware { Topology = HybridTopology() });

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Contains("性能核", item.Checks[1].Expected);
    }

    // ---- 反作弊：精确优先级 + 末核 / 能效核掩码 ----

    [Fact]
    public void Inspect_StandardAntiCheatWithLastCoreMask_IsApplied()
    {
        var processes = new FakeProcessController().Add("sguard", 300);
        var inspector = new FakeInspector().Set(300,
            new ProcessRuntimeFacts(300, ProcessPriorityClass.Idle, null, 0x80, null, 5, null, true, null));
        var service = Create(processes: processes, inspector: inspector);
        var settings = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[0].Outcome);
        Assert.Contains("末核掩码 0x80", item.Checks[1].Expected);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[1].Outcome);
        Assert.All(item.Checks.Skip(2), check => Assert.Equal(RuntimeCheckOutcome.NotRequested, check.Outcome));
    }

    [Fact]
    public void Inspect_StandardAntiCheatWithWrongMask_IsNotApplied()
    {
        var processes = new FakeProcessController().Add("sguard", 300);
        var inspector = new FakeInspector().Set(300,
            new ProcessRuntimeFacts(300, ProcessPriorityClass.Idle, null, 0x40, null, 5, null, true, null));
        var service = Create(processes: processes, inspector: inspector);
        var settings = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.NotApplied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotApplied, item.Checks[1].Outcome);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    [InlineData(128)]
    public void Inspect_AntiCheatBeyondSingleGroup_IsUnsupportedNotFailed(int cpuCount)
    {
        var processes = new FakeProcessController().Add("sguard", 300);
        var inspector = new FakeInspector().Set(300,
            new ProcessRuntimeFacts(300, ProcessPriorityClass.Idle, null, 0x1, null, 5, null, true, null));
        var service = Create(
            processes: processes,
            inspector: inspector,
            system: new FakeSystemInformation { LogicalProcessorCount = cpuCount });
        var settings = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Unsupported, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Unsupported, item.Checks[1].Outcome);
        Assert.Contains("超过 64", item.Checks[1].Expected);
        Assert.Contains("不支持：亲和性", item.Detail);
    }

    [Fact]
    public void Inspect_HybridAntiCheatWithEfficiencyCoreMask_IsApplied()
    {
        var processes = new FakeProcessController().Add("sguard", 300);
        var inspector = new FakeInspector().Set(300,
            new ProcessRuntimeFacts(300, ProcessPriorityClass.Idle, null, 0xF0, null, 5, null, true, null));
        var service = Create(
            processes: processes,
            inspector: inspector,
            affinity: new FakeAffinityPolicyPreferences(AffinityPolicy.HybridAware),
            hardware: new FakeHardware { Topology = HybridTopology() });
        var settings = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Contains("能效核掩码 0xF0", item.Checks[1].Expected);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[1].Outcome);
    }

    // ---- 调度提示（FEAT-31，opt-in） ----

    [Fact]
    public void Inspect_SchedulingHintsForGames_ChecksMemoryPriorityAndThrottling()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.High, null, 0xFE, null, 5, null, true, null));
        var service = Create(
            processes: processes,
            inspector: inspector,
            scheduling: new FakeSchedulingPreferences(new ProcessSchedulingPolicy(true, false)));

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[2].Outcome);
        Assert.Contains("Normal", item.Checks[2].Expected);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[3].Outcome);
        Assert.Contains("已显式关断", item.Checks[3].Actual);
    }

    [Fact]
    public void Inspect_SchedulingHintsEnabled_StillNotRequestedForAntiCheatWhenSubSwitchOff()
    {
        var processes = new FakeProcessController().Add("sguard", 300);
        var inspector = new FakeInspector().Set(300,
            new ProcessRuntimeFacts(300, ProcessPriorityClass.Idle, null, 0x80, null, 5, null, true, null));
        var service = Create(
            processes: processes,
            inspector: inspector,
            scheduling: new FakeSchedulingPreferences(new ProcessSchedulingPolicy(true, false)));
        var settings = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.All(item.Checks.Skip(2), check => Assert.Equal(RuntimeCheckOutcome.NotRequested, check.Outcome));
    }

    [Fact]
    public void Inspect_SchedulingHintsForAntiCheat_ChecksHintsWhenSubSwitchOn()
    {
        var processes = new FakeProcessController().Add("sguard", 300);
        var inspector = new FakeInspector().Set(300,
            new ProcessRuntimeFacts(300, ProcessPriorityClass.Idle, null, 0x80, null, 5, null, true, null));
        var service = Create(
            processes: processes,
            inspector: inspector,
            scheduling: new FakeSchedulingPreferences(new ProcessSchedulingPolicy(true, true)));
        var settings = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[2].Outcome);
        Assert.Equal(RuntimeCheckOutcome.Applied, item.Checks[3].Outcome);
    }

    [Fact]
    public void Inspect_SchedulingHintsBelowExpectation_AreNotApplied()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.High, null, 0xFE, null, 4, null, false, null));
        var service = Create(
            processes: processes,
            inspector: inspector,
            scheduling: new FakeSchedulingPreferences(new ProcessSchedulingPolicy(true, false)));

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.NotApplied, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotApplied, item.Checks[2].Outcome);
        Assert.Equal(RuntimeCheckOutcome.NotApplied, item.Checks[3].Outcome);
        Assert.Contains("未生效：内存优先级 / 电源节流", item.Detail);
    }

    [Fact]
    public void Inspect_SchedulingHintReadFailures_AreUnknownNotNotApplied()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100,
            new ProcessRuntimeFacts(100, ProcessPriorityClass.High, null, 0xFE, null, null, "内存读取失败", null, "节流读取失败"));
        var service = Create(
            processes: processes,
            inspector: inspector,
            scheduling: new FakeSchedulingPreferences(new ProcessSchedulingPolicy(true, false)));

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.ReadFailed, item.Outcome);
        Assert.Equal(RuntimeCheckOutcome.Unknown, item.Checks[2].Outcome);
        Assert.Contains("内存读取失败", item.Checks[2].Actual);
        Assert.Equal(RuntimeCheckOutcome.Unknown, item.Checks[3].Outcome);
        Assert.Contains("节流读取失败", item.Checks[3].Actual);
        Assert.Contains("无法读取：内存优先级 / 电源节流", item.Detail);
    }

    // ---- 身份约束（FEAT-18）与多处理器组呈现 ----

    [Fact]
    public void Inspect_InstallRootWithoutVerifier_IsSkippedConservatively()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFE));
        var settings = new OptimizerSettings
        {
            Games =
            [
                new()
                {
                    Name = "游戏一",
                    Process = "game1.exe",
                    Cpu = CpuPriority.High,
                    InstallRoot = @"C:\Games\Game",
                },
            ],
        };
        var service = Create(processes: processes, inspector: inspector);

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Skipped, item.Outcome);
        Assert.Contains("无法核验进程映像路径", item.Detail);
        Assert.Equal(0, inspector.Calls);
    }

    [Fact]
    public void Inspect_InstallRootWithoutConstraint_DoesNotQueryIdentity()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFE));
        var identity = new FakeIdentityVerifier(ProcessIdentityQueryResult.Ok(@"C:\Elsewhere\game.exe"));
        var service = Create(processes: processes, inspector: inspector, identity: identity);

        var item = Assert.Single(service.Inspect(OneGame(only: true)).Items);

        Assert.Equal(RuntimeVerificationOutcome.Applied, item.Outcome);
        Assert.Equal(0, identity.Calls);
    }

    [Fact]
    public void Inspect_IdentityQueryFailure_IsSkippedWithReason()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFE));
        var service = Create(
            processes: processes,
            inspector: inspector,
            identity: new FakeIdentityVerifier(ProcessIdentityQueryResult.Failed("拒绝访问")));
        var settings = new OptimizerSettings
        {
            Games =
            [
                new()
                {
                    Name = "游戏一",
                    Process = "game1.exe",
                    Cpu = CpuPriority.High,
                    InstallRoot = @"C:\Games\Game",
                },
            ],
        };

        var item = Assert.Single(service.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Skipped, item.Outcome);
        Assert.Contains("拒绝访问", item.Detail);
    }

    [Fact]
    public void Inspect_IdentityMismatch_IsSkippedAndMatchIsInspected()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFE));
        var settings = new OptimizerSettings
        {
            Games =
            [
                new()
                {
                    Name = "游戏一",
                    Process = "game1.exe",
                    Cpu = CpuPriority.High,
                    InstallRoot = @"C:\Games\Game",
                },
            ],
        };
        var mismatch = Create(
            processes: processes,
            inspector: inspector,
            identity: new FakeIdentityVerifier(ProcessIdentityQueryResult.Ok(@"D:\Other\game.exe")));
        var match = Create(
            processes: processes,
            inspector: inspector,
            identity: new FakeIdentityVerifier(ProcessIdentityQueryResult.Ok(@"C:\Games\Game\game.exe")));

        var skipped = Assert.Single(mismatch.Inspect(settings).Items);
        var inspected = Assert.Single(match.Inspect(settings).Items);

        Assert.Equal(RuntimeVerificationOutcome.Skipped, skipped.Outcome);
        Assert.Contains("不在配置的安装目录内", skipped.Detail);
        Assert.Equal(RuntimeVerificationOutcome.Applied, inspected.Outcome);
    }

    [Fact]
    public void Inspect_MultipleProcessorGroups_AddsConservativePresentationNote()
    {
        var processes = new FakeProcessController().Add("game1", 100);
        var inspector = new FakeInspector().Set(100, AppliedGameFacts(100, 0xFE));
        var hardware = new FakeHardware
        {
            Topology = new ProcessorTopology
            {
                LogicalProcessorCount = 128,
                PhysicalCoreCount = 64,
                EfficiencyClasses = [0],
                PerformanceCoreCount = 64,
                ProcessorGroupCount = 2,
                MaxProcessorsPerGroup = 64,
                PerformanceCoreGroupMask = 0xFFFF,
                EfficiencyCoreGroupMask = 0,
            },
        };
        var service = Create(processes: processes, inspector: inspector, hardware: hardware);

        var report = service.Inspect(OneGame(only: true));

        Assert.Single(report.Items);
        Assert.NotNull(report.Note);
        Assert.Contains("2 个处理器组", report.Note);
        Assert.Contains("其余组未核对", report.Note);
    }

    [Fact]
    public void Inspect_SingleProcessorGroup_HasNoTopologyNote()
    {
        var hardware = new FakeHardware { Topology = HybridTopology() };
        var service = Create(hardware: hardware);

        var report = service.Inspect(new OptimizerSettings());

        Assert.Null(report.Note);
    }

    // ---- 布景 ----

    private static OptimizerSettings OneGame(bool only = false) => new()
    {
        Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High }],
        AntiCheat = only
            ? []
            : OneGameOneAntiCheat.AntiCheat,
    };

    private static SettingsLoadResult Settings(OptimizerSettings settings) => new()
    {
        Settings = settings,
        Outcome = SettingsLoadOutcome.Ok,
    };

    private static ProcessRuntimeFacts AppliedGameFacts(int processId, long affinity) =>
        new(processId, ProcessPriorityClass.High, null, affinity, null, 5, null, true, null);

    private static ProcessorTopology HybridTopology() => new()
    {
        LogicalProcessorCount = 8,
        PhysicalCoreCount = 8,
        EfficiencyClasses = [0, 1],
        PerformanceCoreCount = 4,
        EfficiencyCoreCount = 4,
        ProcessorGroupCount = 1,
        MaxProcessorsPerGroup = 64,
        PerformanceCoreGroupMask = 0x0F,
        EfficiencyCoreGroupMask = 0xF0,
    };

    private static RuntimeVerificationService Create(
        SettingsLoadResult? load = null,
        FakeProcessController? processes = null,
        FakeInspector? inspector = null,
        FakeSystemInformation? system = null,
        FakeAffinityPolicyPreferences? affinity = null,
        FakeHardware? hardware = null,
        FakeSchedulingPreferences? scheduling = null,
        FakeIdentityVerifier? identity = null) =>
        new(
            new StubSettingsStore(load ?? Settings(OneGameOneAntiCheat)),
            processes ?? new FakeProcessController(),
            inspector ?? new FakeInspector(),
            system ?? new FakeSystemInformation(),
            affinity ?? new FakeAffinityPolicyPreferences(),
            hardware,
            scheduling ?? new FakeSchedulingPreferences(),
            identity);

    private sealed class StubSettingsStore(SettingsLoadResult result) : IGameSettingsStore
    {
        public int LoadCalls { get; private set; }

        public SettingsLoadResult Load()
        {
            LoadCalls++;
            return result;
        }

        public SettingsSaveResult Save(OptimizerSettings settings) => throw new NotSupportedException();

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) =>
            throw new NotSupportedException();
    }

    private sealed class FakeProcessController : IProcessController
    {
        private readonly Dictionary<string, List<int>> _processes = new(StringComparer.OrdinalIgnoreCase);

        public int FindCalls { get; private set; }

        public Exception? OnFindFailure { get; set; }

        public FakeProcessController Add(string name, int processId)
        {
            var key = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            if (!_processes.TryGetValue(key, out var ids))
            {
                _processes[key] = ids = [];
            }

            ids.Add(processId);
            return this;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName)
        {
            FindCalls++;
            if (OnFindFailure is { } failure)
            {
                throw failure;
            }

            return _processes.TryGetValue(processName, out var ids)
                ? ids.Select(id => new RunningProcess(id, processName)).ToList()
                : [];
        }

        public void SetPriority(int processId, ProcessPriorityClass priority) => throw new NotSupportedException();

        public long GetAffinityMask(int processId) => throw new NotSupportedException();

        public void SetAffinityMask(int processId, long mask) => throw new NotSupportedException();
    }

    private sealed class FakeInspector : IRunningProcessInspector
    {
        private readonly Dictionary<int, ProcessRuntimeFacts> _facts = [];

        public int Calls { get; private set; }

        public Exception? Throw { get; set; }

        public FakeInspector Set(int processId, ProcessRuntimeFacts facts)
        {
            _facts[processId] = facts;
            return this;
        }

        public ProcessRuntimeFacts Inspect(int processId)
        {
            Calls++;
            if (Throw is { } failure)
            {
                throw failure;
            }

            return _facts.TryGetValue(processId, out var facts)
                ? facts
                : new ProcessRuntimeFacts(
                    processId, null, "测试未提供进程事实", null, "测试未提供进程事实",
                    null, "测试未提供进程事实", null, "测试未提供进程事实");
        }
    }

    private sealed class FakeSystemInformation : ISystemInformation
    {
        public int LogicalProcessorCount { get; set; } = 8;

        public int GetLogicalProcessorCount() => LogicalProcessorCount;
    }

    private sealed class FakeAffinityPolicyPreferences(AffinityPolicy policy = AffinityPolicy.Standard)
        : IAffinityPolicyPreferences
    {
        public AffinityPolicy GetPolicy() => policy;

        public void SavePolicy(AffinityPolicy value) => throw new NotSupportedException();
    }

    private sealed class FakeSchedulingPreferences(ProcessSchedulingPolicy? policy = null)
        : IProcessSchedulingPolicyPreferences
    {
        public ProcessSchedulingPolicy GetPolicy() => policy ?? ProcessSchedulingPolicy.Default;

        public void SavePolicy(ProcessSchedulingPolicy value) => throw new NotSupportedException();
    }

    private sealed class FakeHardware : ISystemHardwareInspector
    {
        public ProcessorTopology Topology { get; set; } = new()
        {
            LogicalProcessorCount = 8,
            PhysicalCoreCount = 8,
            EfficiencyClasses = [0],
            PerformanceCoreCount = 8,
            ProcessorGroupCount = 1,
            MaxProcessorsPerGroup = 64,
            PerformanceCoreGroupMask = 0xFF,
            EfficiencyCoreGroupMask = 0,
        };

        public int TopologyCalls { get; private set; }

        public PowerSupplyStatus GetPowerSupply() => new()
        {
            State = PowerSupplyState.Ac,
            HasBattery = false,
        };

        public ProcessorTopology GetProcessorTopology()
        {
            TopologyCalls++;
            return Topology;
        }
    }

    private sealed class FakeIdentityVerifier(ProcessIdentityQueryResult result) : IProcessIdentityVerifier
    {
        public int Calls { get; private set; }

        public ProcessIdentityQueryResult GetImagePath(int processId)
        {
            Calls++;
            return result;
        }
    }
}
