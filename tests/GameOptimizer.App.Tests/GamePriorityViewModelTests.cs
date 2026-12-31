using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 游戏优先级页交互回归（TEST-02）：列表加载与 IFEO 状态回填、单游戏开关转发与拒绝、
/// 增删改校验（重名 / 空值 / 不存在）、批量写入与恢复文案、保存后按变更分节核对订阅
/// （RECON-01：游戏列表变更核对相关性 / 退出还原 / 启动激活三条订阅；预设的反作弊条目核对反作弊订阅；
/// CFG-01 门禁拒绝时零写入）、预设一次落盘与已开启订阅的立即核对（SET-01）、以及忙碌门控。
/// </summary>
public sealed class GamePriorityViewModelTests
{
    /// <summary>FEAT-14：基线快照说明前缀（文件名带时间戳，精确断言只到前缀）。</summary>
    private const string BaselineNotePrefix = "；已自动创建基线快照 state-baseline-";

    private static WorkerCallbackCommand AffinityCallback() =>
        WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    private static WorkerCallbackCommand ExitCallback() =>
        WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandRestorePowerPlan);

    private static WorkerCallbackCommand LaunchCallback() =>
        WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandActivatePowerPlan);

    private static GameDefinition ThirdGame() =>
        new() { Name = "游戏三", Process = "game3.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal };

    [Fact]
    public async Task Reload_BuildsItemsWithIfEOStates()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Games.Count);
        Assert.Equal("已写入", vm.Games[0].StateText);
        Assert.True(vm.Games[0].PriorityOn);
        Assert.Equal("未写入", vm.Games[1].StateText);
        Assert.False(vm.Games[1].PriorityOn);
        Assert.Equal("配置来源：已保存配置（2 项）", vm.SettingsSummary);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsLoading);
        Assert.True(vm.CanModify);
    }

    [Fact]
    public async Task Reload_FallbackSource_ShowsDefaultsSummary()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.SettingsStore.Source = SettingsSource.Defaults;
        harness.SettingsStore.FallbackReason = "配置文件缺失";

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("配置来源：内置默认设置（2 项）；配置文件缺失", vm.SettingsSummary);
    }

    [Fact]
    public async Task Reload_PriorityQueryFailure_MarksRowErrorWithoutBlocking()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.PriorityStore.QueryThrowingProcesses.Add("game1.exe");

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("查询失败", vm.Games[0].StateText);
        Assert.False(vm.Games[0].PriorityOn);
        Assert.Equal("未写入", vm.Games[1].StateText);
    }

    /// <summary>IFEO-01：外部写入显示为 Foreign 且开关为关（不显示为本工具已写入）；拨开即接管，提示外部原值已备份。</summary>
    [Fact]
    public async Task Reload_ForeignValues_ShowsExternalStateAndToggleOff_TogglingOnTakesOver()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.PriorityStore.SeedForeign("game1.exe", CpuPriority.Normal, IoPriority.Normal);

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("外部写入", vm.Games[0].StateText);
        Assert.False(vm.Games[0].PriorityOn);

        vm.ApplyItemToggle(vm.Games[0], true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "接管开关操作收敛");

        Assert.Equal([("game1.exe", CpuPriority.High, IoPriority.High)], harness.PriorityStore.SetCalls);
        Assert.StartsWith("已接管 游戏一 的进程优先级（外部原值已备份，可随时恢复）" + BaselineNotePrefix, vm.LastMessage);
        // 操作完成后按系统实况重建：本工具写入且与配置一致 → 已写入。
        Assert.True(vm.Games[0].PriorityOn);
        Assert.Equal("已写入", vm.Games[0].StateText);
    }

    /// <summary>IFEO-01 接管闭环：接管后恢复，外部原值被还原，状态回到外部写入（快照-恢复语义）。</summary>
    [Fact]
    public async Task TakeOverThenRestore_RestoresForeignValuesAndState()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.PriorityStore.SeedForeign("game1.exe");
        await vm.ReloadCommand.ExecuteAsync(null);

        vm.ApplyItemToggle(vm.Games[0], true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "接管收敛");
        vm.ApplyItemToggle(vm.Games[0], false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "恢复收敛");

        Assert.Equal("已恢复 游戏一 的原始优先级", vm.LastMessage);
        Assert.Equal("外部写入", vm.Games[0].StateText);
        Assert.False(vm.Games[0].PriorityOn);
    }

    /// <summary>IFEO-01：本工具写入的值与当前配置不一致时显示为漂移，开关仍为开（值在现网生效）。</summary>
    [Fact]
    public async Task Reload_DriftedValues_ShowsInconsistentStateWithToggleOn()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        // 配置是 High/High；现网是 Normal/Normal（配置变更前的旧值）→ 漂移。
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.Normal, IoPriority.Normal);

        await vm.ReloadCommand.ExecuteAsync(null);

        Assert.Equal("已写入，与配置不一致", vm.Games[0].StateText);
        Assert.True(vm.Games[0].PriorityOn);
        Assert.Equal("未写入", vm.Games[1].StateText);
    }

    [Fact]
    public async Task ApplyItemToggle_Enable_WritesIfEOAndReloads()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        vm.ApplyItemToggle(vm.Games[0], true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "写入开关操作收敛");

        Assert.Equal([("game1.exe", CpuPriority.High, IoPriority.High)], harness.PriorityStore.SetCalls);
        Assert.StartsWith("已写入 游戏一 的 CPU/I/O 优先级" + BaselineNotePrefix, vm.LastMessage);
        // 操作完成后按系统实况重建列表条目（旧实例被替换，以重建后的开关状态为准）。
        Assert.True(vm.Games[0].PriorityOn);
        Assert.Equal("已写入", vm.Games[0].StateText);
    }

    [Fact]
    public async Task ApplyItemToggle_UsesSameGamePriorityServiceAsDisable_WithoutSpawningBroker()
    {
        // App 本身 requireAdministrator：启用与禁用统一走 GamePriorityService，不再拉起一次性 Broker，
        // 即使注入的 Broker 客户端不可用也仍走同一条本机用例路径（启用、禁用、批量一致）。
        var harness = new AppTestHarness();
        harness.Broker.ResponseOverride = new GameOptimizer.Core.Broker.BrokerResponse(
            GameOptimizer.Core.Broker.BrokerProtocol.CurrentVersion,
            Guid.NewGuid(),
            GameOptimizer.Core.Broker.BrokerOutcomeCode.Unavailable,
            "broker unavailable");
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        vm.ApplyItemToggle(vm.Games[0], true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "启用写入收敛");

        Assert.Single(harness.PriorityStore.SetCalls);
        Assert.True(vm.Games[0].PriorityOn);
        Assert.Contains("已写入 游戏一 的 CPU/I/O 优先级", vm.LastMessage);

        vm.ApplyItemToggle(vm.Games[0], false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "禁用恢复收敛");

        Assert.Equal(["game1.exe"], harness.PriorityStore.RemoveCalls);
        Assert.False(vm.Games[0].PriorityOn);
        Assert.Empty(harness.Broker.Requests);
    }

    [Fact]
    public async Task ApplyItemToggle_Disable_ReportsRemovedNotOwnedAndError()
    {
        // Removed：本工具写入过，恢复原状。
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);
        await vm.ReloadCommand.ExecuteAsync(null);
        vm.ApplyItemToggle(vm.Games[0], false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "恢复开关操作收敛");
        Assert.Equal("已恢复 游戏一 的原始优先级", vm.LastMessage);
        Assert.Equal(["game1.exe"], harness.PriorityStore.RemoveCalls);

        // NotOwned：开关仍显示开启但注册表已无本工具记录（外部移除的竞态窗口），如实报告未修改。
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.PriorityStore.RemovePriority("game1.exe");
        vm.ApplyItemToggle(vm.Games[0], false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "NotOwned 开关操作收敛");
        Assert.Equal("游戏一 未由本工具写入过优先级，未做修改", vm.LastMessage);

        // Error：移除失败如实报告。
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);
        harness.PriorityStore.RemoveError = "注入的移除失败";
        await vm.ReloadCommand.ExecuteAsync(null);
        vm.ApplyItemToggle(vm.Games[0], false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "失败开关操作收敛");
        Assert.Equal("恢复失败：游戏一 —— 注入的移除失败", vm.LastMessage);
    }

    [Fact]
    public async Task ApplyItemToggle_IgnoredWhileBusyAndOnNoChange()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        var item = vm.Games[0];

        // 忙碌期间（重载被门控）：开关被拒绝。
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);
        var reload = vm.ReloadCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            vm.ApplyItemToggle(item, true);
            Assert.Empty(harness.PriorityStore.SetCalls);
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await reload;

        // 无状态变化（同为开启）时不产生系统写入。
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);
        await vm.ReloadCommand.ExecuteAsync(null);
        var written = vm.Games[0];
        vm.ApplyItemToggle(written, true);
        Assert.Equal([("game1.exe", CpuPriority.High, IoPriority.High)], harness.PriorityStore.SetCalls);
    }

    [Fact]
    public async Task AddGame_Valid_SavesRebuildsAffinitySubscriptionAndReloads()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        // 预置与当前列表一致的相关性订阅：新增游戏后应按新列表核对重建。
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();

        var error = await vm.AddGameAsync(ThirdGame());

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        var create = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Contains("game1.exe", create.Query);
        Assert.Contains("game3.exe", create.Query);
        Assert.Equal(3, vm.Games.Count);
        Assert.Equal("游戏三", vm.Games[2].DisplayName);
    }

    /// <summary>
    /// FEAT-14：保存后的订阅核对重建属于系统写入 —— 首次触发基线快照并随提示条说明；
    /// 第二次保存时基线已存在，静默不重复提示。
    /// </summary>
    [Fact]
    public async Task AddGame_ReconcileRebuild_CarriesBaselineNoteOnlyOnce()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        // 用未接线基线闸的服务实例预置订阅：让"保存后的核对重建"成为本测试的首次系统写入。
        new GameAffinitySubscriptionService(harness.WmiManager).Enable(
            harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();

        Assert.Null(await vm.AddGameAsync(ThirdGame()));
        Assert.Contains("游戏列表已保存", vm.LastMessage);
        Assert.Contains("已自动创建基线快照 state-baseline-", vm.LastMessage);
        Assert.Single(harness.SnapshotLibrary.List().Files);

        Assert.Null(await vm.AddGameAsync(new GameDefinition { Name = "游戏四", Process = "game4.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }));
        Assert.DoesNotContain("已自动创建基线快照", vm.LastMessage);
        Assert.Single(harness.SnapshotLibrary.List().Files);
    }

    /// <summary>
    /// RECON-01：三条游戏相关订阅都已开启且漂移时，新增游戏后各按新列表核对重建一次
    /// （各取自己的固定名称与回调命令；反作弊订阅不在游戏分节内，不被触碰）。
    /// </summary>
    [Fact]
    public async Task AddGame_WithExitAndLaunchSubscriptionsEnabled_ReconcilesAllThree()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.GameExitSubscriptions.Enable(harness.SettingsService.Load().Settings.Games, ExitCallback());
        harness.GameLaunchSubscriptions.Enable(harness.SettingsService.Load().Settings.Games, LaunchCallback());
        harness.WmiManager.CreateCalls.Clear();

        var error = await vm.AddGameAsync(ThirdGame());

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Equal(3, harness.WmiManager.CreateCalls.Count);
        var affinity = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.Contains("game3.exe", affinity.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, affinity.ConsumerCommandLineTemplate);
        var exit = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.GameExitWmiFilterName);
        Assert.Contains("game3.exe", exit.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandRestorePowerPlan, exit.ConsumerCommandLineTemplate);
        var launch = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.GameLaunchWmiFilterName);
        Assert.Contains("game3.exe", launch.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandActivatePowerPlan, launch.ConsumerCommandLineTemplate);
        // 提示条逐条说明三条订阅的重建（用户可见的收敛结果）。
        Assert.Contains("游戏相关性订阅内容与当前配置不一致", vm.LastMessage);
        Assert.Contains("游戏退出还原订阅内容与当前配置不一致", vm.LastMessage);
        Assert.Contains("游戏启动激活订阅内容与当前配置不一致", vm.LastMessage);
    }

    /// <summary>
    /// RECON-01：删除最后一个游戏时，三条已开启的游戏订阅都按空列表禁用
    /// （不再继续监控已删除的条目 / 残留电源计划触发）；未开启的订阅不受影响。
    /// </summary>
    [Fact]
    public async Task RemoveLastGame_DisablesAllEnabledGameSubscriptions()
    {
        var harness = new AppTestHarness(new OptimizerSettings
        {
            Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = AppTestHarness.TwoGamesAndOneAntiCheat().AntiCheat,
        });
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.GameExitSubscriptions.Enable(harness.SettingsService.Load().Settings.Games, ExitCallback());
        harness.GameLaunchSubscriptions.Enable(harness.SettingsService.Load().Settings.Games, LaunchCallback());
        harness.WmiManager.CreateCalls.Clear();
        harness.WmiManager.RemoveCalls.Clear();

        var error = await vm.RemoveGameAsync("game1.exe");

        Assert.Null(error);
        Assert.Empty(vm.Games);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(
        [
            (KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
            (KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName),
            (KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName),
        ], harness.WmiManager.RemoveCalls);
        Assert.Equal(3, vm.LastMessage.Split('；').Count(part => part.Contains("已禁用")));
    }

    /// <summary>
    /// CFG-01：保存后配置不可作为系统写入依据（Corrupt / Transient）时，订阅核对被门禁拒绝 ——
    /// 零写入、订阅保持原样，提示条说明并指向下次启动的核对（不得按内置默认列表重写 WQL）。
    /// </summary>
    [Fact]
    public async Task AddGame_ConfigUnusableAfterSave_GateRejectsReconciliationWithoutWrites()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();
        // 模拟保存成功后配置读不到（文件存在但损坏）：门禁必须拒绝按内置默认重建订阅。
        // CFG-04 之后保存前的读取同样受门禁保护，因此"保存后损坏"只能发生在保存成功之后（由保存钩子翻转）。
        harness.SettingsStore.OnSave = settings =>
        {
            harness.SettingsStore.Current = settings;
            harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
            harness.SettingsStore.FallbackReason = "配置文件损坏";
            return SettingsSaveResult.Ok;
        };

        var error = await vm.AddGameAsync(ThirdGame());

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
        Assert.Contains("游戏列表已保存", vm.LastMessage);
        Assert.Contains("配置不可作为系统写入依据", vm.LastMessage);
        Assert.Contains("订阅保持原样", vm.LastMessage);
        Assert.Contains("下次启动会再次核对", vm.LastMessage);
    }

    /// <summary>
    /// CFG-04：配置损坏时所有变更入口零写盘，且原因对用户可见（对话框拿返回值、删除路径只剩提示条）。
    /// </summary>
    [Fact]
    public async Task AddAndRemoveGame_ConfigCorrupt_VisibleStructuredErrorWithoutSaving()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "配置文件损坏";

        var addError = await vm.AddGameAsync(ThirdGame());
        Assert.Contains("新增游戏失败", vm.LastMessage);

        var removeError = await vm.RemoveGameAsync("game1.exe");

        Assert.NotNull(addError);
        Assert.Contains("配置损坏", addError);
        Assert.Contains("本次未改写 games.json", addError);
        Assert.NotNull(removeError);
        Assert.Contains("删除游戏失败", vm.LastMessage);
        Assert.Contains(removeError, vm.LastMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task AddGame_DuplicateProcess_ReturnsErrorWithoutSaving()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddGameAsync(new GameDefinition { Name = "重名", Process = "game1.exe" });

        Assert.Equal("已存在相同进程名的游戏条目：game1.exe", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal(2, vm.Games.Count);
    }

    [Fact]
    public async Task AddGame_InvalidEntry_ReturnsValidatorError()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddGameAsync(new GameDefinition { Name = "", Process = "game9.exe" });

        Assert.Equal("游戏条目无效：Name/Process 不得为空，Cpu 须为 1-6，Io 须为 0-3", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    /// <summary>SEC-05：受保护进程在 UI 入口被明确拒绝（不是泛化的"条目无效"），且保存不落盘。</summary>
    [Fact]
    public async Task AddGame_ProtectedSystemProcess_ReturnsExplicitRejectionWithoutSaving()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddGameAsync(new GameDefinition
        {
            Name = "注入的登录进程",
            Process = "lsass.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.NotNull(error);
        Assert.Contains("关键系统进程", error);
        Assert.Contains("lsass.exe", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.DoesNotContain(vm.Games, g => g.Process == "lsass.exe");
    }

    [Fact]
    public async Task UpdateGame_ProtectedProcess_ReturnsExplicitRejectionWithoutSaving()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.UpdateGameAsync("game1.exe", new GameDefinition
        {
            Name = "改名",
            Process = "csrss.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.NotNull(error);
        Assert.Contains("关键系统进程", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal("game1.exe", vm.Games[0].Process);
    }

    [Fact]
    public async Task AddPresets_OnlyProtectedPreset_ReturnsExplicitRejectionWithoutSaving()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddPresetsAsync(
            [new GameDefinition { Name = "注入的服务控制进程", Process = "svchost", Cpu = CpuPriority.High, Io = IoPriority.High }],
            []);

        Assert.NotNull(error);
        Assert.Contains("关键系统进程", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal(2, vm.Games.Count);
    }

    [Fact]
    public async Task UpdateGame_RenamesProcessAndRebuildsSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();

        var updated = new GameDefinition { Name = "游戏一改名", Process = "game1b.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal };
        var error = await vm.UpdateGameAsync("game1.exe", updated);

        Assert.Null(error);
        Assert.Equal(["game1b.exe", "game2.exe"], vm.Games.Select(g => g.Process));
        Assert.Equal("游戏一改名", vm.Games[0].DisplayName);
        var create = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Contains("game1b.exe", create.Query);
    }

    [Fact]
    public async Task UpdateGame_TargetNotFound_ReturnsError()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.UpdateGameAsync("missing.exe", ThirdGame());

        Assert.Equal("未找到进程名为 missing.exe 的游戏条目", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task RemoveGame_RemovesAndReloads()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.RemoveGameAsync("game1.exe");

        Assert.Null(error);
        Assert.Equal(["game2.exe"], vm.Games.Select(g => g.Process));
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
    }

    /// <summary>
    /// WMI-02：删掉最后一个游戏后订阅不能继续监控已删除的条目 —— 保存后的核对必须禁用订阅，
    /// 并在页面上明确说明（旧实现在空列表上重建失败，旧订阅原样继续监控）。
    /// </summary>
    [Fact]
    public async Task RemoveLastGame_DisablesAffinitySubscriptionAndReportsIt()
    {
        var harness = new AppTestHarness(new OptimizerSettings
        {
            Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = AppTestHarness.TwoGamesAndOneAntiCheat().AntiCheat,
        });
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();

        var error = await vm.RemoveGameAsync("game1.exe");

        Assert.Null(error);
        Assert.Empty(vm.Games);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Contains("列表为空", vm.LastMessage);
        Assert.Contains("已禁用", vm.LastMessage);
    }

    [Fact]
    public async Task RemoveGame_TargetNotFound_ReturnsError()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();

        var error = await vm.RemoveGameAsync("missing.exe");

        Assert.Equal("未找到进程名为 missing.exe 的游戏条目", error);
    }

    [Fact]
    public async Task SetAllPriorities_ReportsPerGameOutcomes()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        await vm.SetAllPrioritiesCommand.ExecuteAsync(null);

        Assert.StartsWith("写入完成：成功 2 项" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.Games.All(g => g.PriorityOn));

        // 部分失败：逐项如实统计（游戏一写入失败，游戏二成功）。
        harness.PriorityStore.FailingSetProcesses.Add("game1.exe");
        await vm.SetAllPrioritiesCommand.ExecuteAsync(null);
        // FEAT-14：基线已存在时静默不重复提示，第二次批量写入的文案与改动前一致。
        Assert.Equal("写入完成：成功 1 项，失败 1 项（游戏一：注入的写入失败：game1.exe）", vm.LastMessage);
        // game1 此前已写入成功，本次重写失败不改变"已写入"的注册表事实。
        Assert.True(vm.Games[0].PriorityOn);
        Assert.True(vm.Games[1].PriorityOn);
    }

    [Fact]
    public async Task RemoveAllPriorities_ReportsSkippedForUnowned()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        harness.PriorityStore.SetPriority("game2.exe", CpuPriority.AboveNormal, IoPriority.Normal);
        await vm.ReloadCommand.ExecuteAsync(null);

        await vm.RemoveAllPrioritiesCommand.ExecuteAsync(null);

        Assert.Equal("恢复完成：成功 1 项，跳过 1 项（未写入项无需恢复）", vm.LastMessage);
        Assert.All(vm.Games, g => Assert.False(g.PriorityOn));
    }

    [Fact]
    public async Task SaveWhileBusy_ReturnsExclusiveError()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var reload = vm.ReloadCommand.ExecuteAsync(null);
        string? error;
        try
        {
            Assert.True(vm.IsBusy);
            Assert.False(vm.SetAllPrioritiesCommand.CanExecute(null));
            Assert.False(vm.RemoveAllPrioritiesCommand.CanExecute(null));
            error = await vm.AddGameAsync(ThirdGame());
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await reload;
        Assert.Equal("已有操作进行中，请稍后重试", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal(2, vm.Games.Count);
    }

    // ---- 预设库添加（FEAT-02；SET-01：一次落盘 + 已开启订阅立即核对） ----

    /// <summary>SET-01 验收：一次读盘 + 一次原子落盘；两类已开启订阅按新列表立即核对重建（不再等下次启动）。</summary>
    [Fact]
    public async Task AddPresets_SingleWrite_RebuildsEnabledSubscriptionsImmediately()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        // 预置与当前配置一致的两条订阅：添加预设后应各按新列表核对重建。
        harness.AntiCheatSubscriptions.Enable(harness.SettingsService.Load().Settings.AntiCheat,
            WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();
        harness.WmiManager.RemoveCalls.Clear();

        var games = new[] { new GameDefinition { Name = "预设一", Process = "preset1.exe", Cpu = CpuPriority.High, Io = IoPriority.High } };
        var antiCheat = new[] { new AntiCheatDefinition { Name = "预设反作弊", Process = "BEService", Priority = AntiCheatPriority.Idle } };

        var error = await vm.AddPresetsAsync(games, antiCheat);

        Assert.Null(error);
        // 整次预设操作只有一次配置写入（旧实现逐条 Load + Save）。
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.StartsWith("预设添加完成：新增 2 项", vm.LastMessage);
        Assert.Contains("反作弊订阅内容与当前配置不一致", vm.LastMessage);
        Assert.Contains("相关性订阅内容与当前配置不一致", vm.LastMessage);
        // 两条订阅各按自己的名单与回调命令重建（一条一条，精确对应两类订阅）。
        Assert.Equal(2, harness.WmiManager.CreateCalls.Count);
        Assert.Empty(harness.WmiManager.RemoveCalls);
        var affinity = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.Contains("preset1.exe", affinity.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, affinity.ConsumerCommandLineTemplate);
        var antiCheatCreate = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains("BEService", antiCheatCreate.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, antiCheatCreate.ConsumerCommandLineTemplate);
        // 页面列表与配置都含新条目。
        Assert.Equal(3, vm.Games.Count);
        Assert.Equal("预设一", vm.Games[2].DisplayName);
        Assert.Contains(harness.SettingsService.Load().Settings.AntiCheat, a => a.Process == "BEService");
    }

    /// <summary>SET-01 边界："已开启才核对"的另一面 —— 订阅未开启时核对零写入，绝不自动启用。</summary>
    [Fact]
    public async Task AddPresets_SubscriptionNotEnabled_NeverEnablesIt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddPresetsAsync(
            [new GameDefinition { Name = "预设一", Process = "preset1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            [new AntiCheatDefinition { Name = "预设反作弊", Process = "BEService", Priority = AntiCheatPriority.Idle }]);

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Equal("预设添加完成：新增 2 项", vm.LastMessage);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
    }

    /// <summary>
    /// 核对失败只追加提示、不回滚已写入的配置（下次启动的既有一致性核对继续收敛）。
    /// RECON-01：仅游戏条目的批量按游戏分节核对三条游戏相关订阅 —— 反作弊订阅不被触碰、不产生备注。
    /// </summary>
    [Fact]
    public async Task AddPresets_RefreshFailure_ReportsItWithoutRollingBackConfig()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.WmiManager.InspectError = "注入的查询失败";

        var error = await vm.AddPresetsAsync(
            [new GameDefinition { Name = "预设一", Process = "preset1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }], []);

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Contains("预设添加完成：新增 1 项", vm.LastMessage);
        Assert.Contains("游戏相关性订阅未完成按新列表的核对", vm.LastMessage);
        Assert.Contains("游戏退出还原订阅未完成按新列表的核对", vm.LastMessage);
        Assert.Contains("游戏启动激活订阅未完成按新列表的核对", vm.LastMessage);
        Assert.DoesNotContain("反作弊订阅", vm.LastMessage);
        Assert.Contains("下次启动会再次核对", vm.LastMessage);
        // 配置已写入且页面按新列表刷新。
        Assert.Equal(3, vm.Games.Count);
    }

    /// <summary>RECON-01：预设两段都有条目时（查询失败注入）四条订阅都核对、都失败、逐条进提示条。</summary>
    [Fact]
    public async Task AddPresets_BothSections_RefreshFailureReportsAllFourSubscriptions()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.WmiManager.InspectError = "注入的查询失败";

        var error = await vm.AddPresetsAsync(
            [new GameDefinition { Name = "预设一", Process = "preset1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            [new AntiCheatDefinition { Name = "预设反作弊", Process = "BEService", Priority = AntiCheatPriority.Idle }]);

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Contains("反作弊订阅未完成按新列表的核对", vm.LastMessage);
        Assert.Contains("游戏相关性订阅未完成按新列表的核对", vm.LastMessage);
        Assert.Contains("游戏退出还原订阅未完成按新列表的核对", vm.LastMessage);
        Assert.Contains("游戏启动激活订阅未完成按新列表的核对", vm.LastMessage);
    }

    /// <summary>
    /// RECON-01 分节边界：仅游戏条目的批量不核对反作弊订阅 —— 反作弊订阅即使已开启且漂移也保持原样
    /// （零写入），其内容收敛走下次启动 / 手动关开 / 反作弊条目保存的核对路径。
    /// </summary>
    [Fact]
    public async Task AddPresets_GamesOnlyBatch_DoesNotReconcileTheAntiCheatSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        // 反作弊订阅已开启但内容漂移（列表不含尚未加入的候选进程）：游戏批量不得替它重建。
        harness.AntiCheatSubscriptions.Enable(
            [new AntiCheatDefinition { Name = "别的反作弊", Process = "other-ac.exe", Priority = AntiCheatPriority.Normal }],
            WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.WmiManager.CreateCalls.Clear();

        var error = await vm.AddPresetsAsync(
            [new GameDefinition { Name = "预设一", Process = "preset1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }], []);

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        // 零写入：没有任何 Create（游戏订阅未开启，反作弊订阅不在分节内）。
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.DoesNotContain("反作弊", vm.LastMessage);
        // 反作弊订阅的现网 WQL 仍是旧列表（未被本次保存重写）。
        var state = harness.WmiManager.Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        Assert.Contains("other-ac.exe", state.FilterQuery);
    }

    /// <summary>SET-01：批量写盘移出调用线程 —— Load 门未开时调用即刻返回未完成的任务，写盘在工作线程等待（不占 UI 线程）。</summary>
    [Fact]
    public async Task AddPresets_BatchWriteDoesNotBlockTheCaller()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var addTask = vm.AddPresetsAsync(
            [new GameDefinition { Name = "预设一", Process = "preset1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }], []);
        // 门未开时批量写不可能完成：短暂等待后任务仍未完成，说明调用线程没有被同步段占住（旧实现会在此阻塞到门超时）。
        // Load 门的等待上限是 10 秒，200ms 的观察窗内任务只会因"调用线程被同步段占用"而完成。
        await Task.Delay(TimeSpan.FromMilliseconds(200));
        var returnedWhileGateClosed = !addTask.IsCompleted;
        harness.SettingsStore.LoadGate!.Set();

        var error = await addTask;
        Assert.True(returnedWhileGateClosed, "批量写盘应发生在工作线程，调用线程不因 Load 门阻塞");
        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task AddPresets_DuplicateEntries_AreSkippedWithReasonInMessage()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddPresetsAsync(
            [
                new GameDefinition { Name = "重复游戏", Process = "GAME1.EXE", Cpu = CpuPriority.High, Io = IoPriority.High },
                new GameDefinition { Name = "新游戏", Process = "preset2.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            ],
            []);

        // 重复项按"已存在跳过"报告且不算失败（对话框可关闭），提示条注明跳过目标与新增数。
        Assert.Null(error);
        Assert.Equal("预设添加完成：新增 1 项；已存在跳过 1 项（重复游戏）", vm.LastMessage);
        Assert.Equal(3, vm.Games.Count);
    }

    [Fact]
    public async Task AddPresets_InvalidEntry_KeepsDialogOpenWithFailureSummary()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddPresetsAsync([new GameDefinition { Name = "", Process = "", Cpu = CpuPriority.High, Io = IoPriority.High }], []);

        Assert.NotNull(error);
        Assert.Contains("失败 1 项", error);
        Assert.StartsWith("预设添加完成：失败 1 项", vm.LastMessage);
        // 无效条目不落盘、不改动列表。
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal(2, vm.Games.Count);
    }

    [Fact]
    public async Task AddPresets_EmptySelection_ReportsWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();

        var error = await vm.AddPresetsAsync([], []);

        Assert.Equal("未选择任何预设条目", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task AddPresets_WhileBusy_IsRejectedWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var reload = vm.ReloadCommand.ExecuteAsync(null);
        string? error;
        try
        {
            Assert.True(vm.IsBusy);
            error = await vm.AddPresetsAsync(
                [new GameDefinition { Name = "预设", Process = "preset3.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
                []);
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await reload;
        Assert.Equal("已有操作进行中，请稍后重试", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    // ---- 配置导出 / 导入（FEAT-03） ----

    [Fact]
    public async Task PrepareExport_ThenWriteExport_ProducesAShareableGamesJsonFile()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        var target = Path.Combine(harness.TransferDirectory, "shared-config.json");

        var content = await vm.PrepareExportAsync();

        Assert.NotNull(content);
        Assert.Equal(2, content.GamesExported);
        Assert.Equal(1, content.AntiCheatExported);
        Assert.Equal("导出预览已生成：游戏 2 项，反作弊 1 项（尚未写入文件）", vm.LastMessage);
        // 预览阶段不写任何文件。
        Assert.False(File.Exists(target));

        var error = await vm.WriteExportAsync(target, content);

        Assert.Null(error);
        Assert.True(File.Exists(target));
        Assert.Equal($"配置已导出：{target}（游戏 2 项，反作弊 1 项）", vm.LastMessage);
        // 导出文件可被同一读取器读回（与 games.json 同 schema）。
        var reloaded = new JsonGameSettingsStore(target).Load();
        Assert.Equal(["game1.exe", "game2.exe"], reloaded.Settings.Games.Select(g => g.Process));
    }

    [Fact]
    public async Task WriteExport_UnwritableTarget_ReportsFailureOnThePage()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        var content = await vm.PrepareExportAsync();

        var error = await vm.WriteExportAsync(harness.TransferDirectory, content!);

        Assert.NotNull(error);
        Assert.Contains("写入导出文件失败", error);
        Assert.Contains("写入导出文件失败", vm.LastMessage);
    }

    /// <summary>
    /// UI-06：配置损坏 / 读取失败时拒绝导出 —— 此时的列表只是内置默认的展示兜底（CFG-01），
    /// 导出它会把默认值伪装成用户保存的配置；原因必须在提示条可见。
    /// </summary>
    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt)]
    [InlineData(SettingsLoadOutcome.Transient)]
    public async Task PrepareExport_ConfigUnreadable_IsBlockedWithVisibleReason(SettingsLoadOutcome outcome)
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.Outcome = outcome;
        harness.SettingsStore.FallbackReason = "配置文件损坏";

        var content = await vm.PrepareExportAsync();

        Assert.Null(content);
        Assert.Contains("已取消导出", vm.LastMessage);
        Assert.Contains("配置不可读", vm.LastMessage);
        Assert.Contains("内置默认值", vm.LastMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    /// <summary>
    /// UI-06：配置不存在（Missing，内置默认列表就是合法基线）时仍允许导出，但预览必须携带
    /// 来源（<see cref="SettingsSource.Defaults"/>）并在提示条与预览对话框警示"不是已保存的配置"。
    /// 导出文本格式不变：写出的文件可被同一读取器读回。
    /// </summary>
    [Fact]
    public async Task PrepareExport_MissingConfig_CarriesBuiltInDefaultsSourceAndWarning()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Missing;
        harness.SettingsStore.Source = SettingsSource.Defaults;

        var content = await vm.PrepareExportAsync();

        Assert.NotNull(content);
        Assert.Equal(SettingsSource.Defaults, content.Source);
        Assert.Contains("内置默认列表", vm.LastMessage);
        Assert.Contains("内置默认列表", ViewModelText.ExportSourceWarning(content.Source));

        var target = Path.Combine(harness.TransferDirectory, "defaults-export.json");
        var error = await vm.WriteExportAsync(target, content);

        Assert.Null(error);
        Assert.Contains("配置已导出", vm.LastMessage);
        Assert.Equal(2, new JsonGameSettingsStore(target).Load().Settings.Games.Count);
    }

    [Fact]
    public async Task PreviewImport_ComputesDiffWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        var source = Path.Combine(harness.TransferDirectory, "incoming.json");
        File.WriteAllText(source, """
            {"schemaVersion":1,
             "games":[
               {"Name":"游戏一改","Process":"game1.exe","Cpu":1,"Io":0},
               {"Name":"游戏二","Process":"game2.exe","Cpu":6,"Io":2},
               {"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],
             "antiCheat":[]}
            """);

        var preview = await vm.PreviewImportAsync(source);

        Assert.NotNull(preview);
        Assert.True(preview.Succeeded);
        Assert.Equal("导入预览：新增 1 项，覆盖 1 项，同名同值跳过 1 项，无效 0 项 —— 确认前不会修改任何数据", vm.LastMessage);
        // 确认之前没有任何写入。
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.False(File.Exists(harness.SettingsStore.FilePath));
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    [Fact]
    public async Task PreviewImport_UnusableFile_ReportsReasonAndOffersNothing()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        var source = Path.Combine(harness.TransferDirectory, "broken.json");
        File.WriteAllText(source, """{"schemaVersion":1,"games":[""");

        var preview = await vm.PreviewImportAsync(source);

        Assert.NotNull(preview);
        Assert.False(preview.Succeeded);
        Assert.Contains("导入文件解析失败", preview.Error);
        Assert.Contains("导入文件解析失败", vm.LastMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task ApplyImport_BacksUpAndRebuildsBothSubscriptionsFromTheNewLists()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        // 现文件与两条订阅都预置成"与当前配置一致"：导入后应按新列表核对重建。
        File.WriteAllText(harness.SettingsStore.FilePath, """{"schemaVersion":1,"games":[],"antiCheat":[]}""");
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.AntiCheatSubscriptions.Enable(harness.SettingsService.Load().Settings.AntiCheat,
            WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.WmiManager.CreateCalls.Clear();
        var source = Path.Combine(harness.TransferDirectory, "incoming.json");
        File.WriteAllText(source, """
            {"schemaVersion":1,
             "games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],
             "antiCheat":[{"Name":"新反作弊","Process":"newac.exe","Priority":"High"}]}
            """);
        var preview = await vm.PreviewImportAsync(source);

        var error = await vm.ApplyImportAsync(preview!);

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        // 提示条含导入计数与备份路径（SET-02：计数是本次新增 / 覆盖的条目数，不是合并后的配置总数）；
        // 备份内容即覆盖前的现文件。
        Assert.Contains("配置已导入：新增 2 项，覆盖 0 项", vm.LastMessage);
        Assert.Contains("原配置已备份为", vm.LastMessage);
        var backup = Assert.Single(Directory.GetFiles(harness.TransferDirectory, "games.json.Import-*.bak"));
        Assert.Equal("""{"schemaVersion":1,"games":[],"antiCheat":[]}""", File.ReadAllText(backup));
        // 两条订阅按合并后的新列表核对重建（各取用自己的回调命令与自己的名单）。
        Assert.Equal(2, harness.WmiManager.CreateCalls.Count);
        var affinity = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.Contains("new.exe", affinity.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, affinity.ConsumerCommandLineTemplate);
        var antiCheat = Assert.Single(harness.WmiManager.CreateCalls,
            r => r.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains("newac.exe", antiCheat.Query);
        // 页面列表随后刷新为新列表。
        await TestWait.UntilAsync(() => !vm.IsBusy, "导入后的页面刷新收敛");
        Assert.Equal(3, vm.Games.Count);
    }

    [Fact]
    public async Task ApplyImport_BackupFailure_KeepsDialogOpenWithoutTouchingCurrentConfig()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        File.WriteAllText(harness.SettingsStore.FilePath, """{"schemaVersion":1,"games":[],"antiCheat":[]}""");
        var source = Path.Combine(harness.TransferDirectory, "incoming.json");
        File.WriteAllText(source, """{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = await vm.PreviewImportAsync(source);
        var before = harness.SettingsStore.Current;

        string? error;
        using (var hold = new FileStream(harness.SettingsStore.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            error = await vm.ApplyImportAsync(preview!);
        }

        // 备份失败即取消：对话框保持打开并展示原因，配置未被修改。
        Assert.NotNull(error);
        Assert.Contains("写入前备份当前配置失败，已取消导入", error);
        // SET-03：写入工作单元在备份阶段取消 —— 只有一次写入尝试，内存状态未被覆盖。
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Same(before, harness.SettingsStore.Current);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(Directory.GetFiles(harness.TransferDirectory, "*.bak"));
    }

    [Fact]
    public async Task ApplyImport_NoDifferences_ReportsWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        var source = Path.Combine(harness.TransferDirectory, "same.json");
        File.WriteAllText(source, """
            {"schemaVersion":1,
             "games":[
               {"Name":"游戏一","Process":"game1.exe","Cpu":3,"Io":3},
               {"Name":"游戏二","Process":"game2.exe","Cpu":6,"Io":2}]}
            """);
        var preview = await vm.PreviewImportAsync(source);

        var error = await vm.ApplyImportAsync(preview!);

        Assert.Equal("导入文件与当前配置没有差异，未修改任何数据", error);
        Assert.Equal("导入文件与当前配置没有差异，未修改任何数据", vm.LastMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task PrepareExportAndPreviewImport_WhileBusy_AreRejectedWithoutSideEffects()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        var source = Path.Combine(harness.TransferDirectory, "incoming.json");
        File.WriteAllText(source, """{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var reload = vm.ReloadCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            Assert.Null(await vm.PrepareExportAsync());
            Assert.Null(await vm.PreviewImportAsync(source));
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await reload;
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    // ---- 本机游戏扫描（FEAT-16：只读折算 + 与预设添加同一条批量写入路径） ----

    /// <summary>扫描零写入：候选与汇总提示条就绪，配置与订阅都不动；页面列表保持原样。</summary>
    [Fact]
    public async Task ScanLocalGames_ReturnsAddableCandidatesAndSummarizesWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameScanner.Found.AddRange(
        [
            new GameInstallCandidate("Counter-Strike 2", "cs2.exe", "Steam", @"C:\Steam\common\cs2"),
            new GameInstallCandidate("Sample", "sample.exe", "Epic", @"C:\Epic\Sample"),
        ]);

        var result = await vm.ScanLocalGamesAsync();

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Addable.Count);
        Assert.Contains("发现 2 项可加入的候选（来源：Steam、Epic）", vm.LastMessage);
        // 扫描不写配置、不动订阅、不改动页面列表。
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(2, vm.Games.Count);
    }

    /// <summary>折算口径：已在列表（含反作弊）与批内重复、准入拒绝分开计数，不把拒绝说成发现。</summary>
    [Fact]
    public async Task ScanLocalGames_FoldsDuplicatesAlreadyListedAndRejected()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameScanner.Found.AddRange(
        [
            new GameInstallCandidate("游戏一", "GAME1.EXE", "WeGame", @"C:\WeGame\游戏一"),
            new GameInstallCandidate("反作弊进程", "sguard.exe", "Steam", @"C:\Steam\sguard"),
            new GameInstallCandidate("重复一", "dup.exe", "Steam", @"C:\A"),
            new GameInstallCandidate("重复二", "DUP.exe", "WeGame", @"C:\B"),
            new GameInstallCandidate("受保护", "svchost.exe", "Steam", @"C:\C"),
        ]);

        var result = await vm.ScanLocalGamesAsync();

        Assert.NotNull(result);
        _ = Assert.Single(result.Addable);
        Assert.Equal(["GAME1.EXE", "sguard.exe"], result.AlreadyListed.Select(candidate => candidate.Process));
        Assert.Equal(["svchost.exe"], result.Rejected);
        Assert.Contains("发现 1 项可加入的候选", vm.LastMessage);
        Assert.Contains("2 项已在列表", vm.LastMessage);
        Assert.Contains("1 项不符合加入条件（svchost.exe）", vm.LastMessage);
    }

    /// <summary>SCAN-01：来源级失败随提示条如实呈现，不把"来源失败"伪装成"未发现"。</summary>
    [Fact]
    public async Task ScanLocalGames_SourceWarnings_AreShownInSummaryWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameScanner.SourceErrors.Add("Steam 库来源扫描失败：注入的来源级失败");

        var result = await vm.ScanLocalGamesAsync();

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Contains("Steam 库来源扫描失败：注入的来源级失败", vm.LastMessage);
        Assert.Contains("未发现可加入的游戏", vm.LastMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    [Fact]
    public async Task ScanLocalGames_NoCandidates_ReportsNotFoundWithoutDialogContent()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var result = await vm.ScanLocalGamesAsync();

        Assert.NotNull(result);
        Assert.True(result.Succeeded);
        Assert.Empty(result.Addable);
        Assert.Equal("扫描完成：未发现可加入的游戏", vm.LastMessage);
    }

    [Fact]
    public async Task ScanLocalGames_WhileBusy_IsRejectedWithoutScanning()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var reload = vm.ReloadCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            Assert.Null(await vm.ScanLocalGamesAsync());
            Assert.Equal(0, harness.GameScanner.Calls);
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await reload;
    }

    /// <summary>确认后的加入与预设添加同一条批量用例：一次落盘 + 已开启订阅立即按新列表核对。</summary>
    [Fact]
    public async Task AddDiscoveredGames_WritesThroughBatchPathAndReconcilesEnabledSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, AffinityCallback());
        harness.WmiManager.CreateCalls.Clear();

        var error = await vm.AddDiscoveredGamesAsync(
            [new GameDefinition { Name = "扫描游戏", Process = "scanned.exe", Cpu = CpuPriority.High, Io = IoPriority.High }]);

        Assert.Null(error);
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.StartsWith("扫描添加完成：新增 1 项", vm.LastMessage);
        // 相关性订阅按新列表核对重建（与预设添加同一条收敛路径）。
        var affinity = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(KnownIdentifiers.GameAffinityWmiFilterName, affinity.FilterName);
        Assert.Contains("scanned.exe", affinity.Query);
        Assert.Equal(3, vm.Games.Count);
    }

    [Fact]
    public async Task AddDiscoveredGames_DuplicateEntry_IsSkippedLikePresets()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        await vm.ReloadCommand.ExecuteAsync(null);

        var error = await vm.AddDiscoveredGamesAsync(
            [new GameDefinition { Name = "游戏一", Process = "GAME1.EXE", Cpu = CpuPriority.High, Io = IoPriority.High }]);

        Assert.Null(error);
        Assert.Equal("扫描添加完成：已存在跳过 1 项（游戏一）", vm.LastMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Equal(2, vm.Games.Count);
    }

    [Fact]
    public async Task AddDiscoveredGames_EmptySelection_ReportsWithoutWriting()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();

        var error = await vm.AddDiscoveredGamesAsync([]);

        Assert.Equal("未选择任何发现的游戏", error);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    /// <summary>
    /// UI-05 判别用例：单条保存（SET-03 写单元：锁等待 + 备份 + 原子替换）经 Task.Run 在线程池
    /// 执行，不阻塞调用线程（红线：All system operations go through Task.Run；注入式 ——
    /// 经假件 OnSave 挂钩捕获执行线程与调用线程对比，不引入真实文件锁竞态）。
    /// </summary>
    [Fact]
    public async Task SaveSingleGame_RunsOnWorkerThread_NotOnCallerThread()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateGamePriorityViewModel();
        var callerThreadId = Environment.CurrentManagedThreadId;
        int? saveThreadId = null;
        harness.SettingsStore.OnSave = _ =>
        {
            saveThreadId = Environment.CurrentManagedThreadId;
            return SettingsSaveResult.Ok;
        };

        var error = await vm.AddGameAsync(ThirdGame());

        Assert.Null(error);
        Assert.NotNull(saveThreadId);
        Assert.NotEqual(callerThreadId, saveThreadId!.Value);
    }
}
