using System.Globalization;
using GameOptimizer.Core.Events;

namespace GameOptimizer.App.ViewModels;

/// <summary>页面与导出共用的诊断事实呈现；不读取系统、不从 PID 或中文错误推测原因。</summary>
internal static class OptimizationExplanationText
{
    public static string Build(OptimizationEvent entry)
    {
        if (entry.Version is null or 1)
        {
            return "历史记录未采集";
        }
        if (entry.Version != 2)
        {
            return "未知事件版本：扩展信息不可用";
        }
        var detail = entry.Explanation;
        var parts = new List<string>
        {
            $"来源：{entry.Source?.ToString() ?? "未采集"}",
            $"动作：{Action(detail?.Action)}",
            $"原因：{Reason(detail?.Reason)}（{detail?.Reason?.ToString() ?? "Unknown"}）",
            $"动作耗时：{(detail?.DurationMs is { } ms ? ms.ToString("0.###", CultureInfo.InvariantCulture) + " ms" : "未采集")}",
            // FEAT-37：启动时延与动作耗时语义独立；旧记录 / 启动时间不可读时如实显示未采集。
            $"生效时延：{(detail?.StartupToActionMs is { } latency ? latency.ToString("0.###", CultureInfo.InvariantCulture) + " ms（进程启动 → 动作写入）" : "未采集")}",
            $"调用关联：{entry.CorrelationId?.ToString("N") ?? "未采集"}",
        };
        if (detail?.PolicySource is { } source)
        {
            parts.Add($"策略来源：{source switch { OptimizationPolicySource.Inherited => "继承全局", OptimizationPolicySource.Override => "单游戏覆盖", _ => "全局" }}");
        }
        if (detail?.RequestedPolicy is { } requested)
        {
            parts.Add($"亲和性策略：{requested} → {detail.AppliedPolicy}");
        }
        if (detail?.Fallback is { } fallback)
        {
            parts.Add($"保守回退：{Fallback(fallback)}（{fallback}）");
        }
        if (detail?.SchedulingPolicyReason is { } scheduling)
        {
            parts.Add($"调度提示：{Reason(scheduling)}（{scheduling}）");
        }
        if (detail?.OmittedEvents is { } omitted)
        {
            parts.Add($"省略动作：{omitted}");
        }
        return string.Join("；", parts);
    }

    private static string Action(OptimizationAction? action) => action switch
    {
        OptimizationAction.Callback => "回调检查",
        OptimizationAction.LoadConfiguration => "读取配置",
        OptimizationAction.LocateProcess => "定位进程",
        OptimizationAction.VerifyIdentity => "核验身份",
        OptimizationAction.Priority => "设置优先级",
        OptimizationAction.Affinity => "设置亲和性",
        OptimizationAction.PowerThrottling => "关闭电源节流",
        OptimizationAction.MemoryPriority => "提升内存优先级",
        OptimizationAction.RestorePowerPlan => "还原电源计划",
        OptimizationAction.ActivatePowerPlan => "激活电源计划",
        OptimizationAction.IfeoRepair => "游戏优先级自动修复",
        OptimizationAction.Truncated => "事件条数限制",
        _ => "未采集或未知",
    };

    private static string Reason(OptimizationReason? reason) => reason switch
    {
        OptimizationReason.Applied => "动作成功",
        OptimizationReason.ConfigUnavailable => "配置不可用",
        OptimizationReason.TargetRejected => "目标准入拒绝",
        OptimizationReason.IdentityRejected => "身份核验不匹配",
        OptimizationReason.IdentityUnavailable => "身份核验不可用",
        OptimizationReason.EnumerationFailed => "进程枚举失败",
        OptimizationReason.AccessFailed => "访问或设置进程失败",
        OptimizationReason.Unsupported => "能力或环境不支持",
        OptimizationReason.PolicyOff => "策略关闭",
        OptimizationReason.AlreadyTarget => "已达目标，零写入",
        OptimizationReason.AffinityFallback => "亲和性保守回退后应用",
        OptimizationReason.ProcessNotRunning => "进程未运行",
        OptimizationReason.EmptyAffinity => "没有可用核心，保持原值",
        OptimizationReason.NoEligibleTargets => "无参与目标",
        OptimizationReason.ForeignOwned => "外部所有，保持原值",
        OptimizationReason.GameStillRunning => "游戏仍在运行",
        OptimizationReason.PlanNotActive => "游戏电源计划未激活",
        OptimizationReason.PlanMissing => "游戏电源计划不存在",
        OptimizationReason.ReadFailed => "读取失败，保持现状",
        OptimizationReason.WriteFailed => "写入失败",
        OptimizationReason.BalancedFallback => "已回退平衡方案",
        OptimizationReason.LimitReached => "超过单次记录上限",
        _ => "原因未采集或未知",
    };

    private static string Fallback(AffinityFallbackCode code) => code switch
    {
        AffinityFallbackCode.TopologyUnavailable => "拓扑不可用",
        AffinityFallbackCode.TopologyReadFailed => "拓扑读取失败",
        AffinityFallbackCode.TopologyIncomplete => "拓扑不完整",
        AffinityFallbackCode.NotHybrid => "非混合处理器",
        AffinityFallbackCode.MultipleGroups => "多个处理器组",
        _ => "核心掩码不可用",
    };
}
