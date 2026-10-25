using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏退出还原订阅与当前配置核对用例（FEAT-08；复用 WMI-01 事务替换与 WMI-02 完整度分派）：
/// 一致时只读跳过，WQL / 回调命令行漂移才重建，结构不完整先补齐，游戏列表为空时禁用，
/// 未开启时不动，查询失败如实报告；默认关因此"未开启"是常态。
/// </summary>
public sealed class GameExitSubscriptionRefresherTests
{
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionState InspectResult { get; set; } = new()
        {
            FilterName = KnownIdentifiers.GameExitWmiFilterName,
            ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
        };

        public int CreateCalls { get; private set; }
        public int InspectCalls { get; private set; }
        public List<(string FilterName, string ConsumerName)> RemoveCalls { get; } = [];
        public WmiSubscriptionRequest? LastRequest { get; private set; }
        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;
        public Func<WmiOperationResult> OnRemove { get; set; } = () => WmiOperationResult.Ok;

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            InspectCalls++;
            return InspectResult;
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls++;
            LastRequest = request;
            return OnCreate(request);
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            return OnRemove();
        }
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
    ];

    /// <summary>与 WmiQueryBuilder 输出格式逐字节一致的期望查询（退出事件 + 10 秒间隔）。</summary>
    private const string ExpectedQuery =
        "SELECT * FROM __InstanceDeletionEvent WITHIN 10\n"
        + "WHERE TargetInstance ISA 'Win32_Process'\n"
        + "AND (TargetInstance.Name = 'game1.exe')";

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(@"C:\App\Worker\GameOptimizer.Worker.exe", KnownIdentifiers.WorkerCommandRestorePowerPlan);

    // ---------- 一致 / 漂移 ----------

    [Fact]
    public void RefreshIfEnabled_SubscriptionConsistent_IsZeroWrite()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.False(result.ChangedSystem);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_QueryDiverged_Rebuilds()
    {
        var manager = new FakeManager { InspectResult = CompleteState("OLD-DEFAULT-QUERY", Callback().CommandLine) };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
        Assert.Contains("已按当前配置重建", result.Message);
    }

    /// <summary>创建事件查询与退出事件查询不能互相顶替：内容不一致必须重建。</summary>
    [Fact]
    public void RefreshIfEnabled_CreationEventQuery_RebuildsToDeletionEvent()
    {
        var creationQuery = WmiQueryBuilder.BuildProcessCreationQuery(["game1.exe"]);
        var manager = new FakeManager { InspectResult = CompleteState(creationQuery, Callback().CommandLine) };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
    }

    [Fact]
    public void RefreshIfEnabled_CommandLineDiverged_Rebuilds()
    {
        var manager = new FakeManager
        {
            InspectResult = CompleteState(ExpectedQuery, "\"C:\\Old\\Worker.exe\" restore-power-plan"),
        };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
    }

    // ---------- WMI-02：结构不完整 ----------

    [Fact]
    public void RefreshIfEnabled_PartialSubscription_RepairsAndReports()
    {
        var manager = new FakeManager
        {
            InspectResult = new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameExitWmiFilterName,
                ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
                FilterExists = true,
                FilterQuery = ExpectedQuery,
            },
        };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Repaired, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
        Assert.Contains("结构不完整", result.Message);
        Assert.Contains("consumer=False", result.Message);
    }

    /// <summary>默认关：不存在订阅时核对是只读空操作 —— 核对不负责开启。</summary>
    [Fact]
    public void RefreshIfEnabled_AbsentSubscription_NoModification()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
    }

    // ---------- WMI-02：目标列表为空 → 禁用订阅 ----------

    [Fact]
    public void RefreshIfEnabled_EmptyGameList_DisablesExistingSubscription()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName)],
            manager.RemoveCalls);
        Assert.Contains("列表为空", result.Message);
    }

    [Fact]
    public void RefreshIfEnabled_EmptyGameListWithPartialSubscription_Disables()
    {
        var manager = new FakeManager
        {
            InspectResult = new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameExitWmiFilterName,
                ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
                ConsumerExists = true,
            },
        };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.Single(manager.RemoveCalls);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_EmptyGameListAndNoSubscription_WritesNothing()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Empty(manager.RemoveCalls);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Contains("订阅未开启", result.Message);
    }

    [Fact]
    public void RefreshIfEnabled_EmptyGameListDisableFails_ReportsFailure()
    {
        var manager = new FakeManager
        {
            InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine),
            OnRemove = () => WmiOperationResult.Fail("绑定删除被拒绝"),
        };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Failed, result.Outcome);
        Assert.Contains("禁用订阅失败", result.Error);
        Assert.Contains("绑定删除被拒绝", result.Error);
    }

    // ---------- 查询失败 / 写入失败 ----------

    [Fact]
    public void RefreshIfEnabled_InspectionFails_ReportsFailureWithoutCreate()
    {
        var manager = new FakeManager
        {
            InspectResult = WmiSubscriptionState.Failed(
                KnownIdentifiers.GameExitWmiFilterName,
                KnownIdentifiers.GameExitWmiConsumerName,
                "WMI 连接失败"),
        };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains("WMI 连接失败", result.Error);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_RebuildFails_Propagates()
    {
        var manager = new FakeManager
        {
            InspectResult = CompleteState(),
            OnCreate = _ => WmiOperationResult.Fail("创建绑定失败"),
        };
        var service = new GameExitSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains("重建失败", result.Error);
        Assert.Contains("创建绑定失败", result.Error);
    }

    // ---------- CFG-01 ----------

    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(SettingsLoadOutcome.Transient, "配置读取失败")]
    public void RefreshIfEnabled_UnavailableSettings_FailsWithoutTouchingWmi(
        SettingsLoadOutcome outcome, string outcomeText)
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new GameExitSubscriptionRefresher(manager);
        var load = new SettingsLoadResult
        {
            Settings = DefaultSettings.Create(),
            Source = SettingsSource.Defaults,
            Outcome = outcome,
            FallbackReason = "注入的读取失败",
        };

        var result = service.RefreshIfEnabled(load, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains($"配置不可作为系统写入依据（{outcomeText}：注入的读取失败）", result.Error);
        Assert.Equal(0, manager.InspectCalls);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
    }

    [Fact]
    public void RefreshIfEnabled_MissingSettingsFile_StillReconciles()
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new GameExitSubscriptionRefresher(manager);
        var load = new SettingsLoadResult
        {
            Settings = DefaultSettings.Create(),
            Source = SettingsSource.Defaults,
            Outcome = SettingsLoadOutcome.Missing,
            FallbackReason = "games.json 不存在（已回退内置默认列表）",
        };

        var result = service.RefreshIfEnabled(load, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(1, manager.CreateCalls);
        Assert.StartsWith("SELECT * FROM __InstanceDeletionEvent", manager.LastRequest!.Query, StringComparison.Ordinal);
    }

    private static WmiSubscriptionState CompleteState(string? query = null, string? commandLine = null) => new()
    {
        FilterName = KnownIdentifiers.GameExitWmiFilterName,
        ConsumerName = KnownIdentifiers.GameExitWmiConsumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };
}
