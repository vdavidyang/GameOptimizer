using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 旧 PowerShell 订阅 → Worker 订阅迁移用例（P4）：
/// 先验证 Worker、同名替换、失败按快照恢复、残余精确清理、终验无旧脚本引用。
/// </summary>
public sealed class WmiLegacySubscriptionMigratorTests
{
    private const string LegacyCommandLine =
        "PowerShell -ExecutionPolicy Bypass -WindowStyle Hidden -File \"C:\\Scripts\\SetAntiCheatOptimizer.ps1\" -Silent";

    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public Dictionary<(string Filter, string Consumer), WmiSubscriptionState> States { get; } = new();
        public List<WmiSubscriptionRequest> CreatedRequests { get; } = new();
        public List<string> RemovedConsumers { get; } = new();
        public Func<WmiSubscriptionRequest, WmiOperationResult> OnCreate { get; set; } = _ => WmiOperationResult.Ok;

        /// <summary>MIG-03：可注入检查阶段的契约外异常（逐项隔离矩阵）。</summary>
        public Func<string, string, WmiSubscriptionState>? OnInspect { get; set; }

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            OnInspect is not null
                ? OnInspect(filterName, consumerName)
                : States.TryGetValue((filterName, consumerName), out var state)
                    ? state
                    : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreatedRequests.Add(request);
            return OnCreate(request);
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemovedConsumers.Add(consumerName);
            States.Remove((filterName, consumerName));
            return WmiOperationResult.Ok;
        }
    }

    private sealed class FakeFinder : ILegacyWmiSubscriptionFinder
    {
        /// <summary>按调用次序返回的扫描结果（迁移流程至少扫描两次：清理 + 终验）。</summary>
        public Queue<IReadOnlyList<LegacyWmiSubscriptionInfo>> Results { get; } = new();

        public int CallCount { get; private set; }

        public IReadOnlyList<LegacyWmiSubscriptionInfo> FindReferencing(string scriptFileName)
        {
            CallCount++;
            return Results.Count > 0 ? Results.Dequeue() : [];
        }
    }

    private sealed class FakeRemover : ILegacyWmiSubscriptionRemover
    {
        public List<LegacyWmiSubscriptionInfo> Removed { get; } = new();
        public Func<LegacyWmiSubscriptionInfo, WmiOperationResult> OnRemove { get; set; } = _ => WmiOperationResult.Ok;

        public WmiOperationResult Remove(LegacyWmiSubscriptionInfo subscription)
        {
            Removed.Add(subscription);
            return OnRemove(subscription);
        }
    }

    private sealed class FakeSettingsStore(SettingsLoadOutcome outcome = SettingsLoadOutcome.Ok, OptimizerSettings? settings = null)
        : IGameSettingsStore
    {
        /// <summary>默认配置：两条列表各有一条目标（MIG-03 空列表矩阵显式传入空列表）。</summary>
        public static OptimizerSettings DefaultSettings { get; } = new()
        {
            Games = [new GameDefinition { Name = "游戏", Process = "game.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [new AntiCheatDefinition { Name = "SGuard", Process = "SGuard", Priority = AntiCheatPriority.Idle }],
        };

        public SettingsLoadResult Load() => new()
        {
            Settings = settings ?? DefaultSettings,
            Source = outcome == SettingsLoadOutcome.Ok ? SettingsSource.File : SettingsSource.Defaults,
            Outcome = outcome,
            FallbackReason = outcome == SettingsLoadOutcome.Ok ? null : "games.json 解析失败：注入的损坏内容",
        };

        public SettingsSaveResult Save(OptimizerSettings settings) => SettingsSaveResult.Ok;

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => Save(settings);
    }

    private static WmiSubscriptionState CompleteState(string? commandLine, string? query = "OLD-QUERY") => new()
    {
        FilterName = "f",
        ConsumerName = "c",
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };

    private static WorkerInstallation CreateWorkerFile()
    {
        var path = Path.Combine(Path.GetTempPath(), $"go-p4-worker-{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, "worker");
        return new WorkerInstallation(path);
    }

    private static (WmiLegacySubscriptionMigrator Migrator, FakeManager Manager, FakeFinder Finder, FakeRemover Remover)
        CreateMigrator(SettingsLoadOutcome outcome = SettingsLoadOutcome.Ok, OptimizerSettings? settings = null)
    {
        var manager = new FakeManager();
        var finder = new FakeFinder();
        var remover = new FakeRemover();
        var migrator = new WmiLegacySubscriptionMigrator(manager, finder, remover, new FakeSettingsStore(outcome, settings));
        return (migrator, manager, finder, remover);
    }

    [Fact]
    public void Migrate_WorkerMissing_FailsWithoutAnyChange()
    {
        var (migrator, manager, finder, remover) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine);

        var result = migrator.Migrate(new WorkerInstallation(@"C:\nonexistent\GameOptimizer.Worker.exe"));

        Assert.False(result.Succeeded);
        Assert.Contains("未做任何修改，旧订阅保留", result.Error);
        Assert.Empty(manager.CreatedRequests);
        Assert.Empty(manager.RemovedConsumers);
        Assert.Empty(remover.Removed);
        Assert.Equal(0, finder.CallCount);
    }

    [Fact]
    public void Migrate_NothingPresent_SucceedsWithoutCreate()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.All(result.Items, i => Assert.Equal(WmiMigrationOutcome.NotPresent, i.Outcome));
            Assert.Empty(manager.CreatedRequests);
            Assert.Equal(0, result.StraysRemoved);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_LegacyStableSubscriptions_ReplacedWithWorkerCallbacks()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-GAME-QUERY");
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.All(result.Items, i => Assert.Equal(WmiMigrationOutcome.Migrated, i.Outcome));
            Assert.Equal(2, manager.CreatedRequests.Count);

            var antiCheat = manager.CreatedRequests[0];
            Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, antiCheat.FilterName);
            Assert.Contains("TargetInstance.Name = 'SGuard.exe'", antiCheat.Query);
            Assert.Contains($"\"{worker.ExePath}\"", antiCheat.ConsumerCommandLineTemplate);
            Assert.EndsWith(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, antiCheat.ConsumerCommandLineTemplate, StringComparison.Ordinal);
            Assert.Equal(Path.GetDirectoryName(worker.ExePath), antiCheat.WorkingDirectory);

            var game = manager.CreatedRequests[1];
            Assert.Equal(KnownIdentifiers.GameAffinityWmiFilterName, game.FilterName);
            Assert.Contains("TargetInstance.Name = 'game.exe'", game.Query);
            Assert.EndsWith(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, game.ConsumerCommandLineTemplate, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>
    /// CFG-01：配置存在但读不到 / 损坏时不得用内置默认列表重建订阅 —— 那会把用户已删除的条目
    /// 重新监控起来；旧订阅保留（旧链路仍可用）并如实失败。
    /// </summary>
    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt)]
    [InlineData(SettingsLoadOutcome.Transient)]
    public void Migrate_SettingsUnavailable_KeepsLegacySubscriptionAndReportsFailure(SettingsLoadOutcome outcome)
    {
        var (migrator, manager, finder, remover) = CreateMigrator(outcome);
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine);
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.Empty(manager.CreatedRequests);
            Assert.Empty(remover.Removed);
            var item = Assert.Single(result.Items, i => i.Kind == "反作弊自动优化");
            Assert.Equal(WmiMigrationOutcome.Failed, item.Outcome);
            Assert.Contains("配置不可作为系统写入依据", item.Detail);
            Assert.Contains("旧订阅保留", item.Detail);
            // 另一条订阅不存在：不需要配置参与，保持 NotPresent 而不是连带失败。
            Assert.Equal(WmiMigrationOutcome.NotPresent, Assert.Single(result.Items, i => i.Kind == "游戏CPU相关性").Outcome);
            Assert.Contains(result.Notes, note => note.Contains("不会用内置默认列表重建订阅"));
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_AlreadyCurrent_SkipsCreate()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        var worker = CreateWorkerFile();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState($"\"{worker.ExePath}\" optimize-anticheat");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState($"\"{worker.ExePath}\" optimize-game-affinity");
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.All(result.Items, i => Assert.Equal(WmiMigrationOutcome.AlreadyCurrent, i.Outcome));
            Assert.Empty(manager.CreatedRequests);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_ForeignCommandLine_LeavesSubscriptionUntouched()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState("some-other-tool.exe --watch");
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(WmiMigrationOutcome.ForeignCommandLine, result.Items[0].Outcome);
            Assert.Empty(manager.CreatedRequests);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_PartialLegacy_MigratesOnlyLegacyKind()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        var worker = CreateWorkerFile();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState($"\"{worker.ExePath}\" optimize-game-affinity");
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(WmiMigrationOutcome.Migrated, result.Items[0].Outcome);
            Assert.Equal(WmiMigrationOutcome.AlreadyCurrent, result.Items[1].Outcome);
            _ = Assert.Single(manager.CreatedRequests);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_CreateFails_ReportsRestoreOutcomeWithoutRebuildingAgain()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        var worker = CreateWorkerFile();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState($"\"{worker.ExePath}\" optimize-game-affinity");

        // 订阅事务（WMI-01）在创建失败时已按快照恢复旧订阅，并把结论写进自己的错误文本；
        // 迁移用例只透传该结论，不再自行重建旧订阅（重复的删除 + 重建会二次打断刚恢复的订阅）。
        manager.OnCreate = _ => WmiOperationResult.Fail("创建消费者失败；旧订阅已按快照恢复");
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.Equal(WmiMigrationOutcome.Failed, result.Items[0].Outcome);
            Assert.Contains("旧订阅已按快照恢复", result.Items[0].Detail);
            // 只有一次创建调用（反作弊新订阅），没有额外的恢复重建。
            var created = Assert.Single(manager.CreatedRequests);
            Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, created.FilterName);
            // 失败不影响另一条订阅继续迁移。
            Assert.Equal(WmiMigrationOutcome.AlreadyCurrent, result.Items[1].Outcome);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_StrayLegacySubscription_RemovedPrecisely()
    {
        var (migrator, manager, finder, remover) = CreateMigrator();
        var stray = new LegacyWmiSubscriptionInfo(
            "SomeOldCopy",
            LegacyCommandLine,
            [new LegacyWmiFilterInfo("SomeOldFilter", "SELECT * FROM __InstanceCreationEvent")]);
        finder.Results.Enqueue([stray]); // 清理扫描
        finder.Results.Enqueue([]);      // 终验扫描
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(1, result.StraysRemoved);
            Assert.Single(remover.Removed);
            Assert.Equal("SomeOldCopy", remover.Removed[0].ConsumerName);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_ResidualRemainsAfterCleanup_Fails()
    {
        var (migrator, manager, finder, remover) = CreateMigrator();
        var stray = new LegacyWmiSubscriptionInfo("StuckCopy", LegacyCommandLine, []);
        finder.Results.Enqueue([stray]);
        finder.Results.Enqueue([stray]); // 终验仍发现 → 失败
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.Contains("仍残留指向旧脚本的订阅：StuckCopy", result.Error);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    private static LegacyWmiSubscriptionInfo StableLegacy(string filterName, string consumerName) =>
        new(consumerName, LegacyCommandLine, [new LegacyWmiFilterInfo(filterName, "SELECT * FROM __InstanceCreationEvent")]);

    /// <summary>
    /// MIG-02：配置读不到（CFG-01）使两条稳定命名订阅都未能重建时，精确清理不得按脚本引用
    /// 一刀切删掉这两条仍可用的旧订阅 —— 应只清散落副本（此处为 0），稳定对原样保留并如实失败。
    /// </summary>
    [Fact]
    public void Migrate_SettingsUnavailable_PreservesStableLegacyPairsAndRemovesNoStray()
    {
        var (migrator, manager, finder, remover) = CreateMigrator(SettingsLoadOutcome.Corrupt);
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-GAME-QUERY");
        var antiCheat = StableLegacy(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var game = StableLegacy(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        finder.Results.Enqueue([antiCheat, game]); // 清理扫描
        finder.Results.Enqueue([antiCheat, game]); // 终验：稳定对仍在 → 如实失败
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.All(result.Items.Take(2), i => Assert.Equal(WmiMigrationOutcome.Failed, i.Outcome));
            Assert.Empty(remover.Removed);
            Assert.Equal(0, result.StraysRemoved);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>
    /// MIG-02：创建失败且订阅事务已按快照恢复旧订阅时，清理同样不得把刚恢复的稳定命名对删掉。
    /// </summary>
    [Fact]
    public void Migrate_CreateFails_PreservesStableLegacyPairsFromSnapshotRestore()
    {
        var (migrator, manager, finder, remover) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-GAME-QUERY");
        manager.OnCreate = _ => WmiOperationResult.Fail("创建消费者失败；旧订阅已按快照恢复");
        var antiCheat = StableLegacy(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var game = StableLegacy(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        finder.Results.Enqueue([antiCheat, game]);
        finder.Results.Enqueue([antiCheat, game]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            var items = result.Items.Take(2).ToList();
            Assert.All(items, i => Assert.Equal(WmiMigrationOutcome.Failed, i.Outcome));
            Assert.All(items, i => Assert.Contains("旧订阅已按快照恢复", i.Detail));
            Assert.Empty(remover.Removed);
            Assert.Equal(0, result.StraysRemoved);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>
    /// MIG-02：迁移成功时两条稳定命名订阅已指向 Worker，非稳定命名的散落副本仍按脚本引用精确清理。
    /// </summary>
    [Fact]
    public void Migrate_Succeeds_CleansOnlyNonStableStrays()
    {
        var (migrator, manager, finder, remover) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-GAME-QUERY");
        var stray = new LegacyWmiSubscriptionInfo(
            "SomeOldCopy", LegacyCommandLine, [new LegacyWmiFilterInfo("SomeOldFilter", "SELECT * FROM __InstanceCreationEvent")]);
        finder.Results.Enqueue([stray]);
        finder.Results.Enqueue([]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.All(result.Items, i => Assert.Equal(WmiMigrationOutcome.Migrated, i.Outcome));
            Assert.All(manager.CreatedRequests, r => Assert.Contains($"\"{worker.ExePath}\"", r.ConsumerCommandLineTemplate));
            Assert.Equal(1, result.StraysRemoved);
            Assert.Equal("SomeOldCopy", Assert.Single(remover.Removed).ConsumerName);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>
    /// MIG-02：一条稳定命名订阅迁移失败、另一条已就绪时，只清非稳定命名的散落副本；
    /// 失败的稳定命名对保留（终验因此如实报告残留并失败）。
    /// </summary>
    [Fact]
    public void Migrate_OneStableFailed_RemovesOnlyNonStableStray()
    {
        var (migrator, manager, finder, remover) = CreateMigrator();
        var worker = CreateWorkerFile();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState($"\"{worker.ExePath}\" optimize-game-affinity");
        manager.OnCreate = _ => WmiOperationResult.Fail("创建消费者失败；旧订阅已按快照恢复");
        var antiCheat = StableLegacy(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var stray = new LegacyWmiSubscriptionInfo(
            "SomeOldCopy", LegacyCommandLine, [new LegacyWmiFilterInfo("SomeOldFilter", "SELECT * FROM __InstanceCreationEvent")]);
        finder.Results.Enqueue([antiCheat, stray]);
        finder.Results.Enqueue([antiCheat]);
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.Equal(WmiMigrationOutcome.Failed, result.Items[0].Outcome);
            Assert.Equal(WmiMigrationOutcome.AlreadyCurrent, result.Items[1].Outcome);
            Assert.Equal(1, result.StraysRemoved);
            Assert.Equal("SomeOldCopy", Assert.Single(remover.Removed).ConsumerName);
            Assert.Contains("反作弊自动优化", result.Error);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    [Fact]
    public void Migrate_StatusQueryFails_ReportsWithoutChanges()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            WmiSubscriptionState.Failed(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, "WMI 不可用");
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.Contains("订阅状态查询失败", result.Items[0].Detail);
            Assert.Empty(manager.CreatedRequests);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>MIG-03：单条订阅的检查阶段契约外异常折算为该条 Failed，另一条继续处理，整次迁移不崩溃。</summary>
    [Fact]
    public void Migrate_KindThrows_FoldsToFailedAndContinuesWithOtherKind()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        manager.OnInspect = (filter, consumer) => filter == KnownIdentifiers.GameAffinityWmiFilterName
            ? throw new InvalidOperationException("注入的检查异常")
            : new WmiSubscriptionState { FilterName = filter, ConsumerName = consumer };
        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            // 前一条不受影响，继续完成（此处为不存在订阅）。
            Assert.Equal(WmiMigrationOutcome.NotPresent,
                Assert.Single(result.Items, i => i.Kind == "反作弊自动优化").Outcome);
            var game = Assert.Single(result.Items, i => i.Kind == "游戏CPU相关性");
            Assert.Equal(WmiMigrationOutcome.Failed, game.Outcome);
            Assert.Contains("迁移步骤未处理异常", game.Detail);
            Assert.Contains("InvalidOperationException", game.Detail);
            Assert.Contains("游戏CPU相关性", result.Error);
            Assert.Empty(manager.CreatedRequests);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>
    /// MIG-03：目标列表为空时不再拼空查询（会抛 ArgumentException 让整次迁移崩溃）——
    /// 该条结构化跳过，旧订阅按 WMI-02 由散落清理移除；另一条正常迁移。
    /// </summary>
    [Fact]
    public void Migrate_EmptyTargetKind_SkipsRebuildAndRemovesLegacyPair()
    {
        var settings = new OptimizerSettings
        {
            Games = [],
            AntiCheat = FakeSettingsStore.DefaultSettings.AntiCheat,
        };
        var (migrator, manager, finder, remover) = CreateMigrator(settings: settings);
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-GAME-QUERY");
        var game = StableLegacy(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        finder.Results.Enqueue([game]); // 清理扫描：空目标的那条旧订阅被移除
        finder.Results.Enqueue([]);     // 终验：无旧脚本引用
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.Equal(WmiMigrationOutcome.Migrated,
                Assert.Single(result.Items, i => i.Kind == "反作弊自动优化").Outcome);
            var skipped = Assert.Single(result.Items, i => i.Kind == "游戏CPU相关性");
            Assert.Equal(WmiMigrationOutcome.SkippedEmptyTargets, skipped.Outcome);
            Assert.Contains("目标列表为空", skipped.Detail);
            Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, Assert.Single(manager.CreatedRequests).FilterName);
            Assert.Equal(KnownIdentifiers.GameAffinityWmiConsumerName, Assert.Single(remover.Removed).ConsumerName);
            Assert.Equal(1, result.StraysRemoved);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>MIG-03 矩阵：空列表 × 订阅状态（不存在 / 已指向 Worker）都结构化返回且零重建。</summary>
    [Theory]
    [InlineData(false)] // 订阅不存在
    [InlineData(true)]  // 订阅已指向 Worker
    public void Migrate_EmptyTargets_StructuredForNonLegacySubscriptionStates(bool workerSubscription)
    {
        var settings = new OptimizerSettings { Games = [], AntiCheat = [] };
        var (migrator, manager, finder, remover) = CreateMigrator(settings: settings);
        var worker = CreateWorkerFile();
        if (workerSubscription)
        {
            manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
                CompleteState($"\"{worker.ExePath}\" optimize-anticheat");
            manager.States[(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)] =
                CompleteState($"\"{worker.ExePath}\" optimize-game-affinity");
        }

        finder.Results.Enqueue([]);
        finder.Results.Enqueue([]);
        try
        {
            var result = migrator.Migrate(worker);

            Assert.True(result.Succeeded, result.Error);
            Assert.All(result.Items, i => Assert.Equal(
                workerSubscription ? WmiMigrationOutcome.AlreadyCurrent : WmiMigrationOutcome.NotPresent,
                i.Outcome));
            Assert.Empty(manager.CreatedRequests);
            Assert.Empty(remover.Removed);
            Assert.Equal(0, result.StraysRemoved);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }

    /// <summary>MIG-03：失败条目与终验残留同时存在时，Error 同时包含两类原因（不再丢弃残留）。</summary>
    [Fact]
    public void Migrate_FailuresAndResidual_BothReportedInError()
    {
        var (migrator, manager, finder, _) = CreateMigrator();
        manager.States[(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)] =
            CompleteState(LegacyCommandLine, "OLD-AC-QUERY");
        manager.OnCreate = _ => WmiOperationResult.Fail("创建消费者失败；旧订阅已按快照恢复");
        var antiCheat = StableLegacy(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        finder.Results.Enqueue([]);          // 清理扫描：无散落副本
        finder.Results.Enqueue([antiCheat]); // 终验：失败的稳定对仍在
        var worker = CreateWorkerFile();
        try
        {
            var result = migrator.Migrate(worker);

            Assert.False(result.Succeeded);
            Assert.Contains("反作弊自动优化", result.Error);
            Assert.Contains("旧订阅已按快照恢复", result.Error);
            Assert.Contains("仍残留指向旧脚本的订阅", result.Error);
        }
        finally
        {
            File.Delete(worker.ExePath);
        }
    }
}
