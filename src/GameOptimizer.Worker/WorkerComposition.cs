using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.Health;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.Broker;
using GameOptimizer.Windows.SystemInterop;

namespace GameOptimizer.Worker;

/// <summary>
/// Worker 的轻量组合根（MAINT-20）。
/// 每个 Worker 命令仍然是短生命周期调用；本类只集中真实适配器的装配，
/// 不引入常驻容器或跨命令共享的可变系统状态。传入的测试端口按回调实例复用，
/// 其余 Windows 适配器按原命令语义逐次创建。
/// </summary>
internal sealed class WorkerComposition
{
    private readonly ProgramDataLocations _locations;
    private readonly IAffinityPolicyPreferences? _affinityPolicy;
    private readonly ISystemHardwareInspector? _hardware;
    private readonly IProcessSchedulingPolicyPreferences? _schedulingPolicy;

    public WorkerComposition(
        ProgramDataLocations locations,
        IAffinityPolicyPreferences? affinityPolicy = null,
        ISystemHardwareInspector? hardware = null,
        IProcessSchedulingPolicyPreferences? schedulingPolicy = null)
    {
        _locations = locations;
        _affinityPolicy = affinityPolicy;
        _hardware = hardware;
        _schedulingPolicy = schedulingPolicy;
    }

    public static WorkerComposition CreateProduction(ProgramDataLocations locations) => new(locations);

    public string? WorkerPath => Environment.ProcessPath;

    public IWorkerUseCases CreateUseCases() => new WorkerUseCases(this);

    internal IGameSettingsStore CreateSettingsStore() => new JsonGameSettingsStore(_locations.GamesJsonPath);

    internal GamePriorityService CreateGamePriorityService()
    {
        var priorities = new IfeoPriorityStore();
        var capture = new StateSnapshotCapture(
            CreateSettingsStore(),
            priorities,
            new WmiSubscriptionManager(),
            new PowerPlanAdapter());
        var files = new StateSnapshotFileStore(
            Path.Combine(_locations.DataDirectory, StateSnapshotFileStore.DefaultDirectoryName));
        return new GamePriorityService(priorities, new BaselineSnapshotGuard(capture, files));
    }

    internal IBrokerRequestReplayStore CreateBrokerRequestReplayStore() =>
        new FileBrokerRequestReplayStore(Path.Combine(_locations.DataDirectory, "broker-replay"));

    internal IAffinityPolicyPreferences CreateAffinityPolicy() =>
        _affinityPolicy ?? new RegistryAffinityPolicyPreferences();

    internal ISystemHardwareInspector CreateHardwareInspector() =>
        _hardware ?? new WindowsSystemHardwareInspector();

    internal IProcessorGroupAffinityController CreateProcessorGroupAffinityController() =>
        new WindowsProcessorGroupAffinityController();

    internal IProcessSchedulingPolicyPreferences CreateSchedulingPolicy() =>
        _schedulingPolicy ?? new RegistryProcessSchedulingPolicyPreferences();

    internal IOptimizerStatusService CreateStatusService() =>
        new OptimizerStatusService(
            new WmiSubscriptionInspector(),
            new PowerPlanInspector(),
            new IfeoPriorityStore(),
            new WindowsSystemHardwareInspector(),
            CreateSettingsStore(),
            new DataDirectoryAclInspector(),
            _locations,
            new WorkerInstallation(WorkerPath ?? string.Empty),
            new JsonOptimizationEventLog(_locations.OptimizationEventsPath),
            new RegistryHeartbeatPreferences(),
            TimeProvider.System);

    internal RuntimeOptimizationService CreateRuntimeOptimizationService() =>
        new(
            new WindowsProcessController(),
            new WindowsSystemInformation(),
            CreateAffinityPolicy(),
            CreateHardwareInspector(),
            new WindowsProcessIdentityVerifier(),
            CreateProcessorGroupAffinityController());

    internal GameAffinityService CreateGameAffinityService() =>
        new(
            new WindowsProcessController(),
            CreateAffinityPolicy(),
            CreateHardwareInspector(),
            new WindowsProcessIdentityVerifier(),
            CreateProcessorGroupAffinityController());

    internal ProcessSchedulingHintService CreateProcessSchedulingHintService()
    {
        var controller = new WindowsProcessSchedulingController();
        return new ProcessSchedulingHintService(controller, controller);
    }

    internal GameExitPowerPlanService CreateGameExitPowerPlanService() =>
        new(new WindowsProcessController(), new PowerPlanAdapter(), new PowerPlanStateStore());

    internal GameLaunchPowerPlanService CreateGameLaunchPowerPlanService() =>
        new(new PowerPlanAdapter(), new PowerPlanStateStore());

    internal ScenarioProfileService CreateScenarioProfileService()
    {
        var settingsStore = CreateSettingsStore();
        return new ScenarioProfileService(
            new JsonScenarioProfileStore(_locations.ProfilesJsonPath),
            settingsStore,
            new AntiCheatSubscriptionService(new WmiSubscriptionManager()),
            new GameAffinitySubscriptionService(new WmiSubscriptionManager()),
            new GameExitSubscriptionService(new WmiSubscriptionManager()),
            new GameLaunchSubscriptionService(new WmiSubscriptionManager()),
            new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()),
            new WorkerInstallation(WorkerPath ?? string.Empty));
    }

    internal GameScenarioAutomationService CreateGameScenarioAutomationService() =>
        new(
            CreateSettingsStore(),
            new JsonScenarioProfileStore(_locations.ProfilesJsonPath),
            new WindowsProcessController(),
            CreateScenarioProfileService(),
            new JsonGameScenarioStateStore(_locations.ScenarioStatePath));

    internal WmiLegacySubscriptionMigrator CreateWmiMigrator()
    {
        var finder = new LegacyWmiSubscriptionFinder();
        return new WmiLegacySubscriptionMigrator(
            new WmiSubscriptionManager(),
            finder,
            finder,
            CreateSettingsStore());
    }

    internal UninstallCleanupService CreateUninstallCleanupService() =>
        new(
            new WmiSubscriptionManager(),
            new IfeoPriorityStore(),
            new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()));

    internal DiagnosticsService CreateDiagnosticsService() =>
        new(
            new WmiSubscriptionInspector(),
            new PowerPlanInspector(),
            new IfeoPriorityStore(),
            new WindowsSystemInformation(),
            CreateHardwareInspector(),
            CreateSettingsStore(),
            _locations,
            new DataDirectoryAclInspector(),
            new SystemHealthCheckService(new WindowsSystemHealthProbe(CreateHardwareInspector())),
            new WorkerInstallation(WorkerPath ?? string.Empty),
            new JsonOptimizationEventLog(_locations.OptimizationEventsPath));

    internal StateSnapshotService CreateStateSnapshotService() =>
        new(
            CreateSettingsStore(),
            new IfeoPriorityStore(),
            new WmiSubscriptionManager(),
            new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()),
            new PowerPlanAdapter(),
            _locations,
            new WorkerInstallation(WorkerPath ?? string.Empty));
}
