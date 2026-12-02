using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>亲和性策略下拉选项（FEAT-15，UI 模型；Label 供 ComboBox 显示）。</summary>
public sealed record AffinityPolicyOption(AffinityPolicy Value, string Label);

/// <summary>状态卡片条目（UI 模型，不持有系统访问能力；可观察以便刷新后更新显示）。</summary>
public sealed partial class StatusItem : ObservableObject
{
    public required string Title { get; init; }

    /// <summary>Normal=已开启，Caution=未开启，Error=查询失败，Pending=检测中。</summary>
    [ObservableProperty]
    public partial string StateLevel { get; set; } = "Pending";

    [ObservableProperty]
    public partial string StateText { get; set; } = "检测中…";

    [ObservableProperty]
    public partial string DetailText { get; set; } = string.Empty;
}

/// <summary>游戏列表条目（UI 模型）。</summary>
public sealed partial class GameListItem : ObservableObject
{
    public required string DisplayName { get; init; }
    public required string Process { get; init; }
    public required string CpuText { get; init; }
    public required string IoText { get; init; }

    /// <summary>Normal=已写入 IFEO，Caution=未写入，Error=查询失败，Pending=未查询。</summary>
    [ObservableProperty]
    public partial string PriorityLevel { get; set; } = "Pending";

    [ObservableProperty]
    public partial string PriorityText { get; set; } = string.Empty;
}

/// <summary>
/// 状态页 ViewModel：只通过 <see cref="IOptimizerStatusService"/>（Core 用例）读取系统状态，
/// 不触碰注册表/WMI。刷新与亲和性策略保存（HKLM 写入）都经共享的 <see cref="ExclusiveOperationRunner"/>
/// 执行（LIFECYCLE-02：忙碌拒绝 + 在途登记延迟关窗的同一单点机制；异常折算到卡片 Error 态
/// 或策略说明文字）。注意：XAML 代码后置类（MainWindow/App）必须位于根命名空间 GameOptimizer.App，
/// 嵌套子命名空间（如 .Views）会触发 WinAppSDK 2.5.1 XAML 编译器 pass1 静默失败（见 P2 报告）。
/// </summary>
public partial class StatusViewModel : ObservableObject
{
    private readonly IOptimizerStatusService _statusService;
    private readonly IAffinityPolicyPreferences _affinityPolicyPreferences;
    private readonly IWmiForeignSubscriptionPreferences _foreignPolicyPreferences;
    private readonly IProcessSchedulingPolicyPreferences _schedulingPolicyPreferences;
    private readonly IHealthReminderPreferences _healthReminderPreferences;
    private readonly IHeartbeatPreferences _heartbeatPreferences;
    private readonly IOptimizationEventLog _eventLog;
    private readonly ILogger<StatusViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;
    private readonly BackfillGuard _policySelectionBackfillGuard = new();
    private readonly BackfillGuard _foreignPolicyBackfillGuard = new();
    private readonly BackfillGuard _heartbeatBackfillGuard = new();
    private IReadOnlyList<string> _healthAttentionSubjects = [];
    private string _healthAttentionBaseText = string.Empty;

    public StatusViewModel(
        IOptimizerStatusService statusService,
        IAffinityPolicyPreferences affinityPolicyPreferences,
        IWmiForeignSubscriptionPreferences foreignPolicyPreferences,
        IProcessSchedulingPolicyPreferences schedulingPolicyPreferences,
        IHealthReminderPreferences healthReminderPreferences,
        IHeartbeatPreferences heartbeatPreferences,
        IOptimizationEventLog eventLog,
        UiBusyTracker tracker,
        ILogger<StatusViewModel> logger)
    {
        _statusService = statusService;
        _affinityPolicyPreferences = affinityPolicyPreferences;
        _foreignPolicyPreferences = foreignPolicyPreferences;
        _schedulingPolicyPreferences = schedulingPolicyPreferences;
        _healthReminderPreferences = healthReminderPreferences;
        _heartbeatPreferences = heartbeatPreferences;
        _eventLog = eventLog;
        _logger = logger;
        // 刷新失败折算到六张状态卡（既有呈现面）；策略保存失败在操作体内折算到策略说明文字，
        // 不会走到该回调（保存失败不得改写状态卡）。
        _runner = new ExclusiveOperationRunner(
            tracker, logger, () => IsBusy, value => IsBusy = value,
            message => SetAllStates("查询失败", message, "Error"));
    }

    public ObservableCollection<StatusItem> Items { get; } =
    [
        new() { Title = "反作弊进程自动优化" },
        new() { Title = "游戏进程 CPU 相关性" },
        new() { Title = "游戏启动自动激活电源计划" },
        new() { Title = "游戏专用电源计划" },
        new() { Title = "供电状态" },
        new() { Title = "处理器拓扑能力" },
    ];

    public ObservableCollection<GameListItem> Games { get; } = [];

    [ObservableProperty]
    public partial string SettingsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    [NotifyPropertyChangedFor(nameof(AffinityPolicyEnabled))]
    [NotifyPropertyChangedFor(nameof(ForeignPolicyEnabled))]
    [NotifyPropertyChangedFor(nameof(HeartbeatToggleEnabled))]
    public partial bool IsBusy { get; set; }

    // ---- 亲和性策略（FEAT-15，拓扑卡片旁的可选偏好）----

    public ObservableCollection<AffinityPolicyOption> AffinityPolicyOptions { get; } =
    [
        new(AffinityPolicy.Standard, "现行规则（默认）"),
        new(AffinityPolicy.HybridAware, "混合架构感知"),
    ];

    /// <summary>下拉当前选中项（程序化回填经 <see cref="ForcePolicySelection"/>，不注册为用户编辑）。</summary>
    [ObservableProperty]
    public partial int SelectedAffinityPolicyIndex { get; set; } = -1;

    /// <summary>混合架构感知策略是否可选用（仅混合架构且拓扑可读时可选）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AffinityPolicyEnabled))]
    public partial bool AffinityPolicyApplicable { get; set; }

    /// <summary>策略卡片的适用性说明（不适用时带原因）。</summary>
    [ObservableProperty]
    public partial string AffinityPolicyStateText { get; set; } = "检测中…";

    /// <summary>策略说明与保存结果（保存失败在此如实提示并回退选择）。</summary>
    [ObservableProperty]
    public partial string AffinityPolicyNoteText { get; set; } = string.Empty;

    /// <summary>下拉仅在"可选用且无在途操作"时可交互。</summary>
    public bool AffinityPolicyEnabled => AffinityPolicyApplicable && !IsBusy;

    // ---- Foreign 订阅处置策略（FEAT-21，机器级 opt-in，默认关）----

    /// <summary>Foreign 订阅"只报告不接管"开关（程序化回填经 <see cref="ForceForeignPolicy"/>，不注册为用户编辑）。</summary>
    [ObservableProperty]
    public partial bool ReportForeignOnly { get; set; }

    /// <summary>Foreign 策略说明与保存结果（保存失败在此如实提示并回退开关）。</summary>
    [ObservableProperty]
    public partial string ForeignPolicyNoteText { get; set; } = string.Empty;

    /// <summary>开关仅在无在途操作时可交互。</summary>
    public bool ForeignPolicyEnabled => !IsBusy;

    // ---- 健康提醒卡（FEAT-24：存在可修复项时的可关闭提醒，不自动修复）----

    /// <summary>提醒卡是否可见：判定可用且存在可修复项，且用户未关闭过同一主题集（新主题出现时提醒回归）。</summary>
    [ObservableProperty]
    public partial bool HasHealthAttention { get; set; }

    /// <summary>提醒卡正文：主题清单（稳定名，不含路径 / 用户名，截图友好）+ 去健康中心的指引。</summary>
    [ObservableProperty]
    public partial string HealthAttentionText { get; set; } = string.Empty;

    // ---- 自动优化心跳（FEAT-37：事件记录尾部的派生事实，零系统写入）----

    /// <summary>心跳检查开关（机器级偏好，默认开；程序化回填经 <see cref="ForceHeartbeat"/>，不注册为用户编辑）。</summary>
    [ObservableProperty]
    public partial bool HeartbeatEnabled { get; set; }

    /// <summary>心跳总状态：正常 / 需要关注（N 项）/ 已关闭 / 不可用 / 未查询。</summary>
    [ObservableProperty]
    public partial string HeartbeatStateText { get; set; } = "检测中…";

    /// <summary>各回调命令的最近一次成功回调（一行一个命令；只陈述已读记录内的事实）。</summary>
    [ObservableProperty]
    public partial string HeartbeatDetailText { get; set; } = string.Empty;

    /// <summary>心跳开关的保存结果 / 失败说明（保存失败回退开关并在卡内提示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHeartbeatNote))]
    public partial string HeartbeatNoteText { get; set; } = string.Empty;

    /// <summary>是否有保存结果说明（为空时不占位）。</summary>
    public bool HasHeartbeatNote => HeartbeatNoteText.Length > 0;

    /// <summary>开关仅在无在途操作时可交互。</summary>
    public bool HeartbeatToggleEnabled => !IsBusy;

    /// <summary>FEAT-31：进程调度提示的当前策略呈现（只读；开关在自动优化页，状态页只展示）。</summary>
    [ObservableProperty]
    public partial string SchedulingPolicyStateText { get; set; } = "检测中…";

    /// <summary>FEAT-31：调度提示的口径说明（恒定文案）。</summary>
    [ObservableProperty]
    public partial string SchedulingPolicyNoteText { get; set; } = string.Empty;

    /// <summary>FEAT-32：最近一次 IFEO 漂移自愈的呈现（只读，来自事件记录尾部；无记录 = 从未触发）。</summary>
    [ObservableProperty]
    public partial string LastIfeoRepairText { get; set; } = "检测中…";

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RefreshAsync() =>
        _runner.RunAsync(
            "刷新状态",
            async () =>
            {
                // 系统查询是同步调用，放到线程池避免阻塞 UI 线程。
                var status = await Task.Run(() => _statusService.GetStatus(new StatusRequest
                {
                    IncludeGamePriorities = true,
                    // FEAT-37：心跳与状态同一次查询产出（偏好关闭时仍零事件记录读取）。
                    IncludeHeartbeat = true,
                }));
                // FEAT-15：策略偏好与拓扑同批读取，刷新后回填下拉（回填不注册为用户编辑，不触发写回）。
                var storedPolicy = await Task.Run(_affinityPolicyPreferences.GetPolicy);
                // FEAT-21：Foreign 处置策略与状态同批读取，刷新后回填开关（回填不注册为用户编辑，不触发写回）。
                var reportForeignOnly = await Task.Run(_foreignPolicyPreferences.GetReportForeignOnly);
                // FEAT-31：调度提示策略与状态同批读取（只读呈现；开关本体在自动优化页）。
                var schedulingPolicy = await Task.Run(_schedulingPolicyPreferences.GetPolicy);
                // FEAT-32：最近一次 IFEO 自愈随状态刷新一并读取（事件记录尾部，只读）。
                var lastRepair = await Task.Run(DescribeLastIfeoRepair);
                // FEAT-24：健康提醒判定随状态查询产出；关闭标记与主题集同批读取（回填不触发写回）。
                var dismissed = await Task.Run(_healthReminderPreferences.GetDismissed);
                var dismissedSubjects = await Task.Run(_healthReminderPreferences.GetDismissedSubjects);
                ApplyStatus(status, storedPolicy);
                ForceForeignPolicy(reportForeignOnly);
                DescribeSchedulingPolicy(schedulingPolicy);
                LastIfeoRepairText = lastRepair;
                ApplyHeartbeat(status.Heartbeat);
                ApplyHealthAttention(status.HealthAttention, dismissed, dismissedSubjects);
                _logger.LogInformation("状态刷新完成：反作弊订阅 {AntiCheat}，相关性订阅 {Affinity}，启动激活订阅 {GameLaunch}，电源计划 {PowerPlan}，游戏 {Games} 项",
                    status.AntiCheatWmi.IsComplete, status.GameAffinityWmi.IsComplete, status.GameLaunchWmi.IsComplete, status.PowerPlan.Exists, status.GameListCount);
                return null;
            },
            // 异常消息原样折算给状态卡（构造时的 setFailureMessage 回调），不再套"操作失败：…"前缀。
            failureMessage: static message => message);

    /// <summary>FEAT-31：调度提示策略的呈现折算（开关在自动优化页；本卡只陈述当前偏好与口径）。</summary>
    private void DescribeSchedulingPolicy(ProcessSchedulingPolicy policy)
    {
        SchedulingPolicyStateText = policy switch
        {
            { Enabled: true, ApplyToAntiCheat: true } => "已开启（游戏与反作弊进程都应用）",
            { Enabled: true } => "已开启（仅游戏进程应用；反作弊保持现状）",
            _ => "关闭（默认）",
        };
        SchedulingPolicyNoteText = "开启后，自动回调会对已成功优化的目标进程关断电源节流（EcoQoS 规避）并把内存优先级"
            + "提到系统默认 Normal —— 进程局部的建议性提示，进程退出即消失，没有还原对象；逐进程结局只写 worker.log。";
    }

    /// <summary>FEAT-32：最近一次 IFEO 自愈的呈现折算（事件记录尾部聚合，单源 <see cref="IfeoDriftRepairEventQueries"/>）。</summary>
    private string DescribeLastIfeoRepair()
    {
        try
        {
            return IfeoDriftRepairEventQueries.LastRun(_eventLog.ReadRecent(OptimizationEventLogTailSize)) is { } run
                ? $"最近一次：{run.StartedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}（重写 {run.Rewritten} 项，失败 {run.Failed} 项）"
                : "无修复记录（自愈未开启或从未触发）";
        }
        catch (Exception ex)
        {
            // 读不到 ≠ 没有发生（ERR-01）：读取失败如实说明，不折算成"无记录"。
            return $"事件记录读取失败（{ex.Message}）";
        }
    }

    /// <summary>自愈行检索的尾部窗口（与事件面板同量级；自愈每启动至多一次）。</summary>
    private const int OptimizationEventLogTailSize = 200;

    private bool CanRefresh() => !IsBusy;

    private void ApplyStatus(OptimizerStatus status, AffinityPolicy storedPolicy)
    {
        var antiCheat = Items[0];
        antiCheat.StateLevel = MapLevel(status.AntiCheatWmi);
        antiCheat.StateText = MapText(status.AntiCheatWmi);
        antiCheat.DetailText = DescribeWmiDetail(status.AntiCheatWmi);

        var affinity = Items[1];
        affinity.StateLevel = MapLevel(status.GameAffinityWmi);
        affinity.StateText = MapText(status.GameAffinityWmi);
        affinity.DetailText = DescribeWmiDetail(status.GameAffinityWmi);

        // FEAT-13：启动激活订阅（默认关、独立生命周期），呈现与另两条订阅同一套口径。
        var gameLaunch = Items[2];
        gameLaunch.StateLevel = MapLevel(status.GameLaunchWmi);
        gameLaunch.StateText = MapText(status.GameLaunchWmi);
        gameLaunch.DetailText = DescribeWmiDetail(status.GameLaunchWmi);

        var powerPlan = Items[3];
        if (!status.PowerPlan.QuerySucceeded)
        {
            powerPlan.StateLevel = "Error";
            powerPlan.StateText = "查询失败";
            powerPlan.DetailText = status.PowerPlan.Error ?? string.Empty;
        }
        else
        {
            powerPlan.StateLevel = status.PowerPlan.Exists && status.PowerPlan.IsActive == true ? "Normal" : "Caution";
            powerPlan.StateText = status.PowerPlan.Exists
                ? (status.PowerPlan.IsActive == true ? "已创建并激活" : "已创建，未激活")
                : "未创建";
            powerPlan.DetailText = ViewModelText.PowerPlanNotes(status.PowerPlan);
        }

        var powerSupply = Items[4];
        if (!status.PowerSupply.QuerySucceeded)
        {
            powerSupply.StateLevel = "Error";
            powerSupply.StateText = "查询失败";
        }
        else
        {
            powerSupply.StateLevel = status.PowerSupply.State switch
            {
                PowerSupplyState.Ac => "Normal",
                PowerSupplyState.Battery => "Caution",
                _ => "Caution",
            };
            powerSupply.StateText = status.PowerSupply.State switch
            {
                PowerSupplyState.Ac => "交流电供电",
                PowerSupplyState.Battery => "电池供电",
                _ => "未知",
            };
        }

        powerSupply.DetailText = ViewModelText.PowerSupplyDetail(status.PowerSupply);

        var topology = Items[5];
        if (!status.Topology.QuerySucceeded)
        {
            topology.StateLevel = "Error";
            topology.StateText = "查询失败";
        }
        else if (status.Topology.PhysicalCoreCount <= 0)
        {
            topology.StateLevel = "Caution";
            topology.StateText = "未知";
        }
        else if (status.Topology.LogicalProcessorCount > 64)
        {
            topology.StateLevel = "Caution";
            topology.StateText = "超过 64 逻辑处理器";
        }
        else
        {
            topology.StateLevel = status.Topology.IsHybrid ? "Caution" : "Normal";
            topology.StateText = status.Topology.IsHybrid ? "混合架构" : "非混合架构";
        }

        topology.DetailText = ViewModelText.ProcessorTopologyDetail(status.Topology);

        ApplyAffinityPolicy(status.Topology, storedPolicy);

        Games.Clear();
        foreach (var game in status.Games)
        {
            Games.Add(BuildGameListItem(game, status.GamePriorities));
        }

        SettingsSummary = ViewModelText.SettingsSummary(status, "来源");
    }

    /// <summary>
    /// 拓扑卡片旁的亲和性策略卡（FEAT-15）：按拓扑事实折算可选用性并回填已存偏好。
    /// 仅混合架构（EfficiencyClass 多于一档）且拓扑可读时可选用；非混合 / 未知 / 超 64 逻辑处理器如实显示"不适用"。
    /// </summary>
    private void ApplyAffinityPolicy(ProcessorTopology topology, AffinityPolicy storedPolicy)
    {
        var (applicable, stateText) = DescribePolicyAvailability(topology);
        AffinityPolicyApplicable = applicable;
        AffinityPolicyStateText = stateText;
        AffinityPolicyNoteText = "策略只影响“立即优化”与自动回调的核心选择：混合架构感知 = 游戏限至性能核、反作弊限至能效核；"
            + "拓扑未知或不适用时自动回退现行规则。";
        ForcePolicySelection(storedPolicy == AffinityPolicy.HybridAware ? 1 : 0);
    }

    private static (bool Applicable, string StateText) DescribePolicyAvailability(ProcessorTopology topology) =>
        !topology.QuerySucceeded ? (false, "不适用（拓扑查询失败）")
        : topology.PhysicalCoreCount <= 0 ? (false, "不适用（拓扑未知）")
        : topology.LogicalProcessorCount > 64 ? (false, "不适用（超过 64 逻辑处理器）")
        : !topology.IsHybrid ? (false, "不适用（非混合架构）")
        : (true, "可选用（混合架构）");

    /// <summary>页面 SelectionChanged 转发：程序化回填 / 越界 / 不可选用 / 忙碌期间一律不触发写回。</summary>
    public void ApplyAffinityPolicySelection(int index)
    {
        if (_policySelectionBackfillGuard.IsBackfilling || index < 0 || index >= AffinityPolicyOptions.Count)
        {
            return;
        }

        if (index == SelectedAffinityPolicyIndex)
        {
            return;
        }

        if (!AffinityPolicyApplicable || IsBusy)
        {
            ForcePolicySelection(SelectedAffinityPolicyIndex);
            return;
        }

        _ = SavePolicyAsync(AffinityPolicyOptions[index].Value, index);
    }

    /// <summary>
    /// 偏好即选即存（机器级 HKLM 写入，需管理员权限）：经独占执行器执行（LIFECYCLE-02），
    /// 写入在途时窗口关闭被 <see cref="UiBusyTracker"/> 延迟；失败回退选择并如实提示。
    /// 失败呈现是策略卡自己的说明文字（不改写状态卡），因此在操作体内折算后正常返回，
    /// 不走构造时的状态卡回调。
    /// </summary>
    private Task SavePolicyAsync(AffinityPolicy policy, int index) =>
        _runner.RunAsync(
            "保存亲和性策略偏好",
            async () =>
            {
                if (await PreferenceSave.TrySaveAsync(_logger, "保存亲和性策略偏好失败",
                        () => _affinityPolicyPreferences.SavePolicy(policy)) is { } error)
                {
                    ForcePolicySelection(SelectedAffinityPolicyIndex);
                    AffinityPolicyNoteText = $"亲和性策略保存失败（需要管理员权限），已恢复为原选择：{error.Message}";
                    return null;
                }

                ForcePolicySelection(index);
                AffinityPolicyNoteText = policy == AffinityPolicy.HybridAware
                    ? "已选择混合架构感知策略：游戏限至性能核、反作弊限至能效核（对之后的所有“立即优化”与自动回调生效）。"
                    : "已选择现行冻结规则：游戏只取消首核绑定，反作弊绑定末核（超过 64 逻辑处理器保守拒绝）。";
                _logger.LogInformation("亲和性策略偏好已保存：{Policy}", policy);
                return null;
            });

    /// <summary>程序化回填下拉选中项：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForcePolicySelection(int index) =>
        _policySelectionBackfillGuard.Run(() =>
            BackfillGuard.Set(index, () => SelectedAffinityPolicyIndex, value => SelectedAffinityPolicyIndex = value,
                OnPropertyChanged, nameof(SelectedAffinityPolicyIndex)));

    /// <summary>
    /// 页面 Foreign 开关事件转发：程序化回填 / 忙碌期间不触发写回；偏好即选即存（机器级 HKLM 写入，
    /// 需管理员权限）经独占执行器执行，失败回退开关并在本卡说明文字如实提示（不改写状态卡）。
    /// </summary>
    public void ApplyForeignPolicyToggle(bool enabled)
    {
        if (_foreignPolicyBackfillGuard.IsBackfilling)
        {
            return;
        }

        if (enabled == ReportForeignOnly || IsBusy)
        {
            ForceForeignPolicy(ReportForeignOnly);
            return;
        }

        _ = SaveForeignPolicyAsync(enabled);
    }

    private Task SaveForeignPolicyAsync(bool enabled) =>
        _runner.RunAsync(
            "保存 Foreign 订阅处置策略",
            async () =>
            {
                if (await PreferenceSave.TrySaveAsync(_logger, "保存 Foreign 订阅处置策略失败",
                        () => _foreignPolicyPreferences.SaveReportForeignOnly(enabled)) is { } error)
                {
                    ForceForeignPolicy(!enabled);
                    ForeignPolicyNoteText = $"Foreign 策略保存失败（需要管理员权限），已恢复为原状态：{error.Message}";
                    return null;
                }

                ForceForeignPolicy(enabled);
                ForeignPolicyNoteText = enabled
                    ? "已开启：内容与当前配置不一致的（Foreign）订阅在核对时只报告、不自动重建 —— 监控名单可能与配置暂时不一致；"
                        + "关闭后下次核对（启动或保存配置）立即按当前配置重建收敛。"
                    : "已关闭（默认）：Foreign 订阅在核对时按当前配置自动重建，监控名单始终收敛到当前配置。";
                _logger.LogInformation("Foreign 订阅处置策略已保存：{Enabled}", enabled);
                return null;
            });

    /// <summary>程序化回填 Foreign 开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceForeignPolicy(bool value) =>
        _foreignPolicyBackfillGuard.Run(() =>
            BackfillGuard.Set(value, () => ReportForeignOnly, enabled => ReportForeignOnly = enabled,
                OnPropertyChanged, nameof(ReportForeignOnly)));

    /// <summary>
    /// 健康提醒卡回填（FEAT-24）：判定由状态用例随查询产出（Core 内完成，无第二诊断入口）。
    /// 用户关闭过"同一主题集"时不再提醒（机器级标记，UpdateCheck 先例）；出现新的可修复主题时提醒回归。
    /// 文案只含稳定主题名 —— 诊断全程只读、提醒卡零系统写入、不自动修复（FEAT-05 冻结边界）。
    /// FEAT-37：心跳主题的查看入口是本页心跳卡（健康中心没有心跳修复项），文案指向心跳卡。
    /// </summary>
    private void ApplyHealthAttention(HealthAttentionStatus attention, bool dismissed, string dismissedSubjects)
    {
        _healthAttentionSubjects = attention.Subjects;
        HasHealthAttention = attention.JudgmentAvailable
            && attention.HasRepairableItems
            && !(dismissed && SameSubjectSet(attention.Subjects, dismissedSubjects));
        var heartbeatSubject = attention.Subjects.Contains("自动优化回调心跳", StringComparer.Ordinal);
        _healthAttentionBaseText = HasHealthAttention
            ? $"健康检查发现 {attention.Subjects.Count} 项可修复问题：{string.Join("、", attention.Subjects)}。"
                + (heartbeatSubject
                    ? "心跳异常请在本页「自动优化心跳」卡查看各命令最近成功时间；其余可修复项可到「其他工具」页的健康中心逐项确认修复。"
                    : "可到「其他工具」页的健康中心逐项确认修复。")
                + "本提醒不会自动执行任何修复。"
            : string.Empty;
        HealthAttentionText = _healthAttentionBaseText;
    }

    /// <summary>主题集一致判定（顺序无关）：关闭只对"同一组问题"生效，新主题加入即提醒回归。</summary>
    private static bool SameSubjectSet(IReadOnlyList<string> subjects, string dismissedSubjects)
    {
        var stored = dismissedSubjects.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return subjects.Count == stored.Length && !subjects.Except(stored, StringComparer.Ordinal).Any();
    }

    /// <summary>
    /// 关闭提醒（用户显式动作才写机器级标记；经独占执行器执行，LIFECYCLE-02）。
    /// 关闭失败折算到本卡（不改写状态卡）：卡片保持可见并在正文后缀失败说明，可重试。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task DismissHealthAttentionAsync() =>
        _runner.RunAsync(
            "关闭健康提醒",
            async () =>
            {
                try
                {
                    var subjects = string.Join(";", _healthAttentionSubjects);
                    await Task.Run(() => _healthReminderPreferences.SaveDismissal(true, subjects));
                    HasHealthAttention = false;
                    _logger.LogInformation("健康提醒已关闭：{Subjects}", subjects);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "关闭健康提醒失败");
                    HasHealthAttention = true;
                    HealthAttentionText = $"{_healthAttentionBaseText}（关闭未成功：写入机器级设置需要管理员权限，可重试）";
                }

                return null;
            });

    /// <summary>
    /// 心跳卡回填（FEAT-37）：偏好与各命令的"最近一次成功回调"都由同一次状态查询产出。
    /// 关闭 / 不可用时如实说明（零查询或读取失败不得折算成"从未触发"，ERR-01）；
    /// 只有可用时才列出各命令状态，且措辞限定在"已读记录内"（事件尾部有界）。
    /// </summary>
    private void ApplyHeartbeat(HeartbeatStatus heartbeat)
    {
        ForceHeartbeat(heartbeat.Enabled);
        switch (heartbeat.Availability)
        {
            case HeartbeatAvailability.NotRequested:
                HeartbeatStateText = "未查询";
                HeartbeatDetailText = string.Empty;
                break;
            case HeartbeatAvailability.Disabled:
                HeartbeatStateText = "已关闭";
                HeartbeatDetailText = "心跳检查已关闭：状态页与健康提醒都不读取事件记录（零查询）。";
                break;
            case HeartbeatAvailability.Unavailable:
                HeartbeatStateText = "不可用";
                HeartbeatDetailText = heartbeat.UnavailableReason ?? "心跳不可用。";
                break;
            default:
                RenderHeartbeat(heartbeat.Summary!);
                break;
        }
    }

    private void RenderHeartbeat(OptimizationHeartbeatSummary summary)
    {
        var needingAttention = summary.Commands.Count(
            command => command.State == HeartbeatCommandState.Stale
                || (command.State == HeartbeatCommandState.NeverSucceeded && command.Events > 0));
        HeartbeatStateText = needingAttention > 0
            ? $"需要关注（{needingAttention} 项）"
            : summary.Commands.Any(command => command.State == HeartbeatCommandState.Normal)
                ? "正常"
                : summary.Commands.All(command => command.State == HeartbeatCommandState.NotExpected)
                    ? "未启用（订阅未开启或无目标）"
                    : "等待首次自动优化回调";
        HeartbeatDetailText = string.Join(
            Environment.NewLine,
            summary.Commands.Select(command => DescribeHeartbeatCommand(command, summary)));
    }

    /// <summary>
    /// 单命令心跳的呈现：未期望命令只说明未启用；三态按"正常 / 长期未触发 / 从未成功"分列，
    /// 时延用本地时间与相对时长 —— 事件尾部有界，措辞统一为"已读记录内"。
    /// </summary>
    private static string DescribeHeartbeatCommand(
        HeartbeatCommandStatus command, OptimizationHeartbeatSummary summary)
    {
        var name = HeartbeatCommandName(command.Operation);
        return command.State switch
        {
            HeartbeatCommandState.NotExpected => $"{name}：未启用（订阅未开启或无目标）",
            HeartbeatCommandState.Normal =>
                $"{name}：正常（最近成功 {DescribeMoment(command.LastSuccessAt!.Value)}，"
                + $"{DescribeAge(summary.EvaluatedAt - command.LastSuccessAt.Value)}）",
            HeartbeatCommandState.Stale =>
                $"{name}：长期未触发（最近成功 {DescribeMoment(command.LastSuccessAt!.Value)}，"
                + $"{DescribeAge(summary.EvaluatedAt - command.LastSuccessAt.Value)}；"
                + $"阈值 {(int)summary.StaleAfter.TotalDays} 天）",
            _ => command.Events > 0
                ? $"{name}：回调过但从未成功（共 {command.Events} 次，最近回调 {DescribeMoment(command.LastEventAt!.Value)}）"
                : $"{name}：已读记录内无回调",
        };
    }

    private static string DescribeMoment(DateTimeOffset value) =>
        value.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    private static string DescribeAge(TimeSpan age) =>
        age < TimeSpan.FromMinutes(1) ? "不到 1 分钟前"
        : age < TimeSpan.FromHours(1) ? $"约 {Math.Max(1, (int)age.TotalMinutes)} 分钟前"
        : age < TimeSpan.FromDays(1) ? $"约 {(int)age.TotalHours} 小时前"
        : $"约 {(int)age.TotalDays} 天前";

    /// <summary>回调命令的呈现名（稳定命令名 → 用户可读名称；未知命令原样显示）。</summary>
    private static string HeartbeatCommandName(string operation) => operation switch
    {
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat => "反作弊自动优化",
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity => "游戏相关性自动优化",
        KnownIdentifiers.WorkerCommandRestorePowerPlan => "游戏退出还原电源计划",
        KnownIdentifiers.WorkerCommandActivatePowerPlan => "游戏启动激活电源计划",
        _ => operation,
    };

    /// <summary>
    /// 页面心跳开关事件转发：程序化回填 / 忙碌期间不触发写回；偏好即选即存（机器级 HKLM 写入，
    /// 需管理员权限）经独占执行器执行，失败回退开关并在本卡说明文字如实提示（不改写状态卡）。
    /// 开启后立即刷新一次，让各命令心跳在本次操作内出现。
    /// </summary>
    public void ApplyHeartbeatToggle(bool enabled)
    {
        if (_heartbeatBackfillGuard.IsBackfilling)
        {
            return;
        }

        if (enabled == HeartbeatEnabled || IsBusy)
        {
            ForceHeartbeat(HeartbeatEnabled);
            return;
        }

        _ = SaveHeartbeatAsync(enabled);
    }

    private async Task SaveHeartbeatAsync(bool enabled)
    {
        var saved = false;
        await _runner.RunAsync(
            "保存心跳偏好",
            async () =>
            {
                if (await PreferenceSave.TrySaveAsync(_logger, "保存心跳偏好失败",
                        () => _heartbeatPreferences.SaveEnabled(enabled)) is { } error)
                {
                    ForceHeartbeat(!enabled);
                    HeartbeatNoteText = $"心跳偏好保存失败（需要管理员权限），已恢复为原状态：{error.Message}";
                    return null;
                }

                ForceHeartbeat(enabled);
                HeartbeatNoteText = enabled
                    ? "已开启：状态页按事件记录尾部显示各命令最近一次成功回调。"
                    : "已关闭：心跳检查不再读取事件记录（零查询），健康提醒也不再包含心跳主题。";
                if (!enabled)
                {
                    HeartbeatStateText = "已关闭";
                    HeartbeatDetailText = "心跳检查已关闭：状态页与健康提醒都不读取事件记录（零查询）。";
                }

                _logger.LogInformation("心跳偏好已保存：{Enabled}", enabled);
                saved = true;
                return null;
            });

        // 开启后补一次刷新（此时独占执行器已释放忙碌门）—— 关闭状态无需读取任何记录。
        if (saved && enabled)
        {
            await RefreshAsync();
        }
    }

    /// <summary>程序化回填心跳开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceHeartbeat(bool value) =>
        _heartbeatBackfillGuard.Run(() =>
            BackfillGuard.Set(value, () => HeartbeatEnabled, enabled => HeartbeatEnabled = enabled,
                OnPropertyChanged, nameof(HeartbeatEnabled)));

    private static GameListItem BuildGameListItem(GameDefinition game, IReadOnlyList<GamePriorityStatus> priorities)
    {
        var item = new GameListItem
        {
            DisplayName = game.Name,
            Process = game.Process,
            CpuText = PriorityNames.Cpu(game.Cpu),
            IoText = PriorityNames.Io(game.Io),
        };

        var priority = priorities.FirstOrDefault(p => string.Equals(p.Process, game.Process, StringComparison.OrdinalIgnoreCase));
        if (priority is null)
        {
            item.PriorityText = "未查询";
            item.PriorityLevel = "Pending";
        }
        else if (!priority.QuerySucceeded)
        {
            item.PriorityText = "查询失败";
            item.PriorityLevel = "Error";
        }
        else
        {
            // IFEO-01：按所有权呈现——外部值不再显示为"已写入"，漂移明示与当前配置不一致。
            item.PriorityText = priority.Ownership switch
            {
                IfeoPriorityOwnership.Owned => "已写入",
                IfeoPriorityOwnership.Drift => "已写入（与配置不一致）",
                IfeoPriorityOwnership.Foreign => "外部写入",
                _ => "未写入",
            };
            item.PriorityLevel = priority.Ownership == IfeoPriorityOwnership.Owned ? "Normal" : "Caution";
        }

        return item;
    }

    private void SetAllStates(string stateText, string detailText, string level)
    {
        foreach (var item in Items)
        {
            item.StateText = stateText;
            item.DetailText = detailText;
            item.StateLevel = level;
        }
    }

    private static string MapLevel(WmiSubscriptionState state) => !state.QuerySucceeded ? "Error" : state.IsComplete ? "Normal" : "Caution";

    private static string MapText(WmiSubscriptionState state) => !state.QuerySucceeded ? "查询失败" : state.IsComplete ? "已开启" : "未开启";

    /// <summary>订阅卡片只在查询失败时补充原因；正常 / 未开启由状态标签表达，不再重复技术细节。</summary>
    private static string DescribeWmiDetail(WmiSubscriptionState state) =>
        state.QuerySucceeded ? string.Empty : state.Error ?? "查询失败";
}
