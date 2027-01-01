using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 自动优化页交互回归（TEST-02）：开关三态（未知 / 已知回填 / 操作中禁用）、订阅开关的
/// 转发与拒绝语义、立即优化结果文案、一键全开的步骤进度 / 取消 / 撤销。全部经由内存
/// 假件驱动真实 Core 用例，不触碰系统状态。
/// </summary>
public sealed class AutoOptimizeViewModelTests
{
    /// <summary>FEAT-14：基线快照说明前缀（文件名带时间戳，精确断言只到前缀；完整文案在基线专项用例核对）。</summary>
    private const string BaselineNotePrefix = "；已自动创建基线快照 state-baseline-";

    private static WorkerCallbackCommand Callback(string command) =>
        WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, command);

    [Fact]
    public async Task Initial_StatesUnknown_TogglesAndImmediateDisabled()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        Assert.False(vm.StatesKnown);
        Assert.False(vm.CanToggle);
        Assert.False(vm.AntiCheatOn);
        Assert.False(vm.GameAffinityOn);
        Assert.False(vm.PowerPlanOn);
        Assert.False(vm.GameExitOn);
        Assert.Empty(vm.LastMessage);
        Assert.Empty(vm.OneClickSteps);
        Assert.False(vm.OneClickRunning);
        Assert.False(vm.HasRevertableSteps);
        Assert.True(vm.RunOneClickCommand.CanExecute(null));
        Assert.False(vm.CancelOneClickCommand.CanExecute(null));
        Assert.False(vm.RevertOneClickCommand.CanExecute(null));

        await vm.RefreshStatesCommand.ExecuteAsync(null);
    }

    [Fact]
    public async Task RefreshStates_BackfillsTogglesAndDetailsFromSystem()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.AntiCheatSubscriptions.Enable(harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.StatesKnown);
        Assert.True(vm.CanToggle);
        Assert.True(vm.AntiCheatOn);
        Assert.False(vm.GameAffinityOn);
        Assert.False(vm.PowerPlanOn);
    }

    [Fact]
    public async Task RefreshStates_PowerPlanCreatedButInactive_KeepsToggleOff()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.PowerPlans.CreateOrUpdate();
        harness.PowerPlanAdapter.ActiveGuid = KnownIdentifiers.BalancedPowerPlanGuid;

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.False(vm.PowerPlanOn);
    }

    /// <summary>PWR-04：电池供电不影响开关回填；当前生效电源列由状态页与诊断报告呈现。</summary>
    [Fact]
    public async Task RefreshStates_PowerPlanOnBattery_KeepsToggleOn()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.PowerPlans.CreateOrUpdate();
        harness.Hardware.PowerSupply = new PowerSupplyStatus
        {
            State = PowerSupplyState.Battery,
            HasBattery = true,
            BatteryPercent = 60,
        };

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.PowerPlanOn);
    }

    /// <summary>PWR-01：方案被改名仍按固定 GUID 认领，开关照常回填。</summary>
    [Fact]
    public async Task RefreshStates_PowerPlanRenamed_StillRecognizedByGuid()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.PowerPlans.CreateOrUpdate();
        harness.PowerPlanAdapter.Schemes
            .Single(s => s.Guid == KnownIdentifiers.GamePowerPlanGuid)
            .Name = "我的游戏方案";

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.PowerPlanOn);
    }

    /// <summary>同名不同 GUID 的方案不是本工具的：开关不亮，不接管、不删除。</summary>
    [Fact]
    public async Task RefreshStates_ForeignSameNamePlan_IsNotOwned()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.PowerPlanAdapter.Schemes.Add(new FakePowerPlanAdapter.Scheme("foreign-guid", KnownIdentifiers.PowerPlanName));
        harness.PowerPlanAdapter.ActiveGuid = "foreign-guid";

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.False(vm.PowerPlanOn);
    }

    [Fact]
    public async Task Toggle_IgnoredWhileStatesUnknown()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        vm.ApplyAntiCheatToggle(true);
        vm.ApplyGameAffinityToggle(true);
        vm.ApplyPowerPlanToggle(true);

        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.PowerPlanAdapter.DuplicateCalls);
        Assert.False(vm.StatesKnown);
        Assert.Empty(vm.LastMessage);

        await Task.CompletedTask;
    }

    // —— 进程调度提示偏好（FEAT-31）：机器级 opt-in 双开关，回填 / 保存 / 失败回退 ——

    [Fact]
    public async Task RefreshStates_BackfillsSchedulingHintsFromPreferences()
    {
        var harness = new AppTestHarness();
        harness.SchedulingPolicyPreferences.Enabled = true;
        harness.SchedulingPolicyPreferences.ApplyToAntiCheat = true;
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.SchedulingHintsOn);
        Assert.True(vm.AntiCheatSchedulingHintsOn);
        Assert.Equal(0, harness.SchedulingPolicyPreferences.SaveCalls);
    }

    [Fact]
    public async Task SchedulingHintsToggle_UserChoice_PersistsBothFields()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplySchedulingHintsToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "总开关操作收敛");

        vm.ApplyAntiCheatSchedulingHintsToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "子开关操作收敛");

        // 两次独立保存（共享一份偏好记录的两个字段，逐一收敛）。
        Assert.Equal(2, harness.SchedulingPolicyPreferences.Saved.Count);
        var saved = harness.SchedulingPolicyPreferences.Saved[^1];
        Assert.True(saved.Enabled);
        Assert.True(saved.ApplyToAntiCheat);
        Assert.True(vm.SchedulingHintsOn);
        Assert.True(vm.AntiCheatSchedulingHintsOn);
        Assert.Contains("已开启进程调度提示", vm.LastMessage);
    }

    [Fact]
    public async Task SchedulingHintsToggle_SaveFailure_RevertsToggleAndExplains()
    {
        var harness = new AppTestHarness();
        harness.SchedulingPolicyPreferences.ThrowOnSave = true;
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplySchedulingHintsToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "调度提示保存失败收敛");

        Assert.False(vm.SchedulingHintsOn);
        Assert.Contains("进程调度提示保存失败", vm.LastMessage);
        Assert.Contains("需要管理员权限", vm.LastMessage);
        // 未改动的子开关保持原值。
        Assert.False(vm.AntiCheatSchedulingHintsOn);
    }

    [Fact]
    public async Task SchedulingHintsToggle_IgnoredWhileStatesUnknownOrBusy()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        // 状态未知（StatesKnown=false）：拒绝执行，不写偏好。
        vm.ApplySchedulingHintsToggle(true);
        Assert.Equal(0, harness.SchedulingPolicyPreferences.SaveCalls);
        Assert.False(vm.SchedulingHintsOn);

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        // 同值转发（回填路径）：零保存调用。
        vm.ApplySchedulingHintsToggle(vm.SchedulingHintsOn);
        Assert.Equal(0, harness.SchedulingPolicyPreferences.SaveCalls);
    }

    // —— IFEO 漂移自愈偏好（FEAT-32）：机器级 opt-in 单开关，回填 / 保存 / 失败回退 ——

    [Fact]
    public async Task RefreshStates_BackfillsIfeoDriftRepairFromPreferences()
    {
        var harness = new AppTestHarness();
        harness.IfeoDriftRepairPreferences.Enabled = true;
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.IfeoDriftRepairOn);
        Assert.Equal(0, harness.IfeoDriftRepairPreferences.SaveCalls);
    }

    [Fact]
    public async Task IfeoDriftRepairToggle_UserChoice_PersistsPreference()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyIfeoDriftRepairToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "自愈开关操作收敛");

        var saved = Assert.Single(harness.IfeoDriftRepairPreferences.Saved);
        Assert.True(saved);
        Assert.True(vm.IfeoDriftRepairOn);
        Assert.Contains("已开启游戏优先级自动修复", vm.LastMessage);
    }

    [Fact]
    public async Task IfeoDriftRepairToggle_SaveFailure_RevertsToggleAndExplains()
    {
        var harness = new AppTestHarness();
        harness.IfeoDriftRepairPreferences.ThrowOnSave = true;
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyIfeoDriftRepairToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "自愈保存失败收敛");

        Assert.False(vm.IfeoDriftRepairOn);
        Assert.Contains("游戏优先级自动修复设置保存失败", vm.LastMessage);
        Assert.Contains("需要管理员权限", vm.LastMessage);
    }

    [Fact]
    public async Task IfeoDriftRepairToggle_IgnoredWhileStatesUnknownOrSameValue()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        // 状态未知（StatesKnown=false）：拒绝执行，不写偏好。
        vm.ApplyIfeoDriftRepairToggle(true);
        Assert.Equal(0, harness.IfeoDriftRepairPreferences.SaveCalls);
        Assert.False(vm.IfeoDriftRepairOn);

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        // 同值转发（回填路径）：零保存调用。
        vm.ApplyIfeoDriftRepairToggle(vm.IfeoDriftRepairOn);
        Assert.Equal(0, harness.IfeoDriftRepairPreferences.SaveCalls);
    }

    [Fact]
    public async Task Toggle_EnableAntiCheat_CreatesWorkerCallbackSubscriptionAndRefreshes()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyAntiCheatToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "反作弊开关操作收敛");

        var create = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, create.FilterName);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiConsumerName, create.ConsumerName);
        Assert.Contains("sguard.exe", create.Query);
        Assert.Equal($"\"{AppTestHarness.WorkerExePath}\" {KnownIdentifiers.WorkerCommandOptimizeAntiCheat}", create.ConsumerCommandLineTemplate);
        Assert.Equal(@"C:\Program Files\GameOptimizer\Worker", create.WorkingDirectory);
        Assert.StartsWith("开启反作弊自动优化订阅成功" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.AntiCheatOn);
    }

    /// <summary>
    /// WMI-02：列表为空时"开启订阅"不应谎报成功 —— 空列表拼不出合法 WQL，订阅不应存在，
    /// 页面改为禁用（收敛可能残留的旧订阅）并说明原因。
    /// </summary>
    [Fact]
    public async Task Toggle_EnableWithEmptyGameList_DisablesInsteadOfCreating()
    {
        var harness = new AppTestHarness(new OptimizerSettings());
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameAffinityToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "空列表开关操作收敛");

        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Contains("列表为空", vm.LastMessage);
        Assert.Contains("已禁用", vm.LastMessage);
        Assert.False(vm.GameAffinityOn);
    }

    [Fact]
    public async Task Toggle_EnableFails_ReportsFailureAndStaysOff()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);
        harness.WmiManager.CreateError = "注入的创建失败";

        vm.ApplyAntiCheatToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "失败的开关操作收敛");

        Assert.StartsWith("开启反作弊自动优化订阅失败：注入的创建失败" + BaselineNotePrefix, vm.LastMessage);
        Assert.False(vm.AntiCheatOn);
    }

    [Fact]
    public async Task RefreshStates_GameExitSubscription_BackfillsFourthToggle()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.GameExitSubscriptions.Enable(
            harness.SettingsService.Load().Settings.Games,
            Callback(KnownIdentifiers.WorkerCommandRestorePowerPlan));

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.GameExitOn);
    }

    [Fact]
    public async Task Toggle_EnableGameExit_CreatesDeletionEventSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameExitToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "退出还原开关操作收敛");

        var create = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(KnownIdentifiers.GameExitWmiFilterName, create.FilterName);
        Assert.Equal(KnownIdentifiers.GameExitWmiConsumerName, create.ConsumerName);
        Assert.StartsWith("SELECT * FROM __InstanceDeletionEvent WITHIN 10", create.Query, StringComparison.Ordinal);
        Assert.Contains("game1.exe", create.Query);
        Assert.Equal(
            $"\"{AppTestHarness.WorkerExePath}\" {KnownIdentifiers.WorkerCommandRestorePowerPlan}",
            create.ConsumerCommandLineTemplate);
        Assert.StartsWith("开启游戏退出还原电源计划成功" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.GameExitOn);
    }

    [Fact]
    public async Task Toggle_EnableGameExitWithEmptyGameList_DisablesInsteadOfCreating()
    {
        var harness = new AppTestHarness(new OptimizerSettings());
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameExitToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "空列表退出还原开关操作收敛");

        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Contains("列表为空", vm.LastMessage);
        Assert.False(vm.GameExitOn);
    }

    [Fact]
    public async Task Toggle_DisableGameExit_RemovesExactSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.GameExitSubscriptions.Enable(
            harness.SettingsService.Load().Settings.Games,
            Callback(KnownIdentifiers.WorkerCommandRestorePowerPlan));
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameExitToggle(false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "关闭退出还原开关操作收敛");

        Assert.Equal(
            [(KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Equal("关闭游戏退出还原电源计划成功", vm.LastMessage);
        Assert.False(vm.GameExitOn);
    }

    [Fact]
    public async Task RefreshStates_GameLaunchSubscription_BackfillsFifthToggle()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.GameLaunchSubscriptions.Enable(
            harness.SettingsService.Load().Settings.Games,
            Callback(KnownIdentifiers.WorkerCommandActivatePowerPlan));

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.GameLaunchOn);
    }

    [Fact]
    public async Task Toggle_EnableGameLaunch_CreatesCreationEventSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameLaunchToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "启动激活开关操作收敛");

        var create = Assert.Single(harness.WmiManager.CreateCalls);
        Assert.Equal(KnownIdentifiers.GameLaunchWmiFilterName, create.FilterName);
        Assert.Equal(KnownIdentifiers.GameLaunchWmiConsumerName, create.ConsumerName);
        Assert.StartsWith("SELECT * FROM __InstanceCreationEvent WITHIN 5", create.Query, StringComparison.Ordinal);
        Assert.Contains("game1.exe", create.Query);
        Assert.Equal(
            $"\"{AppTestHarness.WorkerExePath}\" {KnownIdentifiers.WorkerCommandActivatePowerPlan}",
            create.ConsumerCommandLineTemplate);
        Assert.StartsWith("开启游戏启动自动激活电源计划成功" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.GameLaunchOn);
    }

    [Fact]
    public async Task Toggle_EnableGameLaunchWithEmptyGameList_DisablesInsteadOfCreating()
    {
        var harness = new AppTestHarness(new OptimizerSettings());
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameLaunchToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "空列表启动激活开关操作收敛");

        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Equal(
            [(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Contains("列表为空", vm.LastMessage);
        Assert.False(vm.GameLaunchOn);
    }

    [Fact]
    public async Task Toggle_DisableGameLaunch_RemovesExactSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.GameLaunchSubscriptions.Enable(
            harness.SettingsService.Load().Settings.Games,
            Callback(KnownIdentifiers.WorkerCommandActivatePowerPlan));
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyGameLaunchToggle(false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "关闭启动激活开关操作收敛");

        Assert.Equal(
            [(KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName)],
            harness.WmiManager.RemoveCalls);
        Assert.Equal("关闭游戏启动自动激活电源计划成功", vm.LastMessage);
        Assert.False(vm.GameLaunchOn);
    }

    [Fact]
    public async Task Toggle_DisableAntiCheat_RemovesExactSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.AntiCheatSubscriptions.Enable(harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyAntiCheatToggle(false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "关闭开关操作收敛");

        Assert.Equal([(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName)], harness.WmiManager.RemoveCalls);
        Assert.Equal("关闭反作弊自动优化订阅成功", vm.LastMessage);
        Assert.False(vm.AntiCheatOn);
    }

    [Fact]
    public async Task Toggle_SameAsKnownState_RejectedWithoutSystemCall()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyAntiCheatToggle(false);
        vm.ApplyGameAffinityToggle(false);
        vm.ApplyPowerPlanToggle(false);

        Assert.Empty(harness.WmiManager.RemoveCalls);
        Assert.Empty(harness.PowerPlanAdapter.DeleteCalls);
        Assert.Empty(vm.LastMessage);

        await Task.CompletedTask;
    }

    [Fact]
    public async Task Toggle_WhileBusy_RejectedAndCommandsDisabled()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);
        harness.WmiManager.CreateGate = new ManualResetEventSlim(false);

        vm.ApplyAntiCheatToggle(true);
        await TestWait.UntilAsync(() => harness.WmiManager.CreateCalls.Count == 1, "反作弊订阅创建进入门控");

        // 忙碌期间：其他开关与命令被拒绝。
        vm.ApplyGameAffinityToggle(true);
        Assert.DoesNotContain(harness.WmiManager.CreateCalls, r => r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.False(vm.CanToggle);
        Assert.False(vm.OptimizeAntiCheatNowCommand.CanExecute(null));
        Assert.False(vm.OptimizeGameAffinityNowCommand.CanExecute(null));
        Assert.False(vm.RunOneClickCommand.CanExecute(null));

        harness.WmiManager.CreateGate.Set();
        await TestWait.UntilAsync(() => !vm.IsBusy, "门控操作收敛");
        Assert.True(vm.CanToggle);
        Assert.True(vm.OptimizeAntiCheatNowCommand.CanExecute(null));
    }

    [Fact]
    public async Task Toggle_PowerPlan_CreatesThenRemovesThroughRealService()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyPowerPlanToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "创建电源计划操作收敛");

        Assert.StartsWith("创建游戏专用电源计划成功" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.PowerPlanOn);
        Assert.NotNull(harness.PowerPlanAdapter.ListSchemes().FindByName(KnownIdentifiers.PowerPlanName));
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);

        vm.ApplyPowerPlanToggle(false);
        await TestWait.UntilAsync(() => !vm.IsBusy, "删除电源计划操作收敛");

        Assert.Equal("删除游戏专用电源计划成功", vm.LastMessage);
        Assert.False(vm.PowerPlanOn);
        Assert.Null(harness.PowerPlanAdapter.ListSchemes().FindByName(KnownIdentifiers.PowerPlanName));
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);
    }

    [Fact]
    public async Task OptimizeAntiCheatNow_NoRunningTargets_ReportsSkipped()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.OptimizeAntiCheatNowCommand.ExecuteAsync(null);

        Assert.Equal("反作弊进程：当前无运行中的目标进程（跳过 1 项）", vm.LastMessage);
    }

    /// <summary>ERR-01：进程枚举失败不得显示成"当前无运行中的目标进程"，按失败如实呈现原因。</summary>
    [Fact]
    public async Task OptimizeAntiCheatNow_EnumerationFailure_ReportsEnumerationFailureNotNotFound()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.Processes.OnFindFailure = new InvalidOperationException("拒绝访问。");

        await vm.OptimizeAntiCheatNowCommand.ExecuteAsync(null);

        Assert.Equal("反作弊进程：优化失败 1 项（进程枚举失败：拒绝访问。）", vm.LastMessage);
    }

    [Fact]
    public async Task OptimizeAntiCheatNow_RunningProcess_SetsIdlePriorityAndLastCoreAffinity()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        var process = new FakeProcessController.FakeProcess(42, "sguard") { AffinityMask = 0xFF };
        harness.Processes.Processes.Add(process);

        await vm.OptimizeAntiCheatNowCommand.ExecuteAsync(null);

        Assert.Equal(System.Diagnostics.ProcessPriorityClass.Idle, process.Priority);
        Assert.Equal(0x80, process.AffinityMask);
        Assert.Equal("反作弊进程：已优化 1 项", vm.LastMessage);
    }

    /// <summary>
    /// FEAT-15：请求了混合架构感知策略但拓扑不满足时，立即优化的消息必须带上回退说明（如实提示，不静默）。
    /// </summary>
    [Fact]
    public async Task OptimizeAntiCheatNow_HybridPolicyFallback_MessageCarriesNote()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.AffinityPolicyPreferences.Policy = AffinityPolicy.HybridAware;
        // 生产适配器把查询异常折算为 Failed 拓扑（不外抛），按同一形态注入。
        harness.Hardware.OnTopology = () => ProcessorTopology.Failed("拓扑被拒绝");
        var process = new FakeProcessController.FakeProcess(42, "sguard") { AffinityMask = 0xFF };
        harness.Processes.Processes.Add(process);

        await vm.OptimizeAntiCheatNowCommand.ExecuteAsync(null);

        Assert.StartsWith("已请求混合架构感知策略，但处理器拓扑查询失败（拓扑被拒绝），已回退现行冻结规则。", vm.LastMessage);
        // 回退后按现行规则写末核掩码（8 核 → 0x80）。
        Assert.Equal(0x80, process.AffinityMask);
    }

    [Fact]
    public async Task OptimizeAntiCheatNow_UnsupportedEnvironment_NoSystemTouch()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        var process = new FakeProcessController.FakeProcess(42, "sguard") { AffinityMask = 0xFF };
        harness.Processes.Processes.Add(process);
        harness.SystemInformation.LogicalProcessorCount = 128;

        await vm.OptimizeAntiCheatNowCommand.ExecuteAsync(null);

        Assert.Contains("当前环境不支持", vm.LastMessage);
        Assert.Contains("128", vm.LastMessage);
        Assert.Equal(System.Diagnostics.ProcessPriorityClass.Normal, process.Priority);
        Assert.Equal(0xFF, process.AffinityMask);
    }

    [Fact]
    public async Task OptimizeGameAffinityNow_ClearsOnlyBit0()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        var process = new FakeProcessController.FakeProcess(7, "game1") { AffinityMask = 0xFF };
        harness.Processes.Processes.Add(process);

        await vm.OptimizeGameAffinityNowCommand.ExecuteAsync(null);

        Assert.Equal(0xFE, process.AffinityMask);
        Assert.Equal("游戏进程 CPU 相关性：已优化 1 项", vm.LastMessage);
    }

    [Fact]
    public async Task OneClick_NoRunningAntiCheat_ShowsSkippedStepAndRevertEntry()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.RunOneClickCommand.ExecuteAsync(null);

        Assert.Equal(5, vm.OneClickSteps.Count);
        Assert.Equal(OneClickOptimizationService.PlannedSteps.Select(s => s.Name), vm.OneClickSteps.Select(s => s.Name));
        Assert.Equal("Normal", vm.OneClickSteps[0].StateLevel);
        Assert.Equal("Caution", vm.OneClickSteps[1].StateLevel);
        Assert.Equal("当前无运行中的反作弊进程", vm.OneClickSteps[1].StateText);
        Assert.Equal("Normal", vm.OneClickSteps[2].StateLevel);
        Assert.Equal("Normal", vm.OneClickSteps[3].StateLevel);
        Assert.Equal("Normal", vm.OneClickSteps[4].StateLevel);
        Assert.StartsWith("一键全开完成：成功 4 项，跳过 1 项，失败 0 项" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.HasRevertableSteps);
        Assert.False(vm.OneClickRunning);
        Assert.True(vm.RunOneClickCommand.CanExecute(null));
        Assert.False(vm.CancelOneClickCommand.CanExecute(null));
        Assert.True(vm.RevertOneClickCommand.CanExecute(null));

        // 逐步骤核对系统写入：两条订阅 + 两个 IFEO 优先级 + 电源计划。
        Assert.Equal(2, harness.WmiManager.CreateCalls.Count);
        Assert.Equal(2, harness.PriorityStore.SetCalls.Count);
        Assert.NotNull(harness.PowerPlanAdapter.ListSchemes().FindByName(KnownIdentifiers.PowerPlanName));
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);
    }

    /// <summary>
    /// FEAT-14：首次一键即触发基线快照 —— 文件落在托管快照目录（带 state-baseline- 前缀）、
    /// 出现在工具页快照列表（可核对 / 可恢复），提示条给出文件名与去处。
    /// </summary>
    [Fact]
    public async Task OneClick_FirstRun_CreatesBaselineSnapshotAndMentionsIt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.RunOneClickCommand.ExecuteAsync(null);

        Assert.StartsWith("一键全开完成：成功 4 项，跳过 1 项，失败 0 项" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.BaselineRestoreAvailable);
        Assert.EndsWith("（工具页“状态快照”卡可核对或恢复）", vm.LastMessage);
        var baseline = Assert.Single(harness.SnapshotLibrary.List().Files,
            f => f.FileName.StartsWith("state-baseline-", StringComparison.Ordinal));
        Assert.Equal(StateSnapshotReadOutcome.Ok, harness.SnapshotLibrary.Read(baseline.Path).Outcome);
    }

    /// <summary>FEAT-14：基线只在首次系统写入时创建一次 —— 再次一键不重复创建，也不重复提示。</summary>
    [Fact]
    public async Task OneClick_SecondRun_BaselineAlreadyPresentSilently()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RunOneClickCommand.ExecuteAsync(null);
        var firstMessage = vm.LastMessage;

        await vm.RunOneClickCommand.ExecuteAsync(null);

        Assert.Equal("一键全开完成：成功 4 项，跳过 1 项，失败 0 项", vm.LastMessage);
        Assert.NotEqual(firstMessage, vm.LastMessage);
        Assert.True(vm.HasRevertableSteps);
        Assert.True(vm.RevertOneClickCommand.CanExecute(null));
        Assert.Single(harness.SnapshotLibrary.List().Files);
    }

    /// <summary>FEAT-14：基线创建失败只提示、不阻断 —— 开关的原操作照常完成并如实说明失败。</summary>
    [Fact]
    public async Task Toggle_WhenBaselineCaptureFails_ReportsFailureAndProceeds()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);
        // "snapshots" 位置被同名文件占用：基线写入必然失败。
        Directory.CreateDirectory(Path.GetDirectoryName(harness.SnapshotFiles.DirectoryPath)!);
        File.WriteAllText(harness.SnapshotFiles.DirectoryPath, "not a directory");

        vm.ApplyAntiCheatToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "反作弊开关操作收敛");

        Assert.StartsWith("开启反作弊自动优化订阅成功；自动创建基线快照失败（不影响本次操作）", vm.LastMessage);
        // 原操作未被阻断：订阅照常创建。
        Assert.Single(harness.WmiManager.CreateCalls);
        Assert.True(vm.AntiCheatOn);
    }

    /// <summary>
    /// 一键全开的请求装配（MAINT-03 拆分后新锁）：每条订阅取用自己的 Worker 回调命令与自己那一份
    /// 进程列表——反作弊订阅不能拿到游戏名单，相关性订阅也不能拿到反作弊名单。
    /// </summary>
    [Fact]
    public async Task OneClick_RequestWiresOwnCallbackAndOwnProcessListPerSubscription()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.RunOneClickCommand.ExecuteAsync(null);

        var antiCheat = Assert.Single(harness.WmiManager.CreateCalls, r => r.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        var affinity = Assert.Single(harness.WmiManager.CreateCalls, r => r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);

        Assert.Equal(
            $"\"{AppTestHarness.WorkerExePath}\" {KnownIdentifiers.WorkerCommandOptimizeAntiCheat}",
            antiCheat.ConsumerCommandLineTemplate);
        Assert.Equal(
            $"\"{AppTestHarness.WorkerExePath}\" {KnownIdentifiers.WorkerCommandOptimizeGameAffinity}",
            affinity.ConsumerCommandLineTemplate);

        Assert.Contains("sguard.exe", antiCheat.Query);
        Assert.DoesNotContain("game1.exe", antiCheat.Query);
        Assert.Contains("game1.exe", affinity.Query);
        Assert.DoesNotContain("sguard.exe", affinity.Query);
    }

    [Fact]
    public async Task OneClick_StepFailure_ReportsFailuresAndKeepsRevertEntry()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.WmiManager.CreateError = "注入的创建失败";

        await vm.RunOneClickCommand.ExecuteAsync(null);

        Assert.Equal("Error", vm.OneClickSteps[0].StateLevel);
        Assert.Equal("失败", vm.OneClickSteps[0].StateText);
        Assert.Equal("Error", vm.OneClickSteps[3].StateLevel);
        Assert.StartsWith("一键全开完成：成功 2 项，跳过 1 项，失败 2 项；已成功应用的步骤可点击“撤销已应用步骤”恢复" + BaselineNotePrefix, vm.LastMessage);
        // 失败不阻断后续步骤：IFEO 与电源计划仍写入成功，构成可撤销集合。
        Assert.True(vm.HasRevertableSteps);
        Assert.Equal(2, harness.PriorityStore.SetCalls.Count);
        Assert.NotNull(harness.PowerPlanAdapter.ListSchemes().FindByName(KnownIdentifiers.PowerPlanName));
    }

    [Fact]
    public async Task OneClick_Cancel_CompletesCurrentStepSkipsTheRest()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.WmiManager.CreateGate = new ManualResetEventSlim(false);

        var run = vm.RunOneClickCommand.ExecuteAsync(null);
        try
        {
            Assert.True(vm.OneClickRunning);
            await TestWait.UntilAsync(() => harness.WmiManager.CreateCalls.Count == 1, "第一步进入订阅创建");
            vm.CancelOneClickCommand.Execute(null);
            Assert.Equal("已请求取消：当前步骤完成后停止，剩余步骤记为跳过。", vm.LastMessage);
            Assert.False(vm.CancelOneClickCommand.CanExecute(null));
        }
        finally
        {
            harness.WmiManager.CreateGate.Set();
        }

        await run;

        Assert.Equal("Normal", vm.OneClickSteps[0].StateLevel);
        Assert.All(vm.OneClickSteps.Skip(1), step =>
        {
            Assert.Equal("Caution", step.StateLevel);
            Assert.Equal("已取消", step.StateText);
        });
        // 跳过不是失败，仍提供撤销入口。
        Assert.StartsWith("一键全开已取消：成功 1 项，跳过 4 项，失败 0 项" + BaselineNotePrefix, vm.LastMessage);
        Assert.True(vm.HasRevertableSteps);
        Assert.False(vm.OneClickRunning);
        Assert.False(vm.CancelOneClickCommand.CanExecute(null));
        vm.CancelOneClickCommand.Execute(null);
        Assert.StartsWith("一键全开已取消", vm.LastMessage);
    }

    [Fact]
    public async Task OneClick_CancelBeforeFirstStep_NoWritesOrRevertPrompt()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        using var gate = new ManualResetEventSlim(false);
        harness.SettingsStore.LoadGate = gate;

        var run = vm.RunOneClickCommand.ExecuteAsync(null);
        vm.CancelOneClickCommand.Execute(null);
        gate.Set();
        await run;

        Assert.Equal("一键全开已取消：成功 0 项，跳过 5 项，失败 0 项", vm.LastMessage);
        Assert.False(vm.HasRevertableSteps);
        Assert.False(vm.OneClickRunning);
        Assert.False(vm.BaselineRestoreAvailable);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.PriorityStore.SetCalls);
        Assert.Empty(harness.PowerPlanAdapter.DuplicateCalls);
    }

    [Fact]
    public async Task OneClick_ConfigurationBecomesUnreadable_PreservesPreviousUndoAndClosesWriteCommands()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RunOneClickCommand.ExecuteAsync(null);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Transient;

        await vm.RunOneClickCommand.ExecuteAsync(null);

        Assert.True(vm.HasRevertableSteps);
        Assert.True(vm.RevertOneClickCommand.CanExecute(null));
        Assert.False(vm.RunOneClickCommand.CanExecute(null));
        Assert.DoesNotContain(vm.OneClickSteps, step => step.StateLevel == "Pending");
        Assert.Equal(2, harness.WmiManager.CreateCalls.Count);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Ok;
        await vm.RevertOneClickCommand.ExecuteAsync(null);
        Assert.Equal(2, harness.WmiManager.RemoveCalls.Count);
        Assert.False(vm.HasRevertableSteps);
    }

    [Fact]
    public async Task OneClick_Revert_RestoresSystemStateAndClearsEntry()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RunOneClickCommand.ExecuteAsync(null);

        await vm.RevertOneClickCommand.ExecuteAsync(null);

        Assert.Equal("撤销完成：成功 4 项，失败 0 项", vm.LastMessage);
        Assert.False(vm.HasRevertableSteps);
        Assert.False(vm.RevertOneClickCommand.CanExecute(null));
        Assert.False(harness.WmiManager.Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName).IsComplete);
        Assert.False(harness.WmiManager.Inspect(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName).IsComplete);
        Assert.False(harness.PriorityStore.IsWritten("game1.exe"));
        Assert.False(harness.PriorityStore.IsWritten("game2.exe"));
        Assert.Null(harness.PowerPlanAdapter.ListSchemes().FindByName(KnownIdentifiers.PowerPlanName));
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);
    }

    /// <summary>
    /// OC-01 验收：一键前已开启的订阅不随撤销关闭 —— 撤销只回滚本次创建的对象，
    /// 订阅三要素在撤销后仍完整，页面撤销入口按剩余步骤收口。
    /// </summary>
    [Fact]
    public async Task OneClick_PreExistingSubscription_RevertKeepsItRunning()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.AntiCheatSubscriptions.Enable(harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));

        await vm.RunOneClickCommand.ExecuteAsync(null);
        await vm.RevertOneClickCommand.ExecuteAsync(null);

        Assert.True(harness.WmiManager.Inspect(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName).IsComplete);
        Assert.DoesNotContain(
            (KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
            harness.WmiManager.RemoveCalls);
        Assert.Equal("撤销完成：成功 3 项，失败 0 项", vm.LastMessage);
    }

    /// <summary>OC-01 验收：一键前已存在的电源计划不随撤销删除（即使一键把它重新激活）。</summary>
    [Fact]
    public async Task OneClick_PreExistingPowerPlan_RevertKeepsIt()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.PowerPlans.CreateOrUpdate();
        harness.PowerPlanAdapter.ActiveGuid = KnownIdentifiers.BalancedPowerPlanGuid;

        await vm.RunOneClickCommand.ExecuteAsync(null);
        await vm.RevertOneClickCommand.ExecuteAsync(null);

        Assert.NotNull(harness.PowerPlanAdapter.ListSchemes().FindByGuid(KnownIdentifiers.GamePowerPlanGuid));
        Assert.DoesNotContain(KnownIdentifiers.GamePowerPlanGuid, harness.PowerPlanAdapter.DeleteCalls);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);
    }

    /// <summary>
    /// OC-01 验收：撤销按一键时捕获的游戏列表执行 —— 一键之后新增的游戏不在恢复范围，
    /// 页面不再读取"当前配置"来决定恢复哪些 IFEO 项。
    /// </summary>
    [Fact]
    public async Task OneClick_Revert_UsesEnableTimeGameList()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RunOneClickCommand.ExecuteAsync(null);

        var settings = harness.SettingsService.Load().Settings;
        harness.SettingsStore.Current = new OptimizerSettings
        {
            Games = [.. settings.Games, new GameDefinition { Name = "后加游戏", Process = "later-game.exe" }],
            AntiCheat = settings.AntiCheat,
        };

        await vm.RevertOneClickCommand.ExecuteAsync(null);

        Assert.DoesNotContain("later-game.exe", harness.PriorityStore.RemoveCalls);
        Assert.Equal(["game1.exe", "game2.exe"], harness.PriorityStore.RemoveCalls);
    }

    // ---- CFG-02：自动优化页遵守 CFG-01 配置门禁（Corrupt / Transient 禁用写入路径，Ok / Missing 行为零变化） ----

    /// <summary>CFG-02：配置损坏 / 读取失败时刷新后开关与一键、立即优化全部禁用，提示与状态页 CFG-01 文案同口径。</summary>
    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt)]
    [InlineData(SettingsLoadOutcome.Transient)]
    public async Task ConfigGate_Unreadable_DisablesTogglesAndCommandsWithStatusPageWording(SettingsLoadOutcome outcome)
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.SettingsStore.Outcome = outcome;
        harness.SettingsStore.FallbackReason = "games.json 读取失败（注入）";

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.StatesKnown);
        Assert.False(vm.SettingsApplicable);
        Assert.False(vm.CanToggle);
        Assert.False(vm.OptimizeAntiCheatNowCommand.CanExecute(null));
        Assert.False(vm.OptimizeGameAffinityNowCommand.CanExecute(null));
        Assert.False(vm.RunOneClickCommand.CanExecute(null));
        Assert.Equal("配置不可读，自动优化已暂停：games.json 读取失败（注入）", vm.LastMessage);
    }

    /// <summary>CFG-02：门禁拒绝期间拨动开关不产生任何系统写入，控件回弹到与系统一致的显示。</summary>
    [Fact]
    public async Task ConfigGate_Corrupt_ToggleRefusedWithoutSystemWrite()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "games.json 解析失败（注入）";
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        vm.ApplyAntiCheatToggle(true);
        vm.ApplyGameAffinityToggle(true);
        vm.ApplyGameExitToggle(true);
        vm.ApplyGameLaunchToggle(true);
        vm.ApplyPowerPlanToggle(true);

        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.PowerPlanAdapter.DuplicateCalls);
        Assert.False(vm.AntiCheatOn);
        Assert.StartsWith("配置不可读，自动优化已暂停：", vm.LastMessage);
    }

    /// <summary>CFG-02 定案：立即优化纳入门禁 —— 直接执行命令（绕过 CanExecute 的运行时门禁）同样拒绝，零系统写入。</summary>
    [Fact]
    public async Task ConfigGate_Corrupt_ImmediateOptimizationRefusedAtRuntime()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        var process = new FakeProcessController.FakeProcess(42, "sguard") { AffinityMask = 0xFF };
        harness.Processes.Processes.Add(process);
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "games.json 解析失败（注入）";
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        await vm.OptimizeAntiCheatNowCommand.ExecuteAsync(null);
        await vm.OptimizeGameAffinityNowCommand.ExecuteAsync(null);

        Assert.Equal(System.Diagnostics.ProcessPriorityClass.Normal, process.Priority);
        Assert.Equal(0xFF, process.AffinityMask);
        Assert.StartsWith("配置不可读，自动优化已暂停：", vm.LastMessage);
    }

    /// <summary>CFG-02：一键全开在门禁拒绝时不进入流程（无 WMI 写入、不进入运行态）。</summary>
    [Fact]
    public async Task ConfigGate_Corrupt_OneClickRefusedWithoutSystemWrite()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "games.json 解析失败（注入）";
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        await vm.RunOneClickCommand.ExecuteAsync(null);

        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.False(vm.OneClickRunning);
        Assert.Empty(vm.OneClickSteps);
        Assert.StartsWith("配置不可读，自动优化已暂停：", vm.LastMessage);
    }

    /// <summary>CFG-02：Missing（尚未创建配置）是合法基线 —— 门禁放行，开关与一键照常工作（行为零变化）。</summary>
    [Fact]
    public async Task ConfigGate_Missing_BehaviorUnchanged()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Missing;
        harness.SettingsStore.Source = SettingsSource.Defaults;
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.SettingsApplicable);
        Assert.True(vm.CanToggle);
        Assert.True(vm.OptimizeAntiCheatNowCommand.CanExecute(null));
        Assert.True(vm.RunOneClickCommand.CanExecute(null));

        vm.ApplyAntiCheatToggle(true);
        await TestWait.UntilAsync(() => !vm.IsBusy, "门禁放行后开关收敛");

        Assert.Contains(harness.WmiManager.CreateCalls, r => r.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
    }
}
