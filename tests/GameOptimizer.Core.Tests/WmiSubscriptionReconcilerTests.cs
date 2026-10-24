using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 两条订阅共用的核对规则（WMI-02 定案）：按完整度分派"零写入 / 补齐 / 重建 / 按空列表禁用"，
/// 每一步都如实报告；两类 Refresher 的接线各由自己的用例覆盖，这里锁规则本身与失败路径。
/// </summary>
public sealed class WmiSubscriptionReconcilerTests
{
    private const string Query = "SELECT * FROM __InstanceCreationEvent WITHIN 5";
    private const string CommandLine = "\"C:\\Worker.exe\" optimize-game-affinity";

    private sealed class Recorder
    {
        public int EnableCalls { get; private set; }
        public int DisableCalls { get; private set; }
        public WmiSubscriptionEnableResult EnableResult { get; set; } = WmiSubscriptionEnableResult.Success();
        public WmiOperationResult DisableResult { get; set; } = WmiOperationResult.Ok;

        public WmiSubscriptionEnableResult Enable()
        {
            EnableCalls++;
            return EnableResult;
        }

        public WmiOperationResult Disable()
        {
            DisableCalls++;
            return DisableResult;
        }
    }

    private static WmiSubscriptionRefreshResult Reconcile(WmiSubscriptionState state, int targetCount, Recorder recorder) =>
        WmiSubscriptionReconciler.Reconcile(
            state,
            targetCount,
            targetCount == 0 ? string.Empty : Query,
            CommandLine,
            "测试",
            recorder.Enable,
            recorder.Disable);

    [Fact]
    public void Consistent_IsZeroWrite()
    {
        var recorder = new Recorder();
        var state = State(true, true, true, Query, CommandLine);

        var result = Reconcile(state, targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.False(result.ChangedSystem);
        Assert.Equal(0, recorder.EnableCalls);
        Assert.Equal(0, recorder.DisableCalls);
    }

    /// <summary>核对不负责启用：没有订阅时保持原样（只读）。</summary>
    [Fact]
    public void Absent_IsZeroWrite()
    {
        var recorder = new Recorder();

        var result = Reconcile(State(filter: false, consumer: false, binding: false), targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Equal(0, recorder.EnableCalls);
        Assert.Equal(0, recorder.DisableCalls);
        Assert.Contains("订阅未开启", result.Message);
    }

    [Fact]
    public void Partial_IsRepairedAndReportsMissingPart()
    {
        var recorder = new Recorder();
        var state = State(filter: true, consumer: true, binding: false, query: Query, commandLine: CommandLine);

        var result = Reconcile(state, targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Repaired, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, recorder.EnableCalls);
        Assert.Equal(0, recorder.DisableCalls);
        Assert.Contains("结构不完整", result.Message);
        Assert.Contains("binding=False", result.Message);
    }

    [Fact]
    public void Partial_RepairFails_ReportsFailureWithoutClaimingRepair()
    {
        var recorder = new Recorder
        {
            EnableResult = WmiSubscriptionEnableResult.Fail(
                "预创建校验失败",
                WmiSubscriptionRestoreOutcome.RestoreFailed),
        };
        var state = State(filter: true, consumer: false, binding: false);

        var result = Reconcile(state, targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Contains("补齐失败", result.Error);
        Assert.Contains("预创建校验失败", result.Error);
        // WMI-04：补齐失败时恢复结局同样透传。
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, result.RestoreOutcome);
    }

    [Fact]
    public void Foreign_IsRebuilt()
    {
        var recorder = new Recorder();
        var state = State(true, true, true, "OLD-QUERY", CommandLine);

        var result = Reconcile(state, targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, recorder.EnableCalls);
        Assert.Contains("已按当前配置重建", result.Message);
    }

    [Fact]
    public void Foreign_RebuildFails_ReportsFailure()
    {
        var recorder = new Recorder
        {
            EnableResult = WmiSubscriptionEnableResult.Fail(
                "恢复失败",
                WmiSubscriptionRestoreOutcome.VerifyMismatch),
        };
        var state = State(true, true, true, Query, "OLD-COMMAND-LINE");

        var result = Reconcile(state, targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Failed, result.Outcome);
        Assert.Contains("重建失败", result.Error);
        Assert.Contains("恢复失败", result.Error);
        Assert.Equal(WmiSubscriptionRestoreOutcome.VerifyMismatch, result.RestoreOutcome);
    }

    // ---------- 目标列表为空：订阅不应存在 ----------

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public void EmptyTargets_WithResidue_DisablesAndReports(bool filter, bool consumer, bool binding)
    {
        var recorder = new Recorder();
        var state = State(filter, consumer, binding, Query, CommandLine);

        var result = Reconcile(state, targetCount: 0, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, recorder.DisableCalls);
        Assert.Equal(0, recorder.EnableCalls);
        Assert.Contains("列表为空", result.Message);
        Assert.Contains("已禁用", result.Message);
    }

    [Fact]
    public void EmptyTargets_WithoutSubscription_WritesNothing()
    {
        var recorder = new Recorder();

        var result = Reconcile(State(filter: false, consumer: false, binding: false), targetCount: 0, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.False(result.ChangedSystem);
        Assert.Equal(0, recorder.DisableCalls);
    }

    /// <summary>禁用失败必须如实报失败：一条禁用不掉的订阅仍在监控已删除的条目。</summary>
    [Fact]
    public void EmptyTargets_DisableFails_ReportsFailure()
    {
        var recorder = new Recorder { DisableResult = WmiOperationResult.Fail("绑定残留") };
        var state = State(true, true, true, Query, CommandLine);

        var result = Reconcile(state, targetCount: 0, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Failed, result.Outcome);
        Assert.Contains("禁用订阅失败", result.Error);
        Assert.Contains("绑定残留", result.Error);
        Assert.Contains("filter=True", result.Error);
        // 移除路径不涉及快照恢复：结构化结局保持 NotAttempted。
        Assert.Equal(WmiSubscriptionRestoreOutcome.NotAttempted, result.RestoreOutcome);
    }

    /// <summary>查询失败的状态不允许被当成"未开启"而跳过核对（防御性兜底：不猜、不写）。</summary>
    [Fact]
    public void Unknown_FailsWithoutWriting()
    {
        var recorder = new Recorder();

        var result = Reconcile(WmiSubscriptionState.Failed("f", "c", "WMI 不可用"), targetCount: 1, recorder);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Failed, result.Outcome);
        Assert.Equal(0, recorder.EnableCalls);
        Assert.Equal(0, recorder.DisableCalls);
        Assert.Contains("WMI 不可用", result.Error);
    }

    private static WmiSubscriptionState State(
        bool filter,
        bool consumer,
        bool binding,
        string? query = null,
        string? commandLine = null) => new()
        {
            FilterName = "f",
            ConsumerName = "c",
            FilterExists = filter,
            ConsumerExists = consumer,
            BindingExists = binding,
            FilterQuery = query,
            ConsumerCommandLine = commandLine,
        };
}
