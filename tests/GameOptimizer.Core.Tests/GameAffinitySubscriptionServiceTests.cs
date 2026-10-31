using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>游戏相关性 WMI 订阅用例（P3-3，P4 接入 Worker 回调）：查询由游戏列表动态生成，filter/consumer 用固定命名。</summary>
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

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    [Fact]
    public void Enable_BuildsQueryFromGameList_WithFixedNamesAndWorkerCallback()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable(Games, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.GameAffinityWmiFilterName, manager.LastRequest!.FilterName);
        Assert.Equal(KnownIdentifiers.GameAffinityWmiConsumerName, manager.LastRequest.ConsumerName);
        Assert.Contains("TargetInstance.Name = 'game1.exe'", manager.LastRequest.Query);
        // WQL 转义同样适用于游戏列表（含单引号的进程名）。
        Assert.Contains("TargetInstance.Name = 'it''s game2.exe'", manager.LastRequest.Query);
        Assert.Contains(
            "\"C:\\Program Files\\GameOptimizer\\Worker\\GameOptimizer.Worker.exe\"",
            manager.LastRequest.ConsumerCommandLineTemplate);
        Assert.EndsWith(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, manager.LastRequest.ConsumerCommandLineTemplate, StringComparison.Ordinal);
        Assert.Equal(@"C:\Program Files\GameOptimizer\Worker", manager.LastRequest.WorkingDirectory);
    }

    /// <summary>手编 games.json 的进程名缺 .exe 后缀时补齐，避免 WQL 匹配不到任何进程。</summary>
    [Fact]
    public void Enable_ProcessNameMissingExeSuffix_Normalized()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);
        var games = new[] { new GameDefinition { Name = "游戏", Process = "game", Cpu = CpuPriority.High, Io = IoPriority.High } };

        var result = service.Enable(games, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Contains("TargetInstance.Name = 'game.exe'", manager.LastRequest!.Query);
    }

    /// <summary>
    /// WMI-02：空列表不能生成合法 WQL，也不该留下监控空集合的订阅 —— 返回结构化的"应禁用"结局，
    /// 且不写系统（调用方据此禁用而不是谎报已开启）。
    /// </summary>
    [Fact]
    public void Enable_EmptyGameList_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable([], Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.True(result.RequiresDisable);
        Assert.False(result.Succeeded);
        Assert.Contains("游戏列表为空", result.Message);
        Assert.Null(manager.LastRequest);
    }

    /// <summary>SEC-05：列表非空但全部是受保护进程 / 路径形态进程名时，不得生成监控它们的 WQL。</summary>
    [Fact]
    public void Enable_OnlyProtectedTargets_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable([
            new GameDefinition { Name = "注入的登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "路径形态", Process = @"C:\Games\evil.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ], Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.Contains("没有可监控的目标", result.Message);
        Assert.Contains("lsass.exe", result.Message);
        Assert.Null(manager.LastRequest);
    }

    /// <summary>SEC-05：手工编辑 games.json 留下的受保护条目在运行时生成查询前被过滤（纵深防御）。</summary>
    [Fact]
    public void BuildExpectedQuery_FiltersProtectedTargets()
    {
        var query = GameAffinitySubscriptionService.BuildExpectedQuery([
            new GameDefinition { Name = "安全游戏", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "注入的登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ]);

        Assert.Contains("TargetInstance.Name = 'game1.exe'", query);
        Assert.DoesNotContain("lsass", query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildExpectedQuery_OnlyProtectedTargets_ReturnsEmpty()
    {
        var query = GameAffinitySubscriptionService.BuildExpectedQuery([
            new GameDefinition { Name = "注入", Process = "winlogon.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ]);

        Assert.Equal(string.Empty, query);
    }

    [Fact]
    public void Enable_ManagerFailure_Propagates()
    {
        var manager = new FakeManager
        {
            OnCreate = _ => WmiOperationResult.Fail("创建绑定失败", WmiSubscriptionRestoreOutcome.Restored),
        };
        var service = new GameAffinitySubscriptionService(manager);

        var result = service.Enable(Games, Callback());

        Assert.False(result.Succeeded);
        Assert.Equal("创建绑定失败", result.Error);
        // WMI-04：两条订阅服务都透传结构化恢复结局。
        Assert.Equal(WmiSubscriptionRestoreOutcome.Restored, result.RestoreOutcome);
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
