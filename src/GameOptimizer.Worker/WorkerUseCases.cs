using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.Health;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;

namespace GameOptimizer.Worker;

/// <summary>
/// <see cref="IWorkerUseCases"/> 的真实装配（逐命令现场新建用例与适配器，与提取前的
/// <c>Program.Main</c> 一致：Worker 每次调用都是独立短生命周期进程，无实例共享）。
/// </summary>
internal sealed class WorkerUseCases : IWorkerUseCases
{
    private readonly ProgramDataLocations _locations;
    private readonly IAffinityPolicyPreferences? _affinityPolicy;
    private readonly ISystemHardwareInspector? _hardware;

    /// <summary>
    /// FEAT-15：亲和性策略端口与拓扑探针可注入（Worker.Tests 的装配冒烟用）；
    /// 缺省时逐命令现场新建真实实现，与提取前的 <c>Program.Main</c> 一致。
    /// </summary>
    public WorkerUseCases(
        ProgramDataLocations locations,
        IAffinityPolicyPreferences? affinityPolicy = null,
        ISystemHardwareInspector? hardware = null)
    {
        _locations = locations;
        _affinityPolicy = affinityPolicy;
        _hardware = hardware;
    }

    public string? WorkerPath => Environment.ProcessPath;

    public SettingsLoadResult LoadSettings() =>
        new JsonGameSettingsStore(_locations.GamesJsonPath).Load();

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets) =>
        new RuntimeOptimizationService(
                new WindowsProcessController(),
                new WindowsSystemInformation(),
                _affinityPolicy ?? new RegistryAffinityPolicyPreferences(),
                _hardware ?? new WindowsSystemHardwareInspector(),
                // FEAT-18：条目带安装目录约束时经 QueryFullProcessImageName 核验映像路径。
                new WindowsProcessIdentityVerifier())
            .OptimizeAntiCheat(targets);

    public RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games) =>
        new GameAffinityService(
                new WindowsProcessController(),
                _affinityPolicy ?? new RegistryAffinityPolicyPreferences(),
                _hardware ?? new WindowsSystemHardwareInspector(),
                new WindowsProcessIdentityVerifier())
            .OptimizeRunningGames(games);

    public GameExitPowerPlanResult RestorePowerPlanOnGameExit(IReadOnlyList<GameDefinition> games) =>
        new GameExitPowerPlanService(new WindowsProcessController(), new PowerPlanAdapter(), new PowerPlanStateStore())
            .RestoreIfAllGamesExited(games);

    public GameLaunchPowerPlanResult ActivatePowerPlanOnGameLaunch() =>
        new GameLaunchPowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore())
            .ActivateForGameLaunch();

    public WmiMigrationResult MigrateWmi(string workerPath)
    {
        var finder = new LegacyWmiSubscriptionFinder();
        return new WmiLegacySubscriptionMigrator(
            new WmiSubscriptionManager(),
            finder,
            finder,
            new JsonGameSettingsStore(_locations.GamesJsonPath)).Migrate(new WorkerInstallation(workerPath));
    }

    public UninstallResult Uninstall() =>
        new UninstallCleanupService(
            new WmiSubscriptionManager(),
            new IfeoPriorityStore(),
            new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore())).Run();

    public DiagnosticsReport SelfCheck() =>
        new DiagnosticsService(
            new WmiSubscriptionInspector(),
            new PowerPlanInspector(),
            new IfeoPriorityStore(),
            new WindowsSystemInformation(),
            new WindowsSystemHardwareInspector(),
            new JsonGameSettingsStore(_locations.GamesJsonPath),
            _locations,
            new DataDirectoryAclInspector(),
            // FEAT-29：selfcheck 与 App 共用同一只读体检用例（拓扑探针复用同一次注入的实例）。
            new SystemHealthCheckService(new WindowsSystemHealthProbe(_hardware ?? new WindowsSystemHardwareInspector())),
            new WorkerInstallation(WorkerPath ?? string.Empty)).GetReport();

    public StateSnapshotExportResult ExportState(string? path) =>
        BuildStateSnapshotService().Export(path);

    public StateSnapshotRestoreOutcome RestoreState(string path, StateRestoreOptions options) =>
        BuildStateSnapshotService().Restore(path, options);

    public StateSnapshotVerifyOutcome VerifyState(string path) =>
        BuildStateSnapshotService().Verify(path);

    /// <summary>快照用例的真实装配：捕获 / 核对 / 恢复复用与 selfcheck、卸载清理相同的系统适配器。</summary>
    private StateSnapshotService BuildStateSnapshotService() =>
        new(
            new JsonGameSettingsStore(_locations.GamesJsonPath),
            new IfeoPriorityStore(),
            new WmiSubscriptionManager(),
            new PowerPlanService(new PowerPlanAdapter(), new PowerPlanStateStore()),
            new PowerPlanAdapter(),
            _locations,
            new WorkerInstallation(WorkerPath ?? string.Empty));
}
