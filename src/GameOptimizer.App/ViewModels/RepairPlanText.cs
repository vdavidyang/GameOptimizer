using System.Text;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Status;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 健康中心修复计划 / 结果的呈现文本（FEAT-05）：计划与执行结果是结构化模型（Core 零呈现文案），
/// 每个修复项按"问题 / 将执行 / 影响 / 回滚"渲染；自由文本（错误详情、Worker 路径、回退原因）
/// 经 DIAG-01 的同一脱敏函数处理 —— 由调用方传入 <c>mask</c> 委托（不脱敏时恒等）。
/// </summary>
internal static class RepairPlanText
{
    /// <summary>计划生成后的提示条摘要：可修复项数 + 需手工处置项数。</summary>
    public static string BuildPlanSummary(SystemChangePlan plan)
    {
        var text = plan.Items.Count == 0
            ? "未发现可自动修复的问题"
            : $"发现 {plan.Items.Count} 项可自动修复的问题，请逐项勾选并确认后执行";
        return plan.Findings.Count == 0
            ? text
            : $"{text}；另有 {plan.Findings.Count} 项需手工处置（见下方说明）";
    }

    /// <summary>
    /// 单个修复项的呈现（多行）：目标行 + 问题 / 将执行 / 影响 / 回滚。
    /// 危险项逐项确认的落实之一 —— 用户在勾选前能看到每一项要动什么、动到什么程度、怎么回滚。
    /// </summary>
    public static string DescribeItem(SystemChangeItem item, Func<string?, string?> mask)
    {
        var builder = new StringBuilder();
        builder.AppendLine(Subject(item.Kind));
        builder.AppendLine($"问题：{DescribeProblem(item)}");
        builder.AppendLine($"将执行：{DescribeAction(item)}");
        builder.AppendLine($"影响：{DescribeImpact(item)}");
        builder.Append($"回滚：{DescribeRollback(item)}");
        return builder.ToString();
    }

    /// <summary>一条手工处置建议的呈现（按 Kind 映射建议文案；Detail 先经脱敏）。</summary>
    public static string DescribeFinding(SystemHealthFinding finding, Func<string?, string?> mask) =>
        finding.Kind switch
        {
            SystemHealthFindingKind.WorkerMissing =>
                $"Worker 可执行文件缺失（{mask(finding.Detail)}）：WMI 回调会断链，请重新安装应用（安装包会重建 Worker 文件）",
            SystemHealthFindingKind.ConfigUnusable =>
                $"{finding.Subject}当前不可作为系统写入依据（{mask(finding.Detail)}）：订阅修复与自动优化已暂停；"
                + "请先在“其他工具”页通过“配置急救与备份管理”恢复有效备份，或修复文件内容 / 读取问题后重试",
            SystemHealthFindingKind.ConfigQueryFailed =>
                $"无法确认 {finding.Subject} 的状态：{mask(finding.Detail)}",
            SystemHealthFindingKind.SubscriptionQueryFailed =>
                $"无法确认{finding.Subject}的状态：{mask(finding.Detail)}。为避免在未知状态上写入，未生成修复项",
            SystemHealthFindingKind.AclQueryFailed =>
                $"无法确认{finding.Subject}的状态：{mask(finding.Detail)}",
            SystemHealthFindingKind.DataDirectoryMissing =>
                "数据目录不存在：应用或 Worker 下次启动会自动创建并加固，无需处理",
            SystemHealthFindingKind.WorkerQueryFailed =>
                $"无法确认 Worker 可达性：{mask(finding.Detail)}",
            SystemHealthFindingKind.PowerPlanQueryFailed =>
                $"无法确认{finding.Subject}的状态：{mask(finding.Detail)}",
            SystemHealthFindingKind.PowerPlanNameConflict =>
                $"存在与游戏电源计划同名但 GUID 不同的方案（{mask(finding.Detail)}）：不属于本工具，不会自动处理；"
                + "启用电源计划时会如实报告冲突",
            _ => $"{finding.Subject}：{mask(finding.Detail) ?? "需要人工确认"}",
        };

    /// <summary>执行结果的呈现：汇总一行 + 逐项结局。</summary>
    public static string BuildResultSummary(SystemRepairExecutionResult result, Func<string?, string?> mask)
    {
        var succeeded = result.Items.Count(i => i.Succeeded);
        var failed = result.Items.Count - succeeded;
        var builder = new StringBuilder();
        builder.Append(failed == 0
            ? $"修复完成：{succeeded} 项全部成功。已自动复检，最新状态见上方诊断报告。"
            : $"修复完成：成功 {succeeded} 项，失败 {failed} 项。{DescribeFailureState(result)}已自动复检，最新状态见上方诊断报告。");
        foreach (var item in result.Items)
        {
            builder.AppendLine();
            builder.Append($"[{(item.Succeeded ? "成功" : "失败")}] {Subject(item.Kind)}：{mask(item.Message)}");
        }

        return builder.ToString();
    }

    /// <summary>
    /// 失败项的保底结论按结构化恢复结局（WMI-04）呈现，不解析失败文本：
    /// 旧订阅恢复未确认时不能笼统宣称"目标保持原样"（链路可能已断开）。
    /// </summary>
    private static string DescribeFailureState(SystemRepairExecutionResult result) =>
        result.Items.Any(i => !i.Succeeded
            && i.RestoreOutcome is WmiSubscriptionRestoreOutcome.RestoreFailed
                or WmiSubscriptionRestoreOutcome.VerifyMismatch)
            ? "部分失败项的旧订阅恢复未确认（自动优化链路可能已断开，需人工处理）；"
            : "失败项的目标保持原样；";

    private static string Subject(SystemChangeKind kind) => kind switch
    {
        SystemChangeKind.RepairAntiCheatSubscription => "反作弊自动优化订阅（WMI 永久订阅）",
        SystemChangeKind.RepairGameAffinitySubscription => "游戏相关性自动优化订阅（WMI 永久订阅）",
        SystemChangeKind.RepairGameExitSubscription => "游戏退出还原订阅（WMI 永久订阅）",
        SystemChangeKind.RepairGameLaunchSubscription => "游戏启动激活订阅（WMI 永久订阅）",
        SystemChangeKind.RepairDataDirectoryAcl => "数据目录 ACL（含 games.json 继承）",
        _ => "未知目标",
    };

    private static string DescribeProblem(SystemChangeItem item) => item.Kind switch
    {
        SystemChangeKind.RepairAntiCheatSubscription or SystemChangeKind.RepairGameAffinitySubscription
            or SystemChangeKind.RepairGameExitSubscription or SystemChangeKind.RepairGameLaunchSubscription
            => DescribeSubscriptionProblem(item),
        SystemChangeKind.RepairDataDirectoryAcl
            => item.DataDirectoryAcl is { } acl ? DiagnosticsReportText.DescribeAcl(acl) : "ACL 状态未知",
        _ => "未知问题",
    };

    private static string DescribeSubscriptionProblem(SystemChangeItem item) => item switch
    {
        { SubscriptionCompleteness: WmiSubscriptionCompleteness.Partial } =>
            $"订阅结构不完整（{item.SubscriptionParts}），回调不会触发",
        { TargetCount: 0, Kind: SystemChangeKind.RepairGameExitSubscription or SystemChangeKind.RepairGameLaunchSubscription } =>
            "订阅存在，但当前配置没有任何参与对应功能的目标（列表为空或全部被条目排除），订阅应禁用",
        { TargetCount: 0 } => "当前配置列表为空，订阅仍在监控已删除的条目",
        _ => "订阅内容与当前配置不一致（WQL 或回调命令行漂移，可能指向旧版本 / 旧脚本路径）",
    };

    private static string DescribeAction(SystemChangeItem item) => item.Kind switch
    {
        SystemChangeKind.RepairAntiCheatSubscription or SystemChangeKind.RepairGameAffinitySubscription
            or SystemChangeKind.RepairGameExitSubscription or SystemChangeKind.RepairGameLaunchSubscription
            => item.TargetCount == 0
                ? "移除订阅三要素（filter / consumer / binding），禁用该自动优化"
                : "按当前配置核对并收敛订阅三要素：结构不完整则补齐，内容漂移则事务化重建",
        SystemChangeKind.RepairDataDirectoryAcl
            => "按基线重写目录 DACL（SYSTEM / Administrators 完全控制、Users 只读、禁用继承），"
               + "移除基线外授权；games.json 恢复继承目录",
        _ => "未知动作",
    };

    private static string DescribeImpact(SystemChangeItem item) => item.Kind switch
    {
        SystemChangeKind.RepairGameExitSubscription when item.TargetCount == 0
            => "订阅移除后，游戏退出不再触发电源计划还原",
        SystemChangeKind.RepairGameLaunchSubscription when item.TargetCount == 0
            => "订阅移除后，游戏启动不再触发电源计划激活",
        SystemChangeKind.RepairAntiCheatSubscription or SystemChangeKind.RepairGameAffinitySubscription
            => item.TargetCount == 0
                ? "订阅移除后，对应进程启动不再触发自动优化"
                : "收敛期间订阅短暂不存在，进程恰在该窗口启动则该次不优化；完成后回调指向当前 Worker 与当前配置",
        SystemChangeKind.RepairGameExitSubscription or SystemChangeKind.RepairGameLaunchSubscription
            => "收敛期间订阅短暂不存在，事件恰在该窗口发生则该次不处理；完成后回调指向当前 Worker 与当前配置",
        SystemChangeKind.RepairDataDirectoryAcl
            => "基线外主体的授权会被移除（显式 Deny 规则保留）；修复前的 ACL 审计写入 gui.log",
        _ => "未知影响",
    };

    private static string DescribeRollback(SystemChangeItem item) => item.Kind switch
    {
        SystemChangeKind.RepairAntiCheatSubscription or SystemChangeKind.RepairGameAffinitySubscription
            or SystemChangeKind.RepairGameExitSubscription or SystemChangeKind.RepairGameLaunchSubscription
            => "失败时自动恢复修复前的三要素快照（事务化替换）；如需主动撤销，可在“自动优化”页关闭对应开关",
        SystemChangeKind.RepairDataDirectoryAcl
            => "修复失败时旧 ACL 原样保留；如需撤销，需按 gui.log 中的修复前审计记录（原始授权清单）手工恢复",
        _ => "未知回滚方式",
    };
}
