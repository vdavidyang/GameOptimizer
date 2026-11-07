using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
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

    public WorkerUseCases(ProgramDataLocations locations) => _locations = locations;

    public string? WorkerPath => Environment.ProcessPath;

    public SettingsLoadResult LoadSettings() =>
        new JsonGameSettingsStore(_locations.GamesJsonPath).Load();

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets) =>
        new RuntimeOptimizationService(new WindowsProcessController(), new WindowsSystemInformation())
            .OptimizeAntiCheat(targets);

    public RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games) =>
        new GameAffinityService(new WindowsProcessController()).OptimizeRunningGames(games);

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
