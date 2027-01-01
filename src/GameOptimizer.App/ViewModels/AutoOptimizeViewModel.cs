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

    // ---- 开关操作（页面 Toggled 事件转发；回填/忙碌/无变化时不触发系统修改） ----

    public void ApplyAntiCheatToggle(bool enabled) =>
        DispatchToggle(enabled, AntiCheatOn, "反作弊自动优化订阅", () => ToggleAntiCheatCoreAsync(enabled));

    public void ApplyGameAffinityToggle(bool enabled) =>
        DispatchToggle(enabled, GameAffinityOn, "游戏相关性自动优化订阅", () => ToggleGameAffinityCoreAsync(enabled));

    public void ApplyPowerPlanToggle(bool enabled) =>
        DispatchToggle(enabled, PowerPlanOn, "游戏专用电源计划", () => TogglePowerPlanCoreAsync(enabled));

    /// <summary>FEAT-08：游戏退出还原开关（独于其余订阅；默认关，开启后才写入退出事件订阅）。</summary>
    public void ApplyGameExitToggle(bool enabled) =>
        DispatchToggle(enabled, GameExitOn, "游戏退出还原电源计划", () => ToggleGameExitCoreAsync(enabled));

    /// <summary>FEAT-13：游戏启动自动激活开关（独于其余订阅；默认关，开启后才写入创建事件订阅）。</summary>
    public void ApplyGameLaunchToggle(bool enabled) =>
        DispatchToggle(enabled, GameLaunchOn, "游戏启动自动激活电源计划", () => ToggleGameLaunchCoreAsync(enabled));

    /// <summary>FEAT-31：调度提示总开关事件转发（页面 Toggled → VM）。回填 / 忙碌 / 同值不触发写入。</summary>
    public void ApplySchedulingHintsToggle(bool enabled)
    {
        if (_schedulingHintsBackfillGuard.IsBackfilling || !SchedulingHintsEnabled || enabled == SchedulingHintsOn)
        {
            ForceSchedulingHintsBackfill(SchedulingHintsOn, AntiCheatSchedulingHintsOn);
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}进程调度提示",
            () => SaveSchedulingHintsCoreAsync(enabled, AntiCheatSchedulingHintsOn));
    }

    /// <summary>FEAT-31：反作弊子开关事件转发（同一份偏好记录的另一个字段）。</summary>
    public void ApplyAntiCheatSchedulingHintsToggle(bool enabled)
    {
        if (_schedulingHintsBackfillGuard.IsBackfilling || !SchedulingHintsEnabled || enabled == AntiCheatSchedulingHintsOn)
        {
            ForceSchedulingHintsBackfill(SchedulingHintsOn, AntiCheatSchedulingHintsOn);
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}反作弊进程调度提示",
            () => SaveSchedulingHintsCoreAsync(SchedulingHintsOn, enabled));
    }

    /// <summary>FEAT-31：保存偏好（机器级 HKLM 写入，需管理员权限）；失败回读真实偏好回填并如实提示。</summary>
    private async Task SaveSchedulingHintsCoreAsync(bool enabled, bool antiCheat)
    {
        if (await PreferenceSave.TrySaveAsync(_logger, "保存进程调度提示策略失败",
                () => _schedulingPolicy.SavePolicy(new ProcessSchedulingPolicy(enabled, antiCheat))) is { } error)
        {
            var stored = await Task.Run(_schedulingPolicy.GetPolicy);
            ForceSchedulingHintsBackfill(stored.Enabled, stored.ApplyToAntiCheat);
            LastMessage = $"进程调度提示保存失败（写入机器级设置需要管理员权限）：{error.Message}";
            return;
        }

        ForceSchedulingHintsBackfill(enabled, antiCheat);
        LastMessage = (enabled, antiCheat) switch
        {
            (true, true) => "已开启进程调度提示：回调将对已成功优化的游戏与反作弊进程关断电源节流并提升内存优先级。",
            (true, false) => "已开启进程调度提示：回调将对已成功优化的游戏进程关断电源节流并提升内存优先级（反作弊进程保持现状）。",
            _ => "已关闭进程调度提示（默认）：回调不触碰进程的电源节流与内存优先级。",
        };
        _logger.LogInformation("进程调度提示策略已保存：{Enabled}/{ApplyToAntiCheat}", enabled, antiCheat);
    }

    /// <summary>程序化回填调度提示开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceSchedulingHintsBackfill(bool enabled, bool antiCheat) =>
        _schedulingHintsBackfillGuard.Run(() =>
        {
            BackfillGuard.Set(enabled, () => SchedulingHintsOn, value => SchedulingHintsOn = value,
                OnPropertyChanged, nameof(SchedulingHintsOn));
            BackfillGuard.Set(antiCheat, () => AntiCheatSchedulingHintsOn, value => AntiCheatSchedulingHintsOn = value,
                OnPropertyChanged, nameof(AntiCheatSchedulingHintsOn));
        });

    /// <summary>FEAT-32：IFEO 漂移自愈开关事件转发（页面 Toggled → VM）。回填 / 忙碌 / 同值不触发写入。</summary>
    public void ApplyIfeoDriftRepairToggle(bool enabled)
    {
        if (_ifeoDriftRepairBackfillGuard.IsBackfilling || !IfeoDriftRepairEnabled || enabled == IfeoDriftRepairOn)
        {
            ForceIfeoDriftRepairBackfill(IfeoDriftRepairOn);
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}游戏优先级自动修复",
            () => SaveIfeoDriftRepairCoreAsync(enabled));
    }

    /// <summary>FEAT-32：保存自愈偏好（机器级 HKLM 写入，需管理员权限）；失败回读真实偏好回填并如实提示。</summary>
    private async Task SaveIfeoDriftRepairCoreAsync(bool enabled)
    {
        if (await PreferenceSave.TrySaveAsync(_logger, "保存游戏优先级自动修复设置失败",
                () => _ifeoDriftRepair.Save(enabled)) is { } error)
        {
            var stored = await Task.Run(_ifeoDriftRepair.GetEnabled);
            ForceIfeoDriftRepairBackfill(stored);
            LastMessage = $"游戏优先级自动修复设置保存失败（需要管理员权限）：{error.Message}";
            return;
        }

        ForceIfeoDriftRepairBackfill(enabled);
        LastMessage = enabled
            ? "已开启游戏优先级自动修复。启动时会按当前设置修复缺失或已变更的优先级，外部设置只报告，不会接管。"
            : "已关闭游戏优先级自动修复。启动时不会检查或修改优先级。";
        _logger.LogInformation("IFEO 漂移自愈偏好已保存：{Enabled}", enabled);
    }

    /// <summary>程序化回填自愈开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceIfeoDriftRepairBackfill(bool enabled) =>
        _ifeoDriftRepairBackfillGuard.Run(() =>
            BackfillGuard.Set(enabled, () => IfeoDriftRepairOn, value => IfeoDriftRepairOn = value,
                OnPropertyChanged, nameof(IfeoDriftRepairOn)));

    private void DispatchToggle(bool enabled, bool knownState, string displayName, Func<Task> operation)
    {
        if (!CanToggle || enabled == knownState)
        {
            // 回填或拒绝执行：强制 INPC 通知，让控件回到与系统一致的显示。
            OnPropertyChanged(nameof(AntiCheatOn));
            OnPropertyChanged(nameof(GameAffinityOn));
            OnPropertyChanged(nameof(PowerPlanOn));
            OnPropertyChanged(nameof(GameExitOn));
            OnPropertyChanged(nameof(GameLaunchOn));
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}{displayName}", async () =>
        {
            await operation();
            await RefreshStatesCoreAsync();
        });
    }

    private async Task ToggleAntiCheatCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _antiCheatSubscriptions.Disable());
            SetOutcome("关闭反作弊自动优化订阅", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启反作弊自动优化订阅"))
        {
            return;
        }

        var result = await Task.Run(() => _antiCheatSubscriptions.Enable(
            load.Settings.AntiCheat, BuildCallback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("反作弊自动优化订阅", result, () => _antiCheatSubscriptions.Disable());
            return;
        }

        SetOutcome("开启反作弊自动优化订阅", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    private async Task ToggleGameAffinityCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _gameAffinitySubscriptions.Disable());
            SetOutcome("关闭游戏相关性自动优化订阅", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启游戏相关性自动优化订阅"))
        {
            return;
        }

        var result = await Task.Run(() => _gameAffinitySubscriptions.Enable(
            load.Settings.Games, BuildCallback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("游戏相关性自动优化订阅", result, () => _gameAffinitySubscriptions.Disable());
            return;
        }

        SetOutcome("开启游戏相关性自动优化订阅", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    /// <summary>
    /// FEAT-08：开关游戏退出还原订阅。开启时按当前游戏列表写 <c>__InstanceDeletionEvent</c> 订阅；
    /// 列表为空时与其余订阅同一口径（空列表拼不出合法查询 → 顺手收敛并如实提示，不谎报已开启）。
    /// </summary>
    private async Task ToggleGameExitCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _gameExitSubscriptions.Disable());
            SetOutcome("关闭游戏退出还原电源计划", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启游戏退出还原电源计划"))
        {
            return;
        }

        var result = await Task.Run(() => _gameExitSubscriptions.Enable(
            load.Settings.Games, BuildCallback(KnownIdentifiers.WorkerCommandRestorePowerPlan)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("游戏退出还原电源计划", result, () => _gameExitSubscriptions.Disable());
            return;
        }

        SetOutcome("开启游戏退出还原电源计划", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    /// <summary>
    /// FEAT-13：开关游戏启动激活订阅。开启时按当前游戏列表写 <c>__InstanceCreationEvent</c> 订阅；
    /// 列表为空时与其余订阅同一口径（空列表拼不出合法查询 → 顺手收敛并如实提示，不谎报已开启）。
    /// </summary>
    private async Task ToggleGameLaunchCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _gameLaunchSubscriptions.Disable());
            SetOutcome("关闭游戏启动自动激活电源计划", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启游戏启动自动激活电源计划"))
        {
            return;
        }

        var result = await Task.Run(() => _gameLaunchSubscriptions.Enable(
            load.Settings.Games, BuildCallback(KnownIdentifiers.WorkerCommandActivatePowerPlan)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("游戏启动自动激活电源计划", result, () => _gameLaunchSubscriptions.Disable());
            return;
        }

        SetOutcome("开启游戏启动自动激活电源计划", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    /// <summary>
    /// 目标列表为空时的开启请求（WMI-02）：空列表拼不出合法查询，订阅不应存在 ——
    /// 顺手收敛掉可能残留的旧订阅并如实提示，不谎报"已开启"。
    /// </summary>
    private async Task DisableEmptyTargetSubscriptionAsync(
        string displayName, WmiSubscriptionEnableResult enable, Func<WmiOperationResult> disable)
    {
        var removed = await Task.Run(disable);
        var reason = enable.Message ?? $"{displayName}的目标列表为空";
        LastMessage = removed.Succeeded
            ? $"{reason}（已禁用{displayName}）"
            : $"{reason}（禁用{displayName}失败：{removed.Error}）";
        _logger.LogInformation("开启{DisplayName}被拒绝（目标列表为空）：{Message}", displayName, LastMessage);
    }

    private async Task TogglePowerPlanCoreAsync(bool enable)
    {
        // 电源计划内容不消费游戏列表，但约束 7 的门禁字面覆盖电源计划写入 —— 配置不可读时一并暂停。
        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, enable ? "创建游戏专用电源计划" : "删除游戏专用电源计划"))
        {
            return;
        }

        var result = enable
            ? await Task.Run(() => _powerPlans.CreateOrUpdate())
            : await Task.Run(() => _powerPlans.Remove());
        SetOutcome(enable ? "创建游戏专用电源计划" : "删除游戏专用电源计划",
            result.Succeeded, result.Error ?? result.Message ?? "已完成", result.Baseline);
    }

    // ---- 立即优化 ----

    [RelayCommand(CanExecute = nameof(CanRunImmediate))]
    private async Task OptimizeAntiCheatNowAsync()
    {
        await RunExclusiveAsync("立即优化反作弊进程", async () =>
        {
            // CFG-02 定案：立即优化按配置列表写进程优先级 / 亲和性，属"把配置变成系统状态"，纳入同一门禁。
            var load = await Task.Run(() => _settingsService.Load());
            if (!CheckConfigGate(load, "立即优化反作弊进程"))
            {
                return;
            }

            var result = await Task.Run(() => _runtimeOptimization.OptimizeAntiCheat(load.Settings.AntiCheat));
            LastMessage = DescribeRuntime("反作弊进程", result);
            _logger.LogInformation("立即优化反作弊进程完成：{Message}", LastMessage);
        }, refreshAfter: false);
    }

    [RelayCommand(CanExecute = nameof(CanRunImmediate))]
    private async Task OptimizeGameAffinityNowAsync()
    {
        await RunExclusiveAsync("立即优化游戏相关性", async () =>
        {
            // CFG-02 定案：同上，立即优化纳入 CFG-01 门禁。
            var load = await Task.Run(() => _settingsService.Load());
            if (!CheckConfigGate(load, "立即优化游戏相关性"))
            {
                return;
            }

            var result = await Task.Run(() => _gameAffinity.OptimizeRunningGames(load.Settings.Games));
            LastMessage = DescribeRuntime("游戏进程 CPU 相关性", result);
            _logger.LogInformation("立即优化游戏相关性完成：{Message}", LastMessage);
        }, refreshAfter: false);
    }

    private bool CanRunImmediate() => !IsBusy && SettingsApplicable;

    // ---- 一键全开（步骤进度 + 取消 + 撤销） ----

    [RelayCommand(CanExecute = nameof(CanStartOneClick))]
    private async Task RunOneClickAsync()
    {
        if (IsBusy)
        {
            return;
        }

        OneClickRunning = true;
        _oneClickCancellation = new CancellationTokenSource();
        NotifyOperationCommands();

        // Progress<T> 在 UI 线程回调；Enable 在线程池执行，逐步上报。
        var progress = new Progress<OneClickStepResult>(ApplyStepResult);
        var cancellation = _oneClickCancellation.Token;
        try
        {
            await _runner.RunAsync("一键全开", async () =>
            {
                // CFG-02：一键全开的首步就是按当前列表重建两条订阅 —— 门禁拒绝时整个流程不执行
                // 任何步骤（UI 状态已进入运行态并随后立即收敛，提示条给出暂停原因）。
                var load = await Task.Run(() => _settingsService.Load());
                if (!CheckConfigGate(load, "一键全开"))
                {
                    return null;
                }

                ResetOneClickSteps();
                var result = await Task.Run(() => _oneClick.Enable(BuildOneClickRequest(load.Settings), cancellation, progress));
                var effectiveResult = result with { RevertPlan = MergeRevertPlans(_lastOneClick?.RevertPlan, result.RevertPlan) };
                _lastOneClick = effectiveResult;
                RenderOneClickOutcome(effectiveResult);
                return null;
            }, NotifyOperationCommands, failureMessage: message => $"一键全开执行异常：{message}", isSystemWrite: true);
        }
        finally
        {
            OneClickRunning = false;
            _oneClickCancellation?.Dispose();
            _oneClickCancellation = null;
            NotifyOperationCommands();
        }
    }

    /// <summary>一键全开请求：游戏 / 反作弊列表取自当前配置，两条订阅回调指向本机 Worker。</summary>
    private OneClickRequest BuildOneClickRequest(OptimizerSettings settings) => new()
    {
        Games = settings.Games,
        AntiCheat = settings.AntiCheat,
        AntiCheatCallback = BuildCallback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat),
        GameAffinityCallback = BuildCallback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity),
    };

    /// <summary>把全部计划步骤先呈现为"等待中…"，随执行进度逐个更新结局。</summary>
    private void ResetOneClickSteps()
    {
        OneClickSteps.Clear();
        foreach (var step in OneClickOptimizationService.PlannedSteps)
        {
            OneClickSteps.Add(new OneClickStepItem { Name = step.Name });
        }
    }

    /// <summary>按最终结果重绘步骤并给出汇总（Progress 回调可能与返回次序交错，故以最终结果为准）。</summary>
    private void RenderOneClickOutcome(OneClickResult result)
    {
        foreach (var step in result.Steps)
        {
            ApplyStepResult(step);
        }

        HasRevertableSteps = result.RevertPlan is not null;
        if (result.Baseline is { } baseline)
        {
            BaselineRestoreAvailable = baseline.Succeeded;
        }

        // FEAT-14：一键若触发了首次基线快照（或其失败），随汇总一并提示（已存在时静默不重复打扰）。
        var outcome = result.WasCancelled ? "一键全开已取消" : "一键全开完成";
        var summary = $"{outcome}：成功 {result.SucceededCount} 项，跳过 {result.SkippedCount} 项，失败 {result.FailedCount} 项";
        if (result.HasFailures)
        {
            summary += "；已成功应用的步骤可点击“撤销已应用步骤”恢复";
        }

        LastMessage = ViewModelText.WithBaselineNote(summary, result.Baseline);
        _logger.LogInformation("一键全开完成：{Summary}", string.Join("；", result.Steps.Select(s => $"{s.Name}={s.Status}")));
    }

    private static OneClickRevertPlan? MergeRevertPlans(OneClickRevertPlan? previous, OneClickRevertPlan? current)
    {
        if (previous is null)
        {
            return current;
        }

        if (current is null)
        {
            return previous;
        }

        return new OneClickRevertPlan(
            previous.StepIds.Concat(current.StepIds).Distinct(StringComparer.Ordinal).ToArray(),
            previous.Games.Concat(current.Games).DistinctBy(game => game.Process, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>取消一键全开：令牌只在步骤之间检查，进行中步骤的内部系统写入会完整执行。</summary>
    [RelayCommand(CanExecute = nameof(CanCancelOneClick))]
    private void CancelOneClick()
    {
        var cancellation = _oneClickCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }

        cancellation.Cancel();
        NotifyOperationCommands();
        _logger.LogInformation("一键全开取消请求已提交（在当前步骤结束后生效）");
        LastMessage = "已请求取消：当前步骤完成后停止，剩余步骤记为跳过。";
    }

    /// <summary>恢复入口：撤销一键全开中本次真正创建的步骤（OC-01 撤销计划：一键前已开启的订阅 / 已存在的计划不在其中）。</summary>
    [RelayCommand(CanExecute = nameof(CanRevertOneClick))]
    private async Task RevertOneClickAsync()
    {
        if (_lastOneClick?.RevertPlan is not { } plan)
        {
            return;
        }

        await RunExclusiveAsync("撤销一键全开已应用步骤", async () =>
        {
            // 撤销只消费一键时捕获的计划：不重新读当前配置，一键后新增的游戏不在恢复范围（OC-01）。
            var result = await Task.Run(() => _oneClick.Revert(plan));
            LastMessage = $"撤销完成：成功 {result.SucceededCount} 项，失败 {result.FailedCount} 项"
                + (result.HasFailures ? $"（{ViewModelText.FailureDetails(result.Items)}）" : string.Empty);
            _logger.LogInformation("一键全开撤销完成：{Message}", LastMessage);
            _lastOneClick = null;
            HasRevertableSteps = false;
        });
    }

    private bool CanStartOneClick() => !IsBusy && !OneClickRunning && SettingsApplicable;
    private bool CanCancelOneClick() => OneClickRunning && _oneClickCancellation is { IsCancellationRequested: false };
    private bool CanRevertOneClick() => !IsBusy && HasRevertableSteps;

    /// <summary>刷新全部受门控 / 门禁影响的命令可用性（一键、取消、撤销、基线恢复与两个立即优化）。</summary>
    private void NotifyOperationCommands() =>
        CommandRefresh.Notify(
            OptimizeAntiCheatNowCommand,
            OptimizeGameAffinityNowCommand,
            RunOneClickCommand,
            CancelOneClickCommand,
            RevertOneClickCommand,
            PreviewBaselineRestoreCommand,
            ConfirmBaselineRestoreCommand);

    // ---- 恢复到一键前（FEAT-20：消费 FEAT-14 基线快照；两段式确认与快照库 FEAT-12 同型） ----

    /// <summary>存在基线快照时"恢复到一键前状态"入口可见（随状态刷新读取；恢复目标以基线内容为准）。</summary>
    [ObservableProperty]
    public partial bool BaselineRestoreAvailable { get; set; }

    /// <summary>恢复预览 / 恢复结果的逐项结局（只有真正预览或执行过才显示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBaselinePreviewText))]
    public partial string BaselinePreviewText { get; set; } = string.Empty;

    public bool HasBaselinePreviewText => BaselinePreviewText.Length > 0;

    /// <summary>存在待确认的基线恢复预览（预览与确认之间基线变化会作废它）。</summary>
    [ObservableProperty]
    public partial bool HasBaselineRestorePreview { get; set; }

    public bool CanConfirmBaselineRestore => !IsBusy && HasBaselineRestorePreview;

    /// <summary>恢复预览（第一段）：dry-run 只产出逐项计划，零系统写入。</summary>
    [RelayCommand(CanExecute = nameof(CanPreviewBaselineRestore))]
    private async Task PreviewBaselineRestoreAsync()
    {
        var previewVersion = Interlocked.Increment(ref _baselinePreviewVersion);
        ClearBaselineRestorePreview();
        await RunExclusiveAsync("预览恢复到一键前状态", async () =>
        {
            if (previewVersion != Volatile.Read(ref _baselinePreviewVersion))
            {
                return;
            }

            var outcome = await Task.Run(() => _snapshots.RestoreBaseline(new StateRestoreOptions(DryRun: true)));
            if (previewVersion != Volatile.Read(ref _baselinePreviewVersion))
            {
                return;
            }

            if (!outcome.SnapshotLoaded || outcome.Restore is null)
            {
                BaselinePreviewText = string.Empty;
                ClearBaselineRestorePreview();
                LastMessage = $"恢复预览失败：{outcome.LoadError}";
                _logger.LogWarning("恢复到一键前预览失败：{Error}", outcome.LoadError);
                return;
            }

            if (outcome.Confirmation is null)
            {
                BaselinePreviewText = string.Empty;
                ClearBaselineRestorePreview();
                LastMessage = "无法固定预览的基线版本，请重新预览后再确认恢复";
                return;
            }

            BaselinePreviewText = ViewModelText.DescribeRestore(outcome.Restore, dryRun: true);
            _pendingBaselineRestore = outcome.Confirmation;
            HasBaselineRestorePreview = true;
            LastMessage = $"预览完成：{outcome.Restore.PlannedCount} 项待执行，未写入任何系统状态；确认无误后点击“确认恢复”。";
            _logger.LogInformation("恢复到一键前预览完成：计划 {Planned} 项", outcome.Restore.PlannedCount);
        });
    }

    /// <summary>确认恢复（第二段，唯一真实写入口）：基线路径与预览时不一致即作废（上下文失效与快照库同型）。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmBaselineRestore))]
    private async Task ConfirmBaselineRestoreAsync()
    {
        if (_pendingBaselineRestore is not { } pendingRestore)
        {
            LastMessage = "没有待确认的恢复预览，请先点击“恢复到一键前状态”";
            return;
        }

        await RunExclusiveAsync("确认恢复到一键前状态", async () =>
        {
            if (!ReferenceEquals(_pendingBaselineRestore, pendingRestore))
            {
                LastMessage = "基线恢复预览已失效，请重新预览后再确认";
                return;
            }

            // 预览与确认之间基线被删除或重新捕获（其他操作触发了新的首次写入），旧确认不再成立，必须重新预览。
            var currentPath = _snapshots.FindBaselinePath();
            if (!string.Equals(currentPath, pendingRestore.Path, StringComparison.Ordinal))
            {
                BaselinePreviewText = string.Empty;
                ClearBaselineRestorePreview();
                LastMessage = "基线快照在预览后发生了变化，请重新预览后再确认恢复";
                _logger.LogWarning("基线恢复确认被拒绝：基线路径已变化（{Previewed} → {Current}）", pendingRestore.Path, currentPath);
                return;
            }

            ClearBaselineRestorePreview();
            BaselinePreviewText = string.Empty;
            var outcome = await Task.Run(() => _snapshots.ConfirmRestore(pendingRestore));
            if (!outcome.SnapshotLoaded || outcome.Restore is null)
            {
                LastMessage = $"恢复失败：{outcome.LoadError}";
                _logger.LogWarning("恢复到一键前失败：{Error}", outcome.LoadError);
                return;
            }

            var result = outcome.Restore;
            BaselinePreviewText = ViewModelText.DescribeRestore(result, dryRun: false);
            ClearBaselineRestorePreview();
            LastMessage = result.Succeeded
                ? $"已恢复到基线快照记录的状态：执行 {result.ExecutedCount} 项，跳过 {result.SkippedCount} 项"
                : $"恢复完成，但有 {result.FailedCount} 项失败（其余条目已按计划处理）；可重新预览后重试";
            _logger.LogInformation("恢复到一键前完成：执行 {Executed}，跳过 {Skipped}，失败 {Failed}",
                result.ExecutedCount, result.SkippedCount, result.FailedCount);
        });
    }

    /// <summary>取消待确认的恢复预览（只清除登记，零写入）。</summary>
    [RelayCommand]
    private void CancelBaselineRestore()
    {
        Interlocked.Increment(ref _baselinePreviewVersion);
        BaselinePreviewText = string.Empty;
        ClearBaselineRestorePreview();
        LastMessage = "已取消恢复预览";
    }

    private bool CanPreviewBaselineRestore() => !IsBusy;

    private void ClearBaselineRestorePreview()
    {
        _pendingBaselineRestore = null;
        HasBaselineRestorePreview = false;
    }

    private void ApplyStepResult(OneClickStepResult step)
    {
        var item = OneClickSteps.FirstOrDefault(i => i.Name == step.Name);
        if (item is null)
        {
            return;
        }

        item.StateLevel = step.Status switch
        {
            OperationStatus.Succeeded => "Normal",
            OperationStatus.Skipped => "Caution",
            _ => "Error",
        };
        item.StateText = step.Status switch
        {
            OperationStatus.Succeeded => "成功",
            OperationStatus.Skipped => step.Detail ?? "跳过",
            _ => "失败",
        };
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
