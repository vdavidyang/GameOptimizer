using System.Collections.Concurrent;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Core.Support;
using GameOptimizer.Core.Updates;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace GameOptimizer.App.Tests.TestInfrastructure;

/// <summary>
/// 测试布景：以 <see cref="Fakes"/> 的内存假实现驱动真实 Core 用例，再装配 ViewModel ——
/// 服务的组装方式对齐 App.xaml.cs 组合根的 DI 注册（同一批用例服务 + UiBusyTracker）。
/// 全部状态在内存中，不触碰真实 WMI / 注册表 / powercfg / 文件系统。
/// </summary>
internal sealed class AppTestHarness : IDisposable
{
    // MAINT-19：夹具创建的临时目录按实例登记，实例 Dispose 或测试进程退出时清理；
    // 用例仍可逐例装配全部服务（装配成本已在 App 套件 400 例 ~1s 内证明不是瓶颈）。
    private static readonly ConcurrentBag<string> TempDirectories = [];

    static AppTestHarness() =>
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            foreach (var directory in TempDirectories)
            {
                TryDeleteDirectory(directory);
            }
        };

    public const string WorkerExePath = @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe";

    public FakeSettingsStore SettingsStore { get; } = new();
    public FakeScenarioProfileStore ProfileStore { get; } = new();
    public FakeWmiSubscriptionManager WmiManager { get; } = new();
    public FakeProcessPriorityStore PriorityStore { get; } = new();
    public FakePrivilegedBrokerClient Broker { get; private set; } = null!;
    public FakePowerPlanAdapter PowerPlanAdapter { get; } = new();
    public FakePowerPlanStateStore PowerPlanStateStore { get; } = new();
    public FakePowerPlanInspector PowerPlanInspector { get; }
    public FakeProcessController Processes { get; } = new();
    public FakeRunningProcessInspector RunningProcessInspector { get; } = new();
    public FakeSystemInformation SystemInformation { get; } = new();
    public FakeSystemHardwareInspector Hardware { get; } = new();
    public FakeLoLPathProber Prober { get; } = new();
    public FakeRunningProcessScanner Scanner { get; } = new();
    public FakeGameInstallationScanner GameScanner { get; } = new();

    public GameSettingsService SettingsService { get; }
    public GamePriorityService Priorities { get; }
    public AntiCheatSubscriptionService AntiCheatSubscriptions { get; }
    public GameAffinitySubscriptionService GameAffinitySubscriptions { get; }
    public GameExitSubscriptionService GameExitSubscriptions { get; }
    public GameLaunchSubscriptionService GameLaunchSubscriptions { get; }
    public PowerPlanService PowerPlans { get; }
    public RuntimeOptimizationService RuntimeOptimization { get; }
    /// <summary>FEAT-36：运行态生效核对（只读；进程事实由假件注入，不触碰真实句柄）。</summary>
    public RuntimeVerificationService RuntimeVerification { get; }
    public GameAffinityService GameAffinity { get; }
    public OneClickOptimizationService OneClick { get; }
    public GameAffinitySubscriptionRefresher AffinityRefresher { get; }
    public AntiCheatSubscriptionRefresher AntiCheatRefresher { get; }
    public GameExitSubscriptionRefresher GameExitRefresher { get; }
    public GameLaunchSubscriptionRefresher GameLaunchRefresher { get; }
    public SubscriptionReconciliationCoordinator Reconciler { get; }
    public SettingsTransferService Transfer { get; }
    public OptimizerStatusService StatusService { get; }
    public CrossCacheService CrossCleaner { get; }
    public ScenarioProfileService ScenarioProfiles { get; }
    public WorkerInstallation Worker { get; }
    public FakeDataDirectoryAclInspector AclInspector { get; } = new();
    public FakeDataDirectoryAclRepairer AclRepairer { get; } = new();
    public FakeGameDataLocations Locations { get; } = new();
    public DiagnosticsService Diagnostics { get; }
    public WmiRecoveryCenterService Recovery { get; }
    public SupportPackageService SupportPackage { get; }

    /// <summary>FEAT-29：系统体检归类用例（探针假件可注入事实）。</summary>
    public SystemHealthCheckService SystemHealth { get; }

    public FakeSystemHealthProbe SystemHealthProbe { get; }
    public DiagnosticsReportExporter ReportExport { get; }

    /// <summary>FEAT-30：会话报告导出用例（真实写入单元，测试自选临时路径）。</summary>
    public SessionReportExporter SessionReportExport { get; } = new();
    public HealthRepairService HealthRepair { get; }
    public StateSnapshotService Snapshots { get; }
    public StateSnapshotFileStore SnapshotFiles { get; }
    public BaselineSnapshotGuard Baseline { get; }
    public StateSnapshotLibraryService SnapshotLibrary { get; }
    /// <summary>FEAT-35：配置备份目录与清单（备份目录 = 设置存储声明的 games.json 同目录）。</summary>
    public SettingsBackupService SettingsBackups { get; }
    public FakeReleaseFeed ReleaseFeed { get; } = new();
    public FakeExternalLinkLauncher ExternalLinks { get; } = new();
    /// <summary>FEAT-33：部署体检首次提示偏好与演练的 Worker 试运行假件。</summary>
    public FakeDeploymentWizardPreferences WizardPreferences { get; } = new();
    public FakeWorkerProcessRunner WorkerRunner { get; } = new();
    public FakeUpdateCheckPreferences UpdateCheckPreferences { get; } = new();
    public FakeAffinityPolicyPreferences AffinityPolicyPreferences { get; } = new();
    public FakeWmiForeignSubscriptionPreferences ForeignPolicyPreferences { get; } = new();

    /// <summary>FEAT-31：进程调度提示偏好假件（默认双关）。</summary>
    public FakeProcessSchedulingPolicyPreferences SchedulingPolicyPreferences { get; } = new();

    /// <summary>FEAT-32：IFEO 漂移自愈偏好假件（默认关）。</summary>
    public FakeIfeoDriftRepairPreferences IfeoDriftRepairPreferences { get; } = new();

    /// <summary>FEAT-32：事件记录假件（状态页的"最近一次自愈"与诊断报告分节共用；默认空）。</summary>
    public FakeOptimizationEventLog Events { get; } = new();
    public FakeWmiRecoveryInspector RecoveryInspector { get; } = new();

    public FakeHealthReminderPreferences HealthReminderPreferences { get; } = new();

    /// <summary>FEAT-37：心跳偏好假件（默认开、阈值 7 天）。</summary>
    public FakeHeartbeatPreferences HeartbeatPreferences { get; } = new();
    public FakeEventNotificationPreferences EventNotificationPreferences { get; } = new();
    public FakeEventNotificationWatcher EventNotificationWatcher { get; } = new();
    public UpdateCheckService Updates { get; }
    public GameDiscoveryService Discovery { get; }
    public UiBusyTracker Tracker { get; } = new();

    /// <summary>配置导出 / 导入用例落盘的目录（一次性临时目录，不触碰 %ProgramData%）。</summary>
    public string TransferDirectory { get; }

    public AppTestHarness(OptimizerSettings? initialSettings = null)
    {
        SettingsStore.Current = initialSettings ?? TwoGamesAndOneAntiCheat();
        TransferDirectory = Path.Combine(Path.GetTempPath(), $"GameOptimizer.TransferTests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(TransferDirectory);
        TempDirectories.Add(TransferDirectory);
        TempDirectories.Add(Locations.DataDirectory);
        SettingsStore.FilePath = Path.Combine(TransferDirectory, "games.json");
        // FEAT-35：备份服务按 locations 的 games.json 路径定位同目录备份，必须与设置存储一致。
        Locations.GamesJsonPath = SettingsStore.FilePath;

        // 真实机器总有内置"平衡"方案且一定处于活动状态（创建游戏计划前的原活动方案、删除时的回退目标）。
        PowerPlanAdapter.Schemes.Add(new FakePowerPlanAdapter.Scheme(KnownIdentifiers.BalancedPowerPlanGuid, "平衡"));
        PowerPlanAdapter.ActiveGuid = KnownIdentifiers.BalancedPowerPlanGuid;

        PowerPlanInspector = new FakePowerPlanInspector(PowerPlanAdapter);
        SettingsService = new GameSettingsService(SettingsStore);
        // FEAT-14：基线快照闸（与快照库共用同一批内存假件和临时快照目录），对齐组合根把闸注入全部写入用例。
        SnapshotFiles = new StateSnapshotFileStore(
            Path.Combine(Locations.DataDirectory, StateSnapshotFileStore.DefaultDirectoryName));
        Baseline = new BaselineSnapshotGuard(
            new StateSnapshotCapture(SettingsStore, PriorityStore, WmiManager, PowerPlanAdapter),
            SnapshotFiles);
        Priorities = new GamePriorityService(PriorityStore, Baseline);
        Broker = new FakePrivilegedBrokerClient(Priorities);
        AntiCheatSubscriptions = new AntiCheatSubscriptionService(WmiManager, Baseline);
        GameAffinitySubscriptions = new GameAffinitySubscriptionService(WmiManager, Baseline);
        GameExitSubscriptions = new GameExitSubscriptionService(WmiManager, Baseline);
        GameLaunchSubscriptions = new GameLaunchSubscriptionService(WmiManager, Baseline);
        PowerPlans = new PowerPlanService(PowerPlanAdapter, PowerPlanStateStore, Baseline);
        // FEAT-15：亲和性策略端口与拓扑探针接入两个即时优化服务（对齐组合根的注入形态）。
        RuntimeOptimization = new RuntimeOptimizationService(Processes, SystemInformation, AffinityPolicyPreferences, Hardware);
        RuntimeVerification = new RuntimeVerificationService(
            SettingsStore, Processes, RunningProcessInspector, SystemInformation,
            AffinityPolicyPreferences, Hardware, SchedulingPolicyPreferences);
        GameAffinity = new GameAffinityService(Processes, AffinityPolicyPreferences, Hardware);
        OneClick = new OneClickOptimizationService(AntiCheatSubscriptions, GameAffinitySubscriptions, Priorities, PowerPlans, RuntimeOptimization, Baseline);
        // FEAT-21：Foreign 处置策略端口接入四条核对 Refresher（与组合根同形态，共享同一假件）。
        AffinityRefresher = new GameAffinitySubscriptionRefresher(WmiManager, Baseline, ForeignPolicyPreferences);
        AntiCheatRefresher = new AntiCheatSubscriptionRefresher(WmiManager, Baseline, ForeignPolicyPreferences);
        GameExitRefresher = new GameExitSubscriptionRefresher(WmiManager, Baseline, ForeignPolicyPreferences);
        GameLaunchRefresher = new GameLaunchSubscriptionRefresher(WmiManager, Baseline, ForeignPolicyPreferences);
        Worker = new WorkerInstallation(WorkerExePath);
        // RECON-01：配置变更后的订阅核对协调器（对齐组合根 —— 与四条 Refresher 同一批假件）。
        Reconciler = new SubscriptionReconciliationCoordinator(
            AntiCheatRefresher, AffinityRefresher, GameExitRefresher, GameLaunchRefresher, Worker);
        // FEAT-35：配置备份清单 / 预览 / 恢复（恢复走同一设置存储的写前备份单元）。
        SettingsBackups = new SettingsBackupService(Locations, SettingsStore, Reconciler);
        Transfer = new SettingsTransferService(SettingsStore, Reconciler);
        StatusService = new OptimizerStatusService(WmiManager, PowerPlanInspector, PriorityStore, Hardware, SettingsStore, AclInspector, Locations, Worker,
            Events, HeartbeatPreferences, TimeProvider.System);
        CrossCleaner = new CrossCacheService(Prober, Scanner);
        // FEAT-11：场景配置档（档案目录为内存假件；写前备份目标是设置存储声明的临时 games.json）。
        ScenarioProfiles = new ScenarioProfileService(
            ProfileStore,
            SettingsStore,
            AntiCheatSubscriptions,
            GameAffinitySubscriptions,
            GameExitSubscriptions,
            GameLaunchSubscriptions,
            PowerPlans,
            Worker);
        // FEAT-29：只读系统体检（探针为内存假件；归类用例为真实 Core 用例）。
        SystemHealthProbe = new FakeSystemHealthProbe();
        SystemHealth = new SystemHealthCheckService(SystemHealthProbe);
        // FEAT-04：真实诊断用例（与组合根同一批只读检查器，ACL 检查为内存假件）；
        // FEAT-32：事件记录假件接入（报告的 [IFEO 归属] 分节呈现最近一次自愈）。
        Diagnostics = new DiagnosticsService(
            WmiManager, PowerPlanInspector, PriorityStore, SystemInformation, Hardware,
            SettingsStore, Locations, AclInspector, SystemHealth, Worker, Events);
        Recovery = new WmiRecoveryCenterService(
            Diagnostics, SettingsStore, RecoveryInspector, Events, TimeProvider.System,
            AntiCheatSubscriptions, GameAffinitySubscriptions, GameExitSubscriptions, GameLaunchSubscriptions,
            AntiCheatRefresher, AffinityRefresher, GameExitRefresher, GameLaunchRefresher, Worker);
        SupportPackage = new SupportPackageService(Diagnostics, SettingsStore, Locations, Events);
        // FEAT-17：诊断报告文件导出（真实 Core 用例，写入路径由各用例自建临时目录）。
        ReportExport = new DiagnosticsReportExporter();
        // FEAT-05：健康修复用例（与组合根同一批用例服务；ACL 修复为内存假件；FEAT-27 四条订阅）。
        HealthRepair = new HealthRepairService(
            SettingsStore, Worker, AntiCheatRefresher, AffinityRefresher, GameExitRefresher, GameLaunchRefresher,
            AclRepairer, Locations);
        // FEAT-10：只读更新检查（发布源为内存假件；偏好默认关）。
        Updates = new UpdateCheckService(ReleaseFeed);
        // FEAT-16：本机游戏只读扫描（扫描源为内存假件；折算与加入列表用真实 Core 用例）。
        Discovery = new GameDiscoveryService(GameScanner, SettingsStore);
        // FEAT-12：GUI 快照库（快照目录为一次性临时目录；快照内容来自同一批内存假件）。
        Snapshots = new StateSnapshotService(
            SettingsStore, PriorityStore, WmiManager, PowerPlans, PowerPlanAdapter, Locations, Worker);
        SnapshotLibrary = new StateSnapshotLibraryService(Snapshots, SnapshotFiles);
    }

    public StatusViewModel CreateStatusViewModel() =>
        new(StatusService, AffinityPolicyPreferences, ForeignPolicyPreferences, SchedulingPolicyPreferences, HealthReminderPreferences, HeartbeatPreferences, Events, Tracker, NullLogger<StatusViewModel>.Instance);

    public AutoOptimizeViewModel CreateAutoOptimizeViewModel() =>
        new(StatusService, SettingsService, AntiCheatSubscriptions, GameAffinitySubscriptions, GameExitSubscriptions,
            GameLaunchSubscriptions, PowerPlans, RuntimeOptimization, GameAffinity, OneClick, ScenarioProfiles,
            Worker, SnapshotLibrary, SchedulingPolicyPreferences, IfeoDriftRepairPreferences, Tracker, NullLogger<AutoOptimizeViewModel>.Instance);

    public GamePriorityViewModel CreateGamePriorityViewModel() =>
        new(StatusService, SettingsService, Priorities, Broker, Reconciler, Transfer, Discovery, RuntimeVerification,
            Tracker, NullLogger<GamePriorityViewModel>.Instance);

    public ToolsViewModel CreateToolsViewModel() =>
        new(CrossCleaner, Diagnostics, ReportExport, HealthRepair, SystemHealth, SnapshotLibrary, SettingsBackups, Locations, Tracker,
            NullLogger<ToolsViewModel>.Instance,
            // FEAT-33：部署体检复用 harness 的诊断聚合；演练复用 harness 的 WMI 管理器假件与试运行假件。
            new DeploymentCheckService(Diagnostics),
            new CallbackDrillService(WmiManager, WorkerRunner),
            WizardPreferences,
            Worker,
            Recovery,
            SupportPackage);

    public LogViewModel CreateLogViewModel(IGameDataLocations locations) =>
        new(locations, Tracker, NullLogger<LogViewModel>.Instance);

    public EventsViewModel CreateEventsViewModel(IOptimizationEventLog events, IGameDataLocations locations) =>
        new(events, locations, Tracker, EventNotificationPreferences, EventNotificationWatcher, SessionReportExport, NullLogger<EventsViewModel>.Instance);

    public AboutViewModel CreateAboutViewModel(ILogger<AboutViewModel>? logger = null) =>
        new(Updates, UpdateCheckPreferences, ExternalLinks, logger ?? NullLogger<AboutViewModel>.Instance);

    /// <summary>MAINT-19：释放本实例的临时目录（导出夹具 / 快照目录）；进程退出时兜底清扫全部实例。</summary>
    public void Dispose()
    {
        TryDeleteDirectory(TransferDirectory);
        TryDeleteDirectory(Locations.DataDirectory);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception)
        {
            // 测试清理尽力而为：句柄未释放时由进程退出清扫 / 操作系统回收临时目录，不掩盖用例结果。
        }
    }

    /// <summary>默认布景数据：两个游戏 + 一个反作弊进程。</summary>
    public static OptimizerSettings TwoGamesAndOneAntiCheat() => new()
    {
        Games =
        [
            new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new() { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.AboveNormal, Io = IoPriority.Normal },
        ],
        AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
    };
}
