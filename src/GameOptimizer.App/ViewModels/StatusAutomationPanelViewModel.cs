using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>状态卡片条目（UI 模型，不持有系统访问能力；可观察以便刷新后更新显示）。</summary>
public sealed partial class StatusItem : ObservableObject
{
    public required string Title { get; init; }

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrioritySwitchText))]
    [NotifyPropertyChangedFor(nameof(PrioritySwitchGlyph))]
    public partial string PriorityLevel { get; set; } = "Pending";

    [ObservableProperty]
    public partial string PriorityText { get; set; } = string.Empty;

    public string PrioritySwitchText => PriorityLevel switch
    {
        "Normal" => "已开启",
        "Caution" => "未开启",
        "Error" => "查询失败",
        _ => "检测中…",
    };

    public string PrioritySwitchGlyph => PriorityLevel == "Normal" ? "\uE73E" : "\uE711";
}

/// <summary>
/// 状态页的自动化展示面。它只负责把 Core 返回的事实映射为卡片和游戏列表，
/// 页面 ViewModel 继续负责查询、偏好保存和忙碌协调。
/// </summary>
public sealed class StatusAutomationPanelViewModel
{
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

    public void Apply(OptimizerStatus status)
    {
        ApplySubscription(Items[0], status.AntiCheatWmi);
        ApplySubscription(Items[1], status.GameAffinityWmi);
        ApplySubscription(Items[2], status.GameLaunchWmi);

        ApplyPowerPlan(Items[3], status.PowerPlan);
        ApplyPowerSupply(Items[4], status.PowerSupply);
        ApplyTopology(Items[5], status.Topology);

        Games.Clear();
        foreach (var game in status.Games)
        {
            Games.Add(StatusCardPresentation.BuildGameListItem(game, status.GamePriorities));
        }
    }

    private static void ApplySubscription(StatusItem item, WmiSubscriptionState state)
    {
        item.StateLevel = StatusCardPresentation.WmiLevel(state);
        item.StateText = StatusCardPresentation.WmiText(state);
        item.DetailText = StatusCardPresentation.WmiDetail(state);
    }

    private static void ApplyPowerPlan(StatusItem item, PowerPlanStatus status)
    {
        if (!status.QuerySucceeded)
        {
            item.StateLevel = "Error";
            item.StateText = "查询失败";
            item.DetailText = status.Error ?? string.Empty;
            return;
        }

        item.StateLevel = status.Exists && status.IsActive == true ? "Normal" : "Caution";
        item.StateText = status.Exists
            ? status.IsActive == true ? "已创建并激活" : "已创建，未激活"
            : "未创建";
        item.DetailText = ViewModelText.PowerPlanNotes(status);
    }

    private static void ApplyPowerSupply(StatusItem item, PowerSupplyStatus status)
    {
        if (!status.QuerySucceeded)
        {
            item.StateLevel = "Error";
            item.StateText = "查询失败";
        }
        else
        {
            item.StateLevel = status.State == PowerSupplyState.Ac ? "Normal" : "Caution";
            item.StateText = status.State switch
            {
                PowerSupplyState.Ac => "交流电供电",
                PowerSupplyState.Battery => "电池供电",
                _ => "未知",
            };
        }

        item.DetailText = ViewModelText.PowerSupplyDetail(status);
    }

    private static void ApplyTopology(StatusItem item, ProcessorTopology status)
    {
        if (!status.QuerySucceeded)
        {
            item.StateLevel = "Error";
            item.StateText = "查询失败";
        }
        else if (status.PhysicalCoreCount <= 0)
        {
            item.StateLevel = "Caution";
            item.StateText = "未知";
        }
        else if (status.LogicalProcessorCount > 64)
        {
            item.StateLevel = "Caution";
            item.StateText = "超过 64 逻辑处理器";
        }
        else
        {
            item.StateLevel = status.IsHybrid ? "Caution" : "Normal";
            item.StateText = status.IsHybrid ? "混合架构" : "非混合架构";
        }

        item.DetailText = ViewModelText.ProcessorTopologyDetail(status);
    }
}



