using GameOptimizer.Core.Optimization;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// WMI-01：订阅替换事务的失败注入矩阵（确定性，不触真实 WMI）。
/// 经 <see cref="IWmiSubscriptionStore"/> 接缝逐步注入失败：旧三件套必须仍在（按快照恢复），
/// 幂等路径不得产生任何写入，Remove 必须独立验证 binding 是否消失（绑定残留要报失败）。
/// 失败注入用"从第 N 次调用起失败 / 仅第 N 次失败"两种口径，可精确落在预创建、删除、重建各阶段。
/// </summary>
public sealed class WmiSubscriptionTransactionTests
{
    private const string FilterName = "GameProcessCreated";
    private const string ConsumerName = "GameAffinityOptimizerConsumer";

    private const string OldQuery =
        "SELECT * FROM __InstanceCreationEvent WITHIN 5\nWHERE TargetInstance ISA 'Win32_Process'\nAND (TargetInstance.Name = 'old.exe')";

    private const string NewQuery =
        "SELECT * FROM __InstanceCreationEvent WITHIN 5\nWHERE TargetInstance ISA 'Win32_Process'\nAND (TargetInstance.Name = 'new.exe')";

    private const string OldCommandLine =
        "\"C:\\Program Files\\GameOptimizer\\Worker\\GameOptimizer.Worker.exe\" optimize-game-affinity";

    private const string NewCommandLine =
        "\"D:\\Tools\\GameOptimizer\\Worker\\GameOptimizer.Worker.exe\" optimize-game-affinity";

    private const string OldWorkingDirectory = "C:\\Program Files\\GameOptimizer\\Worker";
    private const string NewWorkingDirectory = "D:\\Tools\\GameOptimizer\\Worker";

    private static readonly string StagedFilterName = WmiSubscriptionTransaction.StagingName(FilterName);
    private static readonly string StagedConsumerName = WmiSubscriptionTransaction.StagingName(ConsumerName);

    private static WmiSubscriptionRequest Request() => new()
    {
        FilterName = FilterName,
        ConsumerName = ConsumerName,
        Query = NewQuery,
        ConsumerCommandLineTemplate = NewCommandLine,
        WorkingDirectory = NewWorkingDirectory,
    };

    /// <summary>已有订阅（内容与 <see cref="Request"/> 不同）+ 完整三件套；WMI-05：可注入非标准命名空间 / 查询语言。</summary>
    private static FakeStore SeededStore(
        string eventNamespace = WmiSubscriptionDefaults.EventNamespace,
        string queryLanguage = WmiSubscriptionDefaults.QueryLanguage)
    {
        var store = new FakeStore();
        store.Seed(FilterName, ConsumerName, OldQuery, OldCommandLine, OldWorkingDirectory, eventNamespace, queryLanguage);
        return store;
    }

    [Fact]
    public void Create_NoExistingSubscription_BuildsCompleteSubscription()
    {
        var store = new FakeStore();

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(NewQuery, store.Filters[FilterName].Query);
        Assert.Equal(NewCommandLine, store.Consumers[ConsumerName].CommandLineTemplate);
        Assert.Equal(NewWorkingDirectory, store.Consumers[ConsumerName].WorkingDirectory);
        Assert.Contains((FilterName, ConsumerName), store.Bindings);
        Assert.DoesNotContain(StagedFilterName, store.Filters.Keys);
        Assert.DoesNotContain(StagedConsumerName, store.Consumers.Keys);
    }

    [Fact]
    public void Create_DriftedSubscription_ReplacesContent()
    {
        var store = SeededStore();

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(NewQuery, store.Filters[FilterName].Query);
        Assert.Equal(NewCommandLine, store.Consumers[ConsumerName].CommandLineTemplate);
        Assert.Contains((FilterName, ConsumerName), store.Bindings);
        Assert.DoesNotContain(StagedFilterName, store.Filters.Keys);
        Assert.DoesNotContain(StagedConsumerName, store.Consumers.Keys);

        // 替换顺序：旧对象先删除，canonical 新对象在其后重建。
        Assert.True(
            store.Journal.IndexOf($"delete-filter:{FilterName}") < store.Journal.IndexOf($"create-filter:{FilterName}"),
            "应先删除旧筛选器再重建：" + string.Join(" → ", store.Journal));
    }

    [Fact]
    public void Create_MatchingSubscription_WritesNothing()
    {
        var store = new FakeStore();
        store.Seed(FilterName, ConsumerName, NewQuery, NewCommandLine, NewWorkingDirectory);

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["read"], store.Journal);
    }

    [Fact]
    public void Create_MatchingCanonicalSubscription_WithSharedReferences_IsStillIdempotent()
    {
        var store = new FakeStore();
        store.Seed(FilterName, ConsumerName, NewQuery, NewCommandLine, NewWorkingDirectory);
        store.Bindings.Add((FilterName, "SharedConsumer"));
        store.Bindings.Add(("SharedFilter", ConsumerName));

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["read"], store.Journal);
        Assert.Contains((FilterName, "SharedConsumer"), store.Bindings);
        Assert.Contains(("SharedFilter", ConsumerName), store.Bindings);
    }

    [Fact]
    public void Create_PartialSubscription_IsRepaired()
    {
        // 只有 filter（查询与请求一致），没有 consumer / binding：不得被当成"已是最新"。
        var store = new FakeStore();
        store.Filters[FilterName] = new WmiFilterDefinition(
            FilterName, WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, NewQuery);

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(NewCommandLine, store.Consumers[ConsumerName].CommandLineTemplate);
        Assert.Contains((FilterName, ConsumerName), store.Bindings);
    }

    [Fact]
    public void Create_SnapshotUnreadable_WritesNothing()
    {
        var store = SeededStore();
        store.FailFrom("read");

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("未做任何修改", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.NotAttempted, result.RestoreOutcome);
        AssertOldSubscriptionIntact(store);
        Assert.Equal(["read"], store.Journal);
    }

    /// <summary>预创建（临时命名校验新内容）阶段的失败：旧订阅必须连一个对象都没被动过。</summary>
    [Theory]
    [InlineData("create-filter")]
    [InlineData("create-consumer")]
    public void Create_StagingFailure_KeepsOldSubscription(string failingStep)
    {
        var store = SeededStore();
        store.FailFrom(failingStep);

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("旧订阅保持原样", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.NotAttempted, result.RestoreOutcome);
        AssertOldSubscriptionIntact(store);
        Assert.DoesNotContain(StagedFilterName, store.Filters.Keys);
        Assert.DoesNotContain(StagedConsumerName, store.Consumers.Keys);
    }

    /// <summary>
    /// 替换阶段的单次失败（删除旧对象 / 重建新对象）：事务必须按快照恢复旧三件套并如实报告。
    /// create-* 的失败落在第 2 次调用（第 1 次是预创建），确保命中的是 canonical 重建而不是预创建。
    /// </summary>
    [Theory]
    [InlineData("delete-binding", 1)]
    [InlineData("delete-filter", 1)]
    [InlineData("delete-consumer", 1)]
    [InlineData("create-filter", 2)]
    [InlineData("create-consumer", 2)]
    public void Create_FailureWhileReplacing_RestoresOldSubscription(string failingStep, int failingCall)
    {
        var store = SeededStore();
        store.FailOnly(failingStep, failingCall);

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("旧订阅已按快照恢复", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.Restored, result.RestoreOutcome);
        AssertOldSubscriptionIntact(store);
    }

    /// <summary>
    /// 旧订阅原本不存在时的失败：恢复动作就是清理本次创建的对象，同样算"已恢复"，
    /// 文本与结构化结局并存（WMI-04）。
    /// </summary>
    [Fact]
    public void Create_NoOldSubscriptionAndBindingFails_ReportsCleanRestore()
    {
        var store = new FakeStore();
        store.FailFrom("create-binding");

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("旧订阅原本不存在", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.Restored, result.RestoreOutcome);
        // canonical 对象已清理；预创建残留由下一次创建 / 移除按精确名称回收（WMI-01 既有语义）。
        Assert.DoesNotContain(FilterName, store.Filters.Keys);
        Assert.DoesNotContain(ConsumerName, store.Consumers.Keys);
        Assert.Empty(store.Bindings);
    }

    /// <summary>绑定始终建不起来时旧订阅无法恢复 —— 必须如实报"恢复失败"，不得谎报成功或静默留空。</summary>
    [Fact]
    public void Create_BindingCannotBeCreated_ReportsRestoreFailure()
    {
        var store = SeededStore();
        store.FailFrom("create-binding");

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("恢复失败", result.Error);
        Assert.Contains("需人工处理", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, result.RestoreOutcome);
        Assert.DoesNotContain((FilterName, ConsumerName), store.Bindings);
    }

    /// <summary>
    /// 恢复动作完成但复核读不到：无法证明链路完好 → 结构化记为恢复失败（WMI-04）。
    /// 读取注入落在第 3 次（快照 / 恢复前读取之后的复核读取）。
    /// </summary>
    [Fact]
    public void Create_RestoreUnverifiable_ReportsRestoreFailed()
    {
        var store = SeededStore();
        store.FailOnly("delete-filter", 1);
        store.FailOnly("read", 3);

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("已重建但无法复核", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, result.RestoreOutcome);
    }

    /// <summary>
    /// 恢复动作完成但复核与快照不一致：必须区分于"恢复步骤失败"，
    /// 结构化记为 VerifyMismatch，文本仍说明需人工处理（WMI-04）。
    /// </summary>
    [Fact]
    public void Create_RestoreVerificationMismatch_ReportsVerifyMismatch()
    {
        var store = SeededStore();
        store.IgnoreBindingCreationAlways = true;

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("恢复后复核不一致", result.Error);
        Assert.Contains("需人工处理", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.VerifyMismatch, result.RestoreOutcome);
        Assert.DoesNotContain((FilterName, ConsumerName), store.Bindings);
    }

    /// <summary>
    /// WMI-05 判别基线：快照携带非标准 EventNamespace / QueryLanguage 的旧筛选器按快照写回后，
    /// 恢复复核判等必须通过 —— 恢复如实还原旧对象（含非标准值）不得被新判等误伤成"复核不一致"。
    /// </summary>
    [Fact]
    public void Create_NonStandardSnapshotRestoredFaithfully_ReportsRestored()
    {
        var store = SeededStore(@"root\custom", "MSWQL");
        store.FailOnly("create-binding", 1);

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("旧订阅已按快照恢复", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.Restored, result.RestoreOutcome);
        Assert.Equal(@"root\custom", store.Filters[FilterName].EventNamespace);
        Assert.Equal("MSWQL", store.Filters[FilterName].QueryLanguage);
    }

    /// <summary>
    /// WMI-05 判别用例：存储写回不保留非标准 EventNamespace（一律落标准值）时，恢复后的现网
    /// 与快照在触发语义上已不一致 —— 判等必须覆盖命名空间 / 查询语言，报告 VerifyMismatch
    /// （需人工处理），不得把"语义已变"谎报为"已按快照恢复"。修复前该用例误判为 Restored。
    /// 取值本身是合成的非标准形态（fake 不校验 WMI 真实可接受的取值）。
    /// </summary>
    [Fact]
    public void Create_NonStandardNamespaceDroppedByStore_ReportsVerifyMismatch()
    {
        var store = SeededStore(@"root\custom", "MSWQL");
        store.FailOnly("create-binding", 1);
        store.DropEventNamespaceOnCreateFilter = true;

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("恢复后复核不一致", result.Error);
        Assert.Contains("需人工处理", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.VerifyMismatch, result.RestoreOutcome);
        Assert.Equal(WmiSubscriptionDefaults.EventNamespace, store.Filters[FilterName].EventNamespace);
    }

    /// <summary>对象都建好了但组合验证不通过（绑定被吞掉）：按验证结果失败并恢复旧订阅。</summary>
    [Fact]
    public void Create_VerificationMismatch_RestoresOldSubscription()
    {
        var store = SeededStore();
        store.IgnoreBindingCreationOnce = true;

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.False(result.Succeeded);
        Assert.Contains("验证失败", result.Error);
        Assert.Contains("旧订阅已按快照恢复", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.Restored, result.RestoreOutcome);
        AssertOldSubscriptionIntact(store);
    }

    [Fact]
    public void Create_LeftoverStagingObjects_AreReclaimed()
    {
        var store = SeededStore();
        store.Filters[StagedFilterName] = new WmiFilterDefinition(
            StagedFilterName, WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, OldQuery);
        store.Consumers[StagedConsumerName] = new WmiConsumerDefinition(StagedConsumerName, OldCommandLine, OldWorkingDirectory);
        store.Bindings.Add((StagedFilterName, StagedConsumerName));

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.DoesNotContain(StagedFilterName, store.Filters.Keys);
        Assert.DoesNotContain(StagedConsumerName, store.Consumers.Keys);
        Assert.DoesNotContain((StagedFilterName, StagedConsumerName), store.Bindings);
    }

    [Fact]
    public void Create_StagingCleanup_DoesNotDeleteNamesThatOnlyContainTheStagingName()
    {
        var store = new FakeStore();
        var nearFilter = StagedFilterName + ".extra";
        var nearConsumer = StagedConsumerName + ".extra";
        store.Filters[nearFilter] = new WmiFilterDefinition(
            nearFilter, WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, OldQuery);
        store.Consumers[nearConsumer] = new WmiConsumerDefinition(nearConsumer, OldCommandLine, OldWorkingDirectory);
        store.Bindings.Add((nearFilter, nearConsumer));

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains(nearFilter, store.Filters.Keys);
        Assert.Contains(nearConsumer, store.Consumers.Keys);
        Assert.Contains((nearFilter, nearConsumer), store.Bindings);
    }

    [Fact]
    public void Create_StagingFilterCleanupFailure_IsStructuredWarningWithoutFailingMainSubscription()
    {
        var store = SeededStore();
        store.Filters[StagedFilterName] = new WmiFilterDefinition(
            StagedFilterName, WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, OldQuery);
        store.FailOnly("delete-filter", 3); // stale cleanup + canonical delete + final cleanup

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        var warning = result.Warnings.First(item => item.Part == WmiStagingCleanupPart.Filter && item.Operation == "delete");
        Assert.Equal(StagedFilterName, warning.Name);
        Assert.Equal("delete", warning.Operation);
        Assert.True(warning.Remains);
        Assert.True(store.Filters.ContainsKey(StagedFilterName));
    }

    [Fact]
    public void Create_StagingConsumerCleanupFailure_IsStructuredWarningWithoutFailingMainSubscription()
    {
        var store = SeededStore();
        store.Consumers[StagedConsumerName] = new WmiConsumerDefinition(StagedConsumerName, OldCommandLine, OldWorkingDirectory);
        store.FailOnly("delete-consumer", 3); // stale cleanup + canonical delete + final cleanup

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        var warning = result.Warnings.First(item => item.Part == WmiStagingCleanupPart.Consumer && item.Operation == "delete");
        Assert.Equal(StagedConsumerName, warning.Name);
        Assert.True(warning.Remains);
        Assert.True(store.Consumers.ContainsKey(StagedConsumerName));
    }

    [Fact]
    public void Create_StagingBindingCleanupFailure_IsStructuredWarningWithoutFailingMainSubscription()
    {
        var store = SeededStore();
        store.Filters[StagedFilterName] = new WmiFilterDefinition(
            StagedFilterName, WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, OldQuery);
        store.Consumers[StagedConsumerName] = new WmiConsumerDefinition(StagedConsumerName, OldCommandLine, OldWorkingDirectory);
        store.Bindings.Add((StagedFilterName, StagedConsumerName));
        store.FailStagingBindingCleanup = true;

        var result = new WmiSubscriptionTransaction(store).Create(Request());

        Assert.True(result.Succeeded, result.Error);
        var warning = result.Warnings.First(item => item.Part == WmiStagingCleanupPart.Binding && item.Operation == "delete");
        Assert.Contains(StagedFilterName, warning.Name);
        Assert.True(warning.Remains);
        Assert.Contains((StagedFilterName, StagedConsumerName), store.Bindings);
    }

    [Fact]
    public void Remove_MissingSubscription_IsIdempotentWithoutWrites()
    {
        var store = new FakeStore();

        var result = new WmiSubscriptionTransaction(store).Remove(FilterName, ConsumerName);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(["read"], store.Journal);
    }

    [Fact]
    public void Remove_CleansReferencesToEitherCanonicalObject_ButPreservesSharedObjectInstancesAndUnrelatedBindings()
    {
        var store = SeededStore();
        store.Filters["SharedFilter"] = new WmiFilterDefinition(
            "SharedFilter", WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, OldQuery);
        store.Consumers["SharedConsumer"] = new WmiConsumerDefinition("SharedConsumer", OldCommandLine, OldWorkingDirectory);
        store.Filters["UnrelatedFilter"] = new WmiFilterDefinition(
            "UnrelatedFilter", WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage, OldQuery);
        store.Consumers["UnrelatedConsumer"] = new WmiConsumerDefinition("UnrelatedConsumer", OldCommandLine, OldWorkingDirectory);
        store.Bindings.Add((FilterName, "SharedConsumer"));
        store.Bindings.Add(("SharedFilter", ConsumerName));
        store.Bindings.Add(("SharedFilter", "SharedConsumer"));
        store.Bindings.Add(("UnrelatedFilter", "UnrelatedConsumer"));

        var result = new WmiSubscriptionTransaction(store).Remove(FilterName, ConsumerName);

        Assert.True(result.Succeeded, result.Error);
        Assert.DoesNotContain(FilterName, store.Filters.Keys);
        Assert.DoesNotContain(ConsumerName, store.Consumers.Keys);
        // Delete-by-object removes every binding that references either canonical endpoint,
        // while the shared endpoint instances themselves remain untouched.
        Assert.DoesNotContain(store.Bindings, binding => binding.Filter == FilterName || binding.Consumer == ConsumerName);
        Assert.Contains("SharedFilter", store.Filters.Keys);
        Assert.Contains("SharedConsumer", store.Consumers.Keys);
        Assert.Contains(("SharedFilter", "SharedConsumer"), store.Bindings);
        Assert.Contains(("UnrelatedFilter", "UnrelatedConsumer"), store.Bindings);
    }

    [Fact]
    public void Remove_FinalVerificationReadFailure_IsStructuredAsRemovalFailure()
    {
        var store = SeededStore();
        store.FailOnly("read", 1);

        var result = new WmiSubscriptionTransaction(store).Remove(FilterName, ConsumerName);

        Assert.False(result.Succeeded);
        Assert.Equal(WmiSubscriptionFailureReason.RemovalFailed, result.ReasonCode);
        Assert.Contains("移除订阅失败", result.Error);
        Assert.Empty(store.Filters);
        Assert.Empty(store.Consumers);
        Assert.Empty(store.Bindings);
    }

    [Fact]
    public void Remove_DeletesBindingBeforeObjects()
    {
        var store = SeededStore();

        var result = new WmiSubscriptionTransaction(store).Remove(FilterName, ConsumerName);

        Assert.True(result.Succeeded, result.Error);
        var mutations = store.Journal.Where(entry => entry != "read").ToList();
        Assert.Equal(3, mutations.Count);
        Assert.Equal("delete-binding", mutations[0]);
        Assert.Equal($"delete-filter:{FilterName}", mutations[1]);
        Assert.Equal($"delete-consumer:{ConsumerName}", mutations[2]);
        Assert.Empty(store.Filters);
        Assert.Empty(store.Consumers);
        Assert.Empty(store.Bindings);
    }

    /// <summary>
    /// 绑定删除被静默吞掉（真实实现里 TryDelete 会吞异常）：filter / consumer 已消失也不能报成功，
    /// 必须重试后如实报告残留绑定。
    /// </summary>
    [Fact]
    public void Remove_BindingLeftBehind_ReportsFailure()
    {
        var store = SeededStore();
        store.IgnoreBindingDeletion = true;

        var result = new WmiSubscriptionTransaction(store).Remove(FilterName, ConsumerName);

        Assert.False(result.Succeeded);
        Assert.Contains("移除后仍残留对象", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.NotAttempted, result.RestoreOutcome);
        Assert.Contains("binding=True", result.Error);
        Assert.Contains((FilterName, ConsumerName), store.Bindings);
        Assert.True(
            store.Calls("delete-binding") >= 2,
            $"绑定删除应至少重试一次，实际调用 {store.Calls("delete-binding")} 次");
    }

    [Fact]
    public void Remove_ThrowingStore_ReportsFailure()
    {
        var store = SeededStore();
        store.FailFrom("delete-filter");

        var result = new WmiSubscriptionTransaction(store).Remove(FilterName, ConsumerName);

        Assert.False(result.Succeeded);
        Assert.Contains("移除订阅失败", result.Error);
    }

    private static void AssertOldSubscriptionIntact(FakeStore store)
    {
        Assert.True(store.Filters.TryGetValue(FilterName, out var filter), "旧筛选器丢失");
        Assert.Equal(OldQuery, filter.Query);
        Assert.True(store.Consumers.TryGetValue(ConsumerName, out var consumer), "旧消费者丢失");
        Assert.Equal(OldCommandLine, consumer.CommandLineTemplate);
        Assert.Equal(OldWorkingDirectory, consumer.WorkingDirectory);
        Assert.Contains((FilterName, ConsumerName), store.Bindings);
    }

    /// <summary>
    /// root\subscription 的内存替身：按名称幂等写入（同名即更新，与 WMI 对键属性相同的实例 Put 一致），
    /// 只记录**实际发生变更**的调用顺序，并支持按"第 N 次调用"注入失败。
    /// </summary>
    private sealed class FakeStore : IWmiSubscriptionStore
    {
        private readonly Dictionary<string, int> _calls = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<int>> _failOnly = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _failFrom = new(StringComparer.Ordinal);

        public Dictionary<string, WmiFilterDefinition> Filters { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, WmiConsumerDefinition> Consumers { get; } = new(StringComparer.Ordinal);

        public HashSet<(string Filter, string Consumer)> Bindings { get; } = [];

        /// <summary>按发生顺序记录真正改变了状态的调用（只读调用记作 read）。</summary>
        public List<string> Journal { get; } = [];

        /// <summary>模拟"绑定删除被吞掉"：调用不报错但没有任何效果（真实实现的 TryDelete 即如此）。</summary>
        public bool IgnoreBindingDeletion { get; set; }

        public bool FailStagingBindingCleanup { get; set; }

        /// <summary>模拟"绑定创建被吞掉一次"：调用不报错但没有产生绑定（用于走组合验证分支）。</summary>
        public bool IgnoreBindingCreationOnce { get; set; }

        /// <summary>模拟"绑定创建始终被吞掉"：调用不报错但从不产生绑定（用于恢复复核不一致分支）。</summary>
        public bool IgnoreBindingCreationAlways { get; set; }

        /// <summary>
        /// WMI-05 判别接缝：模拟"存储不保留 EventNamespace 属性"的写回行为 —— CreateFilter 一律
        /// 以标准命名空间落盘（快照里的非标准命名空间在恢复写回时丢失）。
        /// </summary>
        public bool DropEventNamespaceOnCreateFilter { get; set; }

        public void Seed(string filterName, string consumerName, string query, string commandLine, string? workingDirectory) =>
            Seed(filterName, consumerName, query, commandLine, workingDirectory,
                WmiSubscriptionDefaults.EventNamespace, WmiSubscriptionDefaults.QueryLanguage);

        /// <summary>WMI-05：可指定非标准 EventNamespace / QueryLanguage 的种子（旧对象来自外部写入的形态）。</summary>
        public void Seed(
            string filterName,
            string consumerName,
            string query,
            string commandLine,
            string? workingDirectory,
            string eventNamespace,
            string queryLanguage)
        {
            Filters[filterName] = new WmiFilterDefinition(filterName, eventNamespace, queryLanguage, query);
            Consumers[consumerName] = new WmiConsumerDefinition(consumerName, commandLine, workingDirectory);
            Bindings.Add((filterName, consumerName));
        }

        /// <summary>从第 <paramref name="call"/> 次调用起（含）永远失败。</summary>
        public void FailFrom(string operation, int call = 1) => _failFrom[operation] = call;

        /// <summary>仅第 <paramref name="call"/> 次调用失败。</summary>
        public void FailOnly(string operation, int call)
        {
            if (!_failOnly.TryGetValue(operation, out var calls))
            {
                calls = [];
                _failOnly[operation] = calls;
            }

            calls.Add(call);
        }

        public int Calls(string operation) => _calls.TryGetValue(operation, out var count) ? count : 0;

        public WmiSubscriptionSnapshot Read(string filterName, string consumerName)
        {
            Journal.Add("read");
            Observe("read");
            return new WmiSubscriptionSnapshot
            {
                Filter = Filters.TryGetValue(filterName, out var filter) ? filter : null,
                Consumer = Consumers.TryGetValue(consumerName, out var consumer) ? consumer : null,
                BindingExists = Bindings.Contains((filterName, consumerName)),
            };
        }

        public void CreateFilter(WmiFilterDefinition filter)
        {
            Observe("create-filter");
            Filters[filter.Name] = DropEventNamespaceOnCreateFilter
                ? filter with { EventNamespace = WmiSubscriptionDefaults.EventNamespace }
                : filter;
            Journal.Add($"create-filter:{filter.Name}");
        }

        public void CreateConsumer(WmiConsumerDefinition consumer)
        {
            Observe("create-consumer");
            Consumers[consumer.Name] = consumer;
            Journal.Add($"create-consumer:{consumer.Name}");
        }

        public void CreateBinding(string filterName, string consumerName)
        {
            Observe("create-binding");
            if (!Filters.ContainsKey(filterName) || !Consumers.ContainsKey(consumerName))
            {
                throw new InvalidOperationException("绑定两端必须都存在");
            }

            if (IgnoreBindingCreationOnce)
            {
                IgnoreBindingCreationOnce = false;
                return;
            }

            if (IgnoreBindingCreationAlways)
            {
                return;
            }

            if (Bindings.Add((filterName, consumerName)))
            {
                Journal.Add("create-binding");
            }
        }

        public void DeleteBindingsReferencing(string filterName, string consumerName)
        {
            // 与真实实现同语义：删除引用这两个对象中任一者的全部绑定（WMI-03 语义命名）。
            var matches = Bindings
                .Where(binding => binding.Filter == filterName || binding.Consumer == consumerName)
                .ToList();

            // 没有可删对象时真实实现直接返回（不产生 WMI 写入）：不消耗失败注入次数，
            // 注入因此只会落在真正的删除上，而不是回收预创建对象的空操作上。
            if (matches.Count == 0)
            {
                return;
            }

            if (FailStagingBindingCleanup && filterName.EndsWith(WmiSubscriptionTransaction.StagingSuffix, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("注入失败：staging binding cleanup");
            }

            Observe("delete-binding");
            if (IgnoreBindingDeletion)
            {
                return;
            }

            foreach (var match in matches)
            {
                Bindings.Remove(match);
                Journal.Add("delete-binding");
            }
        }

        public void DeleteFilter(string filterName)
        {
            if (!Filters.ContainsKey(filterName))
            {
                return;
            }

            Observe("delete-filter");
            Filters.Remove(filterName);
            Journal.Add($"delete-filter:{filterName}");
        }

        public void DeleteConsumer(string consumerName)
        {
            if (!Consumers.ContainsKey(consumerName))
            {
                return;
            }

            Observe("delete-consumer");
            Consumers.Remove(consumerName);
            Journal.Add($"delete-consumer:{consumerName}");
        }

        private void Observe(string operation)
        {
            var call = _calls.TryGetValue(operation, out var count) ? count + 1 : 1;
            _calls[operation] = call;

            var fail = (_failOnly.TryGetValue(operation, out var only) && only.Contains(call))
                || (_failFrom.TryGetValue(operation, out var from) && call >= from);
            if (fail)
            {
                throw new InvalidOperationException($"注入失败：{operation} 第 {call} 次调用");
            }
        }
    }
}
