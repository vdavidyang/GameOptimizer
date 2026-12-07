using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 状态页卡片和游戏列表的纯呈现映射。
///
/// 该类型只把 Core 事实映射为已有的 UI 模型，不读取系统、不持有 ViewModel 状态，
/// 让 StatusViewModel 继续负责协调查询、忙碌门和属性回填。
/// </summary>
internal static class StatusCardPresentation
{
    public static GameListItem BuildGameListItem(
        GameDefinition game,
        IReadOnlyList<GamePriorityStatus> priorities)
    {
        var item = new GameListItem
        {
            DisplayName = game.Name,
            Process = game.Process,
            CpuText = PriorityNames.Cpu(game.Cpu),
            IoText = PriorityNames.Io(game.Io),
        };

        var priority = priorities.FirstOrDefault(p =>
            string.Equals(p.Process, game.Process, StringComparison.OrdinalIgnoreCase));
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
            item.PriorityLevel = priority.Ownership == IfeoPriorityOwnership.Owned
                ? "Normal"
                : "Caution";
        }

        return item;
    }

    public static string WmiLevel(WmiSubscriptionState state) =>
        !state.QuerySucceeded ? "Error" : state.IsComplete ? "Normal" : "Caution";

    public static string WmiText(WmiSubscriptionState state) =>
        !state.QuerySucceeded ? "查询失败" : state.IsComplete ? "已开启" : "未开启";

    /// <summary>订阅卡片只在查询失败时补充原因；正常 / 未开启由状态标签表达。</summary>
    public static string WmiDetail(WmiSubscriptionState state) =>
        state.QuerySucceeded ? string.Empty : state.Error ?? "查询失败";
}
