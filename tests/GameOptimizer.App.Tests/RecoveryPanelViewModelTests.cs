using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Domain;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>MAINT-21：恢复中心子 ViewModel 的命令、呈现和失败回归。</summary>
public sealed class RecoveryPanelViewModelTests
{
    [Fact]
    public async Task InspectThenPause_RendersReportAndLastOperation()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        await vm.Recovery.InspectRecoveryCommand.ExecuteAsync(null);

        Assert.True(vm.Recovery.HasReport);
        Assert.Contains("订阅：", vm.Recovery.Text);
        Assert.Contains("Worker 回调：", vm.Recovery.Text);
        Assert.Contains("检查完成", vm.Recovery.StatusText);

        var error = await vm.ConfirmPauseAllAsync();

        Assert.Null(error);
        Assert.Contains("最近操作：PauseAll", vm.Recovery.Text);
        Assert.Contains("已暂停全部自动化", vm.Recovery.StatusText);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    [Fact]
    public async Task ConfirmWithoutInspection_ExplainsThatPreviewIsRequired()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();

        Assert.Equal("未检查现场", await vm.ConfirmPauseAllAsync());
        Assert.Contains("请先检查恢复中心", vm.Recovery.StatusText);

        Assert.Equal("未检查现场", await vm.ConfirmRebuildAsync());
        Assert.Contains("请先检查恢复中心", vm.Recovery.StatusText);
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
    }

    [Fact]
    public async Task RebuildFailure_RendersStructuredReasonAndRestoreUncertainty()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        harness.WmiManager.CreateError = "系统锁不可用";
        harness.WmiManager.CreateRestoreOutcome = WmiSubscriptionRestoreOutcome.RestoreFailed;
        harness.WmiManager.CreateReasonCode = WmiSubscriptionFailureReason.SystemLockUnavailable;
        harness.WmiManager.Seed(
            KnownIdentifiers.AntiCheatWmiFilterName,
            KnownIdentifiers.AntiCheatWmiConsumerName,
            filterExists: true,
            consumerExists: false,
            bindingExists: false,
            query: string.Empty,
            commandLine: string.Empty);

        await vm.Recovery.InspectRecoveryCommand.ExecuteAsync(null);
        var error = await vm.ConfirmRebuildAsync();

        Assert.Equal("部分订阅重建失败", error);
        Assert.Contains("最近操作：Rebuild", vm.Recovery.Text);
        Assert.Contains("SystemLockUnavailable", vm.Recovery.Text);
        Assert.Contains("系统锁不可用", vm.Recovery.Text);
        Assert.Contains("恢复未确认", vm.Recovery.StatusText);
    }

    [Fact]
    public async Task InspectFailures_AreShownAsUnknownEvidence()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateToolsViewModel();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "games.json 缺少必需配置段";
        harness.WmiManager.InspectError = "WinMgmt 不可用";
        harness.Events.FailWith = new IOException("事件文件不可读");

        await vm.Recovery.InspectRecoveryCommand.ExecuteAsync(null);

        Assert.Contains("Corrupt", vm.Recovery.Text);
        Assert.Contains("查询失败：WinMgmt 不可用", vm.Recovery.Text);
        Assert.Contains("无法读取：事件文件不可读", vm.Recovery.Text);
        Assert.Contains("证据读取失败", vm.Recovery.StatusText);
    }
}
