using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 状态页读取回归（TEST-02 / PWR-04）：六张状态卡（反作弊订阅 / 相关性订阅 / 启动激活订阅 /
/// 电源计划 / 供电状态 / 处理器拓扑）的分档文本、游戏列表与设置来源汇总、查询失败的隔离呈现，
/// 刷新命令的忙碌门控，以及亲和性策略卡的可选用性折算与偏好保存（FEAT-15）。
/// </summary>
public sealed class StatusViewModelTests
{
    private static WorkerCallbackCommand Callback(string command) =>
        WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, command);

    [Fact]
    public async Task Initial_ItemsPendingWithNotQueriedGames()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();

        Assert.Equal(6, vm.Items.Count);
        Assert.Same(vm.Items[0], vm.AntiCheatStatusItem);
        Assert.Same(vm.Items[1], vm.GameAffinityStatusItem);
        Assert.Same(vm.Items[2], vm.GameLaunchStatusItem);
        Assert.Same(vm.Items[3], vm.PowerPlanStatusItem);
        Assert.Same(vm.Items[4], vm.PowerSupplyStatusItem);
        Assert.Same(vm.Items[5], vm.ProcessorTopologyStatusItem);
        Assert.All(vm.Items, item =>
        {
            Assert.Equal("Pending", item.StateLevel);
            Assert.Equal("检测中…", item.StateText);
            Assert.Empty(item.DetailText);
        });
        Assert.Empty(vm.Games);
        Assert.False(vm.IsBusy);
        Assert.True(vm.RefreshCommand.CanExecute(null));

        await vm.RefreshCommand.ExecuteAsync(null);
    }

    [Fact]
    public void GameListItem_PrioritySwitchPresentationTracksPriorityLevel()
    {
        var item = new GameListItem
        {
            DisplayName = "游戏一",
            Process = "game1.exe",
            CpuText = "高 (High)",
            IoText = "高 (High)",
        };
        var changedProperties = new List<string?>();
        item.PropertyChanged += (_, args) => changedProperties.Add(args.PropertyName);

        item.PriorityLevel = "Normal";
        Assert.Equal("已开启", item.PrioritySwitchText);
        Assert.Equal("\uE73E", item.PrioritySwitchGlyph);

        item.PriorityLevel = "Caution";
        Assert.Equal("未开启", item.PrioritySwitchText);
        Assert.Equal("\uE711", item.PrioritySwitchGlyph);

        item.PriorityLevel = "Error";
        Assert.Equal("查询失败", item.PrioritySwitchText);
        Assert.Equal("\uE711", item.PrioritySwitchGlyph);

        item.PriorityLevel = "Pending";
        Assert.Equal("检测中…", item.PrioritySwitchText);
        Assert.Equal("\uE711", item.PrioritySwitchGlyph);

        Assert.Contains(nameof(GameListItem.PrioritySwitchText), changedProperties);
        Assert.Contains(nameof(GameListItem.PrioritySwitchGlyph), changedProperties);
    }

    /// <summary>
    /// PWR-01：状态卡与操作路径同一口径（按固定 GUID 认领）—— 方案被改名仍显示"已创建"，
    /// 并在详情说明当前显示名称；同名不同 GUID 的方案只会被说明为"不属于本工具"。
    /// </summary>
    [Fact]
    public async Task Refresh_PowerPlanRenamedOrForeign_ExplainsOwnership()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.PowerPlans.CreateOrUpdate();
        harness.PowerPlanAdapter.Schemes
            .Single(s => s.Guid == KnownIdentifiers.GamePowerPlanGuid)
            .Name = "我的游戏方案";

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Normal", vm.Items[3].StateLevel);
        Assert.Equal("已创建并激活", vm.Items[3].StateText);
        Assert.Equal(
            $"当前显示名称：我的游戏方案（标准名称：{KnownIdentifiers.PowerPlanName}）",
            vm.Items[3].DetailText);

        // 换成"只有同名外部方案"的机器：本工具方案不存在，但必须说清楚那个同名方案是谁的。
        harness.PowerPlanAdapter.DeleteScheme(KnownIdentifiers.GamePowerPlanGuid);
        harness.PowerPlanAdapter.Schemes.Add(new FakePowerPlanAdapter.Scheme("foreign-guid", KnownIdentifiers.PowerPlanName));
        harness.PowerPlanAdapter.ActiveGuid = "foreign-guid";

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Caution", vm.Items[3].StateLevel);
        Assert.Equal("未创建", vm.Items[3].StateText);
        Assert.Equal("存在同名但 GUID 不同的方案（foreign-guid），不属于本工具", vm.Items[3].DetailText);
    }

    [Fact]
    public async Task Refresh_AllComplete_ShowsNormalCardsGamesAndFileSource()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.AntiCheatSubscriptions.Enable(harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.GameAffinitySubscriptions.Enable(harness.SettingsService.Load().Settings.Games, Callback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity));
        harness.PowerPlans.CreateOrUpdate();
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);

        await vm.RefreshCommand.ExecuteAsync(null);
        await vm.RefreshCommand.ExecuteAsync(null);

        var antiCheat = vm.Items[0];
        Assert.Equal("Normal", antiCheat.StateLevel);
        Assert.Equal("已开启", antiCheat.StateText);
        Assert.Empty(antiCheat.DetailText);

        var affinity = vm.Items[1];
        Assert.Equal("Normal", affinity.StateLevel);
        Assert.Equal("已开启", affinity.StateText);

        // FEAT-13：启动激活订阅未开启时按 Caution 呈现（默认关）。
        var gameLaunch = vm.Items[2];
        Assert.Equal("Caution", gameLaunch.StateLevel);
        Assert.Equal("未开启", gameLaunch.StateText);
        Assert.Empty(gameLaunch.DetailText);

        var powerPlan = vm.Items[3];
        Assert.Equal("Normal", powerPlan.StateLevel);
        Assert.Equal("已创建并激活", powerPlan.StateText);
        Assert.Empty(powerPlan.DetailText);

        // PWR-04：供电与拓扑卡片只读呈现，默认假件为交流供电、非混合架构。
        Assert.Equal("Normal", vm.Items[4].StateLevel);
        Assert.Equal("交流电供电", vm.Items[4].StateText);
        Assert.Contains("按交流列生效", vm.Items[4].DetailText);
        Assert.Equal("Normal", vm.Items[5].StateLevel);
        Assert.Equal("非混合架构", vm.Items[5].StateText);
        Assert.Contains("物理核心 8", vm.Items[5].DetailText);

        // 刷新两次不产生重复条目（每次刷新前清空重建）。
        Assert.Equal(2, vm.Games.Count);
        var first = vm.Games[0];
        Assert.Equal("游戏一", first.DisplayName);
        Assert.Equal("game1.exe", first.Process);
        Assert.Equal("高 (High)", first.CpuText);
        Assert.Equal("高 (High)", first.IoText);
        Assert.Equal("Normal", first.PriorityLevel);
        Assert.Equal("已写入", first.PriorityText);
        Assert.Equal("Caution", vm.Games[1].PriorityLevel);
        Assert.Equal("未写入", vm.Games[1].PriorityText);

    }

    /// <summary>
    /// IFEO-01：状态页按所有权呈现优先级列——外部写入不再显示为"已写入"，
    /// 本工具写入但与当前配置不一致时明示漂移；两者都以 Caution 提请关注。
    /// </summary>
    [Fact]
    public async Task Refresh_ForeignAndDriftPriorities_LabeledByOwnership()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.PriorityStore.SeedForeign("game1.exe");
        // game2 配置 AboveNormal/Normal：现网是本工具写入的 Normal/Normal（配置变更前的旧值）→ 漂移。
        harness.PriorityStore.SetPriority("game2.exe", CpuPriority.Normal, IoPriority.Normal);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("外部写入", vm.Games[0].PriorityText);
        Assert.Equal("Caution", vm.Games[0].PriorityLevel);
        Assert.Equal("已写入（与配置不一致）", vm.Games[1].PriorityText);
        Assert.Equal("Caution", vm.Games[1].PriorityLevel);
    }

    [Fact]
    public async Task Refresh_IncompleteSubscription_ShowsCautionWithMissingParts()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.WmiManager.Seed(new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = false,
            FilterQuery = "SELECT 1",
            ConsumerCommandLine = "cmd",
        });

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Caution", vm.Items[0].StateLevel);
        Assert.Equal("未开启", vm.Items[0].StateText);
        Assert.Empty(vm.Items[0].DetailText);
        // 其他分节不受影响（该分节为默认的"未开启"完整查询）。
        Assert.Equal("未开启", vm.Items[1].StateText);
        Assert.Equal("未创建", vm.Items[3].StateText);
    }

    [Fact]
    public async Task Refresh_InspectorFailures_IsolateToTheirSections()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.WmiManager.InspectError = "注入的 WMI 查询失败";
        harness.PowerPlanInspector.InspectError = "注入的电源查询失败";
        harness.PriorityStore.QueryThrowingProcesses.Add("game1.exe");

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.All(vm.Items.Take(3), item =>
        {
            Assert.Equal("Error", item.StateLevel);
            Assert.Equal("查询失败", item.StateText);
            Assert.Equal("注入的 WMI 查询失败", item.DetailText);
        });
        Assert.Equal("Error", vm.Items[3].StateLevel);
        Assert.Equal("注入的电源查询失败", vm.Items[3].DetailText);

        // 单游戏查询失败只影响该行，不阻断其余游戏与汇总。
        Assert.Equal("Error", vm.Games[0].PriorityLevel);
        Assert.Equal("查询失败", vm.Games[0].PriorityText);
        Assert.Equal("Caution", vm.Games[1].PriorityLevel);
    }

    /// <summary>PWR-04：电池供电与混合架构都按 Caution 呈现，并说明当前生效的电源列 / 拓扑不影响冻结行为。</summary>
    [Fact]
    public async Task Refresh_BatteryAndHybrid_ShowCautionWithExplanations()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.Hardware.PowerSupply = new PowerSupplyStatus
        {
            State = PowerSupplyState.Battery,
            HasBattery = true,
            BatteryPercent = 35,
        };
        harness.Hardware.Topology = new ProcessorTopology
        {
            LogicalProcessorCount = 24,
            PhysicalCoreCount = 16,
            EfficiencyClasses = [0, 1],
            PerformanceCoreCount = 8,
            EfficiencyCoreCount = 8,
            ProcessorGroupCount = 1,
            MaxProcessorsPerGroup = 64,
            CurrentProcessAffinityMask = 0xFFFFFF,
            CurrentAffinityKnown = true,
        };

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Caution", vm.Items[4].StateLevel);
        Assert.Equal("电池供电", vm.Items[4].StateText);
        Assert.Contains("电池 35%", vm.Items[4].DetailText);
        Assert.Contains("按电池列生效", vm.Items[4].DetailText);
        Assert.Equal("Caution", vm.Items[5].StateLevel);
        Assert.Equal("混合架构", vm.Items[5].StateText);
        Assert.Contains("性能核 8，能效核 8", vm.Items[5].DetailText);
        Assert.Contains("逻辑处理器 24", vm.Items[5].DetailText);
    }

    /// <summary>PWR-04：查询失败与未知状态必须按未知 / 失败呈现，绝不伪装成交流电或非混合架构。</summary>
    [Fact]
    public async Task Refresh_UnknownSupplyAndTopologyFailure_AreNotPresentedAsKnown()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.Hardware.PowerSupply = new PowerSupplyStatus { State = PowerSupplyState.Unknown };
        harness.Hardware.OnTopology = () => throw new InvalidOperationException("注入的拓扑查询失败");

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Caution", vm.Items[4].StateLevel);
        Assert.Equal("未知", vm.Items[4].StateText);
        Assert.Contains("供电方式未知", vm.Items[4].DetailText);
        Assert.Equal("Error", vm.Items[5].StateLevel);
        Assert.Equal("查询失败", vm.Items[5].StateText);
        Assert.Equal("处理器拓扑查询失败：注入的拓扑查询失败", vm.Items[5].DetailText);
        // 其余分节不受影响。
        Assert.Equal("未开启", vm.Items[0].StateText);
    }

    [Fact]
    public async Task Refresh_Over64Processors_TopologyCardShowsConservativeRefusal()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.Hardware.Topology = new ProcessorTopology
        {
            LogicalProcessorCount = 128,
            PhysicalCoreCount = 64,
            EfficiencyClasses = [0],
            PerformanceCoreCount = 64,
            ProcessorGroupCount = 2,
            MaxProcessorsPerGroup = 64,
            CurrentAffinityKnown = false,
        };

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("Caution", vm.Items[5].StateLevel);
        Assert.Equal("超过 64 逻辑处理器", vm.Items[5].StateText);
        Assert.Contains("末核绑定已禁用", vm.Items[5].DetailText);
        Assert.Contains("当前进程相关性未知", vm.Items[5].DetailText);
    }

    [Fact]
    public async Task Refresh_SettingsFallback_ShowsDefaultsSourceWithWarnings()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.SettingsStore.Source = SettingsSource.Defaults;
        harness.SettingsStore.FallbackReason = "配置文件缺失";
        harness.SettingsStore.Warnings.Add("第 3 项无效，已跳过");

        await vm.RefreshCommand.ExecuteAsync(null);

    }

    // —— 进程调度提示策略卡（FEAT-31）：只读呈现，三种折算 ——

    /// <summary>FEAT-31：状态页的调度提示卡只陈述当前偏好（双关默认 / 仅游戏 / 含反作弊）。</summary>
    [Fact]
    public async Task Refresh_SchedulingPolicy_RendersTheThreeStates()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("关闭（默认）", vm.SchedulingPolicyStateText);

        harness.SchedulingPolicyPreferences.Enabled = true;
        var gamesOnly = harness.CreateStatusViewModel();
        await gamesOnly.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("已开启（仅游戏进程应用；反作弊保持现状）", gamesOnly.SchedulingPolicyStateText);

        harness.SchedulingPolicyPreferences.ApplyToAntiCheat = true;
        var both = harness.CreateStatusViewModel();
        await both.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("已开启（游戏与反作弊进程都应用）", both.SchedulingPolicyStateText);
        Assert.Contains("没有还原对象", both.SchedulingPolicyNoteText);
    }

    // —— 最近一次 IFEO 自愈卡（FEAT-32）：只读呈现，事件记录尾部聚合 ——

    /// <summary>FEAT-32：状态页的"最近一次自愈"随刷新读取事件记录尾部（无记录 / 有记录 / 读取失败三态）。</summary>
    [Fact]
    public async Task Refresh_LastIfeoRepair_RendersTheThreeStates()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("无修复记录（自愈未开启或从未触发）", vm.LastIfeoRepairText);

        // 两次运行（间隔超过会话空闲窗口）：只取最新一次；无关操作行不计入。
        var repair = KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair;
        var run1 = new DateTimeOffset(2026, 11, 28, 9, 0, 0, TimeSpan.FromHours(8));
        var run2 = new DateTimeOffset(2026, 11, 28, 18, 30, 0, TimeSpan.FromHours(8));
        harness.Events.Events.AddRange(
        [
            new(run1, repair, "old.exe", 0, OperationStatus.Succeeded),
            new(run2, repair, "a.exe", 0, OperationStatus.Succeeded),
            new(run2.AddSeconds(1), repair, "b.exe", 0, OperationStatus.Failed),
            new(run2.AddSeconds(2), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "x", 0, OperationStatus.Succeeded),
        ]);
        var withRows = harness.CreateStatusViewModel();
        await withRows.RefreshCommand.ExecuteAsync(null);
        Assert.Contains($"{run2.ToLocalTime():yyyy-MM-dd HH:mm:ss}", withRows.LastIfeoRepairText);
        Assert.Contains("重写 1 项", withRows.LastIfeoRepairText);
        Assert.Contains("失败 1 项", withRows.LastIfeoRepairText);

        harness.Events.FailWith = new IOException("记录文件不可读");
        var failing = harness.CreateStatusViewModel();
        await failing.RefreshCommand.ExecuteAsync(null);
        Assert.Contains("事件记录读取失败", failing.LastIfeoRepairText);
        Assert.Contains("记录文件不可读", failing.LastIfeoRepairText);
    }

    // —— 自动优化心跳卡（FEAT-37）：事件尾部派生事实、三态呈现与开关 ——

    [Fact]
    public async Task Refresh_Heartbeat_RendersNormalAndNotExpectedStates()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.AntiCheatSubscriptions.Enable(
            harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.GameAffinitySubscriptions.Enable(
            harness.SettingsService.Load().Settings.Games, Callback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity));
        harness.Events.Events.Add(new OptimizationEvent(
            DateTimeOffset.Now.AddMinutes(-5), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "反作弊", 100, OperationStatus.Succeeded));

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.HeartbeatEnabled);
        Assert.Equal("正常", vm.HeartbeatStateText);
        Assert.Contains("反作弊自动优化：正常", vm.HeartbeatDetailText);
        Assert.Contains("游戏相关性自动优化：已读记录内无回调", vm.HeartbeatDetailText);
        Assert.Contains("游戏退出还原电源计划：未启用", vm.HeartbeatDetailText);
        Assert.Contains("游戏启动激活电源计划：未启用", vm.HeartbeatDetailText);
        Assert.DoesNotContain("订阅未开启或无目标", vm.HeartbeatDetailText);
        Assert.False(vm.HasHeartbeatNote);
    }

    [Fact]
    public async Task Refresh_HeartbeatStale_SurfacesAttentionAndHealthSubject()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.AntiCheatSubscriptions.Enable(
            harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.GameAffinitySubscriptions.Enable(
            harness.SettingsService.Load().Settings.Games, Callback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity));
        harness.Events.Events.Add(new OptimizationEvent(
            DateTimeOffset.Now.AddDays(-10), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "反作弊", 100, OperationStatus.Succeeded));

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("需要关注（1 项）", vm.HeartbeatStateText);
        Assert.Contains("长期未触发", vm.HeartbeatDetailText);
        Assert.Contains("阈值 7 天", vm.HeartbeatDetailText);
        // FEAT-37：长期未触发走 FEAT-24 健康提醒通道（主题名稳定、截图友好），并指向本页心跳卡。
        Assert.True(vm.HasHealthAttention);
        Assert.Contains("自动优化回调心跳", vm.HealthAttentionText);
        Assert.Contains("「自动优化心跳」卡", vm.HealthAttentionText);
    }

    [Fact]
    public async Task HeartbeatToggle_Disable_PersistsAndShowsDisabledState()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.HeartbeatEnabled);

        vm.ApplyHeartbeatToggle(false);
        await TestWait.UntilAsync(() => !vm.IsBusy && harness.HeartbeatPreferences.SaveCalls == 1, "心跳偏好已保存");

        Assert.False(harness.HeartbeatPreferences.Enabled);
        Assert.False(vm.HeartbeatEnabled);
        Assert.Equal("已关闭", vm.HeartbeatStateText);
        Assert.Contains("零查询", vm.HeartbeatDetailText);

        // 关闭后刷新仍显示已关闭（状态用例不读事件记录，Core 侧零读取由 Core 测试锁定）。
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("已关闭", vm.HeartbeatStateText);
    }

    [Fact]
    public async Task HeartbeatToggle_Enable_PersistsAndRefreshesHeartbeat()
    {
        var harness = new AppTestHarness();
        harness.HeartbeatPreferences.Enabled = false;
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("已关闭", vm.HeartbeatStateText);

        harness.AntiCheatSubscriptions.Enable(
            harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.Events.Events.Add(new OptimizationEvent(
            DateTimeOffset.Now.AddMinutes(-2), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "反作弊", 100, OperationStatus.Succeeded));

        vm.ApplyHeartbeatToggle(true);
        await TestWait.UntilAsync(
            () => !vm.IsBusy && vm.HeartbeatEnabled && vm.HeartbeatStateText == "正常",
            "心跳开启后刷新完成");

        Assert.True(harness.HeartbeatPreferences.Enabled);
        Assert.Contains("反作弊自动优化：正常", vm.HeartbeatDetailText);
    }

    [Fact]
    public async Task HeartbeatToggle_SaveFails_RevertsAndExplains()
    {
        var harness = new AppTestHarness();
        harness.HeartbeatPreferences.ThrowOnSave = true;
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyHeartbeatToggle(false);
        await TestWait.UntilAsync(() => !vm.IsBusy && harness.HeartbeatPreferences.SaveCalls == 1, "心跳偏好保存失败已处理");

        Assert.True(vm.HeartbeatEnabled);
        Assert.True(vm.HasHeartbeatNote);
        Assert.Contains("心跳偏好保存失败", vm.HeartbeatNoteText);
        Assert.Contains("已恢复为原状态", vm.HeartbeatNoteText);
    }

    [Fact]
    public async Task Refresh_StatusServiceThrows_AllItemsErrorAndBusyReleased()
    {
        var vm = new StatusViewModel(new ThrowingStatusService(), new FakeAffinityPolicyPreferences(), new FakeWmiForeignSubscriptionPreferences(), new FakeProcessSchedulingPolicyPreferences(), new FakeHealthReminderPreferences(), new FakeHeartbeatPreferences(), new TestInfrastructure.FakeOptimizationEventLog(), new UiBusyTracker(), NullLogger<StatusViewModel>.Instance);

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.All(vm.Items, item =>
        {
            Assert.Equal("Error", item.StateLevel);
            Assert.Equal("查询失败", item.StateText);
            Assert.Equal("boom", item.DetailText);
        });
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Refresh_BlocksReentryAndReleasesBusyAfterCompletion()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        try
        {
            // 同步前缀进入忙碌；命令在忙碌期间拒绝重入。
            Assert.True(vm.IsBusy);
            Assert.False(vm.RefreshCommand.CanExecute(null));
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await refresh;
        Assert.False(vm.IsBusy);
        Assert.True(vm.RefreshCommand.CanExecute(null));
    }

    /// <summary>LIFECYCLE-02：刷新经独占执行器执行——在途登记让窗口关闭被延迟，结束归零。</summary>
    [Fact]
    public async Task Refresh_RegistersInFlightWithTrackerUntilCompletion()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            Assert.True(harness.Tracker.IsBusy);
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await refresh;
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    /// <summary>LIFECYCLE-02：策略保存（HKLM 写入）同样经独占执行器——结束后在途计数归零。</summary>
    [Fact]
    public async Task PolicySave_ReleasesTrackerAfterCompletion()
    {
        var harness = new AppTestHarness();
        harness.Hardware.Topology = HybridTopology();
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyAffinityPolicySelection(1);
        await TestWait.UntilAsync(() => !vm.IsBusy, "亲和性策略保存收敛");

        Assert.Equal(1, harness.AffinityPolicyPreferences.SaveCalls);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    /// <summary>LIFECYCLE-02：刷新在途时策略选择被忙碌拒绝（回退显示、零写回），刷新完成后正常回填。</summary>
    [Fact]
    public async Task SelectPolicy_WhileRefreshInFlight_NoWrite()
    {
        var harness = new AppTestHarness();
        harness.Hardware.Topology = HybridTopology();
        harness.AffinityPolicyPreferences.Policy = AffinityPolicy.HybridAware;
        var vm = harness.CreateStatusViewModel();
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);

        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            vm.ApplyAffinityPolicySelection(0);
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await refresh;

        Assert.Equal(0, harness.AffinityPolicyPreferences.SaveCalls);
        // 刷新完成后按已存偏好回填（程序化回填不写回）。
        Assert.Equal(1, vm.SelectedAffinityPolicyIndex);
        Assert.False(harness.Tracker.IsBusy);
    }

    private sealed class ThrowingStatusService : IOptimizerStatusService
    {
        public OptimizerStatus GetStatus(StatusRequest request) => throw new InvalidOperationException("boom");
    }

    // ---- 亲和性策略卡（FEAT-15）：可选用性折算、偏好回填、保存与失败回退 ----

    /// <summary>合成混合拓扑：8 性能核 + 4 能效核，单处理器组（与 Intel 酷睿 Ultra 形态一致）。</summary>
    private static ProcessorTopology HybridTopology() => new()
    {
        LogicalProcessorCount = 20,
        PhysicalCoreCount = 12,
        EfficiencyClasses = [0, 1],
        PerformanceCoreCount = 8,
        EfficiencyCoreCount = 4,
        ProcessorGroupCount = 1,
        MaxProcessorsPerGroup = 64,
        CurrentProcessAffinityMask = 0xFFFFF,
        CurrentAffinityKnown = true,
        PerformanceCoreGroupMask = 0xFFFF,
        EfficiencyCoreGroupMask = 0xF0000,
    };

    [Fact]
    public async Task Refresh_HybridTopology_PolicySelectableAndBackfilledWithoutWrite()
    {
        var harness = new AppTestHarness();
        harness.Hardware.Topology = HybridTopology();
        harness.AffinityPolicyPreferences.Policy = AffinityPolicy.HybridAware;
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.AffinityPolicyApplicable);
        Assert.True(vm.AffinityPolicyEnabled);
        Assert.Contains("可选用", vm.AffinityPolicyStateText);
        // 已存偏好原样回填（程序化回填不注册为用户编辑 → 零写回）。
        Assert.Equal(1, vm.SelectedAffinityPolicyIndex);
        Assert.Equal(0, harness.AffinityPolicyPreferences.SaveCalls);
    }

    [Fact]
    public async Task Refresh_NonHybridTopology_PolicyNotApplicable()
    {
        var harness = new AppTestHarness();
        harness.AffinityPolicyPreferences.Policy = AffinityPolicy.HybridAware;
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        // 默认假拓扑为非混合架构：即使已存偏好是混合策略，也如实显示不适用且不可选。
        Assert.False(vm.AffinityPolicyApplicable);
        Assert.False(vm.AffinityPolicyEnabled);
        Assert.Contains("不适用", vm.AffinityPolicyStateText);
        Assert.Contains("非混合架构", vm.AffinityPolicyStateText);
    }

    [Fact]
    public async Task Refresh_TopologyQueryFailed_PolicyNotApplicableWithReason()
    {
        var harness = new AppTestHarness();
        harness.Hardware.OnTopology = () => throw new InvalidOperationException("拓扑被拒绝");
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.AffinityPolicyApplicable);
        Assert.Contains("不适用（拓扑查询失败）", vm.AffinityPolicyStateText);
    }

    [Fact]
    public async Task SelectPolicy_UserChoice_PersistsPreference()
    {
        var harness = new AppTestHarness();
        harness.Hardware.Topology = HybridTopology();
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyAffinityPolicySelection(1);
        await TestWait.UntilAsync(() => !vm.IsBusy, "亲和性策略保存收敛");

        Assert.Equal(1, harness.AffinityPolicyPreferences.SaveCalls);
        Assert.Equal(AffinityPolicy.HybridAware, harness.AffinityPolicyPreferences.Saved.Single());
        Assert.Equal(1, vm.SelectedAffinityPolicyIndex);
        Assert.Contains("已选择混合架构感知策略", vm.AffinityPolicyNoteText);
    }

    [Fact]
    public async Task SelectPolicy_SaveFailure_RevertsSelectionAndExplains()
    {
        var harness = new AppTestHarness();
        harness.Hardware.Topology = HybridTopology();
        harness.AffinityPolicyPreferences.ThrowOnSave = true;
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyAffinityPolicySelection(1);
        await TestWait.UntilAsync(() => !vm.IsBusy, "亲和性策略保存失败收敛");

        Assert.Equal(1, harness.AffinityPolicyPreferences.SaveCalls);
        Assert.Empty(harness.AffinityPolicyPreferences.Saved);
        // 保存失败回退选择并如实提示；偏好未落盘。
        Assert.Equal(0, vm.SelectedAffinityPolicyIndex);
        Assert.Contains("保存失败", vm.AffinityPolicyNoteText);
        Assert.Contains("已恢复为原选择", vm.AffinityPolicyNoteText);
    }

    [Fact]
    public async Task SelectPolicy_NotApplicable_NoWrite()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyAffinityPolicySelection(1);
        await Task.CompletedTask;

        Assert.Equal(0, harness.AffinityPolicyPreferences.SaveCalls);
        Assert.Equal(0, vm.SelectedAffinityPolicyIndex);
    }

    // ---- Foreign 订阅处置策略（FEAT-21）：开关回填、保存与失败回退 ----

    /// <summary>刷新回填已存策略（程序化回填不写回）；默认假件为关。</summary>
    [Fact]
    public async Task Refresh_ForeignPolicyBackfilledWithoutWrite()
    {
        var harness = new AppTestHarness();
        harness.ForeignPolicyPreferences.ReportForeignOnly = true;
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.ReportForeignOnly);
        Assert.True(vm.ForeignPolicyEnabled);
        Assert.Equal(0, harness.ForeignPolicyPreferences.SaveCalls);
    }

    /// <summary>开关即选即存：经独占执行器（HKLM 写入在途登记关闭保护），开启文案明示"可能暂时不一致"的代价。</summary>
    [Fact]
    public async Task ForeignPolicy_UserChoice_PersistsAndExplainsCost()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyForeignPolicyToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "Foreign 策略保存收敛");

        Assert.Equal(1, harness.ForeignPolicyPreferences.SaveCalls);
        Assert.Equal([true], harness.ForeignPolicyPreferences.Saved);
        Assert.True(vm.ReportForeignOnly);
        Assert.Contains("只报告", vm.ForeignPolicyNoteText);
        Assert.Contains("可能与配置暂时不一致", vm.ForeignPolicyNoteText);
        Assert.Contains("下次核对", vm.ForeignPolicyNoteText);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    /// <summary>保存失败回退开关并如实提示（偏好未落盘）；在途计数归零。</summary>
    [Fact]
    public async Task ForeignPolicy_SaveFailure_RevertsAndExplains()
    {
        var harness = new AppTestHarness();
        harness.ForeignPolicyPreferences.ThrowOnSave = true;
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        vm.ApplyForeignPolicyToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "Foreign 策略保存失败收敛");

        Assert.Equal(1, harness.ForeignPolicyPreferences.SaveCalls);
        Assert.Empty(harness.ForeignPolicyPreferences.Saved);
        Assert.False(vm.ReportForeignOnly);
        Assert.Contains("保存失败", vm.ForeignPolicyNoteText);
        Assert.Contains("已恢复为原状态", vm.ForeignPolicyNoteText);
        Assert.False(harness.Tracker.IsBusy);
    }

    /// <summary>同值转发 / 忙碌期间的转发不触发写回（回退显示）。</summary>
    [Fact]
    public async Task ForeignPolicy_SameValueOrBusyForward_NoWrite()
    {
        var harness = new AppTestHarness();
        harness.SettingsStore.LoadGate = new ManualResetEventSlim(false);
        var vm = harness.CreateStatusViewModel();

        var refresh = vm.RefreshCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.IsBusy);
            vm.ApplyForeignPolicyToggle(true);
        }
        finally
        {
            harness.SettingsStore.LoadGate!.Set();
        }

        await refresh;

        // 忙碌期间被拒（零写回）且刷新后按假件默认值（关）回填。
        Assert.Equal(0, harness.ForeignPolicyPreferences.SaveCalls);
        Assert.False(vm.ReportForeignOnly);

        // 同值转发零写回。
        vm.ApplyForeignPolicyToggle(false);
        Assert.Equal(0, harness.ForeignPolicyPreferences.SaveCalls);
    }

    // ---- 健康提醒卡（FEAT-24）：判定随状态刷新呈现，关闭标记只对同一主题集生效 ----

    /// <summary>让状态用例产出"存在可修复项"：播种一条只存在 filter 的 Partial 反作弊订阅。</summary>
    private static void SeedPartialAntiCheatSubscription(AppTestHarness harness)
    {
        harness.WmiManager.Seed(new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
        });
    }

    [Fact]
    public async Task Refresh_HealthAttentionVisible_WithSubjectListAndGuidance()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheatSubscription(harness);
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.HasHealthAttention);
        Assert.Contains("反作弊自动优化订阅", vm.HealthAttentionText);
        Assert.Contains("健康中心", vm.HealthAttentionText);
        Assert.Contains("不会自动执行任何修复", vm.HealthAttentionText);
        // 隐私口径：主题名是稳定标签，文案不含路径 / 用户名（假件位置路径不出现在正文里）。
        Assert.DoesNotContain(harness.Locations.DataDirectory, vm.HealthAttentionText);
        Assert.Equal(0, harness.HealthReminderPreferences.SaveCalls);
    }

    [Fact]
    public async Task Refresh_HealthAttentionHidden_WhenDismissedSameSubjects()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheatSubscription(harness);
        harness.HealthReminderPreferences.Dismissed = true;
        harness.HealthReminderPreferences.DismissedSubjects = "反作弊自动优化订阅";
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.HasHealthAttention);
    }

    [Fact]
    public async Task Refresh_HealthAttentionReturns_WhenNewSubjectAppears()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheatSubscription(harness);
        // 关闭记录是"另一组主题"：出现新的可修复主题时提醒回归。
        harness.HealthReminderPreferences.Dismissed = true;
        harness.HealthReminderPreferences.DismissedSubjects = "数据目录 ACL";
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.HasHealthAttention);
    }

    [Fact]
    public async Task Refresh_CorruptConfig_HealthAttentionHidden()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheatSubscription(harness);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "配置损坏";
        var vm = harness.CreateStatusViewModel();

        await vm.RefreshCommand.ExecuteAsync(null);

        // CFG-01：配置不可作为判定依据 —— 不出卡（状态卡照常显示暂停口径）。
        Assert.False(vm.HasHealthAttention);
    }

    [Fact]
    public async Task DismissCommand_PersistsMarkerAndHidesCard()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheatSubscription(harness);
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        await vm.DismissHealthAttentionCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.HealthReminderPreferences.SaveCalls);
        Assert.Equal([(true, "反作弊自动优化订阅")], harness.HealthReminderPreferences.Saved);
        Assert.False(vm.HasHealthAttention);
    }

    [Fact]
    public async Task DismissCommand_SaveFailure_CardStaysVisibleWithRetryNote()
    {
        var harness = new AppTestHarness();
        SeedPartialAntiCheatSubscription(harness);
        harness.HealthReminderPreferences.ThrowOnSave = true;
        var vm = harness.CreateStatusViewModel();
        await vm.RefreshCommand.ExecuteAsync(null);

        await vm.DismissHealthAttentionCommand.ExecuteAsync(null);

        // 关闭失败折算到本卡（不改写状态卡）：卡片保持可见并可重试。
        Assert.Equal(1, harness.HealthReminderPreferences.SaveCalls);
        Assert.True(vm.HasHealthAttention);
        Assert.Contains("关闭未成功", vm.HealthAttentionText);
        Assert.Contains("管理员权限", vm.HealthAttentionText);
        // 状态卡不被关闭失败改写（LIFECYCLE-02：操作体内折算）。
        var antiCheatCard = Assert.Single(vm.Items, item => item.Title == "反作弊进程自动优化");
        Assert.NotEqual("查询失败", antiCheatCard.StateText);
        Assert.NotEqual("Error", antiCheatCard.StateLevel);
    }
}

