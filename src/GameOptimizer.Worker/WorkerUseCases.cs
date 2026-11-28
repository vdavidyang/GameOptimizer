using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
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
    private readonly IProcessSchedulingPolicyPreferences? _schedulingPolicy;

    /// <summary>
    /// FEAT-15：亲和性策略端口与拓扑探针可注入（Worker.Tests 的装配冒烟用）；
    /// 缺省时逐命令现场新建真实实现，与提取前的 <c>Program.Main</c> 一致。
    /// FEAT-31：调度提示策略端口同型注入。
    /// </summary>
    public WorkerUseCases(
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

    public string? WorkerPath => Environment.ProcessPath;

    public SettingsLoadResult LoadSettings() =>
        new JsonGameSettingsStore(_locations.GamesJsonPath).Load();

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets) =>
        ApplySchedulingHints(
            new RuntimeOptimizationService(
                    new WindowsProcessController(),
                    new WindowsSystemInformation(),
                    _affinityPolicy ?? new RegistryAffinityPolicyPreferences(),
                    _hardware ?? new WindowsSystemHardwareInspector(),
                    // FEAT-18：条目带安装目录约束时经 QueryFullProcessImageName 核验映像路径。
                    new WindowsProcessIdentityVerifier())
                .OptimizeAntiCheat(targets),
            ProcessSchedulingHintTarget.AntiCheat);

    public RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games) =>
        ApplySchedulingHints(
            new GameAffinityService(
                    new WindowsProcessController(),
                    _affinityPolicy ?? new RegistryAffinityPolicyPreferences(),
                    _hardware ?? new WindowsSystemHardwareInspector(),
                    new WindowsProcessIdentityVerifier())
                .OptimizeRunningGames(games),
            ProcessSchedulingHintTarget.Game);

    /// <summary>
    /// FEAT-31：按机器级策略给优化结果附加调度提示结局。策略关闭（或目标类别未被子开关覆盖）时
    /// 不发起任何调用（连能力探测都不发生）；只对"本次成功优化过的进程"（身份门与写入都通过的
    /// 去重 PID）应用 —— 身份门拒绝 / 未找到 / 写失败的进程不应用（身份未确认或进程可能已退出）。
    /// 调度提示是建议性写：单进程失败不改变 <see cref="RuntimeOptimizationResult"/> 的任何结局，
    /// 只随结果逐条留痕（CommandRouter 日志与 FEAT-34 事件扩展）。
    /// </summary>
    private RuntimeOptimizationResult ApplySchedulingHints(RuntimeOptimizationResult result, ProcessSchedulingHintTarget target)
    {
        var policy = (_schedulingPolicy ?? new RegistryProcessSchedulingPolicyPreferences()).GetPolicy();
        if (!policy.AppliesTo(target))
        {
            return result with { SchedulingPolicyReason = OptimizationReason.PolicyOff };
        }

        var processIds = result.Items
            .Where(item => item.Status == OperationStatus.Succeeded && item.ProcessId > 0)
            .Select(item => item.ProcessId)
            .Distinct()
            .ToList();
        if (processIds.Count == 0)
        {
            return result;
        }

        // 控制器单实例共享能力探测缓存（每回调实例至多探测一次）。
        var controller = new WindowsProcessSchedulingController();
        return result with
        {
            SchedulingHints = new ProcessSchedulingHintService(controller, controller).Apply(processIds),
        };
    }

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
            new WorkerInstallation(WorkerPath ?? string.Empty),
            // FEAT-32：报告的 [IFEO 归属] 分节呈现最近一次自愈（读同一份机器级事件记录尾部；只读）。
            new JsonOptimizationEventLog(_locations.OptimizationEventsPath)).GetReport();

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
