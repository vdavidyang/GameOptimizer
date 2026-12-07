using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Maintenance;

/// <summary>单个卸载清理步骤结果（失败时 Detail 含对象与原因）。</summary>
public sealed record UninstallStepResult(string Step, bool Succeeded, string? Detail = null)
{
    /// <summary>稳定机器可读原因；呈现层可以自由翻译 <see cref="Detail"/>。</summary>
    public UninstallStepReasonCode ReasonCode { get; init; } = UninstallStepReasonCode.Unknown;
}

/// <summary>卸载步骤的稳定原因码，保持与用户可见 Detail 文案解耦。</summary>
public enum UninstallStepReasonCode
{
    Unknown,
    Completed,
    WmiRemovalFailed,
    IfeoRestoreFailed,
    PowerPlanRemovalFailed,
    VerificationFailed,
}

/// <summary>卸载清理结果（Succeeded = 全部步骤成功）。</summary>
public sealed record UninstallResult(bool Succeeded, IReadOnlyList<UninstallStepResult> Steps);

/// <summary>
/// 卸载清理用例（P4，计划 §3 P4"卸载时精确移除本工具创建的 WMI 对象；按明确的卸载策略处理 IFEO 与电源计划"）。
/// 卸载策略（明确定义）：
/// - WMI：四条稳定命名订阅始终精确移除 —— 回调指向将被卸载删除的 Worker，残留即永久断链；
/// - IFEO：枚举本工具的备份记录，逐进程恢复原始值/类型并清除备份（系统回到安装前状态）；
/// - 电源计划：删除游戏专用方案并优先恢复记录的原活动方案（PowerPlanService.Remove）；
/// - 用户数据（games.json、日志）不在本用例处理范围 —— 由安装程序按用户选择保留或删除。
/// 全部步骤幂等：对象不存在视为成功。
/// **收尾校验（INS-01）**：移除之后再读一次现网状态，确认四条订阅都不存在；残留或查询失败即
/// 整体失败 —— 安装器据此保留 Worker，不让"回调指向已删除的程序"这种永久断链被当成卸载成功。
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

    /// <summary>本工具拥有的四条订阅（呈现名 + filter / consumer 精确名称）；移除与收尾校验共用这一份清单。</summary>
    private static readonly (string Label, string FilterName, string ConsumerName)[] OwnedSubscriptions =
    [
        ("反作弊自动优化", KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        ("游戏 CPU 相关性", KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        ("游戏退出还原电源计划", KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
        ("游戏启动激活电源计划", KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
    ];

    public UninstallResult Run()
    {
        var steps = new List<UninstallStepResult>();

        foreach (var (label, filterName, consumerName) in OwnedSubscriptions)
        {
            var removed = _subscriptions.Remove(filterName, consumerName);
            steps.Add(new UninstallStepResult($"移除{label} WMI 订阅", removed.Succeeded, removed.Error)
            {
                ReasonCode = removed.Succeeded ? UninstallStepReasonCode.Completed : UninstallStepReasonCode.WmiRemovalFailed,
            });
        }

        steps.Add(RestoreIfeoPriorities());

        var powerPlan = _powerPlan.Remove();
        steps.Add(new UninstallStepResult("删除游戏电源计划并恢复原活动方案", powerPlan.Succeeded, powerPlan.Error ?? powerPlan.Message)
        {
            ReasonCode = powerPlan.Succeeded ? UninstallStepReasonCode.Completed : UninstallStepReasonCode.PowerPlanRemovalFailed,
        });

        steps.Add(VerifySubscriptionsRemoved());

        return new UninstallResult(steps.All(s => s.Succeeded), steps);
    }

    /// <summary>
    /// 卸载后校验：三条订阅都不应再存在（INS-01）。
    /// 移除调用"报告成功"不等于现网真的干净 —— 这里独立再读一次现网状态：
    /// 仍存在（含只剩一部分）或查询失败（无法确认）都按失败上报，安装器因此保留 Worker 而不是
    /// 删除回调目标、留下一条指向空路径的永久订阅。
    /// </summary>
    private UninstallStepResult VerifySubscriptionsRemoved()
    {
        const string Step = "校验四条 WMI 订阅已移除";
        var problems = new List<string>();

        foreach (var (label, filterName, consumerName) in OwnedSubscriptions)
        {
            var state = _subscriptions.Inspect(filterName, consumerName);
            if (!state.QuerySucceeded)
            {
                problems.Add($"{label}：无法确认（{state.Error}）");
            }
            else if (state.Completeness != WmiSubscriptionCompleteness.Absent)
            {
                problems.Add($"{label}：仍然存在（{state.DescribeParts()}）");
            }
        }

        return problems.Count == 0
            ? new UninstallStepResult(Step, true, "四条订阅均不存在")
            {
                ReasonCode = UninstallStepReasonCode.Completed,
            }
            : new UninstallStepResult(Step, false, string.Join("；", problems))
            {
                ReasonCode = UninstallStepReasonCode.VerificationFailed,
            };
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
        return new UninstallStepResult("恢复 IFEO 优先级（含原始值还原）", errors.Count == 0, detail)
        {
            ReasonCode = errors.Count == 0 ? UninstallStepReasonCode.Completed : UninstallStepReasonCode.IfeoRestoreFailed,
        };
    }
}
