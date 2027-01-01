using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Snapshot;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// "恢复到一键前状态"（FEAT-20）：一键结果面板消费 FEAT-14 基线快照的第二恢复入口。
/// 锁定两段式确认纪律（预览 dry-run → 确认才真实写回）、无基线 / 基线漂移的如实失败与
/// 上下文失效（预览与确认之间基线变化即作废）。全部经内存假件驱动真实 Core 用例，
/// 快照目录为一次性临时目录，不触碰系统状态。
/// </summary>
public sealed class AutoOptimizeBaselineRestoreTests
{
    private static WorkerCallbackCommand Callback(string command) =>
        WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, command);

    /// <summary>模拟"一键全开"的系统漂移：开启反作弊订阅并创建游戏电源计划（都会命中基线闸，零新增快照）。</summary>
    private static void ApplyOneClickDrift(AppTestHarness harness)
    {
        harness.AntiCheatSubscriptions.Enable(
            harness.SettingsService.Load().Settings.AntiCheat, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat));
        harness.PowerPlans.CreateOrUpdate();
    }

    [Fact]
    public async Task RefreshStates_WithoutBaseline_EntryHidden()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.StatesKnown);
        Assert.False(vm.BaselineRestoreAvailable);
        Assert.False(vm.HasBaselineRestorePreview);
        Assert.False(vm.HasBaselinePreviewText);
        Assert.False(vm.ConfirmBaselineRestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task RefreshStates_WithBaseline_EntryAvailable()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.Baseline.Ensure();

        await vm.RefreshStatesCommand.ExecuteAsync(null);

        Assert.True(vm.BaselineRestoreAvailable);
    }

    [Fact]
    public async Task Preview_WithoutBaseline_ReportsHonestlyWithoutPending()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        await vm.RefreshStatesCommand.ExecuteAsync(null);

        await vm.PreviewBaselineRestoreCommand.ExecuteAsync(null);

        Assert.False(vm.HasBaselineRestorePreview);
        Assert.False(vm.HasBaselinePreviewText);
        Assert.Contains("基线快照", vm.LastMessage);
        // 无基线可恢复时零写入：假 WMI 上没有任何创建 / 移除调用。
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
    }

    [Fact]
    public async Task PreviewThenConfirm_RestoresBaselineRecordedState()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.Baseline.Ensure();
        ApplyOneClickDrift(harness);

        await vm.RefreshStatesCommand.ExecuteAsync(null);
        Assert.True(vm.BaselineRestoreAvailable);
        Assert.True(vm.AntiCheatOn);

        await vm.PreviewBaselineRestoreCommand.ExecuteAsync(null);

        Assert.True(vm.HasBaselineRestorePreview);
        Assert.True(vm.CanConfirmBaselineRestore);
        Assert.True(vm.HasBaselinePreviewText);
        Assert.Contains("dry-run", vm.BaselinePreviewText);
        // dry-run 零写入：订阅与电源计划都保持原样。
        Assert.True(harness.WmiManager.Inspect(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName).IsComplete);
        Assert.Contains(harness.PowerPlanAdapter.Schemes, s => s.Guid == KnownIdentifiers.GamePowerPlanGuid);

        await vm.ConfirmBaselineRestoreCommand.ExecuteAsync(null);

        Assert.False(vm.HasBaselineRestorePreview);
        Assert.False(vm.ConfirmBaselineRestoreCommand.CanExecute(null));
        Assert.Contains("已恢复到基线快照记录的状态", vm.LastMessage);
        // 系统回到基线：订阅移除、电源计划删除，开关回填与真实状态一致。
        Assert.False(harness.WmiManager.Inspect(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName).IsComplete);
        Assert.DoesNotContain(harness.PowerPlanAdapter.Schemes, s => s.Guid == KnownIdentifiers.GamePowerPlanGuid);
        Assert.Equal(KnownIdentifiers.BalancedPowerPlanGuid, harness.PowerPlanAdapter.ActiveGuid);
        Assert.False(vm.AntiCheatOn);
        Assert.False(vm.PowerPlanOn);
    }

    [Fact]
    public async Task Confirm_BaselineChangedAfterPreview_IsInvalidatedWithoutWrites()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.Baseline.Ensure();
        ApplyOneClickDrift(harness);

        await vm.RefreshStatesCommand.ExecuteAsync(null);
        await vm.PreviewBaselineRestoreCommand.ExecuteAsync(null);
        Assert.True(vm.HasBaselineRestorePreview);

        // 预览之后基线发生变化（如用户删除了旧基线后又发生了新的首次写入）：旧确认不再成立。
        var previewed = harness.SnapshotLibrary.FindBaselinePath()!;
        File.Move(previewed, Path.Combine(harness.SnapshotLibrary.DirectoryPath, "state-baseline-20991231-235959.json"));

        await vm.ConfirmBaselineRestoreCommand.ExecuteAsync(null);

        Assert.False(vm.HasBaselineRestorePreview);
        Assert.Contains("重新预览", vm.LastMessage);
        // 拒绝即零写入：订阅保持开启，没有被旧预览恢复掉。
        Assert.True(harness.WmiManager.Inspect(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName).IsComplete);
        Assert.Contains(harness.PowerPlanAdapter.Schemes, s => s.Guid == KnownIdentifiers.GamePowerPlanGuid);
    }

    [Fact]
    public async Task Confirm_ReplacedBaselineAtSamePath_RequiresFreshPreviewWithoutWriting()
    {
        using var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        var baseline = harness.Baseline.Ensure().Path!;
        await vm.PreviewBaselineRestoreCommand.ExecuteAsync(null);
        harness.SettingsStore.Current = new OptimizerSettings { Games = [], AntiCheat = [] };
        Assert.True(harness.Snapshots.Export(baseline).Succeeded);

        await vm.ConfirmBaselineRestoreCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.Contains("重新预览", vm.LastMessage);
        Assert.False(vm.HasBaselineRestorePreview);
        Assert.False(vm.HasBaselinePreviewText);
    }

    [Fact]
    public async Task Cancel_AfterPreview_ClearsPendingConfirmation()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateAutoOptimizeViewModel();
        harness.Baseline.Ensure();
        ApplyOneClickDrift(harness);
        await vm.RefreshStatesCommand.ExecuteAsync(null);
        await vm.PreviewBaselineRestoreCommand.ExecuteAsync(null);
        Assert.True(vm.HasBaselineRestorePreview);

        vm.CancelBaselineRestoreCommand.Execute(null);

        Assert.False(vm.HasBaselineRestorePreview);
        Assert.False(vm.HasBaselinePreviewText);
        Assert.False(vm.ConfirmBaselineRestoreCommand.CanExecute(null));
        // 取消零写入：系统保持漂移后的状态。
        Assert.True(harness.WmiManager.Inspect(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName).IsComplete);
    }
}
