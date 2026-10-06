using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 反作弊订阅与当前配置核对用例（P6 升级迁移；MIG-01 定案核对语义）：
/// 一致时只读跳过，WQL / 回调命令行漂移才重建，未开启时不动，查询失败如实报告 ——
/// 语义与相关性订阅核对对称。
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
        public WmiSubscriptionRequest? LastRequest { get; private set; }
        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;

        public WmiSubscriptionState Inspect(string filterName, string consumerName) => InspectResult;

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls++;
            LastRequest = request;
            return OnCreate(request);
        }

        public WmiOperationResult Remove(string filterName, string consumerName) => WmiOperationResult.Ok;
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

        Assert.True(result.Succeeded, result.Error);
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

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(0, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_QueryDiverged_Rebuilds()
    {
        // 模拟安装期安全门迁移：订阅已指向 Worker，但查询仍基于旧（内置默认）列表 ——
        // App 启动核对应按导入后的最终配置重建（MIG-01 收敛路径）。
        var manager = new FakeManager { InspectResult = CompleteState("OLD-DEFAULT-QUERY", Callback().CommandLine) };
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.True(result.Succeeded, result.Error);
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

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(1, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_SubscriptionAbsent_NoModification()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Targets, Callback());

        Assert.True(result.Succeeded, result.Error);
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
        Assert.Equal("创建绑定失败", result.Error);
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
