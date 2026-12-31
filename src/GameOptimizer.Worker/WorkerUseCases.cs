using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.IO;
namespace GameOptimizer.Worker;

/// <summary>
/// <see cref="IWorkerUseCases"/> 的命令入口。真实适配器和 Core 用例由
/// <see cref="WorkerComposition"/> 集中装配；Worker 每次调用仍是独立短生命周期进程，
/// 不共享跨命令的可变系统状态。
/// </summary>
internal sealed class WorkerUseCases : IWorkerUseCases
{
    private readonly WorkerComposition _composition;

    /// <summary>
    /// 测试仍可通过同一组合入口注入策略、拓扑和调度偏好端口。
    /// </summary>
    public WorkerUseCases(
        ProgramDataLocations locations,
        IAffinityPolicyPreferences? affinityPolicy = null,
        ISystemHardwareInspector? hardware = null,
        IProcessSchedulingPolicyPreferences? schedulingPolicy = null)
        : this(new WorkerComposition(locations, affinityPolicy, hardware, schedulingPolicy))
    {
    }

    internal WorkerUseCases(WorkerComposition composition)
    {
        _composition = composition;
    }

    public string? WorkerPath => _composition.WorkerPath;

    public SettingsLoadResult LoadSettings() =>
        _composition.CreateSettingsStore().Load();

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets) =>
        ApplySchedulingHints(
            _composition.CreateRuntimeOptimizationService().OptimizeAntiCheat(targets),
            ProcessSchedulingHintTarget.AntiCheat);

    public RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games) =>
        ApplySchedulingHints(
            _composition.CreateGameAffinityService().OptimizeRunningGames(games),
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
        var policy = _composition.CreateSchedulingPolicy().GetPolicy();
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
        return result with
        {
            SchedulingHints = _composition.CreateProcessSchedulingHintService().Apply(processIds),
        };
    }

    public GameExitPowerPlanResult RestorePowerPlanOnGameExit(IReadOnlyList<GameDefinition> games)
    {
        var scenario = _composition.CreateGameScenarioAutomationService().HandleExit();
        if (scenario.Outcome == GameScenarioAutomationOutcome.SkippedGameStillRunning)
        {
            return new GameExitPowerPlanResult(
                GameExitPowerPlanOutcome.SkippedGameStillRunning,
                scenario.Message) { Scenario = scenario };
        }

        if (scenario.Outcome == GameScenarioAutomationOutcome.Restored)
        {
            return new GameExitPowerPlanResult(
                GameExitPowerPlanOutcome.Restored,
                scenario.Message,
                Warnings: scenario.Warnings.Count > 0 ? scenario.Warnings : null) { Scenario = scenario };
        }

        // 场景退出处理失败绝不跳过基础电源计划还原：先照常尝试 RestoreIfAllGamesExited，
        // 再如实汇总两侧结局——场景未恢复仍是失败（退出码 / Succeeded 不虚报成功），基础还原结果写入消息、警告与 GUID。
        var power = _composition.CreateGameExitPowerPlanService().RestoreIfAllGamesExited(games);
        if (scenario.Outcome != GameScenarioAutomationOutcome.Failed)
        {
            return power with { Scenario = scenario };
        }

        var warnings = new List<string>(power.WarningList)
        {
            $"自动场景恢复失败：{scenario.Message}",
        };
        warnings.AddRange(scenario.Warnings);
        return new GameExitPowerPlanResult(
            GameExitPowerPlanOutcome.Failed,
            $"自动场景恢复失败（基础电源方案还原已执行：{power.Message}）：{scenario.Message}",
            power.RestoredSchemeGuid,
            warnings)
        {
            Scenario = scenario,
            FailureReason = power.FailureReason ?? OptimizationReason.WriteFailed,
        };
    }

    public GameLaunchPowerPlanResult ActivatePowerPlanOnGameLaunch() =>
        ActivatePowerPlanWithScenario();

    private GameLaunchPowerPlanResult ActivatePowerPlanWithScenario()
    {
        var scenario = _composition.CreateGameScenarioAutomationService().HandleLaunch();
        if (scenario.Outcome == GameScenarioAutomationOutcome.Failed)
        {
            return new GameLaunchPowerPlanResult(
                GameLaunchPowerPlanOutcome.Failed,
                scenario.Message) { Scenario = scenario, FailureReason = OptimizationReason.WriteFailed };
        }

        return _composition.CreateGameLaunchPowerPlanService().ActivateForGameLaunch() with { Scenario = scenario };
    }

    public WmiMigrationResult MigrateWmi(string workerPath)
        => _composition.CreateWmiMigrator().Migrate(new WorkerInstallation(workerPath));

    public UninstallResult Uninstall() =>
        _composition.CreateUninstallCleanupService().Run();

    public DiagnosticsReport SelfCheck() => _composition.CreateDiagnosticsService().GetReport();

    public OptimizerStatus GetStatus() =>
        _composition.CreateStatusService().GetStatus(new StatusRequest
        {
            IncludeGamePriorities = true,
            IncludeHeartbeat = true,
        });

    public OptimizerStatus GetStatusReadOnly() =>
        _composition.CreateStatusService().GetStatus(new StatusRequest
        {
            IncludeGamePriorities = true,
            IncludeHeartbeat = true,
        }, readOnlySettings: true);

    public StateSnapshotExportResult ExportState(string? path) =>
        BuildStateSnapshotService().Export(path);

    public StateSnapshotRestoreOutcome RestoreState(string path, StateRestoreOptions options) =>
        BuildStateSnapshotService().Restore(path, options);

    public StateSnapshotVerifyOutcome VerifyState(string path) =>
        BuildStateSnapshotService().Verify(path);

    public BrokerResponse ApplyBrokerIfeoPriority(BrokerRequest request)
    {
        var invalid = BrokerRequestValidator.Validate(request, TimeProvider.System.GetUtcNow());
        if (invalid is not null)
        {
            var code = request.ProtocolVersion == BrokerProtocol.CurrentVersion
                ? BrokerOutcomeCode.InvalidRequest
                : BrokerOutcomeCode.ProtocolMismatch;
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, code, invalid);
        }

        var replay = _composition.CreateBrokerRequestReplayStore().TryConsume(request.RequestId, DateTimeOffset.UtcNow);
        if (replay.Status != BrokerRequestReplayStatus.Accepted)
        {
            var code = replay.Status == BrokerRequestReplayStatus.ReplayRejected
                ? BrokerOutcomeCode.ReplayRejected
                : BrokerOutcomeCode.Unavailable;
            return new BrokerResponse(request.ProtocolVersion, request.RequestId, code, replay.Error);
        }

        var result = _composition.CreateGamePriorityService().SetCustom(
            request.ProcessName,
            request.CpuPriority,
            request.IoPriority,
            request.ProcessName);
        return new BrokerResponse(
            request.ProtocolVersion,
            request.RequestId,
            result.Status == OperationStatus.Succeeded ? BrokerOutcomeCode.Applied : BrokerOutcomeCode.Failed,
            result.Message)
        {
            Baseline = result.Baseline,
        };
    }

    /// <summary>快照用例的真实装配：捕获 / 核对 / 恢复复用与 selfcheck、卸载清理相同的系统适配器。</summary>
    private StateSnapshotService BuildStateSnapshotService() => _composition.CreateStateSnapshotService();
}
