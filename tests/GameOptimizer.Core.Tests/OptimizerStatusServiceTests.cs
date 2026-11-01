using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>状态用例编排测试：用假检查器验证分节隔离、汇总逻辑与 IFEO 所有权归类（IFEO-01），不触碰系统。</summary>
public sealed class OptimizerStatusServiceTests
{
    private sealed class FakeWmiInspector(Func<string, string, WmiSubscriptionState> impl) : IWmiSubscriptionInspector
    {
        public WmiSubscriptionState Inspect(string filterName, string consumerName) => impl(filterName, consumerName);
    }

    private sealed class FakePowerPlanInspector(Func<PowerPlanStatus> impl) : IPowerPlanInspector
    {
        public PowerPlanStatus GetStatus() => impl();
    }

    private sealed class FakePriorityInspector(Func<string, GamePriorityStatus> impl) : IProcessPriorityInspector
    {
        public GamePriorityStatus GetPriorityState(string processName) => impl(processName);
    }

    private sealed class FakeHardwareInspector(
        Func<PowerSupplyStatus>? powerSupply = null,
        Func<ProcessorTopology>? topology = null) : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => powerSupply?.Invoke()
            ?? new PowerSupplyStatus { State = PowerSupplyState.Ac, HasBattery = true, BatteryPercent = 85 };

        public ProcessorTopology GetProcessorTopology() => topology?.Invoke()
            ?? new ProcessorTopology
            {
                LogicalProcessorCount = 16,
                PhysicalCoreCount = 8,
                EfficiencyClasses = [0],
                PerformanceCoreCount = 8,
                ProcessorGroupCount = 1,
                MaxProcessorsPerGroup = 64,
                CurrentProcessAffinityMask = 0xFFFF,
                CurrentAffinityKnown = true,
            };
    }

    private sealed class FixedStore(
        OptimizerSettings settings,
        SettingsSource source = SettingsSource.File,
        SettingsLoadOutcome outcome = SettingsLoadOutcome.Ok) : IGameSettingsStore
    {
        public SettingsLoadResult Load() => new() { Settings = settings, Source = source, Outcome = outcome };

        public SettingsSaveResult Save(OptimizerSettings newSettings) => SettingsSaveResult.Ok;

        public SettingsSaveResult Save(OptimizerSettings newSettings, SettingsWriteOptions options) => Save(newSettings);
    }

    private static readonly OptimizerSettings TestSettings = new()
    {
        Games =
        [
            new GameDefinition { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Low },
        ],
        AntiCheat = [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.Idle }],
    };

    /// <summary>现网事实：本工具已写入两值（有备份，On=true）。</summary>
    private static GamePriorityStatus OwnedFacts(string process, CpuPriority cpu, IoPriority io) => new()
    {
        Process = process,
        CpuPresent = true,
        IoPresent = true,
        CpuValue = (int)cpu,
        IoValue = (int)io,
        OwnedBackup = true,
    };

    /// <summary>现网事实：外部写入的两值（无备份 → Foreign；IFEO-01）。</summary>
    private static GamePriorityStatus ForeignFacts(string process, CpuPriority cpu, IoPriority io) => new()
    {
        Process = process,
        CpuPresent = true,
        IoPresent = true,
        CpuValue = (int)cpu,
        IoValue = (int)io,
        OwnedBackup = false,
    };

    /// <summary>现网事实：两值都不存在。</summary>
    private static GamePriorityStatus AbsentFacts(string process) => new() { Process = process };

    [Fact]
    public void GetStatus_CompleteSubscriptions_ReportedOn()
    {
        WmiSubscriptionState Complete(string f, string c) => new()
        {
            FilterName = f,
            ConsumerName = c,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        };

        var service = new OptimizerStatusService(
            new FakeWmiInspector(Complete),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true, Guid = "0b7ba5e7-0000-0000-0000-000000000000", IsActive = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.True(status.AntiCheatWmi.IsComplete);
        Assert.True(status.GameAffinityWmi.IsComplete);
        Assert.True(status.PowerPlan.Exists);
        Assert.True(status.PowerPlan.IsActive);
        Assert.Equal(2, status.GameListCount);
        Assert.Empty(status.GamePriorities); // 未请求时不做逐游戏查询
    }

    [Fact]
    public void GetStatus_HardwareSections_SurfacePowerSupplyAndTopology()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(AbsentFacts),
            new FakeHardwareInspector(
                () => new PowerSupplyStatus { State = PowerSupplyState.Battery, HasBattery = true, BatteryPercent = 40 },
                () => new ProcessorTopology
                {
                    LogicalProcessorCount = 24,
                    PhysicalCoreCount = 16,
                    EfficiencyClasses = [0, 1],
                    PerformanceCoreCount = 8,
                    EfficiencyCoreCount = 8,
                    ProcessorGroupCount = 1,
                    MaxProcessorsPerGroup = 64,
                }),
            new FixedStore(TestSettings));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.Equal(PowerSupplyState.Battery, status.PowerSupply.State);
        Assert.Equal(40, status.PowerSupply.BatteryPercent);
        Assert.True(status.Topology.IsHybrid);
        Assert.Equal(8, status.Topology.EfficiencyCoreCount);
    }

    /// <summary>PWR-04：供电 / 拓扑查询失败只隔离到各自分节，未知状态绝不伪装成交流电或非混合架构。</summary>
    [Fact]
    public void GetStatus_HardwareQueryFailure_IsolatesSections()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(AbsentFacts),
            new FakeHardwareInspector(
                () => throw new InvalidOperationException("供电查询失败"),
                () => throw new InvalidOperationException("拓扑查询失败")),
            new FixedStore(TestSettings));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.False(status.PowerSupply.QuerySucceeded);
        Assert.Equal(PowerSupplyState.Unknown, status.PowerSupply.State);
        Assert.Contains("供电查询失败", status.PowerSupply.Error);
        Assert.False(status.Topology.QuerySucceeded);
        Assert.Contains("拓扑查询失败", status.Topology.Error);
        Assert.Equal(2, status.GameListCount);
    }

    [Fact]
    public void GetStatus_PartialFailure_IsolatesSections()
    {
        static WmiSubscriptionState Throwing(string f, string c) => throw new InvalidOperationException("WMI 爆炸");

        var service = new OptimizerStatusService(
            new FakeWmiInspector(Throwing),
            new FakePowerPlanInspector(() => throw new InvalidOperationException("powercfg 失败")),
            new FakePriorityInspector(AbsentFacts),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings));

        var status = service.GetStatus(new StatusRequest { IncludeGamePriorities = true });

        Assert.False(status.AntiCheatWmi.QuerySucceeded);
        Assert.Contains("WMI", status.AntiCheatWmi.Error);
        Assert.False(status.GameAffinityWmi.QuerySucceeded);
        Assert.False(status.PowerPlan.QuerySucceeded);
        // 其余分节不受影响
        Assert.Equal(2, status.GameListCount);
        Assert.Equal(2, status.GamePriorities.Count);
        Assert.All(status.GamePriorities, p => Assert.False(p.On));
    }

    /// <summary>订阅三要素只缺 binding 时不算已开启（P1 完整组合语义）。</summary>
    [Fact]
    public void GetStatus_MissingBinding_NotComplete()
    {
        WmiSubscriptionState NoBinding(string f, string c) => new()
        {
            FilterName = f,
            ConsumerName = c,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = false,
        };

        var service = new OptimizerStatusService(
            new FakeWmiInspector(NoBinding),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(AbsentFacts),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.False(status.AntiCheatWmi.IsComplete);
        Assert.False(status.GameAffinityWmi.IsComplete);
    }

    [Fact]
    public void GetStatus_GamePriorities_MatchedPerProcess()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(p => p == "game1.exe"
                ? OwnedFacts(p, CpuPriority.High, IoPriority.High)
                : AbsentFacts(p)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings));

        var status = service.GetStatus(new StatusRequest { IncludeGamePriorities = true });

        Assert.True(status.GamePriorities.Single(p => p.Process == "game1.exe").On);
        Assert.False(status.GamePriorities.Single(p => p.Process == "game2.exe").On);
    }

    [Fact]
    public void GetStatus_SettingsFallback_ReasonSurfaced()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(AbsentFacts),
            new FakeHardwareInspector(),
            new FixedStore(DefaultSettings.Create(), SettingsSource.Defaults, SettingsLoadOutcome.Missing));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.Equal(SettingsSource.Defaults, status.SettingsSource);
        // CFG-01：状态页需要加载结局才能区分"文件不存在"与"配置不可读"。
        Assert.Equal(SettingsLoadOutcome.Missing, status.SettingsOutcome);
        // FixedStore 不带 reason；JsonGameSettingsStore 的回退原因在存储测试中覆盖
        Assert.Equal(12, status.GameListCount);
        Assert.Equal(12, status.Games.Count);
    }

    // ---- IFEO-01：所有权归类（Owned / Drift / Foreign / Missing）----

    /// <summary>归类纯函数矩阵：无值 Missing；有值无备份 Foreign；有备份且两值与配置一致 Owned；其余 Drift。</summary>
    [Theory]
    [InlineData(false, false, null, null, false, IfeoPriorityOwnership.Missing)]  // 无值无备份
    [InlineData(false, false, null, null, true, IfeoPriorityOwnership.Missing)]    // 无值（备份残留，现网已被外部清空）
    [InlineData(true, true, 3, 3, false, IfeoPriorityOwnership.Foreign)]           // 有值无备份（值与配置一致也不算本工具写入）
    [InlineData(true, false, 3, null, false, IfeoPriorityOwnership.Foreign)]       // 单值无备份同样外部
    [InlineData(true, true, 3, 3, true, IfeoPriorityOwnership.Owned)]              // 有备份且两值与配置一致
    [InlineData(true, true, 2, 3, true, IfeoPriorityOwnership.Drift)]              // CPU 值与配置不一致
    [InlineData(true, true, 3, 2, true, IfeoPriorityOwnership.Drift)]              // Io 值与配置不一致
    [InlineData(true, false, 3, null, true, IfeoPriorityOwnership.Drift)]          // 有备份但只剩一个值
    [InlineData(false, true, null, 2, true, IfeoPriorityOwnership.Drift)]          // 有备份但只剩 Io 值
    [InlineData(true, true, null, 3, true, IfeoPriorityOwnership.Drift)]           // 值为非整数类型，不可比
    public void ClassifyOwnership_SeparatesOwnedFromDriftForeignMissing(
        bool cpuPresent, bool ioPresent, int? cpuValue, int? ioValue, bool ownedBackup,
        IfeoPriorityOwnership expected)
    {
        Assert.Equal(
            expected,
            GamePriorityStatus.ClassifyOwnership(cpuPresent, ioPresent, cpuValue, ioValue, ownedBackup, expectedCpu: 3, expectedIo: 3));
    }

    /// <summary>状态用例按当前配置归类：一致 Owned，不一致 Drift（IFEO-01）。</summary>
    [Fact]
    public void GetStatus_GamePriorities_ClassifiedAgainstCurrentConfig()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(p => p switch
            {
                // game1 配置 High/High：现网两值一致 → Owned
                "game1.exe" => OwnedFacts(p, CpuPriority.High, IoPriority.High),
                // game2 配置 Normal/Low：现网 AboveNormal/Normal → Drift
                "game2.exe" => OwnedFacts(p, CpuPriority.AboveNormal, IoPriority.Normal),
                _ => AbsentFacts(p),
            }),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings));

        var status = service.GetStatus(new StatusRequest { IncludeGamePriorities = true });

        Assert.Equal(IfeoPriorityOwnership.Owned, status.GamePriorities.Single(p => p.Process == "game1.exe").Ownership);
        Assert.Equal(IfeoPriorityOwnership.Drift, status.GamePriorities.Single(p => p.Process == "game2.exe").Ownership);
    }

    /// <summary>外部值即使与配置一致也不算本工具写入（所有权看备份，不看值）：开关回填为关（IFEO-01）。</summary>
    [Fact]
    public void GetStatus_GamePriorities_ForeignValuesNeverCountAsOwned()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(p => ForeignFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings));

        var status = service.GetStatus(new StatusRequest { IncludeGamePriorities = true });

        Assert.All(status.GamePriorities, p =>
        {
            Assert.Equal(IfeoPriorityOwnership.Foreign, p.Ownership);
            Assert.False(p.On);
        });
    }
}
