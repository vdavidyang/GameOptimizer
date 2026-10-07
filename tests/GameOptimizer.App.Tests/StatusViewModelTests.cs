using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 状态页读取回归（TEST-02）：三张状态卡（反作弊订阅 / 相关性订阅 / 电源计划）的分档文本、
/// 游戏列表与设置来源汇总、查询失败的隔离呈现，以及刷新命令的忙碌门控。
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

        Assert.Equal(3, vm.Items.Count);
        Assert.All(vm.Items, item =>
        {
            Assert.Equal("Pending", item.StateLevel);
            Assert.Equal("检测中…", item.StateText);
            Assert.Empty(item.DetailText);
        });
        Assert.Empty(vm.Games);
        Assert.Equal(string.Empty, vm.SettingsSummary);
        Assert.False(vm.IsBusy);
        Assert.True(vm.RefreshCommand.CanExecute(null));

        await vm.RefreshCommand.ExecuteAsync(null);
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
        Assert.Equal("filter / consumer / binding 三要素齐全", antiCheat.DetailText);

        var affinity = vm.Items[1];
        Assert.Equal("Normal", affinity.StateLevel);
        Assert.Equal("已开启", affinity.StateText);

        var powerPlan = vm.Items[2];
        Assert.Equal("Normal", powerPlan.StateLevel);
        Assert.Equal("已创建并激活", powerPlan.StateText);
        Assert.Equal($"GUID：{KnownIdentifiers.GamePowerPlanGuid}", powerPlan.DetailText);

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

        Assert.Equal("来源：games.json（2 项）", vm.SettingsSummary);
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
        Assert.Equal("三要素缺失：filter=True，consumer=True，binding=False", vm.Items[0].DetailText);
        // 其他分节不受影响（该分节为默认的"未开启"完整查询）。
        Assert.Equal("未开启", vm.Items[1].StateText);
        Assert.Equal("未创建", vm.Items[2].StateText);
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

        Assert.All(vm.Items.Take(2), item =>
        {
            Assert.Equal("Error", item.StateLevel);
            Assert.Equal("查询失败", item.StateText);
            Assert.Equal("注入的 WMI 查询失败", item.DetailText);
        });
        Assert.Equal("Error", vm.Items[2].StateLevel);
        Assert.Equal("注入的电源查询失败", vm.Items[2].DetailText);

        // 单游戏查询失败只影响该行，不阻断其余游戏与汇总。
        Assert.Equal("Error", vm.Games[0].PriorityLevel);
        Assert.Equal("查询失败", vm.Games[0].PriorityText);
        Assert.Equal("Caution", vm.Games[1].PriorityLevel);
        Assert.Equal("来源：games.json（2 项）", vm.SettingsSummary);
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

        Assert.Equal("来源：内置默认（2 项）；配置文件缺失；1 条解析警告", vm.SettingsSummary);
    }

    [Fact]
    public async Task Refresh_StatusServiceThrows_AllItemsErrorAndBusyReleased()
    {
        var vm = new StatusViewModel(new ThrowingStatusService(), NullLogger<StatusViewModel>.Instance);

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

    private sealed class ThrowingStatusService : IOptimizerStatusService
    {
        public OptimizerStatus GetStatus(StatusRequest request) => throw new InvalidOperationException("boom");
    }
}
