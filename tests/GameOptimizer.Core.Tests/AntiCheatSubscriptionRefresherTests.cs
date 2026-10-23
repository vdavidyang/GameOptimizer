using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 反作弊订阅与当前配置核对用例（P6 升级迁移；MIG-01 定案核对语义 + WMI-02 定案完整度分派）：
/// 一致时只读跳过，WQL / 回调命令行漂移才重建，结构不完整先补齐，列表为空时禁用订阅，
/// 未开启时不动，查询失败如实报告 —— 语义与相关性订阅核对对称。
/// </summary>
public sealed class AntiCheatSubscriptionRefresherTests
{
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionState InspectResult { get; set; } = new()
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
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

    private static readonly AntiCheatDefinition[] Targets =
    [
        new() { Name = "TX反作弊-SGuard", Process = "SGuard64", Priority = AntiCheatPriority.Idle },
    ];

    /// <summary>与 WmiQueryBuilder 输出格式逐字节一致的期望查询（锁定比对基准，防格式漂移）。</summary>
    private const string ExpectedQuery =
        "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
        + "WHERE TargetInstance ISA 'Win32_Process'\n"
        + "AND (TargetInstance.Name = 'SGuard64.exe')";

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(@"C:\App\Worker\GameOptimizer.Worker.exe", KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

    [Fact]
    public void RefreshIfEnabled_SubscriptionComplete_RebuildsFromCurrentTargets()
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, manager.LastRequest!.FilterName);
        Assert.Contains("SGuard64.exe", manager.LastRequest.Query);
        Assert.Equal(Callback().CommandLine, manager.LastRequest.ConsumerCommandLineTemplate);
    }

    [Fact]
    public void RefreshIfEnabled_SubscriptionConsistent_SkipsCreate()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
    }

    [Fact]
    public void RefreshIfEnabled_QueryDiverged_Rebuilds()
    {
        // 模拟安装期安全门迁移：订阅已指向 Worker，但查询仍基于旧（内置默认）列表 ——
        // App 启动核对应按导入后的最终配置重建（MIG-01 收敛路径）。
        var manager = new FakeManager { InspectResult = CompleteState("OLD-DEFAULT-QUERY", Callback().CommandLine) };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Equal(ExpectedQuery, manager.LastRequest!.Query);
    }

    [Fact]
    public void RefreshIfEnabled_CommandLineDiverged_Rebuilds()
    {
        // 查询一致但回调命令行指向旧 Worker 位置 → 仍需重建，避免回调断链。
        var manager = new FakeManager
        {
            InspectResult = CompleteState(ExpectedQuery, "\"C:\\Old\\Worker.exe\" optimize-anticheat"),
        };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
    }

    /// <summary>WMI-02：partial 过去直接返回 Ok、永不修复；现在必须补齐并报告缺失项。</summary>
    [Fact]
    public void RefreshIfEnabled_PartialSubscription_RepairsAndReports()
    {
        var manager = new FakeManager
        {
            InspectResult = new WmiSubscriptionState
            {
                FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = false,
            },
        };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Repaired, result.Outcome);
        Assert.Equal(1, manager.CreateCalls);
        Assert.Contains("结构不完整", result.Message);
        Assert.Contains("binding=False", result.Message);
    }

    [Fact]
    public void RefreshIfEnabled_SubscriptionAbsent_NoModification()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Empty(manager.RemoveCalls);
    }

    /// <summary>WMI-02：目标列表为空时订阅不应继续监控已删除的条目 —— 禁用并报告。</summary>
    [Fact]
    public void RefreshIfEnabled_EmptyTargetList_DisablesExistingSubscription()
    {
        var manager = new FakeManager { InspectResult = CompleteState(ExpectedQuery, Callback().CommandLine) };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, result.Outcome);
        Assert.True(result.ChangedSystem);
        Assert.Equal(0, manager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)],
            manager.RemoveCalls);
        Assert.Contains("已禁用", result.Message);
    }

    [Fact]
    public void RefreshIfEnabled_EmptyTargetListAndNoSubscription_WritesNothing()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled([], Callback());

        Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, result.Outcome);
        Assert.Empty(manager.RemoveCalls);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_InspectionFails_ReportsFailureWithoutCreate()
    {
        var manager = new FakeManager
        {
            InspectResult = WmiSubscriptionState.Failed(
                KnownIdentifiers.AntiCheatWmiFilterName,
                KnownIdentifiers.AntiCheatWmiConsumerName,
                "WMI 连接失败"),
        };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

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
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.False(result.Succeeded);
        Assert.Contains("重建失败", result.Error);
        Assert.Contains("创建绑定失败", result.Error);
    }

    // ---------- CFG-01：配置不可用时不得按内置默认重建订阅 ----------

    /// <summary>
    /// 文件存在但读不到 / 损坏：连订阅状态都不必查，不写任何 WMI 对象，并如实失败
    /// （按内置默认列表重建会把用户已删除的条目重新监控起来）。
    /// </summary>
    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(SettingsLoadOutcome.Transient, "配置读取失败")]
    public void RefreshIfEnabled_UnavailableSettings_FailsWithoutTouchingWmi(SettingsLoadOutcome outcome, string outcomeText)
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new AntiCheatSubscriptionRefresher(manager);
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
        var service = new AntiCheatSubscriptionRefresher(manager);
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
        Assert.Contains("SGuard", manager.LastRequest!.Query);
    }

    private static WmiSubscriptionState CompleteState(string? query = null, string? commandLine = null) => new()
    {
        FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
        ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };
}
