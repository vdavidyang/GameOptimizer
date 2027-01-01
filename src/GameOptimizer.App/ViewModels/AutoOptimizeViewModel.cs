using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>一键全开步骤条目（UI 模型；StateLevel：Pending=等待 Normal=成功 Caution=跳过 Error=失败）。</summary>
public sealed partial class OneClickStepItem : ObservableObject
{
    public required string Name { get; init; }

    [ObservableProperty]
    public partial string StateText { get; set; } = "等待中…";

    [ObservableProperty]
    public partial string StateLevel { get; set; } = "Pending";
}

/// <summary>
/// 自动优化页 ViewModel（P5）：开关展示从系统读取的真实状态（加载中禁用，
/// 回填不触发修改）；一键全开逐步展示进度与成功/失败，失败不计为成功且提供"撤销已应用步骤"
/// 恢复入口；全部耗时操作经 Task.Run 异步执行，操作期间通过 UiBusyTracker 延迟窗口关闭。
/// FEAT-08：「游戏退出还原」独立于其余开关（默认关，只在订阅存在时才生效），
/// 其状态直接取自订阅三要素 —— 它没有"创建电源计划"的前置条件。
/// FEAT-13：「游戏启动自动激活」同一形态（默认关），状态取自状态聚合的同一套订阅检查。
/// CFG-02：页面消费完整 <see cref="SettingsLoadResult"/> 并遵守 CFG-01 门禁 —— 配置损坏 /
/// 读取失败时开关与一键禁用、提示与状态页同口径，绝不按内置默认列表重建现网 WQL 或写入系统。
/// 系统访问全部经由 Core 用例，不触碰注册表/WMI。
/// </summary>
public partial class AutoOptimizeViewModel : ObservableObject, IOperationHost
{
    private readonly IOptimizerStatusService _statusService;
    private readonly GameSettingsService _settingsService;
    private readonly AntiCheatSubscriptionService _antiCheatSubscriptions;
    private readonly GameAffinitySubscriptionService _gameAffinitySubscriptions;
    private readonly GameExitSubscriptionService _gameExitSubscriptions;
    private readonly GameLaunchSubscriptionService _gameLaunchSubscriptions;
    private readonly PowerPlanService _powerPlans;
    private readonly RuntimeOptimizationService _runtimeOptimization;
    private readonly GameAffinityService _gameAffinity;
    private readonly OneClickOptimizationService _oneClick;
    private readonly WorkerInstallation _worker;
    private readonly StateSnapshotLibraryService _snapshots;
    private readonly IProcessSchedulingPolicyPreferences _schedulingPolicy;
    private readonly IIfeoDriftRepairPreferences _ifeoDriftRepair;
    private readonly ILogger<AutoOptimizeViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;

    private CancellationTokenSource? _oneClickCancellation;
    private OneClickResult? _lastOneClick;
    private SnapshotRestoreConfirmation? _pendingBaselineRestore;
    private long _baselinePreviewVersion;
    private readonly BackfillGuard _schedulingHintsBackfillGuard = new();
    private readonly BackfillGuard _ifeoDriftRepairBackfillGuard = new();

    public AutoOptimizeViewModel(
        IOptimizerStatusService statusService,
        GameSettingsService settingsService,
        AntiCheatSubscriptionService antiCheatSubscriptions,
        GameAffinitySubscriptionService gameAffinitySubscriptions,
        GameExitSubscriptionService gameExitSubscriptions,
        GameLaunchSubscriptionService gameLaunchSubscriptions,
        PowerPlanService powerPlans,
        RuntimeOptimizationService runtimeOptimization,
        GameAffinityService gameAffinity,
        OneClickOptimizationService oneClick,
        ScenarioProfileService scenarioProfiles,
        WorkerInstallation worker,
        StateSnapshotLibraryService snapshots,
        IProcessSchedulingPolicyPreferences schedulingPolicy,
        IIfeoDriftRepairPreferences ifeoDriftRepair,
        UiBusyTracker tracker,
        ILogger<AutoOptimizeViewModel> logger,
        SystemWriteCoordinator? writeCoordinator = null)
    {
        _statusService = statusService;
        _settingsService = settingsService;
        _antiCheatSubscriptions = antiCheatSubscriptions;
        _gameAffinitySubscriptions = gameAffinitySubscriptions;
        _gameExitSubscriptions = gameExitSubscriptions;
        _gameLaunchSubscriptions = gameLaunchSubscriptions;
        _powerPlans = powerPlans;
        _runtimeOptimization = runtimeOptimization;
        _gameAffinity = gameAffinity;
        _oneClick = oneClick;
        _worker = worker;
        _snapshots = snapshots;
        _schedulingPolicy = schedulingPolicy;
        _ifeoDriftRepair = ifeoDriftRepair;
        _logger = logger;
        _runner = new ExclusiveOperationRunner(tracker, logger, this, writeCoordinator);

        // FEAT-11：档位区块与页面共用同一个独占执行器（切换与开关 / 一键全开互斥）。
        Profiles = new ScenarioProfileViewModel(
            scenarioProfiles,
            (name, operation) => RunExclusiveAsync(name, operation),
            () => IsBusy,
            logger);
    }

    /// <summary>场景配置档区块（FEAT-11）：保存当前为档案、一键切换、半切换重试与删除。</summary>
    public ScenarioProfileViewModel Profiles { get; }

    // ---- 开关状态：加载中（StatesKnown=false）与系统实际状态分开呈现 ----

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    [NotifyPropertyChangedFor(nameof(SchedulingHintsEnabled))]
    [NotifyPropertyChangedFor(nameof(IfeoDriftRepairEnabled))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    [NotifyPropertyChangedFor(nameof(SchedulingHintsEnabled))]
    [NotifyPropertyChangedFor(nameof(IfeoDriftRepairEnabled))]
    public partial bool StatesKnown { get; set; }

    /// <summary>
    /// CFG-01 / CFG-02：当前配置能否驱动系统写入（仅 Ok / Missing 为真）。false 时开关、
    /// 立即优化与一键全开全部禁用（"自动优化已暂停"），直到下一次状态刷新读到可用的配置。
    /// 初始为 true（首次刷新前状态未知，不提前拒绝）。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    public partial bool SettingsApplicable { get; set; } = true;

    [ObservableProperty]
    public partial bool AntiCheatOn { get; set; }

    [ObservableProperty]
    public partial bool GameAffinityOn { get; set; }

    [ObservableProperty]
    public partial bool PowerPlanOn { get; set; }

    /// <summary>FEAT-08：游戏退出还原订阅是否存在（默认关）。</summary>
    [ObservableProperty]
    public partial bool GameExitOn { get; set; }

    /// <summary>FEAT-13：游戏启动自动激活订阅是否存在（默认关）。</summary>
    [ObservableProperty]
    public partial bool GameLaunchOn { get; set; }

    /// <summary>FEAT-31：进程调度提示总开关（机器级 opt-in，默认关；回填经 ForceSchedulingHintsBackfill）。</summary>
    [ObservableProperty]
    public partial bool SchedulingHintsOn { get; set; }

    /// <summary>FEAT-31：反作弊进程的显式子开关（默认关；反作弊对调度提示更敏感，不随总开关连带生效）。</summary>
    [ObservableProperty]
    public partial bool AntiCheatSchedulingHintsOn { get; set; }

    /// <summary>调度提示偏好开关仅"状态已知且无在途操作"时可操作（偏好是机器级设置，不依赖 CFG-01 配置门）。</summary>
    public bool SchedulingHintsEnabled => StatesKnown && !IsBusy;

    /// <summary>FEAT-32：IFEO 漂移自愈开关（机器级 opt-in，默认关；回填经 ForceIfeoDriftRepairBackfill）。</summary>
    [ObservableProperty]
    public partial bool IfeoDriftRepairOn { get; set; }

    /// <summary>自愈偏好开关仅"状态已知且无在途操作"时可操作（与调度提示同一门禁口径）。</summary>
    public bool IfeoDriftRepairEnabled => StatesKnown && !IsBusy;

    /// <summary>最近一次操作的用户可读结果（供页面提示条展示）。</summary>
    [ObservableProperty]
    public partial string LastMessage { get; set; } = string.Empty;

    /// <summary>开关仅在"状态已知、配置可驱动系统写入且当前无在途操作"时可操作（CFG-02 门禁；回填期间禁用，防误触发）。</summary>
    public bool CanToggle => StatesKnown && SettingsApplicable && !IsBusy;

    /// <summary>忙碌状态同步给档位区块：切换与开关 / 一键全开共用同一个门控。</summary>
    partial void OnIsBusyChanged(bool value) => Profiles?.NotifyBusyChanged(value);

    // ---- 一键全开 ----

    public ObservableCollection<OneClickStepItem> OneClickSteps { get; } = [];

    [ObservableProperty]
    public partial bool OneClickRunning { get; set; }

    [ObservableProperty]
    public partial bool HasRevertableSteps { get; set; }

    // ---- 状态刷新 ----

    [RelayCommand]
    private async Task RefreshStatesAsync()
    {
        await _runner.RunAsync("自动优化页状态刷新", async () =>
        {
            await RefreshStatesCoreAsync();
            _logger.LogInformation("自动优化页状态刷新完成");
            return null;
        }, failureMessage: message => $"状态刷新失败：{message}");
    }

    /// <summary>从系统读取真实状态并回填（先回填开关值、最后置 StatesKnown，保证回填不触发修改）。</summary>
    private async Task RefreshStatesCoreAsync()
    {
        var status = await Task.Run(() => _statusService.GetStatus(new StatusRequest { IncludeGamePriorities = false }));
        // FEAT-08 的订阅不在状态聚合内（默认关、独立生命周期），直接读它的三要素；只读，零写入。
        var gameExit = await Task.Run(() => _gameExitSubscriptions.Inspect());

        // CFG-02：页面持有完整加载结果并据此门禁（Corrupt / Transient 时开关与一键禁用）。
        var load = await Task.Run(() => _settingsService.Load());
        SettingsApplicable = load.CanApplyToSystem;
        if (!load.CanApplyToSystem)
        {
            LastMessage = ViewModelText.ConfigGatePaused(load.Outcome, load.FallbackReason);
            _logger.LogWarning("自动优化页暂停：{Message}", LastMessage);
        }

        AntiCheatOn = status.AntiCheatWmi.IsComplete;
        GameAffinityOn = status.GameAffinityWmi.IsComplete;
        PowerPlanOn = status.PowerPlan.QuerySucceeded && status.PowerPlan.Exists && status.PowerPlan.IsActive == true;
        GameExitOn = gameExit.IsComplete;
        GameLaunchOn = status.GameLaunchWmi.IsComplete;

        // FEAT-31：调度提示偏好随刷新回填（FEAT-15 / FEAT-21 同型：读取失败按关折算 = 默认关，零调用）。
        var schedulingPolicy = await Task.Run(_schedulingPolicy.GetPolicy);
        ForceSchedulingHintsBackfill(schedulingPolicy.Enabled, schedulingPolicy.ApplyToAntiCheat);

        // FEAT-32：自愈偏好随刷新回填（读取失败按关折算 = 默认关，零调用）。
        var ifeoRepairEnabled = await Task.Run(_ifeoDriftRepair.GetEnabled);
        ForceIfeoDriftRepairBackfill(ifeoRepairEnabled);

        // FEAT-20：基线快照存在性随状态刷新一并读取（只读目录枚举），驱动"恢复到一键前"入口可见性。
        BaselineRestoreAvailable = _snapshots.FindBaselinePath() is not null;

        StatesKnown = true;
    }

    // ---- 公共辅助 ----

    /// <summary>独占执行一个操作（忙碌门控、异常折算与命令刷新在 <see cref="ExclusiveOperationRunner"/>），完成后按需刷新状态。</summary>
    private Task<string?> RunExclusiveAsync(string operationName, Func<Task> operation, bool refreshAfter = true) =>
        _runner.RunAsync(operationName, async () =>
        {
            await operation();
            if (refreshAfter)
            {
                await RefreshStatesCoreAsync();
            }

            return null;
        }, NotifyOperationCommands, isSystemWrite: true);

    /// <summary>读取完整加载结果（CFG-02）：系统写入消费方必须先过 <see cref="CheckConfigGate"/>，不得直接取 <see cref="SettingsLoadResult.Settings"/>。</summary>
    private SettingsLoadResult LoadSettings() => _settingsService.Load();

    /// <summary>
    /// CFG-01 / CFG-02 门禁：配置损坏或读取失败时拒绝系统写入并提示（与状态页"配置不可读，自动优化已暂停"同口径）。
    /// 返回 false；调用方必须就此返回，不得改用内置默认列表继续写入。
    /// </summary>
    private bool CheckConfigGate(SettingsLoadResult load, string operation)
    {
        SettingsApplicable = load.CanApplyToSystem;
        if (load.CanApplyToSystem)
        {
            return true;
        }

        LastMessage = ViewModelText.ConfigGatePaused(load.Outcome, load.FallbackReason);
        _logger.LogWarning("{Operation}被配置门禁拒绝：{Message}", operation, LastMessage);
        return false;
    }

    private WorkerCallbackCommand BuildCallback(string command) =>
        WorkerCallbackCommand.Create(_worker.ExePath, command);

    private void SetOutcome(string operation, bool succeeded, string detail, BaselineSnapshotEnsureResult? baseline = null)
    {
        // FEAT-14：启用 / 创建可能顺带触发首次基线快照（或其失败），随操作结局一并提示。
        LastMessage = ViewModelText.WithBaselineNote(
            succeeded ? $"{operation}成功" : $"{operation}失败：{detail}", baseline);
        _logger.LogInformation("{Operation}：{Outcome}", operation, LastMessage);
    }

    private static string DescribeRuntime(string kind, RuntimeOptimizationResult result)
    {
        if (!result.EnvironmentSupported)
        {
            return $"{kind}：当前环境不支持 —— {result.UnsupportedReason}";
        }

        // FEAT-15：混合架构感知策略回退现行规则时随消息如实说明（非空即有需要呈现的说明）。
        var policyNote = result.PolicyNote is { } note ? $"{note} " : string.Empty;
        var failed = result.Items.Count(i => i.Status.IsFailure());
        var skipped = result.Items.Count(i => i.Status == OperationStatus.Skipped);
        if (result.AppliedCount > 0)
        {
            var suffix = failed > 0 ? $"（另有 {failed} 项失败）" : string.Empty;
            return $"{policyNote}{kind}：已优化 {result.AppliedCount} 项{suffix}";
        }

        if (failed > 0)
        {
            // 含进程枚举失败：无法判定时不能说"当前无运行中的目标进程"（ERR-01）。
            return $"{policyNote}{kind}：优化失败 {failed} 项（{string.Join("；", result.Items.Where(i => i.Status.IsFailure()).Select(i => i.Message))}）";
        }

        return $"{policyNote}{kind}：当前无运行中的目标进程（跳过 {skipped} 项）";
    }
}
