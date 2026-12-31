using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 自动优化页的档位区块（FEAT-11）：读取 / 保存当前 / 一键切换 / 半切换重试 / 删除，
/// 以及"切换与开关共用同一个忙碌门控"和"切换后页面的开关状态随之刷新"。
/// </summary>
public sealed class ScenarioProfileViewModelTests
{
    [Fact]
    public async Task Refresh_ListsProfilesAndSelectsActiveOne()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-daily",
            Profiles =
            [
                Profile("p-game", "游戏模式", new ScenarioProfileSwitches { AntiCheatSubscription = true }),
                Profile("p-daily", "日常模式"),
            ],
        };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Profiles.Items.Count);
        Assert.True(vm.Profiles.HasProfiles);
        Assert.Equal("p-daily", vm.Profiles.SelectedItem!.Id);
        Assert.True(vm.Profiles.SelectedItem.IsActive);
        Assert.Contains("当前档", vm.Profiles.SelectedItem.DisplayName);
        Assert.Contains("反作弊 开", vm.Profiles.Items[0].Detail);
        Assert.Contains("2 个游戏", vm.Profiles.Items[0].Detail);
        Assert.Contains("2 个配置档", vm.Profiles.StatusMessage);
    }

    [Fact]
    public async Task Refresh_EmptyCatalog_ExplainsHowToStart()
    {
        var vm = new AppTestHarness().CreateAutoOptimizeViewModel();

        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(vm.Profiles.Items);
        Assert.False(vm.Profiles.HasProfiles);
        Assert.False(vm.Profiles.CanSwitch);
        Assert.Contains("尚未保存任何配置档", vm.Profiles.StatusMessage);
    }

    /// <summary>档案文件读不出来时不显示成"没有档案"，并且切换不可用（不拿空目录当基线）。</summary>
    [Fact]
    public async Task Refresh_UnusableFile_ReportsReasonAndDisablesSwitching()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Outcome = SettingsLoadOutcome.Transient;
        harness.ProfileStore.FallbackReason = "读取 profiles.json 失败：文件被占用";
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog { Profiles = [Profile("p-game", "游戏模式")] };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(vm.Profiles.Items);
        Assert.False(vm.Profiles.CanSwitch);
        Assert.Contains("配置档不可用，切换已暂停", vm.Profiles.StatusMessage);
        Assert.Contains("文件被占用", vm.Profiles.StatusMessage);
    }

    [Fact]
    public async Task SaveCurrent_CapturesLiveStateAndMarksItActive()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);
        vm.Profiles.NewProfileName = "  游戏模式  ";

        await vm.Profiles.SaveCurrentCommand.ExecuteAsync(null);

        var saved = Assert.Single(harness.ProfileStore.Catalog.Profiles);
        Assert.Equal("游戏模式", saved.Name);
        Assert.Equal(2, saved.Settings.Games.Count);
        Assert.Single(saved.Settings.AntiCheat);
        Assert.Equal(saved.Id, harness.ProfileStore.Catalog.ActiveProfileId);
        Assert.Equal(string.Empty, vm.Profiles.NewProfileName);
        Assert.Contains("已保存配置档", vm.Profiles.StatusMessage);
        Assert.True(Assert.Single(vm.Profiles.Items).IsActive);
    }

    [Fact]
    public async Task SaveCurrent_EmptyName_KeepsCommandDisabled()
    {
        var vm = new AppTestHarness().CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.Profiles.SaveCurrentCommand.CanExecute(null));

        vm.Profiles.NewProfileName = "   ";

        Assert.False(vm.Profiles.SaveCurrentCommand.CanExecute(null));
    }

    [Fact]
    public async Task Switch_AppliesProfileConvergesSwitchesAndRefreshesPageStates()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog
        {
            Profiles =
            [
                Profile("p-game", "游戏模式", new ScenarioProfileSwitches
                {
                    AntiCheatSubscription = true,
                    GameAffinitySubscription = true,
                    PowerPlan = true,
                }),
            ],
        };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        await vm.Profiles.SwitchCommand.ExecuteAsync(null);

        // 机器级配置按档案写入。
        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Equal(2, harness.SettingsStore.Current.Games.Count);

        // 订阅：档案开启的两条被创建；电源计划被创建并激活。
        Assert.Contains(harness.WmiManager.CreateCalls, call => call.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains(harness.WmiManager.CreateCalls, call => call.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.Contains(harness.PowerPlanAdapter.Schemes, scheme => scheme.Guid == KnownIdentifiers.GamePowerPlanGuid);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);

        // 上一档可切回、当前档标记落在目标档案、页面开关随之刷新。
        Assert.NotNull(harness.ProfileStore.Catalog.Find(ScenarioProfile.PreviousProfileId));
        Assert.Equal("p-game", harness.ProfileStore.Catalog.ActiveProfileId);
        Assert.True(vm.AntiCheatOn);
        Assert.True(vm.GameAffinityOn);
        Assert.True(vm.PowerPlanOn);
        Assert.False(vm.Profiles.HasFailedSwitch);
        Assert.Contains("已切换到", vm.Profiles.StatusMessage);
        Assert.True(vm.Profiles.Items.Single(item => item.Id == "p-game").IsActive);
    }

    /// <summary>半切换：失败步骤不阻断其余步骤，界面如实提示并可重试；重试后收敛并记录当前档。</summary>
    [Fact]
    public async Task Switch_PartialFailure_ReportsHalfSwitchAndRetryConverges()
    {
        var harness = new AppTestHarness();
        harness.WmiManager.CreateError = "创建订阅失败";
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式", new ScenarioProfileSwitches { AntiCheatSubscription = true })],
        };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        await vm.Profiles.SwitchCommand.ExecuteAsync(null);

        Assert.True(vm.Profiles.HasFailedSwitch);
        Assert.Contains("切换未完成", vm.Profiles.StatusMessage);
        Assert.Contains("反作弊自动优化订阅", vm.Profiles.StatusMessage);
        Assert.Contains("重试切换", vm.Profiles.StatusMessage);
        Assert.Null(harness.ProfileStore.Catalog.ActiveProfileId);
        Assert.True(vm.Profiles.RetryCommand.CanExecute(null));

        harness.WmiManager.CreateError = null;
        await vm.Profiles.RetryCommand.ExecuteAsync(null);

        Assert.False(vm.Profiles.HasFailedSwitch);
        Assert.False(vm.Profiles.RetryCommand.CanExecute(null));
        Assert.Equal("p-game", harness.ProfileStore.Catalog.ActiveProfileId);
        Assert.Contains("已切换到", vm.Profiles.StatusMessage);
    }

    [Fact]
    public async Task Retry_WithoutFailedSwitch_IsDisabled()
    {
        var vm = new AppTestHarness().CreateAutoOptimizeViewModel();

        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.Profiles.HasFailedSwitch);
        Assert.False(vm.Profiles.RetryCommand.CanExecute(null));
    }

    [Fact]
    public async Task Switch_UnusableFile_ReportsNotExecutedWithoutWrites()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog { Profiles = [Profile("p-game", "游戏模式")] };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        // 读取成功后文件变得不可用（例如被其他进程损坏）：切换必须拒绝且不动系统。
        harness.ProfileStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.ProfileStore.FallbackReason = "profiles.json 解析失败";

        vm.Profiles.Select(vm.Profiles.Items[0]);
        await vm.Profiles.SwitchCommand.ExecuteAsync(null);

        Assert.Contains("切换未执行", vm.Profiles.StatusMessage);
        Assert.False(vm.Profiles.HasFailedSwitch);
        Assert.False(vm.Profiles.RetryCommand.CanExecute(null));
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    [Fact]
    public async Task Delete_RemovesSelectedProfileOnly()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-daily",
            Profiles = [Profile("p-game", "游戏模式"), Profile("p-daily", "日常模式")],
        };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);
        vm.Profiles.Select(vm.Profiles.Items.Single(item => item.Id == "p-game"));

        await vm.Profiles.DeleteSelectedAsync();

        Assert.Equal("p-daily", Assert.Single(harness.ProfileStore.Catalog.Profiles).Id);
        Assert.Contains("已删除配置档", vm.Profiles.StatusMessage);
        // 删除只动档案文件，不改当前系统状态。
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Empty(harness.PowerPlanAdapter.DeleteCalls);
    }

    /// <summary>档位切换与开关 / 一键全开共用页面的忙碌门控：忙碌时命令禁用且不会真正执行。</summary>
    [Fact]
    public async Task Busy_MirrorsHostAndBlocksProfileOperations()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog
        {
            Profiles = [Profile("p-game", "游戏模式")],
        };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);
        Assert.True(vm.Profiles.CanSwitch);

        vm.IsBusy = true;
        Assert.True(vm.Profiles.IsBusy);
        Assert.False(vm.Profiles.CanSwitch);
        Assert.False(vm.Profiles.CanDeleteSelected);

        await vm.Profiles.SwitchCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);

        vm.IsBusy = false;
        Assert.True(vm.Profiles.CanSwitch);
    }

    [Fact]
    public async Task Delete_WhileBusy_DoesNothing()
    {
        var harness = new AppTestHarness();
        harness.ProfileStore.Catalog = new ScenarioProfileCatalog { Profiles = [Profile("p-game", "游戏模式")] };

        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.Profiles.RefreshCommand.ExecuteAsync(null);

        vm.IsBusy = true;
        await vm.Profiles.DeleteSelectedAsync();

        Assert.Single(harness.ProfileStore.Catalog.Profiles);
        Assert.Equal(0, harness.ProfileStore.SaveCalls);
    }

    private static ScenarioProfile Profile(
        string id,
        string name,
        ScenarioProfileSwitches? switches = null,
        OptimizerSettings? settings = null) => new()
        {
            Id = id,
            Name = name,
            Switches = switches ?? new ScenarioProfileSwitches(),
            Settings = settings ?? AppTestHarness.TwoGamesAndOneAntiCheat(),
        };
}
