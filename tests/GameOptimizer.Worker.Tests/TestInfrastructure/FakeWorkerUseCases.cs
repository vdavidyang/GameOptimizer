using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Worker.Tests.TestInfrastructure;

/// <summary>
/// <see cref="IWorkerUseCases"/> 的测试替身：结果可设定、调用可回溯，
/// 让退出码矩阵的每个分支都能被确定性注入（真实实现装配的 WMI / 注册表 / 进程操作一概不触）。
/// </summary>
internal sealed class FakeWorkerUseCases : IWorkerUseCases
{
    /// <summary>迁移命令期望的 Worker 绝对路径（替身值，不落盘）。</summary>
    public const string DefaultWorkerPath = @"C:\GameOptimizer\Worker\GameOptimizer.Worker.exe";

    private readonly List<string> _calls = [];

    /// <summary>含一条游戏与一条反作弊项的配置，用于断言回调命令各自取用正确的列表。</summary>
    public static OptimizerSettings SampleSettings { get; } = new()
    {
        Games = [new GameDefinition { Name = "测试游戏", Process = "testgame.exe" }],
        AntiCheat = [new AntiCheatDefinition { Name = "测试反作弊", Process = "testac.exe" }],
    };

    public string? WorkerPath { get; init; } = DefaultWorkerPath;
    public SettingsLoadResult SettingsResult { get; init; } = new() { Settings = SampleSettings };
    public RuntimeOptimizationResult AntiCheatResult { get; init; } = OptimizationCompleted();
    public RuntimeOptimizationResult GameAffinityResult { get; init; } = OptimizationCompleted();
    public GameExitPowerPlanResult RestorePowerPlanResult { get; init; } = new(
        GameExitPowerPlanOutcome.SkippedPlanNotActive, "当前活动方案不是游戏专用电源计划；无需还原");
    public GameLaunchPowerPlanResult ActivatePowerPlanResult { get; init; } = new(
        GameLaunchPowerPlanOutcome.SkippedPlanAlreadyActive, "当前活动方案已是游戏专用电源计划；无需激活");
    public WmiMigrationResult MigrateResult { get; init; } = MigrationSucceeded();
    public UninstallResult UninstallResult { get; init; } = UninstallSucceeded();
    public DiagnosticsReport SelfCheckResult { get; init; } = HealthySelfCheck();
    public OptimizerStatus StatusResult { get; init; } = HealthyStatus();

    /// <summary>ERR-05：非 null 时 selfcheck 抛出该异常（命令处理函数兜底矩阵）。</summary>
    public Exception? SelfCheckFailure { get; init; }
    public StateSnapshotExportResult ExportStateResult { get; init; } = ExportSucceeded();
    public StateSnapshotRestoreOutcome RestoreStateOutcome { get; init; } = RestoreSucceeded();
    public StateSnapshotVerifyOutcome VerifyStateOutcome { get; init; } = VerifyConsistent();
    public BrokerResponse BrokerResult { get; init; } = new(
        BrokerProtocol.CurrentVersion,
        Guid.Empty,
        BrokerOutcomeCode.Applied);

    /// <summary>按调用顺序记录进入过的接缝方法。</summary>
    public IReadOnlyList<string> Calls => _calls;

    public IReadOnlyList<AntiCheatDefinition>? ReceivedAntiCheatTargets { get; private set; }
    public IReadOnlyList<GameDefinition>? ReceivedGames { get; private set; }
    public IReadOnlyList<GameDefinition>? ReceivedRestoreGames { get; private set; }
    public string? ReceivedMigrateWorkerPath { get; private set; }
    public string? ReceivedExportPath { get; private set; }
    public string? ReceivedRestorePath { get; private set; }
    public StateRestoreOptions? ReceivedRestoreOptions { get; private set; }
    public string? ReceivedVerifyPath { get; private set; }

    /// <summary>selfcheck 的健康报告现场（分节可注入失败以锁定日志留痕）。</summary>
    public static DiagnosticsReport HealthySelfCheck(
        DiagnosticsSection<SystemCapabilities>? system = null,
        DiagnosticsSection<PowerSupplyStatus>? powerSupply = null,
        DiagnosticsSection<ProcessorTopology>? processorTopology = null,
        WmiSubscriptionState? antiCheatWmi = null,
        WmiSubscriptionState? gameAffinityWmi = null,
        WmiSubscriptionState? gameExitWmi = null,
        WmiSubscriptionState? gameLaunchWmi = null,
        PowerPlanStatus? powerPlan = null,
        DiagnosticsSection<IReadOnlyList<string>>? ifeoBackups = null,
        DiagnosticsSection<IfeoOwnershipDiagnostics>? ifeoOwnership = null,
        DataDirectoryAclStatus? acl = null,
        DiagnosticsSection<SettingsDiagnostics>? settings = null,
        DiagnosticsSection<SystemHealthReport>? systemHealth = null) => new()
    {
        Version = "1.0.0",
        GeneratedAt = DateTimeOffset.Now,
        UserName = "tester",
        IsElevated = true,
        DataDirectory = @"C:\ProgramData\GameOptimizer",
        System = system ?? DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(8)),
        PowerSupply = powerSupply ?? DiagnosticsSection<PowerSupplyStatus>.Ok(new PowerSupplyStatus
        {
            State = PowerSupplyState.Ac,
            HasBattery = true,
            BatteryPercent = 100,
        }),
        ProcessorTopology = processorTopology ?? DiagnosticsSection<ProcessorTopology>.Ok(new ProcessorTopology
        {
            LogicalProcessorCount = 16,
            PhysicalCoreCount = 8,
            EfficiencyClasses = [0],
            PerformanceCoreCount = 8,
            ProcessorGroupCount = 1,
            MaxProcessorsPerGroup = 64,
            CurrentProcessAffinityMask = 0xFFFF,
            CurrentAffinityKnown = true,
        }),
        AntiCheatWmi = antiCheatWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        },
        GameAffinityWmi = gameAffinityWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        },
        GameExitWmi = gameExitWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
        },
        GameLaunchWmi = gameLaunchWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameLaunchWmiFilterName,
            ConsumerName = KnownIdentifiers.GameLaunchWmiConsumerName,
        },
        PowerPlan = powerPlan ?? new PowerPlanStatus { Exists = true, Guid = KnownIdentifiers.GamePowerPlanGuid, IsActive = true },
        IfeoBackups = ifeoBackups ?? DiagnosticsSection<IReadOnlyList<string>>.Ok(["testgame.exe"]),
        IfeoOwnership = ifeoOwnership ?? DiagnosticsSection<IfeoOwnershipDiagnostics>.Ok(new IfeoOwnershipDiagnostics { ConfigUsable = true }),
        Worker = DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(DefaultWorkerPath, Exists: true)),
        DataDirectoryAcl = acl ?? new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        },
        Settings = settings ?? DiagnosticsSection<SettingsDiagnostics>.Ok(
            new SettingsDiagnostics(SettingsSource.File, null, [], 1, 1)),
        // FEAT-29：selfcheck 日志矩阵不消费体检分节，默认给空报告（专用用例注入逐项结论）。
        SystemHealth = systemHealth ?? DiagnosticsSection<SystemHealthReport>.Ok(new SystemHealthReport([])),
    };

    public static RuntimeOptimizationResult OptimizationCompleted(params ProcessOptimizationResult[] items) =>
        new(EnvironmentSupported: true, UnsupportedReason: null, items);

    /// <summary>结构性拒绝：环境不支持且不触碰任何进程（反作弊分支由超过 64 逻辑核心触发）。</summary>
    public static RuntimeOptimizationResult StructurallyRefused(string reason = "当前逻辑核心数为 128（超过 64 核心需要处理器组支持，暂未支持）。") =>
        new(EnvironmentSupported: false, UnsupportedReason: reason, []);

    public static OptimizerStatus HealthyStatus(
        PowerPlanStatus? powerPlan = null,
        WmiSubscriptionState? gameExitWmi = null,
        WmiSubscriptionState? gameLaunchWmi = null) => new()
    {
        AntiCheatWmi = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        },
        GameAffinityWmi = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
        },
        GameExitWmi = gameExitWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
        },
        GameLaunchWmi = gameLaunchWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameLaunchWmiFilterName,
            ConsumerName = KnownIdentifiers.GameLaunchWmiConsumerName,
        },
        PowerPlan = powerPlan ?? new PowerPlanStatus { Exists = true, IsActive = true },
        PowerSupply = new PowerSupplyStatus { State = PowerSupplyState.Ac },
        Topology = new ProcessorTopology
        {
            QuerySucceeded = true,
            LogicalProcessorCount = 8,
            PhysicalCoreCount = 4,
            ProcessorGroupCount = 1,
            EfficiencyClasses = [0],
        },
        Games = SampleSettings.Games,
        GameListCount = SampleSettings.Games.Count,
        SettingsOutcome = SettingsLoadOutcome.Ok,
        SettingsSource = SettingsSource.File,
        GamePriorities = [],
        HealthAttention = HealthAttentionStatus.Unavailable,
        Heartbeat = HeartbeatStatus.NotRequested,
    };

    public static ProcessOptimizationResult Item(string target, OperationStatus status, string message = "test item") =>
        new(target, 1234, status, message);

    public static WmiMigrationResult MigrationSucceeded() =>
        new(true, null, [new WmiMigrationItemResult("反作弊自动优化", WmiMigrationOutcome.Migrated)], [], 0);

    public static WmiMigrationResult MigrationFailed() =>
        new(
            false,
            "终验失败：仍有消费者引用旧脚本",
            [new WmiMigrationItemResult("反作弊自动优化", WmiMigrationOutcome.Failed, "创建筛选器失败")],
            ["设置加载回退内置默认"],
            1);

    public static UninstallResult UninstallSucceeded() =>
        new(true, [new UninstallStepResult("移除反作弊自动优化 WMI 订阅", true)]);

    public static UninstallResult UninstallFailed() =>
        new(false, [new UninstallStepResult("删除游戏电源计划并恢复原活动方案", false, "powercfg 失败（退出码 1）")]);

    public static StateSnapshotExportResult ExportSucceeded() =>
        new(true, @"C:\ProgramData\GameOptimizer\snapshots\state-20261024-120000.json", null, new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            ToolVersion = "1.0.0",
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Ok },
            Ifeo = [new SnapshotIfeoEntry { Process = "testgame.exe" }],
            WmiSubscriptions = [new SnapshotWmiSubscription
            {
                FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            }],
            PowerPlan = new SnapshotPowerPlan { Exists = true, IsActive = true },
        });

    public static StateSnapshotRestoreOutcome RestoreSucceeded() =>
        new(true, null, new StateRestoreResult
        {
            Items =
            [
                StateRestoreItemResult.Executed("games.json", "已按快照写回配置"),
                StateRestoreItemResult.Skipped("testgame.exe", "现网已与快照一致，零写入"),
            ],
        });

    public static StateSnapshotRestoreOutcome RestorePreview() =>
        new(true, null, new StateRestoreResult
        {
            DryRun = true,
            Items =
            [
                StateRestoreItemResult.Planned("games.json", "将按快照内容写回 games.json（现有文件先备份）"),
                StateRestoreItemResult.Planned("testgame.exe", "将按快照写入 IFEO 优先级（写前记录现网原值）"),
            ],
        });

    public static StateSnapshotRestoreOutcome RestoreFailed() =>
        new(true, null, new StateRestoreResult
        {
            Items = [StateRestoreItemResult.Fail("testgame.exe", "按快照写入 IFEO 优先级失败（现网值保持原样）：注入失败")],
        });

    public static StateSnapshotRestoreOutcome RestoreLoadFailed() =>
        StateSnapshotRestoreOutcome.LoadFailed("状态快照文件不存在：注入路径");

    public static StateSnapshotVerifyOutcome VerifyConsistent() =>
        new(true, null, new StateSnapshotVerification
        {
            VerifiedAt = DateTimeOffset.Now,
            Settings = StateVerificationStatus.Match,
            Ifeo = [new StateIfeoVerification("testgame.exe", StateVerificationStatus.Match)],
            Wmi = [new StateWmiVerification(KnownIdentifiers.AntiCheatWmiFilterName, StateVerificationStatus.Match)],
            PowerPlan = StateVerificationStatus.Match,
        });

    public static StateSnapshotVerifyOutcome VerifyDiverged() =>
        new(true, null, new StateSnapshotVerification
        {
            VerifiedAt = DateTimeOffset.Now,
            Settings = StateVerificationStatus.Match,
            Ifeo = [new StateIfeoVerification("testgame.exe", StateVerificationStatus.Differs)],
            Wmi = [new StateWmiVerification(
                KnownIdentifiers.AntiCheatWmiFilterName, StateVerificationStatus.LiveQueryFailed)],
            PowerPlan = StateVerificationStatus.Match,
        });

    public SettingsLoadResult LoadSettings()
    {
        _calls.Add(nameof(LoadSettings));
        return SettingsResult;
    }

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets)
    {
        _calls.Add(nameof(OptimizeAntiCheat));
        ReceivedAntiCheatTargets = targets;
        return AntiCheatResult;
    }

    public RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games)
    {
        _calls.Add(nameof(OptimizeGameAffinity));
        ReceivedGames = games;
        return GameAffinityResult;
    }

    public GameExitPowerPlanResult RestorePowerPlanOnGameExit(IReadOnlyList<GameDefinition> games)
    {
        _calls.Add(nameof(RestorePowerPlanOnGameExit));
        ReceivedRestoreGames = games;
        return RestorePowerPlanResult;
    }

    public GameLaunchPowerPlanResult ActivatePowerPlanOnGameLaunch()
    {
        _calls.Add(nameof(ActivatePowerPlanOnGameLaunch));
        return ActivatePowerPlanResult;
    }

    public WmiMigrationResult MigrateWmi(string workerPath)
    {
        _calls.Add(nameof(MigrateWmi));
        ReceivedMigrateWorkerPath = workerPath;
        return MigrateResult;
    }

    public UninstallResult Uninstall()
    {
        _calls.Add(nameof(Uninstall));
        return UninstallResult;
    }

    public DiagnosticsReport SelfCheck()
    {
        _calls.Add(nameof(SelfCheck));
        if (SelfCheckFailure is not null)
        {
            throw SelfCheckFailure;
        }

        return SelfCheckResult;
    }

    public OptimizerStatus GetStatus()
    {
        _calls.Add(nameof(GetStatus));
        return StatusResult;
    }

    public StateSnapshotExportResult ExportState(string? path)
    {
        _calls.Add(nameof(ExportState));
        ReceivedExportPath = path;
        return ExportStateResult;
    }

    public StateSnapshotRestoreOutcome RestoreState(string path, StateRestoreOptions options)
    {
        _calls.Add(nameof(RestoreState));
        ReceivedRestorePath = path;
        ReceivedRestoreOptions = options;
        return RestoreStateOutcome;
    }

    public StateSnapshotVerifyOutcome VerifyState(string path)
    {
        _calls.Add(nameof(VerifyState));
        ReceivedVerifyPath = path;
        return VerifyStateOutcome;
    }

    public BrokerResponse ApplyBrokerIfeoPriority(BrokerRequest request)
    {
        _calls.Add(nameof(ApplyBrokerIfeoPriority));
        return BrokerResult with { RequestId = request.RequestId };
    }
}
