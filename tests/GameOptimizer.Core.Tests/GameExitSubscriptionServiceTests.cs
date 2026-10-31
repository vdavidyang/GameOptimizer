using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 游戏退出还原订阅用例（FEAT-08）：WQL 取 <c>__InstanceDeletionEvent</c>（与创建事件同一套名称条件），
/// filter / consumer 固定命名，回调指向 Worker；空列表返回结构化的"应禁用"结局且不写系统。
/// </summary>
public sealed class GameExitSubscriptionServiceTests
{
    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionRequest? LastRequest { get; private set; }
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
            Assert.Equal(KnownIdentifiers.GameExitWmiFilterName, filterName);
            Assert.Equal(KnownIdentifiers.GameExitWmiConsumerName, consumerName);
            return WmiOperationResult.Ok;
        }
    }

    private static readonly GameDefinition[] Games =
    [
        new() { Name = "游戏一", Process = "game1.exe" },
        new() { Name = "游戏二", Process = "Game2" },
    ];

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandRestorePowerPlan);

    [Fact]
    public void BuildQuery_UsesDeletionEvent_WithNormalizedNames()
    {
        var query = GameExitSubscriptionService.BuildQuery(Games);

        Assert.StartsWith("SELECT * FROM __InstanceDeletionEvent WITHIN 10", query, StringComparison.Ordinal);
        Assert.Contains("TargetInstance.Name = 'game1.exe'", query);
        Assert.Contains("TargetInstance.Name = 'Game2.exe'", query);
        Assert.DoesNotContain("__InstanceCreationEvent", query, StringComparison.Ordinal);
    }

    [Fact]
    public void Enable_BuildsDeletionQueryWithFixedNamesAndWorkerCallback()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionService(manager);

        var result = service.Enable(Games, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.GameExitWmiFilterName, manager.LastRequest!.FilterName);
        Assert.Equal(KnownIdentifiers.GameExitWmiConsumerName, manager.LastRequest.ConsumerName);
        Assert.StartsWith("SELECT * FROM __InstanceDeletionEvent", manager.LastRequest.Query, StringComparison.Ordinal);
        Assert.Contains(
            "\"C:\\Program Files\\GameOptimizer\\Worker\\GameOptimizer.Worker.exe\"",
            manager.LastRequest.ConsumerCommandLineTemplate);
        Assert.EndsWith(KnownIdentifiers.WorkerCommandRestorePowerPlan,
            manager.LastRequest.ConsumerCommandLineTemplate, StringComparison.Ordinal);
        Assert.Equal(@"C:\Program Files\GameOptimizer\Worker", manager.LastRequest.WorkingDirectory);
    }

    /// <summary>WMI-02：空列表返回结构化的"应禁用"结局，且不写系统。</summary>
    [Fact]
    public void Enable_EmptyGameList_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionService(manager);

        var result = service.Enable([], Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.True(result.RequiresDisable);
        Assert.False(result.Succeeded);
        Assert.Contains("游戏列表为空", result.Message);
        Assert.Null(manager.LastRequest);
    }

    /// <summary>SEC-05：退出事件查询同样不得监控受保护进程 / 路径形态进程名。</summary>
    [Fact]
    public void Enable_OnlyProtectedTargets_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionService(manager);

        var result = service.Enable([
            new GameDefinition { Name = "注入的登录进程", Process = "lsass.exe" },
            new GameDefinition { Name = "路径形态", Process = @"C:\Games\evil.exe" },
        ], Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.Contains("没有可监控的目标", result.Message);
        Assert.Contains("lsass.exe", result.Message);
        Assert.Null(manager.LastRequest);
    }

    [Fact]
    public void BuildExpectedQuery_FiltersProtectedTargets()
    {
        var query = GameExitSubscriptionService.BuildExpectedQuery([
            new GameDefinition { Name = "安全游戏", Process = "game1.exe" },
            new GameDefinition { Name = "注入的登录进程", Process = "lsass.exe" },
        ]);

        Assert.StartsWith("SELECT * FROM __InstanceDeletionEvent", query, StringComparison.Ordinal);
        Assert.Contains("TargetInstance.Name = 'game1.exe'", query);
        Assert.DoesNotContain("lsass", query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildExpectedQuery_OnlyProtectedTargets_ReturnsEmpty()
    {
        var query = GameExitSubscriptionService.BuildExpectedQuery([
            new GameDefinition { Name = "注入", Process = "csrss.exe" },
        ]);

        Assert.Equal(string.Empty, query);
    }

    [Fact]
    public void Enable_ManagerFailure_PropagatesRestoreOutcome()
    {
        var manager = new FakeManager
        {
            OnCreate = _ => WmiOperationResult.Fail(
                "创建绑定失败；旧订阅恢复失败（需人工处理）",
                WmiSubscriptionRestoreOutcome.RestoreFailed),
        };
        var service = new GameExitSubscriptionService(manager);

        var result = service.Enable(Games, Callback());

        Assert.False(result.Succeeded);
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, result.RestoreOutcome);
    }

    [Fact]
    public void Disable_RemovesFixedNamedSubscription()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionService(manager);

        var result = service.Disable();

        Assert.True(result.Succeeded);
        Assert.Equal(1, manager.RemoveCalls);
    }
}
