using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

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
/// 不触碰注册表/WMI。刷新为异步命令，忙碌期间禁止重入。
/// 注意：XAML 代码后置类（MainWindow/App）必须位于根命名空间 GameOptimizer.App，
/// 嵌套子命名空间（如 .Views）会触发 WinAppSDK 2.5.1 XAML 编译器 pass1 静默失败（见 P2 报告）。
/// </summary>
public partial class StatusViewModel : ObservableObject
{
    private readonly IOptimizerStatusService _statusService;
    private readonly ILogger<StatusViewModel> _logger;

    public StatusViewModel(IOptimizerStatusService statusService, ILogger<StatusViewModel> logger)
    {
        _statusService = statusService;
        _logger = logger;
    }

    public ObservableCollection<StatusItem> Items { get; } =
    [
        new() { Title = "反作弊进程自动优化（WMI 订阅）" },
        new() { Title = "游戏进程 CPU 相关性（WMI 订阅）" },
        new() { Title = "游戏专用电源计划" },
    ];

    public ObservableCollection<GameListItem> Games { get; } = [];

    [ObservableProperty]
    public partial string SettingsSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshCommand))]
    public partial bool IsBusy { get; set; }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            // 系统查询是同步调用，放到线程池避免阻塞 UI 线程。
            var status = await Task.Run(() => _statusService.GetStatus(new StatusRequest { IncludeGamePriorities = true }));
            ApplyStatus(status);
            _logger.LogInformation("状态刷新完成：反作弊订阅 {AntiCheat}，相关性订阅 {Affinity}，电源计划 {PowerPlan}，游戏 {Games} 项",
                status.AntiCheatWmi.IsComplete, status.GameAffinityWmi.IsComplete, status.PowerPlan.Exists, status.GameListCount);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "状态刷新失败");
            SetAllStates("查询失败", ex.Message, "Error");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private bool CanRefresh() => !IsBusy;

    private void ApplyStatus(OptimizerStatus status)
    {
        var antiCheat = Items[0];
        antiCheat.StateLevel = MapLevel(status.AntiCheatWmi);
        antiCheat.StateText = MapText(status.AntiCheatWmi);
        antiCheat.DetailText = Describe(status.AntiCheatWmi);

        var affinity = Items[1];
        affinity.StateLevel = MapLevel(status.GameAffinityWmi);
        affinity.StateText = MapText(status.GameAffinityWmi);
        affinity.DetailText = Describe(status.GameAffinityWmi);

        var powerPlan = Items[2];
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
                ? (status.PowerPlan.IsActive == true ? "已创建并激活" : "已创建（未激活）")
                : "未创建";
            powerPlan.DetailText = status.PowerPlan.Guid is null ? string.Empty : $"GUID：{status.PowerPlan.Guid}";
        }

        Games.Clear();
        foreach (var game in status.Games)
        {
            Games.Add(BuildGameListItem(game, status.GamePriorities));
        }

        var sourceText = status.SettingsSource == SettingsSource.File
            ? $"来源：games.json（{status.GameListCount} 项）"
            : $"来源：内置默认（{status.GameListCount} 项）";
        if (!string.IsNullOrEmpty(status.SettingsFallbackReason))
        {
            sourceText += $"；{status.SettingsFallbackReason}";
        }
        if (status.SettingsWarnings.Count > 0)
        {
            sourceText += $"；{status.SettingsWarnings.Count} 条解析警告";
        }
        SettingsSummary = sourceText;
    }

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
            item.PriorityText = priority.On ? "已写入" : "未写入";
            item.PriorityLevel = priority.On ? "Normal" : "Caution";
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

    private static string Describe(WmiSubscriptionState state)
    {
        if (!state.QuerySucceeded)
        {
            return state.Error ?? string.Empty;
        }

        return state.IsComplete
            ? "filter / consumer / binding 三要素齐全"
            : $"三要素缺失：filter={state.FilterExists}，consumer={state.ConsumerExists}，binding={state.BindingExists}";
    }
}
