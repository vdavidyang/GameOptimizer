using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 三条订阅共用的核对规则（WMI-02 定案）：把现网状态按
/// <see cref="WmiSubscriptionCompleteness.Absent"/> / <see cref="WmiSubscriptionCompleteness.Partial"/> /
/// <see cref="WmiSubscriptionCompleteness.Complete"/> / <see cref="WmiSubscriptionCompleteness.Foreign"/>
/// 分派到"零写入 / 补齐 / 重建 / 按空列表禁用"，每一种结局都如实报告。
/// <para>规则：</para>
/// <list type="bullet">
/// <item>目标列表为空时订阅不应存在：现网还有对象就禁用并报告，本来就没有对象则零写入
/// （空列表不能拼出合法 WQL，也不能留下继续监控已删除条目的陈旧订阅）。</item>
/// <item>结构不完整（Partial）不再被当成"未开启"跳过：按当前配置补齐并报告补了什么。</item>
/// <item>内容与当前配置不一致（Foreign）按 MIG-01 的核对语义重建（最终 WQL 与最终配置一致）。</item>
/// <item>未开启（Absent）时不做任何修改：核对不负责启用自动优化。</item>
/// </list>
/// </summary>
internal static class WmiSubscriptionReconciler
{
    /// <summary>
    /// 计算一次核对应做的动作并执行。<paramref name="expectedQuery"/> 在
    /// <paramref name="targetCount"/> 为 0 时不参与判定（空列表没有合法查询）。
    /// <paramref name="reportForeignOnly"/>（FEAT-21，默认关）只改 Foreign 分支的处置：
    /// 开启时 Foreign 折算为结构化报告跳过（零写入），Partial 补齐 / 空列表禁用 /
    /// 查询失败零写入三条现行规则不受影响；关闭（默认）时行为与本文件冻结口径逐字节一致。
    /// </summary>
    public static WmiSubscriptionRefreshResult Reconcile(
        WmiSubscriptionState state,
        int targetCount,
        string expectedQuery,
        string expectedCommandLine,
        string subject,
        Func<WmiSubscriptionEnableResult> enable,
        Func<WmiOperationResult> disable,
        bool reportForeignOnly = false)
    {
        if (targetCount == 0)
        {
            return DisableForEmptyTargets(state, subject, disable);
        }

        switch (state.Classify(expectedQuery, expectedCommandLine))
        {
            case WmiSubscriptionCompleteness.Complete:
                return WmiSubscriptionRefreshResult.Unchanged($"{subject}订阅已与当前配置一致");

            case WmiSubscriptionCompleteness.Absent:
                return WmiSubscriptionRefreshResult.Unchanged($"{subject}订阅未开启（未做修改）");

            case WmiSubscriptionCompleteness.Partial:
                var repaired = enable();
                return WithBaseline(repaired, repaired.Succeeded
                    ? WmiSubscriptionRefreshResult.Repaired(
                        $"{subject}订阅结构不完整（{state.DescribeParts()}），已按当前配置补齐")
                    : WmiSubscriptionRefreshResult.Fail(
                        $"{subject}订阅结构不完整（{state.DescribeParts()}），补齐失败：{repaired.Error}",
                        repaired.RestoreOutcome,
                        repaired.ReasonCode ?? WmiSubscriptionFailureReason.Unknown));

            case WmiSubscriptionCompleteness.Foreign:
                if (reportForeignOnly)
                {
                    // FEAT-21：用户选择先观察（可能来自其他管理工具或企业策略）——只报告不接管，零写入；
                    // 关闭开关后下次核对走下方重建分支，收敛性保留。
                    return WmiSubscriptionRefreshResult.ForeignReported(
                        $"{subject}订阅内容与当前配置不一致（可能来自其他工具或旧版本），已按“只报告”策略保留原样未重建；"
                        + "关闭该开关后下次核对会按当前配置重建");
                }

                var rebuilt = enable();
                return WithBaseline(rebuilt, rebuilt.Succeeded
                    ? WmiSubscriptionRefreshResult.Rebuilt(
                        $"{subject}订阅内容与当前配置不一致，已按当前配置重建")
                    : WmiSubscriptionRefreshResult.Fail(
                        $"{subject}订阅内容与当前配置不一致，重建失败：{rebuilt.Error}",
                        rebuilt.RestoreOutcome,
                        rebuilt.ReasonCode ?? WmiSubscriptionFailureReason.Unknown));

            default:
                // 查询失败由调用方在 Inspect 之后先行返回；这里是防御性兜底，不猜状态也不写系统。
                return WmiSubscriptionRefreshResult.Fail(
                    $"无法判定{subject}订阅状态（{state.Error}），未刷新",
                    WmiSubscriptionFailureReason.SubscriptionStateQueryFailed);
        }
    }

    /// <summary>
    /// FEAT-14：补齐 / 重建属于系统写入，启用路径里触发的基线快照结局随核对结果透传，
    /// 让启动核对 / 保存后核对 / 导入核对等调用方都能留痕，不必解析文本。
    /// </summary>
    private static WmiSubscriptionRefreshResult WithBaseline(WmiSubscriptionEnableResult enable, WmiSubscriptionRefreshResult refresh)
    {
        var result = refresh;
        if (enable.Baseline is not null)
        {
            result = result with { Baseline = enable.Baseline };
        }

        return enable.Warnings.Count == 0
            ? result
            : result with { Warnings = enable.Warnings };
    }

    /// <summary>目标列表为空：现网有残留对象就禁用（并报告禁用结果），本来就没有对象则零写入。</summary>
    private static WmiSubscriptionRefreshResult DisableForEmptyTargets(
        WmiSubscriptionState state,
        string subject,
        Func<WmiOperationResult> disable)
    {
        if (state.Completeness == WmiSubscriptionCompleteness.Absent)
        {
            return WmiSubscriptionRefreshResult.Unchanged($"{subject}列表为空且订阅未开启（未做修改）");
        }

        var removed = disable();
        var result = removed.Succeeded
            ? WmiSubscriptionRefreshResult.Disabled($"{subject}列表为空，已禁用订阅（不再监控任何进程）")
            : WmiSubscriptionRefreshResult.Fail(
                $"{subject}列表为空，但禁用订阅失败（{state.DescribeParts()}）：{removed.Error}",
                removed.RestoreOutcome,
                removed.ReasonCode ?? WmiSubscriptionFailureReason.Unknown);
        return removed.Warnings.Count == 0 ? result : result with { Warnings = removed.Warnings };
    }
}
