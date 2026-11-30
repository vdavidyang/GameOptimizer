using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 配置变更后的订阅核对协调器（RECON-01）：按变更分节选择核对对象 —— 反作弊列表只进反作弊订阅，
/// 游戏列表进游戏相关性 / 退出还原 / 启动激活三条订阅；一致零写入、漂移重建、空列表禁用、
/// 未开启不动、单条失败不阻断其余订阅、CFG-01 门禁拒绝时零写入。
/// </summary>
public sealed class SubscriptionReconciliationCoordinatorTests
{
    private static readonly OptimizerSettings Settings = new()
    {
        Games =
        [
            new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
    };

    /// <summary>按（筛选器, 消费者）保存状态的假管理器：四条订阅互不串扰，可按名字注入查询失败。</summary>
    private sealed class FakeWmiManager : IWmiSubscriptionManager
    {
        private readonly Dictionary<(string Filter, string Consumer), WmiSubscriptionState> _states = [];

        public HashSet<string> InspectErrorNames { get; } = [];

        public string? InspectError { get; set; } = "注入的查询失败";

        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];

        public List<(string Filter, string Consumer)> RemoveCalls { get; } = [];

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            if (InspectError is not null && InspectErrorNames.Contains(filterName))
            {
                return WmiSubscriptionState.Failed(filterName, consumerName, InspectError);
            }

            return _states.TryGetValue((filterName, consumerName), out var state)
                ? state
                : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls.Add(request);
            _states[(request.FilterName, request.ConsumerName)] = new WmiSubscriptionState
            {
                FilterName = request.FilterName,
                ConsumerName = request.ConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = request.Query,
                ConsumerCommandLine = request.ConsumerCommandLineTemplate,
            };
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            _states.Remove((filterName, consumerName));
            return WmiOperationResult.Ok;
        }

        /// <summary>布置一条"三要素齐全但查询 / 命令行已过期"的订阅：核对必须发现漂移并重建。</summary>
        public void SeedComplete(string filterName, string consumerName) =>
            _states[(filterName, consumerName)] = new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = "stale query",
                ConsumerCommandLine = "stale command",
            };

        public void SeedExact(string filterName, string consumerName, string query, string commandLine) =>
            _states[(filterName, consumerName)] = new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = query,
                ConsumerCommandLine = commandLine,
            };
    }

    private static SubscriptionReconciliationCoordinator CreateCoordinator(FakeWmiManager wmi) => new(
        new AntiCheatSubscriptionRefresher(wmi),
        new GameAffinitySubscriptionRefresher(wmi),
        new GameExitSubscriptionRefresher(wmi),
        new GameLaunchSubscriptionRefresher(wmi),
        new WorkerInstallation(@"C:\App\Worker\GameOptimizer.Worker.exe"));

    private static (string Filter, string Consumer)[] GameSubscriptionNames =>
    [
        (KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
        (KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
        (KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
    ];

    [Fact]
    public void GamesSection_ReconcilesExactlyTheThreeGameSubscriptions()
    {
        var wmi = new FakeWmiManager();
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        wmi.SeedComplete(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(Settings, SettingsChangeSections.Games);

        // 三条游戏相关订阅各重建一次，反作弊订阅完全不被触碰（连查询都没有）。
        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Items.Count);
        Assert.All(result.Items, item => Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, item.Result.Outcome));
        Assert.Equal(
            [WmiSubscriptionKind.GameAffinity, WmiSubscriptionKind.GameExit, WmiSubscriptionKind.GameLaunch],
            result.Items.Select(item => item.Kind));
        Assert.Equal(
            [KnownIdentifiers.WorkerCommandOptimizeGameAffinity, KnownIdentifiers.WorkerCommandRestorePowerPlan, KnownIdentifiers.WorkerCommandActivatePowerPlan],
            wmi.CreateCalls.Select(call => call.ConsumerCommandLineTemplate.Split(' ')[^1]));
        Assert.Equal(3, wmi.CreateCalls.Count);
        Assert.DoesNotContain(wmi.CreateCalls, call => call.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.All(wmi.CreateCalls, call => Assert.Contains("game1.exe", call.Query));
        Assert.True(result.ChangedSystem);
    }

    [Fact]
    public void AntiCheatSection_ReconcilesOnlyTheAntiCheatSubscription()
    {
        var wmi = new FakeWmiManager();
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        wmi.SeedComplete(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(Settings, SettingsChangeSections.AntiCheat);

        var item = Assert.Single(result.Items);
        Assert.Equal(WmiSubscriptionKind.AntiCheat, item.Kind);
        Assert.Equal(SubscriptionReconciliationCoordinator.AntiCheatSubject, item.Subject);
        Assert.Equal(WmiSubscriptionRefreshOutcome.Rebuilt, item.Result.Outcome);
        var create = Assert.Single(wmi.CreateCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, create.FilterName);
        Assert.Contains("sguard.exe", create.Query);
    }

    [Fact]
    public void BothSections_ReconcileAllFourSubscriptionsOnceEach()
    {
        var wmi = new FakeWmiManager();
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        wmi.SeedComplete(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(
            Settings, SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);

        Assert.Equal(4, result.Items.Count);
        Assert.Equal(4, wmi.CreateCalls.Count);
        Assert.True(wmi.CreateCalls.All(call =>
            call.FilterName == KnownIdentifiers.AntiCheatWmiFilterName
            || call.FilterName == KnownIdentifiers.GameAffinityWmiFilterName
            || call.FilterName == KnownIdentifiers.GameExitWmiFilterName
            || call.FilterName == KnownIdentifiers.GameLaunchWmiFilterName));
    }

    [Fact]
    public void NoneSection_ProducesNoItemsAndNoWmiAccess()
    {
        var wmi = new FakeWmiManager();

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(Settings, SettingsChangeSections.None);

        Assert.Empty(result.Items);
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Empty(wmi.CreateCalls);
    }

    [Fact]
    public void ConsistentContent_IsZeroWriteForEachReconciledSubscription()
    {
        var wmi = new FakeWmiManager();
        var coordinator = CreateCoordinator(wmi);
        // 先按当前配置重建一遍（三要素与当前配置一致），再核对一次：必须零写入。
        coordinator.ReconcileAfterSettingsChange(
            Settings, SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);
        wmi.CreateCalls.Clear();

        var result = coordinator.ReconcileAfterSettingsChange(
            Settings, SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);

        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.All(result.Items, item => Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, item.Result.Outcome));
        Assert.Empty(wmi.CreateCalls);
        Assert.Empty(wmi.RemoveCalls);
    }

    [Fact]
    public void DisabledSubscriptions_AreOnlyInspectedNeverWritten()
    {
        var wmi = new FakeWmiManager();

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(
            Settings, SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);

        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.All(result.Items, item => Assert.Equal(WmiSubscriptionRefreshOutcome.Unchanged, item.Result.Outcome));
        Assert.Empty(wmi.CreateCalls);
        Assert.Empty(wmi.RemoveCalls);
    }

    [Fact]
    public void EmptyGamesList_DisablesTheEnabledGameSubscriptions()
    {
        var wmi = new FakeWmiManager();
        var coordinator = CreateCoordinator(wmi);
        // 核对不负责开启：先用漂移内容触发重建，让三条游戏订阅处于"已开启"状态。
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        coordinator.ReconcileAfterSettingsChange(Settings, SettingsChangeSections.Games);
        wmi.RemoveCalls.Clear();

        var result = coordinator.ReconcileAfterSettingsChange(
            new OptimizerSettings(), SettingsChangeSections.Games);

        // 空游戏列表：三条已开启的游戏订阅全部禁用；反作弊订阅不在本次分节内，不受影响。
        Assert.True(result.Succeeded);
        Assert.True(result.ChangedSystem);
        Assert.All(result.Items, item => Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, item.Result.Outcome));
        Assert.Equal(3, wmi.RemoveCalls.Count);
        Assert.Equal(GameSubscriptionNames, wmi.RemoveCalls);
        Assert.DoesNotContain(
            (KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
            wmi.RemoveCalls);
        Assert.Contains("已禁用", string.Join("；", result.ChangedNotes()));
    }

    /// <summary>
    /// CFG-05：合法的空配置（显式空数组 → Outcome Ok）不被门禁拒绝 —— 三条游戏订阅按空列表禁用，
    /// 而不是保持监控已删除条目的陈旧 WQL。
    /// </summary>
    [Fact]
    public void EmptyButValidConfigurationLoad_DisablesGameSubscriptionsInsteadOfGating()
    {
        var wmi = new FakeWmiManager();
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        var load = new SettingsLoadResult
        {
            Settings = new OptimizerSettings(),
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
        };

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(load, SettingsChangeSections.Games);

        Assert.Null(result.GateError);
        Assert.True(result.Succeeded);
        Assert.All(result.Items, item => Assert.Equal(WmiSubscriptionRefreshOutcome.Disabled, item.Result.Outcome));
        Assert.Equal(GameSubscriptionNames, wmi.RemoveCalls);
        Assert.Empty(wmi.CreateCalls);
    }

    [Fact]
    public void SingleSubscriptionFailure_DoesNotBlockTheOthersAndIsReportedPerItem()
    {
        var wmi = new FakeWmiManager();
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        // 只让游戏退出还原订阅查询失败：其余两条仍完成重建，失败逐项携带。
        wmi.InspectErrorNames.Add(KnownIdentifiers.GameExitWmiFilterName);

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(Settings, SettingsChangeSections.Games);

        Assert.False(result.Succeeded);
        Assert.True(result.ChangedSystem);
        var failed = Assert.Single(result.Items, item => !item.Result.Succeeded);
        Assert.Equal(WmiSubscriptionKind.GameExit, failed.Kind);
        Assert.Equal(SubscriptionReconciliationCoordinator.GameExitSubject, failed.Subject);
        Assert.Contains("注入的查询失败", failed.Result.Error);
        var rebuilt = result.Items.Where(item => item.Result.Outcome == WmiSubscriptionRefreshOutcome.Rebuilt).ToList();
        Assert.Equal(
            [WmiSubscriptionKind.GameAffinity, WmiSubscriptionKind.GameLaunch],
            rebuilt.Select(item => item.Kind));
        Assert.Equal(2, wmi.CreateCalls.Count);
        var note = Assert.Single(result.FailureNotes());
        Assert.Contains("下次启动会再次核对", note);
        Assert.Contains("游戏退出还原订阅未完成按新列表的核对", note);
    }

    [Fact]
    public void CorruptConfig_IsRejectedByTheCfG01GateWithoutAnyWmiAccess()
    {
        var wmi = new FakeWmiManager();
        var load = new SettingsLoadResult
        {
            Settings = new OptimizerSettings(),
            Outcome = SettingsLoadOutcome.Corrupt,
            FallbackReason = "配置文件损坏",
        };

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(
            load, SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);

        // CFG-01：损坏配置不得驱动订阅重写（内置默认不是本机基线）——零查询、零写入、明确失败。
        Assert.False(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Empty(result.Items);
        Assert.NotNull(result.GateError);
        Assert.Contains("配置不可作为系统写入依据", result.GateError);
        Assert.Equal(["配置不可作为系统写入依据（配置损坏：配置文件损坏），订阅保持原样（下次启动会再次核对）"], result.FailureNotes());
        Assert.Empty(wmi.CreateCalls);
        Assert.Empty(wmi.RemoveCalls);
    }

    [Fact]
    public void MissingConfig_IsAValidBaselineAndReconcilesNormally()
    {
        var wmi = new FakeWmiManager();
        var load = new SettingsLoadResult
        {
            Settings = Settings,
            Outcome = SettingsLoadOutcome.Missing,
        };

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(load, SettingsChangeSections.Games);

        // Missing = 内置列表就是本机唯一基线：允许作为系统写入依据（CFG-01）。
        Assert.True(result.Succeeded);
        Assert.False(result.ChangedSystem);
        Assert.Equal(3, result.Items.Count);
        Assert.Empty(wmi.CreateCalls);
    }

    [Fact]
    public void LoadDrivenReconciliation_UsesTheLoadedListsAndReportsPerItem()
    {
        var wmi = new FakeWmiManager();
        foreach (var (filter, consumer) in GameSubscriptionNames)
        {
            wmi.SeedComplete(filter, consumer);
        }

        var load = new SettingsLoadResult { Settings = Settings };

        var result = CreateCoordinator(wmi).ReconcileAfterSettingsChange(load, SettingsChangeSections.Games);

        Assert.True(result.Succeeded);
        Assert.Equal(3, wmi.CreateCalls.Count);
        Assert.Contains("game1.exe", Assert.Single(wmi.CreateCalls, c => c.FilterName == KnownIdentifiers.GameAffinityWmiFilterName).Query);
    }
}
