using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>游戏相关性 WMI 订阅用例（P3-3）：查询由游戏列表动态生成，filter/consumer 用固定命名。</summary>
public sealed class GameAffinitySubscriptionServiceTests
{
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionRequest? LastRequest { get; set; }
        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;

        public int RemoveCalls { get; private set; }

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            new() { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            LastRequest = request;
            return OnCreate(request);
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls++;
            Assert.Equal(KnownIdentifiers.GameAffinityWmiFilterName, filterName);
            Assert.Equal(KnownIdentifiers.GameAffinityWmiConsumerName, consumerName);
            return WmiOperationResult.Ok;
        }
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        new() { Name = "游戏二", Process = "it's game2.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
    ];

    [Fact]
    public void Enable_BuildsQueryFromGameList_WithFixedNames()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable(Games, "Worker.exe optimize-game-affinity");

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.GameAffinityWmiFilterName, manager.LastRequest!.FilterName);
        Assert.Equal(KnownIdentifiers.GameAffinityWmiConsumerName, manager.LastRequest.ConsumerName);
        Assert.Equal("Worker.exe optimize-game-affinity", manager.LastRequest.ConsumerCommandLineTemplate);
        Assert.Contains("TargetInstance.Name = 'game1.exe'", manager.LastRequest.Query);
        // WQL 转义同样适用于游戏列表（含单引号的进程名）。
        Assert.Contains("TargetInstance.Name = 'it''s game2.exe'", manager.LastRequest.Query);
    }

    [Fact]
    public void Enable_EmptyGameList_FailsWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable([], "Worker.exe optimize-game-affinity");

        Assert.False(result.Succeeded);
        Assert.Null(manager.LastRequest);
    }

    [Fact]
    public void Enable_ManagerFailure_Propagates()
    {
        var manager = new FakeManager { OnCreate = _ => WmiOperationResult.Fail("创建绑定失败") };
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable(Games, "cmd");

        Assert.False(result.Succeeded);
        Assert.Equal("创建绑定失败", result.Error);
    }

    [Fact]
    public void Disable_RemovesFixedNamedSubscription()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Disable();

        Assert.True(result.Succeeded);
        Assert.Equal(1, manager.RemoveCalls);
    }
}
