using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;

namespace GameOptimizer.Core.Maintenance;

/// <summary>单个卸载清理步骤结果（失败时 Detail 含对象与原因）。</summary>
public sealed record UninstallStepResult(string Step, bool Succeeded, string? Detail = null);

/// <summary>卸载清理结果（Succeeded = 全部步骤成功）。</summary>
public sealed record UninstallResult(bool Succeeded, IReadOnlyList<UninstallStepResult> Steps);

/// <summary>
/// 卸载清理用例（P4，计划 §3 P4"卸载时精确移除本工具创建的 WMI 对象；按明确的卸载策略处理 IFEO 与电源计划"）。
/// 卸载策略（明确定义）：
/// - WMI：两条稳定命名订阅始终精确移除 —— 回调指向将被卸载删除的 Worker，残留即永久断链；
/// - IFEO：枚举本工具的备份记录，逐进程恢复原始值/类型并清除备份（系统回到安装前状态）；
/// - 电源计划：删除游戏专用方案并优先恢复记录的原活动方案（PowerPlanService.Remove）；
/// - 用户数据（games.json、日志）不在本用例处理范围 —— 由安装程序按用户选择保留或删除。
/// 全部步骤幂等：对象不存在视为成功。
/// </summary>
public sealed class UninstallCleanupService
{
    private readonly IWmiSubscriptionManager _subscriptions;
    private readonly IProcessPriorityStore _ifeo;
    private readonly PowerPlanService _powerPlan;

    public UninstallCleanupService(IWmiSubscriptionManager subscriptions, IProcessPriorityStore ifeo, PowerPlanService powerPlan)
    {
        _subscriptions = subscriptions;
        _ifeo = ifeo;
        _powerPlan = powerPlan;
    }

    public UninstallResult Run()
    {
        var steps = new List<UninstallStepResult>();

        var antiCheat = _subscriptions.Remove(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        steps.Add(new UninstallStepResult("移除反作弊自动优化 WMI 订阅", antiCheat.Succeeded, antiCheat.Error));

        var gameAffinity = _subscriptions.Remove(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        steps.Add(new UninstallStepResult("移除游戏 CPU 相关性 WMI 订阅", gameAffinity.Succeeded, gameAffinity.Error));

        steps.Add(RestoreIfeoPriorities());

        var powerPlan = _powerPlan.Remove();
        steps.Add(new UninstallStepResult("删除游戏电源计划并恢复原活动方案", powerPlan.Succeeded, powerPlan.Error ?? powerPlan.Message));

        return new UninstallResult(steps.All(s => s.Succeeded), steps);
    }

    private UninstallStepResult RestoreIfeoPriorities()
    {
        var restored = 0;
        var skipped = 0;
        var errors = new List<string>();
        try
        {
            foreach (var processName in _ifeo.GetBackedUpProcessNames())
            {
                var removal = _ifeo.RemovePriority(processName);
                switch (removal.Status)
                {
                    case PriorityRemovalStatus.Removed:
                        restored++;
                        break;
                    case PriorityRemovalStatus.NotOwned:
                        // 有备份键但注册表已无对应状态：按无操作跳过（幂等，不算失败）。
                        skipped++;
                        break;
                    default:
                        errors.Add($"{processName}：{removal.Error}");
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            errors.Add($"枚举 IFEO 备份记录失败：{ex.Message}");
        }

        var detail = $"恢复 {restored} 项，无记录跳过 {skipped} 项"
            + (errors.Count > 0 ? $"；失败：{string.Join("；", errors)}" : "");
        return new UninstallStepResult("恢复 IFEO 优先级（含原始值还原）", errors.Count == 0, detail);
    }
}
