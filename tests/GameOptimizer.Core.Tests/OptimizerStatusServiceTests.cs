using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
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

        var service = CreateService(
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
        var service = CreateService(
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
        var service = CreateService(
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

        var service = CreateService(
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

        var service = CreateService(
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
        var service = CreateService(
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
        var service = CreateService(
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
        var service = CreateService(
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
        var service = CreateService(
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

    // ---- FEAT-24 健康提醒判定：与健康修复计划同向的可修复项面 ----

    private const string WorkerPath = @"C:\Program Files\GameOptimizer\GameOptimizer.Worker.exe";

    /// <summary>反作弊订阅的当前配置期望（WQL + 回调命令行，SEC-05 同口径）。</summary>
    private static (string Query, string CommandLine) ExpectedAntiCheat()
    {
        var query = AntiCheatSubscriptionService.BuildExpectedQuery(TestSettings.AntiCheat);
        var command = WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat).CommandLine;
        return (query, command);
    }

    /// <summary>游戏相关性订阅的当前配置期望（WQL + 回调命令行）。</summary>
    private static (string Query, string CommandLine) ExpectedAffinity()
    {
        var query = GameAffinitySubscriptionService.BuildExpectedQuery(TestSettings.Games);
        var command = WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity).CommandLine;
        return (query, command);
    }

    /// <summary>游戏退出还原订阅的当前配置期望（WQL + 回调命令行，FEAT-27 提醒面）。</summary>
    private static (string Query, string CommandLine) ExpectedGameExit()
    {
        var query = GameExitSubscriptionService.BuildExpectedQuery(TestSettings.Games);
        var command = WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandRestorePowerPlan).CommandLine;
        return (query, command);
    }

    /// <summary>游戏启动激活订阅的当前配置期望（WQL + 回调命令行，FEAT-27 提醒面）。</summary>
    private static (string Query, string CommandLine) ExpectedGameLaunch()
    {
        var query = GameLaunchSubscriptionService.BuildExpectedQuery(TestSettings.Games);
        var command = WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandActivatePowerPlan).CommandLine;
        return (query, command);
    }

    /// <summary>四条订阅一律按当前配置期望返回齐全状态（健康提醒判定的健康背景，FEAT-27）。</summary>
    private static WmiSubscriptionState CompleteExpected(string filterName, string consumerName)
    {
        var (query, command) = filterName switch
        {
            _ when filterName == KnownIdentifiers.AntiCheatWmiFilterName => ExpectedAntiCheat(),
            _ when filterName == KnownIdentifiers.GameAffinityWmiFilterName => ExpectedAffinity(),
            _ when filterName == KnownIdentifiers.GameExitWmiFilterName => ExpectedGameExit(),
            _ => ExpectedGameLaunch(),
        };
        return CompleteWith(filterName, consumerName, query, command);
    }

    private static WmiSubscriptionState CompleteWith(
        string filterName, string consumerName, string query, string commandLine) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };

    private static WmiSubscriptionState CompleteDrifted(string filterName, string consumerName) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = "SELECT * FROM MSFT_OtherTool",
        ConsumerCommandLine = @"C:\other\tool.exe watch",
    };

    [Fact]
    public void GetStatus_HealthySystem_HealthAttentionHasNoSubjects()
    {
        var service = CreateService(
            new FakeWmiInspector(CompleteExpected),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.True(attention.JudgmentAvailable);
        Assert.False(attention.HasRepairableItems);
        Assert.Empty(attention.Subjects);
    }

    [Fact]
    public void GetStatus_PartialSubscription_SurfaceHealthAttentionSubject()
    {
        var antiCheat = ExpectedAntiCheat();
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => filter == KnownIdentifiers.AntiCheatWmiFilterName
                ? new WmiSubscriptionState
                {
                    FilterName = filter,
                    ConsumerName = consumer,
                    FilterExists = true,
                    FilterQuery = antiCheat.Query,
                }
                : CompleteExpected(filter, consumer)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.True(attention.HasRepairableItems);
        Assert.Equal(["反作弊自动优化订阅"], attention.Subjects);
    }

    [Fact]
    public void GetStatus_ForeignSubscriptionContent_SurfaceHealthAttentionSubject()
    {
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => filter == KnownIdentifiers.AntiCheatWmiFilterName
                ? CompleteDrifted(filter, consumer)
                : CompleteExpected(filter, consumer)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.Equal(["反作弊自动优化订阅"], attention.Subjects);
    }

    [Fact]
    public void GetStatus_PartialGameExitSubscription_SurfaceHealthAttentionSubject()
    {
        // FEAT-27：opt-in 订阅存在（用户已开启）但结构不完整 → 提醒主题；"未开启 + Absent"才是正常态。
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => filter == KnownIdentifiers.GameExitWmiFilterName
                ? new WmiSubscriptionState
                {
                    FilterName = filter,
                    ConsumerName = consumer,
                    FilterExists = true,
                    FilterQuery = "OLD",
                }
                : CompleteExpected(filter, consumer)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.True(attention.HasRepairableItems);
        Assert.Equal(["游戏退出还原订阅"], attention.Subjects);
    }

    [Fact]
    public void GetStatus_AbsentOptInSubscriptions_AreNotAttentionSubjects()
    {
        // FEAT-27 定案：退出还原 / 启动激活订阅未开启（Absent）是正常态 —— 提醒面不出主题；
        // 状态模型仍携带退出还原订阅的现网事实（FEAT-24 判定的输入），状态页呈现边界不变。
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => filter is KnownIdentifiers.GameExitWmiFilterName
                or KnownIdentifiers.GameLaunchWmiFilterName
                ? new WmiSubscriptionState { FilterName = filter, ConsumerName = consumer }
                : CompleteExpected(filter, consumer)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            worker: new WorkerInstallation(WorkerPath));

        var status = service.GetStatus(StatusRequest.Default);
        var attention = status.HealthAttention;

        Assert.False(status.GameExitWmi.IsComplete);
        Assert.True(attention.JudgmentAvailable);
        Assert.False(attention.HasRepairableItems);
        Assert.Empty(attention.Subjects);
    }

    [Fact]
    public void GetStatus_EmptyTargetList_ShouldDisable_IsNotAHealthAttentionSubject()
    {
        // 空列表的"应禁用"由启动核对自动收敛（WMI-02），不需要用户感知 —— 提醒面刻意不含它。
        var emptySettings = new OptimizerSettings();
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => CompleteDrifted(filter, consumer)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(emptySettings),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.True(attention.JudgmentAvailable);
        Assert.False(attention.HasRepairableItems);
    }

    [Fact]
    public void GetStatus_AclDrift_SurfaceHealthAttentionSubject()
    {
        var service = CreateService(
            new FakeWmiInspector(CompleteExpected),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            aclInspector: new HealthyAclInspector
            {
                Status = new DataDirectoryAclStatus { DirectoryExists = true, UsersReadOnly = false },
            },
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.Equal(["数据目录 ACL"], attention.Subjects);
    }

    [Fact]
    public void GetStatus_CorruptConfig_HealthAttentionUnavailable()
    {
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => CompleteDrifted(filter, consumer)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings, outcome: SettingsLoadOutcome.Corrupt),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        // CFG-01：配置不可作为判定依据 —— 不出卡（不猜）。
        Assert.False(attention.JudgmentAvailable);
        Assert.False(attention.HasRepairableItems);
    }

    [Fact]
    public void GetStatus_SubscriptionQueryFailed_HealthAttentionUnavailable()
    {
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => WmiSubscriptionState.Failed(filter, consumer, "拒绝访问")),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        Assert.False(attention.JudgmentAvailable);
    }

    [Fact]
    public void GetStatus_AclQueryFailed_HealthAttentionUnavailable()
    {
        var antiCheat = ExpectedAntiCheat();
        var service = CreateService(
            new FakeWmiInspector((filter, consumer) => CompleteWith(filter, consumer, antiCheat.Query, antiCheat.CommandLine)),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings),
            aclInspector: new HealthyAclInspector { Status = DataDirectoryAclStatus.Failed("拒绝访问") },
            worker: new WorkerInstallation(WorkerPath));

        var attention = service.GetStatus(StatusRequest.Default).HealthAttention;

        // ACL 查询失败 = 无法确认"没有可修复项"：保守折算为不出卡。
        Assert.False(attention.JudgmentAvailable);
    }

    // ---- FEAT-37 回调心跳：一次有界事件尾部读取 + 健康提醒主题 ----

    private static readonly DateTimeOffset HeartbeatNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.FromHours(8));

    private static OptimizationEvent HeartbeatEvent(DateTimeOffset at, string operation, OperationStatus status) =>
        new(at, operation, "目标", 1234, status) { Version = 2, Source = OptimizationEventSource.Worker };

    private static OptimizerStatusService CreateHeartbeatService(
        IReadOnlyList<OptimizationEvent>? events,
        Exception? failure = null,
        bool enabled = true,
        SettingsLoadOutcome outcome = SettingsLoadOutcome.Ok,
        Func<string, string, WmiSubscriptionState>? wmi = null,
        FakeEventLog? log = null)
    {
        log ??= new FakeEventLog(events, failure);
        return CreateService(
            new FakeWmiInspector(wmi ?? CompleteExpected),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true }),
            new FakePriorityInspector(p => OwnedFacts(p, CpuPriority.High, IoPriority.High)),
            new FakeHardwareInspector(),
            new FixedStore(TestSettings, outcome: outcome),
            eventLog: log,
            heartbeatPreferences: new FakeHeartbeatPreferences { Enabled = enabled },
            timeProvider: new FixedTimeProvider(HeartbeatNow),
            worker: new WorkerInstallation(WorkerPath));
    }

    [Fact]
    public void GetStatus_HeartbeatNotRequested_ZeroEventLogRead()
    {
        var log = new FakeEventLog([HeartbeatEvent(HeartbeatNow, KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.Succeeded)]);
        var service = CreateHeartbeatService(null, log: log);

        var status = service.GetStatus(StatusRequest.Default);

        Assert.Equal(HeartbeatAvailability.NotRequested, status.Heartbeat.Availability);
        Assert.Null(status.Heartbeat.Summary);
        Assert.Equal(0, log.ReadCalls);
    }

    [Fact]
    public void GetStatus_HeartbeatDisabled_ZeroEventLogReadAndNoHeartbeatSubject()
    {
        var log = new FakeEventLog();
        var service = CreateHeartbeatService(null, enabled: false, log: log);

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        Assert.Equal(HeartbeatAvailability.Disabled, status.Heartbeat.Availability);
        Assert.False(status.Heartbeat.Enabled);
        Assert.Null(status.Heartbeat.Summary);
        Assert.Equal(0, log.ReadCalls);
        Assert.True(status.HealthAttention.JudgmentAvailable);
        Assert.DoesNotContain("自动优化回调心跳", status.HealthAttention.Subjects);
    }

    [Fact]
    public void GetStatus_HeartbeatFreshSuccess_ReportsNormalWithoutHeartbeatSubject()
    {
        var lastSuccess = HeartbeatNow.AddHours(-1);
        var service = CreateHeartbeatService(
            [HeartbeatEvent(lastSuccess, KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.Succeeded)]);

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        Assert.Equal(HeartbeatAvailability.Available, status.Heartbeat.Availability);
        var command = Assert.Single(
            status.Heartbeat.Summary!.Commands,
            c => c.Operation == KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.Normal, command.State);
        Assert.Equal(lastSuccess, command.LastSuccessAt);
        Assert.Equal(1, command.Events);
        Assert.Equal(1, command.Succeeded);

        // 其余期望命令从未触发（零事件）不提醒；四条订阅齐全且无漂移 → 健康面为空。
        Assert.True(status.HealthAttention.JudgmentAvailable);
        Assert.DoesNotContain("自动优化回调心跳", status.HealthAttention.Subjects);
    }

    [Fact]
    public void GetStatus_HeartbeatExactlyAtThreshold_StillNormal()
    {
        var service = CreateHeartbeatService(
            [HeartbeatEvent(HeartbeatNow.AddDays(-7), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.Succeeded)]);

        var command = Assert.Single(
            service.GetStatus(new StatusRequest { IncludeHeartbeat = true }).Heartbeat.Summary!.Commands,
            c => c.Operation == KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

        // 阈值判定是"超过"（严格大于）：恰好 7 天仍在阈值内。
        Assert.Equal(HeartbeatCommandState.Normal, command.State);
    }

    [Fact]
    public void GetStatus_HeartbeatStaleSuccess_SurfacesHeartbeatHealthSubject()
    {
        var service = CreateHeartbeatService(
            [HeartbeatEvent(HeartbeatNow.AddDays(-8), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.Succeeded)]);

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        var command = Assert.Single(
            status.Heartbeat.Summary!.Commands,
            c => c.Operation == KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.Stale, command.State);
        Assert.True(status.Heartbeat.Summary.NeedsAttention);
        Assert.Contains("自动优化回调心跳", status.HealthAttention.Subjects);
    }

    [Fact]
    public void GetStatus_HeartbeatCallbacksNeverSucceeded_SurfacesHeartbeatHealthSubject()
    {
        var service = CreateHeartbeatService(
            [HeartbeatEvent(HeartbeatNow.AddHours(-2), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, OperationStatus.Failed)]);

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        var command = Assert.Single(
            status.Heartbeat.Summary!.Commands,
            c => c.Operation == KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.NeverSucceeded, command.State);
        Assert.Equal(1, command.Events);
        Assert.Equal(0, command.Succeeded);
        Assert.Contains("自动优化回调心跳", status.HealthAttention.Subjects);
    }

    [Fact]
    public void GetStatus_HeartbeatEventLogUnreadable_UnavailableAndNoHeartbeatSubject()
    {
        var service = CreateHeartbeatService([], failure: new IOException("记录文件不可读"));

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        Assert.Equal(HeartbeatAvailability.Unavailable, status.Heartbeat.Availability);
        Assert.Contains("事件记录读取失败", status.Heartbeat.UnavailableReason);
        Assert.Contains("记录文件不可读", status.Heartbeat.UnavailableReason);
        Assert.Null(status.Heartbeat.Summary);
        // 心跳不可用不使健康判定失效：心跳卡如实呈现原因，健康中心没有心跳修复项。
        Assert.True(status.HealthAttention.JudgmentAvailable);
        Assert.DoesNotContain("自动优化回调心跳", status.HealthAttention.Subjects);
    }

    [Fact]
    public void GetStatus_HeartbeatWithCorruptConfig_UnavailableAndZeroRead()
    {
        var log = new FakeEventLog();
        var service = CreateHeartbeatService(null, outcome: SettingsLoadOutcome.Corrupt, log: log);

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        Assert.Equal(HeartbeatAvailability.Unavailable, status.Heartbeat.Availability);
        Assert.Contains("自动优化已暂停", status.Heartbeat.UnavailableReason);
        Assert.Equal(0, log.ReadCalls);
    }

    [Fact]
    public void GetStatus_HeartbeatAbsentSubscription_ReportedNotExpected()
    {
        var service = CreateHeartbeatService(
            [],
            wmi: (filter, consumer) => filter == KnownIdentifiers.AntiCheatWmiFilterName
                ? new WmiSubscriptionState { FilterName = filter, ConsumerName = consumer }
                : CompleteExpected(filter, consumer));

        var status = service.GetStatus(new StatusRequest { IncludeHeartbeat = true });

        var command = Assert.Single(
            status.Heartbeat.Summary!.Commands,
            c => c.Operation == KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
        Assert.Equal(HeartbeatCommandState.NotExpected, command.State);
        Assert.False(status.Heartbeat.Summary.NeedsAttention);
    }

    /// <summary>布景装配（FEAT-24）：原五参构造点统一走本助手，健康提醒判定所需的 ACL / 位置 / Worker
    /// 缺省为健康现场（既有用例零断言改动即可全绿）。FEAT-37：心跳依赖缺省为"关闭记录读取的空假件"，
    /// 既有用例（不请求心跳）零事件记录读取。</summary>
    private static OptimizerStatusService CreateService(
        IWmiSubscriptionInspector wmiInspector,
        IPowerPlanInspector powerPlanInspector,
        IProcessPriorityInspector priorityInspector,
        ISystemHardwareInspector hardwareInspector,
        IGameSettingsStore settingsStore,
        IDataDirectoryAclInspector? aclInspector = null,
        IGameDataLocations? locations = null,
        WorkerInstallation? worker = null,
        IOptimizationEventLog? eventLog = null,
        IHeartbeatPreferences? heartbeatPreferences = null,
        TimeProvider? timeProvider = null) => new(
            wmiInspector,
            powerPlanInspector,
            priorityInspector,
            hardwareInspector,
            settingsStore,
            aclInspector ?? new HealthyAclInspector(),
            locations ?? new FixedLocations(),
            worker ?? new WorkerInstallation(@"C:\Program Files\GameOptimizer\GameOptimizer.Worker.exe"),
            eventLog ?? new FakeEventLog(),
            heartbeatPreferences ?? new FakeHeartbeatPreferences(),
            timeProvider ?? TimeProvider.System);

    /// <summary>事件记录假件（FEAT-37）：返回预置事件或抛出读取失败；读取次数供"零查询"断言。</summary>
    private sealed class FakeEventLog(
        IReadOnlyList<OptimizationEvent>? events = null,
        Exception? failure = null) : IOptimizationEventLog
    {
        public int ReadCalls { get; private set; }

        public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events) => OptimizationEventAppendResult.Ok;

        public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount)
        {
            ReadCalls++;
            return failure is not null ? throw failure : events ?? [];
        }
    }

    /// <summary>心跳偏好假件（FEAT-37）：默认开、阈值 7 天。</summary>
    private sealed class FakeHeartbeatPreferences : IHeartbeatPreferences
    {
        public bool Enabled { get; set; } = true;

        public int StaleAfterDays { get; set; } = IHeartbeatPreferences.DefaultStaleAfterDays;

        public bool GetEnabled() => Enabled;

        public int GetStaleAfterDays() => StaleAfterDays;

        public void SaveEnabled(bool enabled) => Enabled = enabled;
    }

    /// <summary>固定时钟（FEAT-37）：心跳阈值断言不依赖真实时间。</summary>
    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>缺省 ACL 假件：已加固、查询成功（健康提醒无 ACL 主题）。</summary>
    private sealed class HealthyAclInspector : IDataDirectoryAclInspector
    {
        public DataDirectoryAclStatus Status { get; set; } = new()
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        };

        public DataDirectoryAclStatus Inspect(IGameDataLocations locations) => Status;
    }

    /// <summary>固定位置假件（路径不参与断言，仅满足接口）。</summary>
    private sealed class FixedLocations : IGameDataLocations
    {
        public string DataDirectory => @"C:\GameOptimizer";

        public string GamesJsonPath => @"C:\GameOptimizer\games.json";

        public string ProfilesJsonPath => @"C:\GameOptimizer\profiles.json";

        public string LogsDirectory => @"C:\GameOptimizer\logs";

        public string GuiLogPath => @"C:\GameOptimizer\logs\gui.log";

        public string WorkerLogPath => @"C:\GameOptimizer\logs\worker.log";

        public string OptimizationEventsPath => @"C:\GameOptimizer\logs\optimize-events.jsonl";
    }
}
