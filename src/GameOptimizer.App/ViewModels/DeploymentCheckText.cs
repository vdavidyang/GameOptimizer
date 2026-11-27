using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 部署体检（FEAT-33）的呈现文本：检查面标题、结论词与"怎么办"处理说明的单源 —— Core 只产出
/// 分类与事实明细（DeploymentCheckService），此处按 Kind / Status 折算文案，脱敏沿用诊断报告
/// 同一委托（数据目录 / 用户名掩码）。演练结果同样在这里折算（含"因前一步失败未执行"的补行）。
/// </summary>
internal static class DeploymentCheckText
{
    public static IReadOnlyList<string> BuildLines(DeploymentCheckReport report, Func<string?, string?> mask) =>
        report.Items.SelectMany(item => Describe(item, mask)).ToList();

    private static IEnumerable<string> Describe(DeploymentCheckItem item, Func<string?, string?> mask)
    {
        yield return $"{Title(item.Kind)}：{StatusWord(item.Status)}";
        foreach (var detail in item.Details)
        {
            yield return $"　· {mask(detail)}";
        }

        foreach (var remedy in Remedies(item))
        {
            yield return $"　→ {remedy}";
        }
    }

    private static string Title(DeploymentCheckKind kind) => kind switch
    {
        DeploymentCheckKind.WorkerInstallation => "Worker 与安装布局",
        DeploymentCheckKind.DataDirectoryAcl => "数据目录 ACL",
        DeploymentCheckKind.SubscriptionCompleteness => "WMI 订阅完整性",
        _ => "Defender 状态",
    };

    private static string StatusWord(DeploymentCheckStatus status) => status switch
    {
        DeploymentCheckStatus.Pass => "通过",
        DeploymentCheckStatus.ActionRequired => "需要处理",
        _ => "无法确认",
    };

    /// <summary>处理说明单源：只有"需要处理"面给指引（体检不自动修复；Defender 面永不给出自动修改建议）。</summary>
    private static IEnumerable<string> Remedies(DeploymentCheckItem item)
    {
        if (item.Status == DeploymentCheckStatus.Unknown)
        {
            yield return "该面暂时无法确认；多数是查询瞬时失败，可重跑部署体检，持续失败再看日志页的错误原因。";
            yield break;
        }

        if (item.Status != DeploymentCheckStatus.ActionRequired)
        {
            yield break;
        }

        switch (item.Kind)
        {
            case DeploymentCheckKind.WorkerInstallation:
                yield return "重新安装本工具（安装包含 Worker；若文件被安全软件隔离，请先恢复并按安装目录处理）。";
                break;
            case DeploymentCheckKind.DataDirectoryAcl:
                yield return "到「其他工具 → 健康中心」执行数据目录 ACL 修复项；App / Worker 启动时也会自动按基线修复。";
                break;
            case DeploymentCheckKind.SubscriptionCompleteness:
                yield return "到「自动优化」页把对应订阅关掉再打开（按当前配置重建）；或在「健康中心」逐项勾选修复。";
                break;
        }
    }

    /// <summary>演练结果折算：已执行步骤逐行 + 因前一步失败未执行的步骤补"未执行"行（清理步骤保证存在）；错误文本随行脱敏。</summary>
    public static IReadOnlyList<string> BuildDrillLines(CallbackDrillResult result, Func<string?, string?> mask)
    {
        var lines = new List<string>();
        foreach (var kind in Enum.GetValues<CallbackDrillStepKind>())
        {
            var step = result.Steps.FirstOrDefault(candidate => candidate.Kind == kind);
            if (step is null)
            {
                lines.Add($"　· {StepTitle(kind)}：未执行（前一步失败）");
                continue;
            }

            var error = step.Error is null ? "" : $"：{mask(step.Error)}";
            lines.Add($"　· {StepTitle(kind)}：{(step.Succeeded ? "完成" : "失败")}{error}");
        }

        if (result.DrillSucceeded && !result.CleanupStep.Succeeded)
        {
            lines.Add("　→ 链路验收已通过，但临时订阅清理失败：可重跑演练（会按精确名重试删除）；"
                + $"对象名 filter={KnownIdentifiers.DeploymentDrillWmiFilterName}，"
                + $"consumer={KnownIdentifiers.DeploymentDrillWmiConsumerName}（root\\subscription）。");
        }

        return lines;
    }

    private static string StepTitle(CallbackDrillStepKind kind) => kind switch
    {
        CallbackDrillStepKind.CreateSubscription => "创建临时订阅（WMI 接受性）",
        CallbackDrillStepKind.VerifySubscription => "回读验证三要素",
        CallbackDrillStepKind.RunWorker => "试运行 Worker（要求退出码 0）",
        _ => "清理临时订阅（核实零残留）",
    };
}
