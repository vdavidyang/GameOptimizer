using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏相关性订阅与当前配置核对用例（P5；MIG-01 定案核对语义 + WMI-02 定案完整度分派）：
/// 一致时只读跳过，WQL / 回调命令行漂移才重建，结构不完整先补齐，游戏列表为空时禁用订阅，
/// 未开启时不动，查询失败如实报告。
/// </summary>
public sealed class GameAffinitySubscriptionRefresherTests
{
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionState InspectResult { get; set; } = new()
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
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

    /// <summary>与 WmiQueryBuilder 输出格式逐字节一致的期望查询（锁定比对基准，防格式漂移）。</summary>
    private const string ExpectedQuery =
        "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
        + "WHERE TargetInstance ISA 'Win32_Process'\n"
        + "AND (TargetInstance.Name = 'game1.exe')";

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(@"C:\App\Worker\GameOptimizer.Worker.exe", KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    // ---------- 一致 / 漂移 ----------

    [Fact]
    public void RefreshIfEnabled_SubscriptionConsistent_IsZeroWrite()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.False(result.ChangedSystem);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_QueryDiverged_Rebuilds()
    {
        // 模拟安装期安全门迁移：订阅已指向 Worker，但查询仍基于旧（内置默认）列表 ——
        // App 启动核对应按导入后的最终配置重建（MIG-01 收敛路径）。
        var manager = new FakeManager { InspectResult = CompleteState("OLD-DEFAULT-QUERY", Callback().CommandLine) };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
        Assert.Contains("已按当前配置重建", result.Message);
    }

    [Fact]
    public void RefreshIfEnabled_CommandLineDiverged_Rebuilds()
    {
        // 查询一致但回调命令行指向旧 Worker 位置 → 仍需重建，避免回调断链。
        var manager = new FakeManager
        {
            InspectResult = CompleteState(ExpectedQuery, "\"C:\\Old\\Worker.exe\" optimize-game-affinity"),
        };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
    }

    // ---------- WMI-02：结构不完整不再被当成"未开启" ----------

    /// <summary>partial（只剩 filter）过去直接返回 Ok、永不修复；现在必须按当前配置补齐并报告缺失项。</summary>
    [Fact]
    public void RefreshIfEnabled_PartialSubscription_RepairsAndReports()
    {
        var manager = new FakeManager
        {
            InspectResult = new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                FilterExists = true,
                FilterQuery = ExpectedQuery,
            },
        };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Repaired, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
        Assert.Contains("结构不完整", result.Message);
        Assert.Contains("consumer=False", result.Message);
    }

    [Fact]
    public void RefreshIfEnabled_AbsentSubscription_NoModification()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
    }

    // ---------- WMI-02：目标列表为空 → 禁用订阅（不留陈旧 WQL） ----------

    /// <summary>删除最后一个游戏后订阅仍有对象：必须禁用，而不是"查询与配置不同但重建失败"地继续监控已删条目。</summary>
    [Fact]
    public void RefreshIfEnabled_EmptyGameList_DisablesExistingSubscription()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)],
            manager.RemoveCalls);
        Assert.Contains("列表为空", result.Message);
        Assert.Contains("已禁用", result.Message);
    }

    /// <summary>partial 残留 + 空列表同样要收敛：残留对象不能靠"残缺所以跳过"留下来。</summary>
    [Fact]
    public void RefreshIfEnabled_EmptyGameListWithPartialSubscription_Disables()
    {
        var manager = new FakeManager
        {
            InspectResult = new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                ConsumerExists = true,
            },
        };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.Single(manager.RemoveCalls);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_EmptyGameListAndNoSubscription_WritesNothing()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionRefresher(manager);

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
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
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
                KnownIdentifiers.GameAffinityWmiFilterName,
                KnownIdentifiers.GameAffinityWmiConsumerName,
                "WMI 连接失败"),
        };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains("WMI 连接失败", result.Error);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_RebuildFails_Propagates()
    {
        var manager = new FakeManager { InspectResult = CompleteState(), OnCreate = _ => WmiOperationResult.Fail("创建绑定失败") };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains("重建失败", result.Error);
        Assert.Contains("创建绑定失败", result.Error);
    }

    // ---------- CFG-01：配置不可用时不得按内置默认重建订阅 ----------

    /// <summary>
    /// 文件存在但读不到 / 损坏：连订阅状态都不必查，不写任何 WMI 对象，并如实失败
    /// （按内置默认列表重建会把用户已删除的游戏重新监控起来）。
    /// </summary>
    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(SettingsLoadOutcome.Transient, "配置读取失败")]
    public void RefreshIfEnabled_UnavailableSettings_FailsWithoutTouchingWmi(SettingsLoadOutcome outcome, string outcomeText)
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new GameAffinitySubscriptionRefresher(manager);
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

    /// <summary>文件不存在时内置默认是合法基线：核对照旧执行（既有 MIG-01 收敛语义保持）。</summary>
    [Fact]
    public void RefreshIfEnabled_MissingSettingsFile_StillReconciles()
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new GameAffinitySubscriptionRefresher(manager);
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
        Assert.Contains("League of Legends.exe", manager.LastRequest!.Query);
    }

    // ---------- FEAT-21：Foreign 订阅"只报告"策略（策略位只门 Foreign 分支） ----------

    /// <summary>FEAT-21 策略端口内存假件：开关回填与读取计数（每次核对恰好读一次）。</summary>
    private sealed class FakeForeignPolicy : IWmiForeignSubscriptionPreferences
    {
        public bool ReportForeignOnly { get; set; }

        public int ReadCalls { get; private set; }

        public bool GetReportForeignOnly()
        {
            ReadCalls++;
            return ReportForeignOnly;
        }

        public void SaveReportForeignOnly(bool reportForeignOnly) => ReportForeignOnly = reportForeignOnly;
    }

    /// <summary>策略开启：Foreign 判定折算为结构化报告跳过 —— 零写入、不是失败、明示关闭后收敛路径。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOn_ForeignIsReportedWithoutRebuild()
    {
        var manager = new FakeManager { InspectResult = CompleteState("OLD-QUERY", Callback().CommandLine) };
        var policy = new FakeForeignPolicy { ReportForeignOnly = true };
        var service = new GameAffinitySubscriptionRefresher(manager, null, policy);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.ForeignReported, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
        Assert.Contains("只报告", result.Message);
        Assert.Contains("保留原样未重建", result.Message);
        Assert.Contains("关闭该开关后下次核对", result.Message);
        Assert.Equal(1, policy.ReadCalls);
    }

    /// <summary>策略关闭（默认）：Foreign 仍按当前配置重建 —— 冻结口径逐字节一致。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOff_ForeignStillRebuilds()
    {
        var manager = new FakeManager { InspectResult = CompleteState("OLD-QUERY", Callback().CommandLine) };
        var service = new GameAffinitySubscriptionRefresher(manager, null, new FakeForeignPolicy { ReportForeignOnly = false });

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Contains("已按当前配置重建", result.Message);
    }

    /// <summary>策略位只门 Foreign：Partial 补齐不被策略拦下（链路完整性优先于观察偏好）。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOn_PartialStillRepairs()
    {
        var manager = new FakeManager
        {
            InspectResult = new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                FilterExists = true,
                FilterQuery = ExpectedQuery,
            },
        };
        var service = new GameAffinitySubscriptionRefresher(manager, null, new FakeForeignPolicy { ReportForeignOnly = true });

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Repaired, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(1, manager.CreateCalls);
    }

    /// <summary>策略位只门 Foreign：空列表禁用不被策略拦下（空列表拼不出合法查询，订阅不应存在）。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOn_EmptyTargetsStillDisables()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new GameAffinitySubscriptionRefresher(manager, null, new FakeForeignPolicy { ReportForeignOnly = true });

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.Single(manager.RemoveCalls);
        Assert.Equal(0, manager.CreateCalls);
    }

    /// <summary>策略开启不改变一致 / 未开启的零写入口径。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOn_CompleteAndAbsentStayUnchanged()
    {
        var policy = new FakeForeignPolicy { ReportForeignOnly = true };

        var completeManager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var completeResult = new GameAffinitySubscriptionRefresher(completeManager, null, policy)
            .RefreshIfEnabled(Games, Callback());
        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, completeResult.Outcome);
        Assert.Equal(0, completeManager.CreateCalls);

        var absentManager = new FakeManager();
        var absentResult = new GameAffinitySubscriptionRefresher(absentManager, null, policy)
            .RefreshIfEnabled(Games, Callback());
        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, absentResult.Outcome);
        Assert.Equal(0, absentManager.CreateCalls);
    }

    /// <summary>CFG-01 门禁优先于策略位：配置不可作为写入依据时连订阅状态都不查，策略读取不发生。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOn_Cfg01GateStillWins()
    {
        var manager = new FakeManager { InspectResult = CompleteState("OLD-QUERY", Callback().CommandLine) };
        var policy = new FakeForeignPolicy { ReportForeignOnly = true };
        var service = new GameAffinitySubscriptionRefresher(manager, null, policy);
        var load = new SettingsLoadResult
        {
            Settings = DefaultSettings.Create(),
            Source = SettingsSource.Defaults,
            Outcome = SettingsLoadOutcome.Corrupt,
            FallbackReason = "注入的读取失败",
        };

        var result = service.RefreshIfEnabled(load, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains("配置不可作为系统写入依据", result.Error);
        Assert.Equal(0, manager.InspectCalls);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Equal(0, policy.ReadCalls);
    }

    /// <summary>显式旁路（FEAT-05 手工修复的传参形态）：策略开启时 respectForeignPolicy=false 仍按当前配置重建。</summary>
    [Fact]
    public void RefreshIfEnabled_ForeignPolicyOn_ExplicitBypassStillRebuilds()
    {
        var manager = new FakeManager { InspectResult = CompleteState("OLD-QUERY", Callback().CommandLine) };
        var service = new GameAffinitySubscriptionRefresher(manager, null, new FakeForeignPolicy { ReportForeignOnly = true });

        var result = service.RefreshIfEnabled(Games, Callback(), respectForeignPolicy: false);

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
    }

    private static WmiSubscriptionState CompleteState(string? query = null, string? commandLine = null) => new()
    {
        FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
        ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };
}
