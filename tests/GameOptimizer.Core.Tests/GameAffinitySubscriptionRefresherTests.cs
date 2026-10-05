using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>游戏列表变更后刷新相关性订阅用例（P5）：开启时幂等重建，未开启时不动，查询失败如实报告。</summary>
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
        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;

        public WmiSubscriptionState Inspect(string filterName, string consumerName) => InspectResult;

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls++;
            return OnCreate(request);
        }

        public WmiOperationResult Remove(string filterName, string consumerName) => WmiOperationResult.Ok;
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
    ];

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(@"C:\App\Worker\GameOptimizer.Worker.exe", KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    [Fact]
    public void RefreshIfEnabled_SubscriptionComplete_RebuildsWithNewGames()
    {
        var manager = new FakeManager { InspectResult = CompleteState() };
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(1, manager.CreateCalls);
    }

    [Fact]
    public void RefreshIfEnabled_SubscriptionAbsent_NoModification()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionRefresher(manager);

        var result = service.RefreshIfEnabled(Games, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(0, manager.CreateCalls);
    }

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
        Assert.Equal("创建绑定失败", result.Error);
    }

    private static WmiSubscriptionState CompleteState() => new()
    {
        FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
        ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
    };
}
