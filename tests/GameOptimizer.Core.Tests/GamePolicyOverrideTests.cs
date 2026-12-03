using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 每游戏策略继承与覆盖（FEAT-19）：亲和性策略覆盖按"条目覆盖 → 全局默认"解析（默认路径逐字节一致、
/// 探针每次调用至多一次）；退出还原 / 启动激活订阅的 WQL 目标只含参与游戏（空集 = 应禁用，不生成永不触发的
/// WQL）；退出还原的"全部已退出"判定只等待参与游戏（被排除游戏不得永久阻塞还原）；配置旧文件读取零警告、
/// 缺省字段不写出、非法覆盖值整条无效、导出保留覆盖字段（不涉隐私）并剥离身份约束路径（FEAT-18）。
/// </summary>
public sealed class GamePolicyOverrideTests : IDisposable
{
    private const string WorkerExePath = @"C:\App\Worker\GameOptimizer.Worker.exe";
    private const string UserPlanGuid = "11111111-2222-3333-4444-555555555555";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));

    public GamePolicyOverrideTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // 已被清理：无害。
        }
    }

    // ---- 亲和性策略覆盖：解析矩阵 ----

    /// <summary>默认（继承全局 + 全局现行规则）与 FEAT-19 之前逐字节一致：清 bit 0，拓扑探针绝不被查询。</summary>
    [Fact]
    public void OptimizeRunningGames_InheritGlobalStandard_ClearsBit0WithoutTopologyQuery()
    {
        var controller = new FakeAffinityController();
        controller.AddProcess("game1", 200, affinity: 0xFF);
        var throwingHardware = new ThrowingHardware();
        var service = new GameAffinityService(
            controller, new FixedPolicyPreferences(AffinityPolicy.Standard), throwingHardware);

        var result = service.OptimizeRunningGames([Game("game1.exe")]);

        Assert.True(result.EnvironmentSupported);
        Assert.Equal(AffinityPolicy.Standard, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        Assert.Contains("affinity:200:254", controller.Log);
        Assert.Equal(0, throwingHardware.QueryCalls);
    }

    /// <summary>继承全局 + 全局混合策略：与 FEAT-15 行为一致（限至性能核交集，无回退说明）。</summary>
    [Fact]
    public void OptimizeRunningGames_InheritGlobalHybrid_RestrictsToPerformanceCoreIntersection()
    {
        var controller = new FakeAffinityController();
        controller.AddProcess("game1", 200, affinity: 0xF_FFFF);
        var service = new GameAffinityService(
            controller, new FixedPolicyPreferences(AffinityPolicy.HybridAware), new FixedHardware(HybridTopology()));

        var result = service.OptimizeRunningGames([Game("game1.exe")]);

        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        Assert.Contains("affinity:200:65535", controller.Log);
    }

    /// <summary>全局混合策略但条目覆盖为现行规则：该条目清 bit 0；继承全局的另一条目仍限至性能核；探针只查询一次。</summary>
    [Fact]
    public void OptimizeRunningGames_StandardOverrideOnGlobalHybrid_PerEntryResolution()
    {
        var controller = new FakeAffinityController();
        controller.AddProcess("gameStd", 201, affinity: 0xF_FFFF);
        controller.AddProcess("gameInh", 202, affinity: 0xF_FFFF);
        var hardware = new CountingHardware(HybridTopology());
        var service = new GameAffinityService(
            controller, new FixedPolicyPreferences(AffinityPolicy.HybridAware), hardware);

        var result = service.OptimizeRunningGames(
        [
            Game("gameStd.exe", GameAffinityPolicyOverride.Standard),
            Game("gameInh.exe"),
        ]);

        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        // 覆盖为现行规则的条目只清 bit 0；继承全局的条目限至性能核（0xFFFF）。
        Assert.Contains("affinity:201:1048574", controller.Log);
        Assert.Contains("affinity:202:65535", controller.Log);
        Assert.Equal(1, hardware.QueryCalls);
    }

    /// <summary>全局现行规则但条目覆盖为混合策略：该条目限至性能核；探针被查询一次（覆盖触发，默认路径不查询）。</summary>
    [Fact]
    public void OptimizeRunningGames_HybridOverrideOnGlobalStandard_RestrictsToPerformanceCore()
    {
        var controller = new FakeAffinityController();
        controller.AddProcess("game1", 200, affinity: 0xF_FFFF);
        var hardware = new CountingHardware(HybridTopology());
        var service = new GameAffinityService(
            controller, new FixedPolicyPreferences(AffinityPolicy.Standard), hardware);

        var result = service.OptimizeRunningGames([Game("game1.exe", GameAffinityPolicyOverride.HybridAware)]);

        Assert.Equal(AffinityPolicy.HybridAware, result.AppliedPolicy);
        Assert.Null(result.PolicyNote);
        Assert.Contains("affinity:200:65535", controller.Log);
        Assert.Equal(1, hardware.QueryCalls);
    }

    /// <summary>
    /// 多条目都覆盖混合策略但拓扑失败：全部回退清 bit 0；AppliedPolicy 聚合为 Standard；
    /// 单一探针只能有一种解析结局 → 回退说明为一条不带条目前缀的原文。
    /// </summary>
    [Fact]
    public void OptimizeRunningGames_HybridOverrideFallsBack_UniformNoteAndStandardAggregate()
    {
        var controller = new FakeAffinityController();
        controller.AddProcess("game1", 201, affinity: 0b11111111);
        controller.AddProcess("game2", 202, affinity: 0b11111111);
        var hardware = new CountingHardware(FailedTopology());
        var service = new GameAffinityService(
            controller, new FixedPolicyPreferences(AffinityPolicy.Standard), hardware);

        var result = service.OptimizeRunningGames(
        [
            Game("game1.exe", GameAffinityPolicyOverride.HybridAware),
            Game("game2.exe", GameAffinityPolicyOverride.HybridAware),
        ]);

        Assert.Equal(AffinityPolicy.Standard, result.AppliedPolicy);
        Assert.NotNull(result.PolicyNote);
        Assert.StartsWith("已请求混合架构感知策略，但", result.PolicyNote);
        Assert.EndsWith("，已回退现行冻结规则。", result.PolicyNote);
        Assert.DoesNotContain("game1：", result.PolicyNote);
        Assert.Contains("affinity:201:254", controller.Log);
        Assert.Contains("affinity:202:254", controller.Log);
        Assert.Equal(1, hardware.QueryCalls);
    }

    /// <summary>运行时优化覆盖全部游戏：被排除电源自动化的条目照常参与亲和性优化。</summary>
    [Fact]
    public void OptimizeRunningGames_PowerPlanExcludedGame_StillOptimized()
    {
        var controller = new FakeAffinityController();
        controller.AddProcess("game1", 200, affinity: 0xFF);
        var service = new GameAffinityService(
            controller, new FixedPolicyPreferences(AffinityPolicy.Standard), new ThrowingHardware());

        var result = service.OptimizeRunningGames(
        [
            Game("game1.exe", exitRestore: GamePowerPlanParticipation.Exclude, launchActivation: GamePowerPlanParticipation.Exclude),
        ]);

        Assert.Contains("affinity:200:254", controller.Log);
        var item = Assert.Single(result.Items);
        Assert.Equal(Operations.OperationStatus.Succeeded, item.Status);
    }

    // ---- 订阅 WQL 目标集合：只含参与游戏 ----

    /// <summary>退出还原订阅目标：被条目排除的游戏不进 WQL；运行时优化不受影响（见上节）。</summary>
    [Fact]
    public void ExitSubscription_SelectTargets_ExcludesNonParticipatingGames()
    {
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", exitRestore: GamePowerPlanParticipation.Exclude),
        };

        var targets = GameExitSubscriptionService.SelectTargets(games);

        var target = Assert.Single(targets);
        Assert.Equal("gameIn.exe", target.Process);
    }

    /// <summary>启动激活订阅目标：被条目排除的游戏不进 WQL。</summary>
    [Fact]
    public void LaunchSubscription_SelectTargets_ExcludesNonParticipatingGames()
    {
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", launchActivation: GamePowerPlanParticipation.Exclude),
        };

        var targets = GameLaunchSubscriptionService.SelectTargets(games);

        var target = Assert.Single(targets);
        Assert.Equal("gameIn.exe", target.Process);
    }

    /// <summary>游戏相关性订阅（运行时优化的创建事件触发器）不受参与排除影响：目标仍含全部合格游戏。</summary>
    [Fact]
    public void AffinitySubscription_SelectTargets_KeepsAllEligibleGamesRegardlessOfParticipation()
    {
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", exitRestore: GamePowerPlanParticipation.Exclude, launchActivation: GamePowerPlanParticipation.Exclude),
        };

        var targets = GameAffinitySubscriptionService.SelectTargets(games);

        Assert.Equal(2, targets.Count);
    }

    /// <summary>退出还原订阅期望查询：只含参与游戏的进程名（核对口径与实际创建同一构造，不会漂移）。</summary>
    [Fact]
    public void ExitSubscription_BuildExpectedQuery_ContainsOnlyParticipatingGames()
    {
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", exitRestore: GamePowerPlanParticipation.Exclude),
        };

        var query = GameExitSubscriptionService.BuildExpectedQuery(games);

        Assert.Contains("gameIn", query);
        Assert.DoesNotContain("gameOut", query);
    }

    /// <summary>启动激活订阅期望查询：只含参与游戏的进程名。</summary>
    [Fact]
    public void LaunchSubscription_BuildExpectedQuery_ContainsOnlyParticipatingGames()
    {
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", launchActivation: GamePowerPlanParticipation.Exclude),
        };

        var query = GameLaunchSubscriptionService.BuildExpectedQuery(games);

        Assert.Contains("gameIn", query);
        Assert.DoesNotContain("gameOut", query);
    }

    /// <summary>全部游戏被排除：退出还原订阅返回结构化"应禁用"（独立文案，区别于准入过滤），零写入。</summary>
    [Fact]
    public void ExitSubscription_Enable_AllGamesExcluded_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionService(manager);
        var games = new[]
        {
            Game("game1.exe", exitRestore: GamePowerPlanParticipation.Exclude),
            Game("game2.exe", exitRestore: GamePowerPlanParticipation.Exclude),
        };

        var result = service.Enable(games, Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.Equal(GameExitSubscriptionService.AllExcludedMessage, result.Message);
        Assert.Null(manager.LastRequest);
    }

    /// <summary>全部游戏被排除：启动激活订阅返回独立的"应禁用"文案，零写入。</summary>
    [Fact]
    public void LaunchSubscription_Enable_AllGamesExcluded_RequiresDisableWithoutCreate()
    {
        var manager = new FakeManager();
        var service = new GameLaunchSubscriptionService(manager);
        var games = new[]
        {
            Game("game1.exe", launchActivation: GamePowerPlanParticipation.Exclude),
        };

        var result = service.Enable(games, Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.DisableRequired, result.Outcome);
        Assert.Equal(GameLaunchSubscriptionService.AllExcludedMessage, result.Message);
        Assert.Null(manager.LastRequest);
    }

    /// <summary>混合参与：订阅创建请求的 WQL 只含参与游戏（照常走既有事务路径）。</summary>
    [Fact]
    public void ExitSubscription_Enable_MixedParticipation_CreatesQueryWithParticipatingOnly()
    {
        var manager = new FakeManager();
        var service = new GameExitSubscriptionService(manager);
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", exitRestore: GamePowerPlanParticipation.Exclude),
        };

        var result = service.Enable(games, Callback());

        Assert.Equal(WmiSubscriptionEnableOutcome.Enabled, result.Outcome);
        Assert.NotNull(manager.LastRequest);
        Assert.Contains("gameIn", manager.LastRequest.Query);
        Assert.DoesNotContain("gameOut", manager.LastRequest.Query);
    }

    // ---- 退出还原：只等待参与游戏 ----

    /// <summary>被排除的游戏仍在运行、参与游戏已全部退出：照常还原（被排除游戏不得永久阻塞还原）。</summary>
    [Fact]
    public void RestoreIfAllGamesExited_ExcludedGameStillRunning_StillRestores()
    {
        var controller = new FakeRestoreController(runningNames: ["gameOut"]);
        var adapter = new FakeRestoreAdapter(activeGuid: KnownIdentifiers.GamePowerPlanGuid);
        var stateStore = new FakeStateStore(recorded: UserPlanGuid);
        var service = new GameExitPowerPlanService(controller, adapter, stateStore);
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", exitRestore: GamePowerPlanParticipation.Exclude),
        };

        var result = service.RestoreIfAllGamesExited(games);

        Assert.Equal(GameExitPowerPlanOutcome.Restored, result.Outcome);
        Assert.Equal([UserPlanGuid], adapter.SetActiveCalls);
        // 枚举只发生在参与游戏上：被排除游戏不阻塞判定，也不被查询。
        Assert.Equal(["gameIn"], controller.FindCalls);
    }

    /// <summary>参与游戏仍在运行：照旧跳过（既有语义不变）。</summary>
    [Fact]
    public void RestoreIfAllGamesExited_ParticipatingGameStillRunning_Skips()
    {
        var controller = new FakeRestoreController(runningNames: ["gameIn"]);
        var adapter = new FakeRestoreAdapter(activeGuid: KnownIdentifiers.GamePowerPlanGuid);
        var service = new GameExitPowerPlanService(controller, adapter, new FakeStateStore(recorded: UserPlanGuid));
        var games = new[]
        {
            Game("gameIn.exe"),
            Game("gameOut.exe", exitRestore: GamePowerPlanParticipation.Exclude),
        };

        var result = service.RestoreIfAllGamesExited(games);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedGameStillRunning, result.Outcome);
        Assert.Empty(adapter.SetActiveCalls);
    }

    /// <summary>全部游戏被排除：结构化跳过（订阅不应存在），零写入，独立文案。</summary>
    [Fact]
    public void RestoreIfAllGamesExited_AllGamesExcluded_SkipsWithDistinctMessage()
    {
        var controller = new FakeRestoreController(runningNames: ["game1"]);
        var adapter = new FakeRestoreAdapter(activeGuid: KnownIdentifiers.GamePowerPlanGuid);
        var service = new GameExitPowerPlanService(controller, adapter, new FakeStateStore(recorded: null));
        var games = new[] { Game("game1.exe", exitRestore: GamePowerPlanParticipation.Exclude) };

        var result = service.RestoreIfAllGamesExited(games);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedNoConfiguredGames, result.Outcome);
        Assert.Contains("都不参与游戏退出还原", result.Message);
        Assert.Empty(adapter.SetActiveCalls);
        Assert.Empty(controller.FindCalls);
    }

    // ---- 配置兼容：旧文件读取、缺省不写出、非法值、导出 ----

    /// <summary>旧格式文件（无覆盖字段）读取后全部继承全局，零警告；序列化不产生新字段名。</summary>
    [Fact]
    public void Load_OldFormatWithoutOverrideFields_DefaultsInheritWithoutWarnings()
    {
        const string legacyJson = """
            {"schemaVersion":1,"games":[{"Name":"游戏一","Process":"game1.exe","Cpu":3,"Io":3}],
            "antiCheat":[{"Name":"反作弊A","Process":"acA.exe","Priority":"Idle"}]}
            """;
        var path = Path.Combine(_directory, "legacy.json");
        File.WriteAllText(path, legacyJson);
        var store = new JsonGameSettingsStore(path);

        var loaded = store.Load();

        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        var game = Assert.Single(loaded.Settings.Games);
        Assert.Equal(GameAffinityPolicyOverride.Inherit, game.AffinityPolicyOverride);
        Assert.Equal(GamePowerPlanParticipation.Inherit, game.ExitRestoreParticipation);
        Assert.Equal(GamePowerPlanParticipation.Inherit, game.LaunchActivationParticipation);
        Assert.Empty(loaded.Warnings);

        // 旧文件往返：写回不产生新字段名（旧格式逐字节等价的新字段面为零）。
        var serialized = JsonGameSettingsStore.Serialize(loaded.Settings);
        Assert.DoesNotContain("AffinityPolicyOverride", serialized);
        Assert.DoesNotContain("ExitRestoreParticipation", serialized);
        Assert.DoesNotContain("LaunchActivationParticipation", serialized);
    }

    /// <summary>覆盖字段往返：非缺省字段写出为名称字符串，读取保留值；继承全局的条目不写出任何覆盖字段。</summary>
    [Fact]
    public void Serialize_OverrideFields_WrittenOnlyWhenNonDefaultAndRoundTrips()
    {
        var settings = new OptimizerSettings
        {
            Games =
            [
                Game("gameIn.exe"),
                Game("gameMix.exe", GameAffinityPolicyOverride.HybridAware, exitRestore: GamePowerPlanParticipation.Exclude),
            ],
            AntiCheat = [],
        };

        var json = JsonGameSettingsStore.Serialize(settings);

        Assert.Contains("\"AffinityPolicyOverride\": \"HybridAware\"", json);
        Assert.Contains("\"ExitRestoreParticipation\": \"Exclude\"", json);

        var path = Path.Combine(_directory, "roundtrip.json");
        File.WriteAllText(path, json);
        var reloaded = new JsonGameSettingsStore(path).Load();
        Assert.Equal(SettingsLoadOutcome.Ok, reloaded.Outcome);
        var mixed = Assert.Single(reloaded.Settings.Games, g => g.Process == "gameMix.exe");
        Assert.Equal(GameAffinityPolicyOverride.HybridAware, mixed.AffinityPolicyOverride);
        Assert.Equal(GamePowerPlanParticipation.Exclude, mixed.ExitRestoreParticipation);
        Assert.Equal(GamePowerPlanParticipation.Inherit, mixed.LaunchActivationParticipation);
    }

    /// <summary>
    /// 非法覆盖值（未知策略名）：该条整条无效（跳过并警告），其余合法条目照常保留；
    /// 绝不按继承全局静默执行。全文件只有这一条时按既有口径整体回退 Corrupt（另有专项覆盖）。
    /// </summary>
    [Fact]
    public void Load_InvalidAffinityOverrideValue_EntryInvalidWithWarning()
    {
        const string json = """
            {"schemaVersion":1,"games":[{"Name":"游戏一","Process":"game1.exe","Cpu":3,"Io":3,"AffinityPolicyOverride":"Nonsense"},
            {"Name":"游戏二","Process":"game2.exe","Cpu":3,"Io":3}],
            "antiCheat":[]}
            """;
        var path = Path.Combine(_directory, "invalid-override.json");
        File.WriteAllText(path, json);

        var loaded = new JsonGameSettingsStore(path).Load();

        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        var game = Assert.Single(loaded.Settings.Games);
        Assert.Equal("game2.exe", game.Process);
        Assert.Contains(loaded.Warnings, w => w.Contains("games 段存在无效条目"));
    }

    /// <summary>非法参与值（未知参与名）：该条整条无效（同一 fail-closed 口径），其余合法条目照常保留。</summary>
    [Fact]
    public void Load_InvalidParticipationValue_EntryInvalidWithWarning()
    {
        const string json = """
            {"schemaVersion":1,"games":[{"Name":"游戏一","Process":"game1.exe","Cpu":3,"Io":3,"ExitRestoreParticipation":"Sometimes"},
            {"Name":"游戏二","Process":"game2.exe","Cpu":3,"Io":3}],
            "antiCheat":[]}
            """;
        var path = Path.Combine(_directory, "invalid-participation.json");
        File.WriteAllText(path, json);

        var loaded = new JsonGameSettingsStore(path).Load();

        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        var game = Assert.Single(loaded.Settings.Games);
        Assert.Equal("game2.exe", game.Process);
        Assert.Contains(loaded.Warnings, w => w.Contains("games 段存在无效条目"));
    }

    [Theory]
    [InlineData("AffinityPolicyOverride", "99")]
    [InlineData("AffinityPolicyOverride", "null")]
    [InlineData("AffinityPolicyOverride", "[]")]
    [InlineData("AffinityPolicyOverride", "{}")]
    [InlineData("ExitRestoreParticipation", "99")]
    [InlineData("ExitRestoreParticipation", "null")]
    [InlineData("ExitRestoreParticipation", "[]")]
    [InlineData("ExitRestoreParticipation", "{}")]
    [InlineData("LaunchActivationParticipation", "99")]
    [InlineData("LaunchActivationParticipation", "null")]
    [InlineData("LaunchActivationParticipation", "[]")]
    [InlineData("LaunchActivationParticipation", "{}")]
    public void Load_OptionalEnumWithWrongJsonType_EntryIsInvalid(string property, string value)
    {
        var path = Path.Combine(_directory, $"invalid-{property}-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, $$"""
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "坏类型", "Process": "bad.exe", "Cpu": 3, "Io": 3, "{{property}}": {{value}} },
                { "Name": "合法项", "Process": "good.exe", "Cpu": 3, "Io": 3 }
              ],
              "antiCheat": []
            }
            """);

        var loaded = new JsonGameSettingsStore(path).Load();

        Assert.Equal(SettingsLoadOutcome.Ok, loaded.Outcome);
        Assert.Single(loaded.Settings.Games);
        Assert.Equal("good.exe", loaded.Settings.Games[0].Process);
        Assert.Contains(loaded.Warnings, warning => warning.Contains("games 段存在无效条目"));
    }

    [Fact]
    public void Load_OptionalEnumMissing_StillUsesInheritDefault()
    {
        var path = Path.Combine(_directory, "missing-optional-enums.json");
        File.WriteAllText(path, """
            {
              "schemaVersion": 1,
              "games": [ { "Name": "旧格式", "Process": "legacy.exe", "Cpu": 3, "Io": 3 } ],
              "antiCheat": []
            }
            """);

        var loaded = new JsonGameSettingsStore(path).Load();

        var game = Assert.Single(loaded.Settings.Games);
        Assert.Equal(GameAffinityPolicyOverride.Inherit, game.AffinityPolicyOverride);
        Assert.Equal(GamePowerPlanParticipation.Inherit, game.ExitRestoreParticipation);
        Assert.Equal(GamePowerPlanParticipation.Inherit, game.LaunchActivationParticipation);
        Assert.Empty(loaded.Warnings);
    }

    /// <summary>导出保留覆盖字段（不携带机器本地信息）、剥离身份约束路径（FEAT-18），条目数不变。</summary>
    [Fact]
    public void BuildExportContent_PreservesOverrideFieldsAndStripsInstallRoot()
    {
        var settings = new OptimizerSettings
        {
            Games =
            [
                new GameDefinition
                {
                    Name = "游戏一",
                    Process = "game1.exe",
                    Cpu = CpuPriority.High,
                    Io = IoPriority.High,
                    InstallRoot = @"C:\Games\MyGame",
                    AffinityPolicyOverride = GameAffinityPolicyOverride.HybridAware,
                    ExitRestoreParticipation = GamePowerPlanParticipation.Exclude,
                },
            ],
            AntiCheat = [],
        };
        var service = new SettingsTransferService(
            new FakeSettingsStore(settings),
            new SubscriptionReconciliationCoordinator(
                new AntiCheatSubscriptionRefresher(_wmi),
                new GameAffinitySubscriptionRefresher(_wmi),
                new GameExitSubscriptionRefresher(_wmi),
                new GameLaunchSubscriptionRefresher(_wmi),
                new WorkerInstallation(WorkerExePath)));

        var content = service.BuildExportContent(settings);

        Assert.Contains("\"AffinityPolicyOverride\": \"HybridAware\"", content.Text);
        Assert.Contains("\"ExitRestoreParticipation\": \"Exclude\"", content.Text);
        Assert.DoesNotContain("InstallRoot", content.Text);
        Assert.Equal(1, content.GamesExported);
    }

    // ---- 假件 ----

    private readonly FakeManager _wmi = new();

    private static GameDefinition Game(
        string process,
        GameAffinityPolicyOverride affinityOverride = GameAffinityPolicyOverride.Inherit,
        GamePowerPlanParticipation exitRestore = GamePowerPlanParticipation.Inherit,
        GamePowerPlanParticipation launchActivation = GamePowerPlanParticipation.Inherit) => new()
    {
        Name = process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process[..^4] : process,
        Process = process,
        Cpu = CpuPriority.High,
        Io = IoPriority.High,
        AffinityPolicyOverride = affinityOverride,
        ExitRestoreParticipation = exitRestore,
        LaunchActivationParticipation = launchActivation,
    };

    private static WorkerCallbackCommand Callback() =>
        WorkerCallbackCommand.Create(WorkerExePath, "optimize-anticheat");

    private static ProcessorTopology HybridTopology() => new()
    {
        LogicalProcessorCount = 24,
        PhysicalCoreCount = 14,
        EfficiencyClasses = [0, 1],
        PerformanceCoreCount = 8,
        EfficiencyCoreCount = 6,
        ProcessorGroupCount = 1,
        MaxProcessorsPerGroup = 64,
        PerformanceCoreGroupMask = 0xFFFF,
        EfficiencyCoreGroupMask = 0xF_0000,
    };

    private static ProcessorTopology FailedTopology() => new()
    {
        QuerySucceeded = false,
        Error = "查询失败",
    };

    private sealed class FixedPolicyPreferences(AffinityPolicy policy) : IAffinityPolicyPreferences
    {
        public AffinityPolicy GetPolicy() => policy;

        public void SavePolicy(AffinityPolicy value) => throw new NotSupportedException("用例不写偏好");
    }

    private sealed class FixedHardware(ProcessorTopology topology) : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException("用例不查询供电");

        public ProcessorTopology GetProcessorTopology() => topology;
    }

    private sealed class CountingHardware(ProcessorTopology topology) : ISystemHardwareInspector
    {
        public int QueryCalls { get; private set; }

        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException("用例不查询供电");

        public ProcessorTopology GetProcessorTopology()
        {
            QueryCalls++;
            return topology;
        }
    }

    private sealed class ThrowingHardware : ISystemHardwareInspector
    {
        public int QueryCalls { get; private set; }

        public PowerSupplyStatus GetPowerSupply() => throw new NotSupportedException("用例不查询供电");

        public ProcessorTopology GetProcessorTopology()
        {
            QueryCalls++;
            throw new InvalidOperationException("默认策略不得查询拓扑");
        }
    }

    /// <summary>带掩码日志的进程假件（与 AffinityPolicyTests 的 PolicyFakeController 同构）。</summary>
    private sealed class FakeAffinityController : IProcessController
    {
        private readonly Dictionary<string, List<RunningProcess>> _processes = [];
        private readonly Dictionary<int, long> _affinity = [];

        public List<string> Log { get; } = [];

        public void AddProcess(string name, int id, long affinity)
        {
            if (!_processes.TryGetValue(name, out var list))
            {
                _processes[name] = list = [];
            }

            list.Add(new RunningProcess(id, name));
            _affinity[id] = affinity;
        }

        public IReadOnlyList<RunningProcess> FindByName(string processName) =>
            _processes.TryGetValue(processName, out var list) ? list : [];

        public void SetPriority(int processId, ProcessPriorityClass priority) => Log.Add($"priority:{processId}:{priority}");

        public long GetAffinityMask(int processId) => _affinity.GetValueOrDefault(processId);

        public void SetAffinityMask(int processId, long mask)
        {
            _affinity[processId] = mask;
            Log.Add($"affinity:{processId}:{mask}");
        }
    }

    private sealed class FakeManager : IWmiSubscriptionManager
    {
        public WmiSubscriptionRequest? LastRequest { get; private set; }

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            new() { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            LastRequest = request;
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName) => WmiOperationResult.Ok;
    }

    /// <summary>退出还原用例的进程假件：按名字单列出运行进程并记录查询。</summary>
    private sealed class FakeRestoreController(HashSet<string> runningNames) : IProcessController
    {
        public List<string> FindCalls { get; } = [];

        public IReadOnlyList<RunningProcess> FindByName(string processName)
        {
            FindCalls.Add(processName);
            return runningNames.Contains(processName) ? [new RunningProcess(4242, processName)] : [];
        }

        public void SetPriority(int processId, ProcessPriorityClass priority) =>
            throw new NotSupportedException("本用例不使用进程写入");

        public long GetAffinityMask(int processId) => throw new NotSupportedException("本用例不使用进程读写");

        public void SetAffinityMask(int processId, long mask) => throw new NotSupportedException("本用例不使用进程读写");
    }

    private sealed class FakeRestoreAdapter(string? activeGuid) : IPowerPlanAdapter
    {
        public List<string> SetActiveCalls { get; } = [];

        public PowerPlanListResult ListSchemes() => new(true, schemes:
        [
            new(KnownIdentifiers.BalancedPowerPlanGuid, "平衡", false),
            new(KnownIdentifiers.GamePowerPlanGuid, "游戏方案", true),
            new(UserPlanGuid, "用户方案", false),
        ]);

        public PowerPlanGuidResult GetActiveScheme() => activeGuid is null
            ? new PowerPlanGuidResult(false, Error: "no scheme")
            : new PowerPlanGuidResult(true, Guid: activeGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            throw new NotSupportedException("本用例不创建方案");

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) =>
            throw new NotSupportedException("本用例不改名");

        public PowerPlanStepResult SetActiveScheme(string schemeGuid)
        {
            SetActiveCalls.Add(schemeGuid);
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult DeleteScheme(string schemeGuid) => throw new NotSupportedException("本用例不删除方案");

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) =>
            throw new NotSupportedException("本用例不写设置");
    }

    private sealed class FakeStateStore(string? recorded) : IPowerPlanStateStore
    {
        public string? GetPreviousActiveSchemeGuid() => recorded;

        public void SavePreviousActiveSchemeGuid(string guid) => throw new NotSupportedException("本用例不写记录");

        public void ClearPreviousActiveSchemeGuid() => throw new NotSupportedException("本用例不清记录");
    }

    private sealed class FakeSettingsStore(OptimizerSettings settings) : IGameSettingsStore
    {
        public SettingsLoadResult Load() => new()
        {
            Settings = settings,
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
            Warnings = [],
        };

        public SettingsSaveResult Save(OptimizerSettings newSettings) =>
            throw new NotSupportedException("本用例不写配置");

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) =>
            throw new NotSupportedException("本用例不写配置");
    }
}
