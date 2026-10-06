using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 反作弊配置变更后刷新订阅用例（P6 升级迁移）：开启时以当前反作弊列表幂等重建，
/// 未开启时不动，查询失败如实报告 —— 语义与相关性订阅刷新对称。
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

    private static WmiSubscriptionState CompleteState() => new()
    {
        FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
        ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
    };
}
