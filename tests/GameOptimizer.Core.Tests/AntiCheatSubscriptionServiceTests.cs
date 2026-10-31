using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>反作弊 WMI 订阅用例（P4）：WQL 由反作弊配置生成（补 .exe），filter/consumer 固定命名，回调指向 Worker。</summary>
public sealed class AntiCheatSubscriptionServiceTests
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
            Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, filterName);
            Assert.Equal(KnownIdentifiers.AntiCheatWmiConsumerName, consumerName);
            return WmiOperationResult.Ok;
        }
    }

    private static readonly AntiCheatDefinition[] Targets =
    [
        new() { Name = "SGuard", Process = "SGuard", Priority = AntiCheatPriority.Idle },
        new() { Name = "SGuard64", Process = "SGuard64.exe", Priority = AntiCheatPriority.Idle },
    ];

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(
            @"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe",
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

    [Fact]
    public void Enable_BuildsQueryWithExeSuffix_WithFixedNamesAndWorkerCallback()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionService(manager);

        var result = service.Enable(Targets, Callback());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, manager.LastRequest!.FilterName);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiConsumerName, manager.LastRequest.ConsumerName);
        // 配置中的 "SGuard" 无 .exe 后缀，生成 WQL 时补齐（Win32_Process.Name 含 .exe）。
        Assert.Contains("TargetInstance.Name = 'SGuard.exe'", manager.LastRequest.Query);
        Assert.Contains("TargetInstance.Name = 'SGuard64.exe'", manager.LastRequest.Query);
        Assert.Contains(
            "\"C:\\Program Files\\GameOptimizer\\Worker\\GameOptimizer.Worker.exe\"",
            manager.LastRequest.ConsumerCommandLineTemplate);
        Assert.EndsWith(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, manager.LastRequest.ConsumerCommandLineTemplate, StringComparison.Ordinal);
        Assert.Equal(@"C:\Program Files\GameOptimizer\Worker", manager.LastRequest.WorkingDirectory);
    }

    /// <summary>WMI-02：空列表返回结构化的"应禁用"结局，且不写系统。</summary>
    [Fact]
    public void Enable_EmptyTargetList_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionService(manager);

        var result = service.Enable([], Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.True(result.RequiresDisable);
        Assert.False(result.Succeeded);
        Assert.Contains("反作弊进程列表为空", result.Message);
        Assert.Null(manager.LastRequest);
    }

    [Fact]
    public void Enable_ManagerFailure_Propagates()
    {
        var manager = new FakeManager
        {
            OnCreate = _ => WmiOperationResult.Fail(
                "创建绑定失败；旧订阅恢复失败（需人工处理）",
                WmiSubscriptionRestoreOutcome.RestoreFailed),
        };
        var service = new AntiCheatSubscriptionService(manager);

        var result = service.Enable(Targets, Callback());

        Assert.False(result.Succeeded);
        Assert.Equal("创建绑定失败；旧订阅恢复失败（需人工处理）", result.Error);
        // WMI-04：结构化恢复结局随结果透传，消费方不必解析中文。
        Assert.Equal(WmiSubscriptionRestoreOutcome.RestoreFailed, result.RestoreOutcome);
    }

    [Theory]
    [InlineData(WmiSubscriptionRestoreOutcome.NotAttempted)]
    [InlineData(WmiSubscriptionRestoreOutcome.Restored)]
    [InlineData(WmiSubscriptionRestoreOutcome.RestoreFailed)]
    [InlineData(WmiSubscriptionRestoreOutcome.VerifyMismatch)]
    public void Enable_ManagerFailure_PropagatesRestoreOutcome(WmiSubscriptionRestoreOutcome outcome)
    {
        var manager = new FakeManager { OnCreate = _ => WmiOperationResult.Fail("创建订阅失败", outcome) };
        var service = new AntiCheatSubscriptionService(manager);

        var result = service.Enable(Targets, Callback());

        Assert.False(result.Succeeded);
        Assert.Equal(outcome, result.RestoreOutcome);
    }

    [Fact]
    public void Disable_RemovesFixedNamedSubscription()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionService(manager);

        var result = service.Disable();

        Assert.True(result.Succeeded);
        Assert.Equal(1, manager.RemoveCalls);
    }

    /// <summary>SEC-05：列表非空但全部是受保护进程 / 路径形态进程名时，不得生成监控它们的 WQL。</summary>
    [Fact]
    public void Enable_OnlyProtectedTargets_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new AntiCheatSubscriptionService(manager);

        var result = service.Enable([
            new AntiCheatDefinition { Name = "注入的登录进程", Process = "lsass.exe", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "路径形态", Process = @"C:\Games\evil.exe", Priority = AntiCheatPriority.Idle },
        ], Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.True(result.RequiresDisable);
        Assert.False(result.Succeeded);
        Assert.Contains("没有可监控的目标", result.Message);
        Assert.Contains("lsass.exe", result.Message);
        Assert.Contains(@"C:\Games\evil.exe", result.Message);
        Assert.Null(manager.LastRequest);
    }

    /// <summary>SEC-05：手工编辑 games.json 留下的受保护条目在运行时生成查询前被过滤（纵深防御）。</summary>
    [Fact]
    public void BuildExpectedQuery_FiltersProtectedTargets()
    {
        var query = AntiCheatSubscriptionService.BuildExpectedQuery([
            new AntiCheatDefinition { Name = "安全反作弊", Process = "SGuard64", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "注入的登录进程", Process = "lsass.exe", Priority = AntiCheatPriority.Idle },
        ]);

        Assert.Contains("TargetInstance.Name = 'SGuard64.exe'", query);
        Assert.DoesNotContain("lsass", query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void BuildExpectedQuery_OnlyProtectedTargets_ReturnsEmpty()
    {
        var query = AntiCheatSubscriptionService.BuildExpectedQuery([
            new AntiCheatDefinition { Name = "注入", Process = "csrss.exe", Priority = AntiCheatPriority.Idle },
        ]);

        Assert.Equal(string.Empty, query);
    }
}
