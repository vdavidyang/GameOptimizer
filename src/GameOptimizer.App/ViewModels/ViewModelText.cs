using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 页面共享呈现文本（MAINT-02）：同一事实在自动优化页与状态页、优先级页只保留一份格式化实现，
/// 逐页差异（如汇总前缀文案）由调用方作为参数给出。
/// </summary>
internal static class ViewModelText
{
    /// <summary>WMI 订阅状态详情：三要素齐全 / 缺失清单 / 查询失败原因。</summary>
    public static string WmiSubscriptionDetail(WmiSubscriptionState state)
    {
        if (!state.QuerySucceeded)
        {
            // 状态契约保证查询失败时 Error 非空，回退文本与状态页该卡片的"查询失败"标签一致。
            return state.Error ?? "查询失败";
        }

        return state.IsComplete
            ? "filter / consumer / binding 三要素齐全"
            : $"三要素缺失：filter={state.FilterExists}，consumer={state.ConsumerExists}，binding={state.BindingExists}";
    }

    /// <summary>设置来源汇总：来源与条目数，附"配置不可读"提示、回退原因与解析警告条数。
    /// <paramref name="sourceLabel"/> 为各页前缀文案。</summary>
    public static string SettingsSummary(OptimizerStatus status, string sourceLabel)
    {
        var source = status.SettingsSource switch
        {
            SettingsSource.File => "games.json",
            SettingsSource.LastKnownGood => "上次读取成功的配置",
            _ => "内置默认",
        };
        var text = $"{sourceLabel}：{source}（{status.GameListCount} 项）";
        if (!status.SettingsOutcome.CanApplyToSystem())
        {
            text += "；配置不可读，自动优化已暂停";
        }

        if (!string.IsNullOrEmpty(status.SettingsFallbackReason))
        {
            text += $"；{status.SettingsFallbackReason}";
        }

        if (status.SettingsWarnings.Count > 0)
        {
            text += $"；{status.SettingsWarnings.Count} 条解析警告";
        }

        return text;
    }

    /// <summary>批量条目失败摘要："目标：消息"以"；"连接；无失败条目时为空字符串。</summary>
    public static string FailureDetails(IReadOnlyList<OperationItemResult> items) =>
        string.Join("；", items.Where(i => i.Status.IsFailure()).Select(i => $"{i.Target}：{i.Message}"));
}
