using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>状态用例编排测试：用假检查器验证分节隔离、汇总逻辑，不触碰系统。</summary>
public sealed class OptimizerStatusServiceTests
{
    private sealed class FakeWmiInspector(Func<string, string, WmiSubscriptionState> impl) : IWmiSubscriptionInspector
    {
        public WmiSubscriptionState Inspect(string filterName, string consumerName) => impl(filterName, consumerName);
    }

    private sealed class FakePowerPlanInspector(Func<PowerPlanStatus> impl) : IPowerPlanInspector
    {
        public PowerPlanStatus GetStatus() => impl();
    }

    private sealed class FakePriorityInspector(Func<string, GamePriorityStatus> impl) : IProcessPriorityInspector
    {
        public GamePriorityStatus GetPriorityState(string processName) => impl(processName);
    }

    private sealed class FixedStore(
        OptimizerSettings settings,
        SettingsSource source = SettingsSource.File,
        SettingsLoadOutcome outcome = SettingsLoadOutcome.Ok) : IGameSettingsStore
    {
        public SettingsLoadResult Load() => new() { Settings = settings, Source = source, Outcome = outcome };

        public SettingsSaveResult Save(OptimizerSettings newSettings) => SettingsSaveResult.Ok;
    }

    private static readonly OptimizerSettings TestSettings = new()
    {
        Games =
        [
            new GameDefinition { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Low },
        ],
        AntiCheat = [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.Idle }],
    };

    [Fact]
    public void GetStatus_CompleteSubscriptions_ReportedOn()
    {
        WmiSubscriptionState Complete(string f, string c) => new()
        {
            FilterName = f,
            ConsumerName = c,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        };

        var service = new OptimizerStatusService(
            new FakeWmiInspector(Complete),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = true, Guid = "0b7ba5e7-0000-0000-0000-000000000000", IsActive = true }),
            new FakePriorityInspector(p => new GamePriorityStatus { Process = p, On = true }),
            new FixedStore(TestSettings));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.True(status.AntiCheatWmi.IsComplete);
        Assert.True(status.GameAffinityWmi.IsComplete);
        Assert.True(status.PowerPlan.Exists);
        Assert.True(status.PowerPlan.IsActive);
        Assert.Equal(2, status.GameListCount);
        Assert.Empty(status.GamePriorities); // 未请求时不做逐游戏查询
    }

    [Fact]
    public void GetStatus_PartialFailure_IsolatesSections()
    {
        static WmiSubscriptionState Throwing(string f, string c) => throw new InvalidOperationException("WMI 爆炸");

        var service = new OptimizerStatusService(
            new FakeWmiInspector(Throwing),
            new FakePowerPlanInspector(() => throw new InvalidOperationException("powercfg 失败")),
            new FakePriorityInspector(p => new GamePriorityStatus { Process = p, On = false }),
            new FixedStore(TestSettings));

        var status = service.GetStatus(new StatusRequest { IncludeGamePriorities = true });

        Assert.False(status.AntiCheatWmi.QuerySucceeded);
        Assert.Contains("WMI", status.AntiCheatWmi.Error);
        Assert.False(status.GameAffinityWmi.QuerySucceeded);
        Assert.False(status.PowerPlan.QuerySucceeded);
        // 其余分节不受影响
        Assert.Equal(2, status.GameListCount);
        Assert.Equal(2, status.GamePriorities.Count);
        Assert.All(status.GamePriorities, p => Assert.False(p.On));
    }

    /// <summary>订阅三要素只缺 binding 时不算已开启（P1 完整组合语义）。</summary>
    [Fact]
    public void GetStatus_MissingBinding_NotComplete()
    {
        WmiSubscriptionState NoBinding(string f, string c) => new()
        {
            FilterName = f,
            ConsumerName = c,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = false,
        };

        var service = new OptimizerStatusService(
            new FakeWmiInspector(NoBinding),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(_ => new GamePriorityStatus { Process = "?", On = false }),
            new FixedStore(TestSettings));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.False(status.AntiCheatWmi.IsComplete);
        Assert.False(status.GameAffinityWmi.IsComplete);
    }

    [Fact]
    public void GetStatus_GamePriorities_MatchedPerProcess()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(p => p == "game1.exe"
                ? new GamePriorityStatus { Process = p, On = true }
                : new GamePriorityStatus { Process = p, On = false }),
            new FixedStore(TestSettings));

        var status = service.GetStatus(new StatusRequest { IncludeGamePriorities = true });

        Assert.True(status.GamePriorities.Single(p => p.Process == "game1.exe").On);
        Assert.False(status.GamePriorities.Single(p => p.Process == "game2.exe").On);
    }

    [Fact]
    public void GetStatus_SettingsFallback_ReasonSurfaced()
    {
        var service = new OptimizerStatusService(
            new FakeWmiInspector((f, c) => new WmiSubscriptionState { FilterName = f, ConsumerName = c }),
            new FakePowerPlanInspector(() => new PowerPlanStatus { Exists = false }),
            new FakePriorityInspector(_ => new GamePriorityStatus { Process = "?", On = false }),
            new FixedStore(DefaultSettings.Create(), SettingsSource.Defaults, SettingsLoadOutcome.Missing));

        var status = service.GetStatus(StatusRequest.Default);

        Assert.Equal(SettingsSource.Defaults, status.SettingsSource);
        // CFG-01：状态页需要加载结局才能区分"文件不存在"与"配置不可读"。
        Assert.Equal(SettingsLoadOutcome.Missing, status.SettingsOutcome);
        // FixedStore 不带 reason；JsonGameSettingsStore 的回退原因在存储测试中覆盖
        Assert.Equal(12, status.GameListCount);
        Assert.Equal(12, status.Games.Count);
    }
}
