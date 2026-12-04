using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 单条 WMI 永久事件订阅的替换事务（WMI-01 定案）。创建步骤固定为：
/// 读现网快照 → 内容与绑定都已一致则零写入返回 → 在临时命名下预创建新 filter / consumer
/// （验证新 WQL 与回调命令行能被 WMI 接受，此阶段旧订阅仍在线）→ 精确删除旧三要素
/// （binding → filter → consumer）→ 按已验证内容重建 canonical 三要素 → 三要素组合验证 →
/// 回收预创建对象。任一步失败都按快照把旧订阅恢复到原样，并把"恢复成功 / 恢复失败"写进错误文本
/// （恢复失败明确提示需人工处理，不谎报成功、不静默留空）；同一结论同时以
/// <see cref="WmiSubscriptionRestoreOutcome"/> 结构化返回，消费方不必解析中文（WMI-04）。
/// 移除独立验证 binding 是否消失：绑定删除在真实实现里走"精确引用扫描 + 逐条删除"，
/// 单条失败会被吞掉，因此这里重试后仍残留即报失败。
/// 边界：只触碰精确命名的对象（不做子串清理）；跨进程串行化不在本类（见 LIFECYCLE-01）。
/// </summary>
internal sealed class WmiSubscriptionTransaction
{
    /// <summary>预创建对象的名字后缀：由本工具稳定名称派生，下一次创建 / 移除可按精确名称回收。</summary>
    internal const string StagingSuffix = ".staging";

    private readonly IWmiSubscriptionStore _store;

    public WmiSubscriptionTransaction(IWmiSubscriptionStore store) => _store = store;

    internal static string StagingName(string name) => name + StagingSuffix;

    public WmiOperationResult Create(WmiSubscriptionRequest request)
    {
        WmiSubscriptionSnapshot snapshot;
        try
        {
            snapshot = _store.Read(request.FilterName, request.ConsumerName);
        }
        catch (Exception ex)
        {
            // 读不到现网状态就无法保证可恢复：宁可失败，也不在"旧状态未知"的前提上先删后建。
            return WmiOperationResult.Fail(
                $"无法读取现网订阅快照（未做任何修改）：{ex.Message}",
                WmiSubscriptionFailureReason.SnapshotReadFailed);
        }

        if (Matches(snapshot, request))
        {
            // 内容与绑定都已一致：幂等返回，不为"重建"而打断一个正在工作的订阅。
            return WithWarnings(WmiOperationResult.Ok, CleanupStaging(request.FilterName, request.ConsumerName));
        }

        // 步骤 1：临时命名下预创建，验证新内容可被 WMI 接受；失败时旧订阅一个对象都没动过。
        if (!TryCreateStaging(request, out var stagingError, out var stagingWarnings))
        {
            return WithWarnings(WmiOperationResult.Fail(
                $"预创建校验失败（旧订阅保持原样）：{stagingError}",
                WmiSubscriptionFailureReason.StagingValidationFailed), stagingWarnings);
        }

        // 步骤 2：精确删除旧三要素，再按已验证的内容重建 canonical 三要素。
        var step = "删除旧订阅";
        try
        {
            DeleteCanonical(request.FilterName, request.ConsumerName);
            step = "创建筛选器";
            _store.CreateFilter(new WmiFilterDefinition(
                request.FilterName,
                WmiSubscriptionDefaults.EventNamespace,
                WmiSubscriptionDefaults.QueryLanguage,
                request.Query));
            step = "创建消费者";
            _store.CreateConsumer(new WmiConsumerDefinition(
                request.ConsumerName,
                request.ConsumerCommandLineTemplate,
                request.WorkingDirectory));
            step = "创建绑定";
            _store.CreateBinding(request.FilterName, request.ConsumerName);
        }
        catch (Exception ex)
        {
            var restore = RestoreSnapshot(snapshot, request.FilterName, request.ConsumerName);
            var cleanup = CleanupStaging(request.FilterName, request.ConsumerName);
            return WithWarnings(WmiOperationResult.Fail(
                $"{step}失败：{ex.Message}；{restore.Message}",
                restore.Outcome,
                WmiSubscriptionFailureReason.ReplacementFailed), Combine(stagingWarnings, cleanup));
        }

        // 步骤 3：组合验证（必须重新读取，不以"创建调用没抛异常"代替验证）。
        WmiSubscriptionSnapshot verified;
        try
        {
            verified = _store.Read(request.FilterName, request.ConsumerName);
        }
        catch (Exception ex)
        {
            var restore = RestoreSnapshot(snapshot, request.FilterName, request.ConsumerName);
            var cleanup = CleanupStaging(request.FilterName, request.ConsumerName);
            return WithWarnings(WmiOperationResult.Fail(
                $"订阅创建后无法复核：{ex.Message}；{restore.Message}",
                restore.Outcome,
                WmiSubscriptionFailureReason.VerificationReadFailed), Combine(stagingWarnings, cleanup));
        }

        if (!Matches(verified, request))
        {
            var restore = RestoreSnapshot(snapshot, request.FilterName, request.ConsumerName);
            var cleanup = CleanupStaging(request.FilterName, request.ConsumerName);
            return WithWarnings(WmiOperationResult.Fail(
                $"订阅创建验证失败：filter={verified.Filter is not null}，"
                + $"consumer={verified.Consumer is not null}，binding={verified.BindingExists}；"
                + restore.Message,
                restore.Outcome,
                WmiSubscriptionFailureReason.VerificationMismatch), Combine(stagingWarnings, cleanup));
        }

        // 步骤 4：回收预创建对象（失败不改变结论：订阅已完整，残留可由下次创建精确回收）。
        return WithWarnings(
            WmiOperationResult.Ok,
            Combine(stagingWarnings, CleanupStaging(request.FilterName, request.ConsumerName, verify: true)));
    }

    public WmiOperationResult Remove(string filterName, string consumerName)
    {
        try
        {
            DeleteCanonical(filterName, consumerName);
            var cleanup = CleanupStaging(filterName, consumerName);

            var left = _store.Read(filterName, consumerName);
            if (left.IsEmpty)
            {
                return WithWarnings(WmiOperationResult.Ok, cleanup);
            }

            if (left.BindingExists)
            {
                // 绑定删除失败会被逐条删除逻辑吞掉：重试一次再判定，不把一次瞬时失败报成永久残留，
                // 也不把残留报成成功（旧实现只检查 filter / consumer）。
                _store.DeleteBindingsReferencing(filterName, consumerName);
                left = _store.Read(filterName, consumerName);
                if (left.IsEmpty)
                {
                    return WithWarnings(WmiOperationResult.Ok, cleanup);
                }
            }

            return WithWarnings(WmiOperationResult.Fail(
                $"移除后仍残留对象：filter={left.Filter is not null}，"
                + $"consumer={left.Consumer is not null}，binding={left.BindingExists}",
                WmiSubscriptionFailureReason.ObjectsRemain), cleanup);
        }
        catch (Exception ex)
        {
            return WmiOperationResult.Fail(
                $"移除订阅失败：{ex.Message}",
                WmiSubscriptionFailureReason.RemovalFailed);
        }
    }

    /// <summary>删除绑定 → filter → consumer；绑定仅按 __RELPATH 后缀精确引用匹配（P1 纪律）。</summary>
    private void DeleteCanonical(string filterName, string consumerName)
    {
        _store.DeleteBindingsReferencing(filterName, consumerName);
        _store.DeleteFilter(filterName);
        _store.DeleteConsumer(consumerName);
    }

    /// <summary>回收临时命名的预创建对象；失败和残留作为 warning，不改变主订阅结论。</summary>
    private IReadOnlyList<WmiStagingCleanupWarning> CleanupStaging(
        string filterName,
        string consumerName,
        bool verify = false)
    {
        var stagedFilter = StagingName(filterName);
        var stagedConsumer = StagingName(consumerName);
        var warnings = new List<WmiStagingCleanupWarning>();
        TryCleanup(
            () => _store.DeleteBindingsReferencing(stagedFilter, stagedConsumer),
            WmiStagingCleanupPart.Binding,
            $"{stagedFilter} ↔ {stagedConsumer}",
            warnings);
        TryCleanup(() => _store.DeleteFilter(stagedFilter), WmiStagingCleanupPart.Filter, stagedFilter, warnings);
        TryCleanup(() => _store.DeleteConsumer(stagedConsumer), WmiStagingCleanupPart.Consumer, stagedConsumer, warnings);
        if (verify)
        {
            VerifyStagingCleanup(stagedFilter, stagedConsumer, warnings);
        }
        return warnings;
    }

    /// <summary>临时命名下预创建新 filter / consumer：只验证"内容能被 WMI 接受"，不建立绑定（不会触发回调）。</summary>
    private bool TryCreateStaging(
        WmiSubscriptionRequest request,
        out string? error,
        out IReadOnlyList<WmiStagingCleanupWarning> cleanupWarnings)
    {
        error = null;
        var warnings = new List<WmiStagingCleanupWarning>();
        cleanupWarnings = warnings;
        var step = "筛选器";
        try
        {
            // 上次中断（进程被杀 / WMI 瞬时失败）可能留下同名残留：先精确回收再预创建。
            warnings.AddRange(CleanupStaging(request.FilterName, request.ConsumerName));
            _store.CreateFilter(new WmiFilterDefinition(
                StagingName(request.FilterName),
                WmiSubscriptionDefaults.EventNamespace,
                WmiSubscriptionDefaults.QueryLanguage,
                request.Query));
            step = "消费者";
            _store.CreateConsumer(new WmiConsumerDefinition(
                StagingName(request.ConsumerName),
                request.ConsumerCommandLineTemplate,
                request.WorkingDirectory));
            return true;
        }
        catch (Exception ex)
        {
            error = $"{step}预创建失败：{ex.Message}";
            warnings.AddRange(CleanupStaging(request.FilterName, request.ConsumerName));
            return false;
        }
    }

    /// <summary>
    /// 按快照恢复旧订阅：先读当前状态，只修正与快照不一致的要素（不做无谓重写），
    /// 最后重新读取复核；任何一步失败或复核不一致都如实返回失败文本与结构化结局（WMI-04）。
    /// </summary>
    private RestoreReport RestoreSnapshot(WmiSubscriptionSnapshot snapshot, string filterName, string consumerName)
    {
        WmiSubscriptionSnapshot current;
        try
        {
            current = _store.Read(filterName, consumerName);
        }
        catch (Exception ex)
        {
            return new RestoreReport(
                WmiSubscriptionRestoreOutcome.RestoreFailed,
                $"旧订阅恢复失败：无法读取当前状态（{ex.Message}）（自动优化链路可能已断开，需人工处理）");
        }

        var failures = new List<string>();

        if (snapshot.Filter is null)
        {
            if (current.Filter is not null)
            {
                TryStep(() => _store.DeleteFilter(filterName), failures, "删除多余筛选器");
            }
        }
        else if (!FilterEquals(current.Filter, snapshot.Filter))
        {
            TryStep(() => _store.CreateFilter(snapshot.Filter), failures, "恢复筛选器");
        }

        if (snapshot.Consumer is null)
        {
            if (current.Consumer is not null)
            {
                TryStep(() => _store.DeleteConsumer(consumerName), failures, "删除多余消费者");
            }
        }
        else if (!ConsumerEquals(current.Consumer, snapshot.Consumer))
        {
            TryStep(() => _store.CreateConsumer(snapshot.Consumer), failures, "恢复消费者");
        }

        if (failures.Count == 0)
        {
            var bothPresent = snapshot.Filter is not null && snapshot.Consumer is not null;
            if (snapshot.BindingExists && bothPresent && !current.BindingExists)
            {
                TryStep(() => _store.CreateBinding(filterName, consumerName), failures, "恢复绑定");
            }
            else if (!snapshot.BindingExists && current.BindingExists)
            {
                TryStep(() => _store.DeleteBindingsReferencing(filterName, consumerName), failures, "移除多余绑定");
            }
        }

        if (failures.Count > 0)
        {
            return new RestoreReport(
                WmiSubscriptionRestoreOutcome.RestoreFailed,
                $"旧订阅恢复失败：{string.Join("；", failures)}（自动优化链路可能已断开，需人工处理）");
        }

        try
        {
            var restored = _store.Read(filterName, consumerName);
            if (!SnapshotEquals(restored, snapshot))
            {
                return new RestoreReport(
                    WmiSubscriptionRestoreOutcome.VerifyMismatch,
                    "旧订阅恢复后复核不一致（自动优化链路可能已断开，需人工处理）");
            }

            return new RestoreReport(
                WmiSubscriptionRestoreOutcome.Restored,
                snapshot.IsEmpty ? "旧订阅原本不存在（已清理本次创建的对象）" : "旧订阅已按快照恢复");
        }
        catch (Exception ex)
        {
            // 恢复动作已执行但读不到结果：无法证明链路完好，按"恢复失败"处理（需人工确认）。
            return new RestoreReport(
                WmiSubscriptionRestoreOutcome.RestoreFailed,
                $"旧订阅已重建但无法复核：{ex.Message}（请人工确认订阅状态）");
        }
    }

    /// <summary>恢复动作的结构化结局 + 中文结论文本（WMI-04：两者并存，互不替代）。</summary>
    private readonly record struct RestoreReport(WmiSubscriptionRestoreOutcome Outcome, string Message);

    private static void TryStep(Action step, List<string> failures, string description)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            failures.Add($"{description}时出错：{ex.Message}");
        }
    }

    private void TryCleanup(
        Action action,
        WmiStagingCleanupPart part,
        string name,
        List<WmiStagingCleanupWarning> warnings)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            warnings.Add(new WmiStagingCleanupWarning(part, name, "delete", ex.Message, ReadStagingRemains(part, name)));
        }
    }

    private bool? ReadStagingRemains(WmiStagingCleanupPart part, string name)
    {
        try
        {
            var (filterName, consumerName) = part == WmiStagingCleanupPart.Binding
                ? (name[..name.IndexOf(" ↔ ", StringComparison.Ordinal)], name[(name.IndexOf(" ↔ ", StringComparison.Ordinal) + 3)..])
                : (name, name);
            var state = _store.Read(filterName, consumerName);
            return part switch
            {
                WmiStagingCleanupPart.Binding => state.BindingExists,
                WmiStagingCleanupPart.Filter => state.Filter is not null,
                WmiStagingCleanupPart.Consumer => state.Consumer is not null,
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    private void VerifyStagingCleanup(
        string stagedFilter,
        string stagedConsumer,
        List<WmiStagingCleanupWarning> warnings)
    {
        try
        {
            var state = _store.Read(stagedFilter, stagedConsumer);
            if (state.BindingExists)
            {
                warnings.Add(new WmiStagingCleanupWarning(
                    WmiStagingCleanupPart.Binding,
                    $"{stagedFilter} ↔ {stagedConsumer}",
                    "verify",
                    "绑定清理后仍残留",
                    true));
            }

            if (state.Filter is not null)
            {
                warnings.Add(new WmiStagingCleanupWarning(
                    WmiStagingCleanupPart.Filter, stagedFilter, "verify", "筛选器清理后仍残留", true));
            }

            if (state.Consumer is not null)
            {
                warnings.Add(new WmiStagingCleanupWarning(
                    WmiStagingCleanupPart.Consumer, stagedConsumer, "verify", "消费者清理后仍残留", true));
            }
        }
        catch (Exception ex)
        {
            warnings.Add(new WmiStagingCleanupWarning(
                WmiStagingCleanupPart.Verification,
                $"{stagedFilter} ↔ {stagedConsumer}",
                "verify",
                ex.Message,
                null));
        }
    }

    private WmiOperationResult WithWarnings(
        WmiOperationResult result,
        IReadOnlyList<WmiStagingCleanupWarning> warnings) =>
        warnings.Count == 0 ? result : result with { Warnings = warnings };

    private static IReadOnlyList<WmiStagingCleanupWarning> Combine(
        IReadOnlyList<WmiStagingCleanupWarning> first,
        IReadOnlyList<WmiStagingCleanupWarning> second)
    {
        if (first.Count == 0)
        {
            return second;
        }

        if (second.Count == 0)
        {
            return first;
        }

        return first.Concat(second).ToList();
    }

    /// <summary>请求所描述的三要素是否已完整落在现网（幂等判定，含工作目录）。</summary>
    private static bool Matches(WmiSubscriptionSnapshot snapshot, WmiSubscriptionRequest request) =>
        snapshot.BindingExists
        && snapshot.Filter is not null
        && string.Equals(snapshot.Filter.Query, request.Query, StringComparison.Ordinal)
        && snapshot.Consumer is not null
        && string.Equals(snapshot.Consumer.CommandLineTemplate, request.ConsumerCommandLineTemplate, StringComparison.Ordinal)
        && string.Equals(
            snapshot.Consumer.WorkingDirectory ?? string.Empty,
            request.WorkingDirectory ?? string.Empty,
            StringComparison.Ordinal);

    private static bool SnapshotEquals(WmiSubscriptionSnapshot actual, WmiSubscriptionSnapshot expected) =>
        FilterEquals(actual.Filter, expected.Filter)
        && ConsumerEquals(actual.Consumer, expected.Consumer)
        && actual.BindingExists == expected.BindingExists;

    private static bool FilterEquals(WmiFilterDefinition? actual, WmiFilterDefinition? expected)
    {
        if (expected is null)
        {
            return actual is null;
        }

        return actual is not null
            && string.Equals(actual.Query, expected.Query, StringComparison.Ordinal)
            // WMI-05：EventNamespace / QueryLanguage 一并判定 —— 快照携带非标准值的旧对象与按默认
            // （root\cimv2 / WQL）重建的对象不得被判等，否则恢复报告 Restored 而触发语义已静默变化。
            // 全部真实写者产出标准值，常规路径零行为变化；非标准值只在恢复复核时如实呈现差异。
            && string.Equals(actual.EventNamespace, expected.EventNamespace, StringComparison.Ordinal)
            && string.Equals(actual.QueryLanguage, expected.QueryLanguage, StringComparison.Ordinal);
    }

    private static bool ConsumerEquals(WmiConsumerDefinition? actual, WmiConsumerDefinition? expected)
    {
        if (expected is null)
        {
            return actual is null;
        }

        return actual is not null
            && string.Equals(actual.CommandLineTemplate, expected.CommandLineTemplate, StringComparison.Ordinal)
            && string.Equals(
                actual.WorkingDirectory ?? string.Empty,
                expected.WorkingDirectory ?? string.Empty,
                StringComparison.Ordinal);
    }
}
