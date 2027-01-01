using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 工具页“状态快照与回滚”区块（FEAT-12）：空态、列表映射、详情、核对、预览与确认的两阶段门控、
/// 外部写入选项的失效、逐项结果与失败提示、删除二次确认与忙碌禁用。
/// 系统访问经真实 Core 用例 + 内存假件，快照文件写在一次性临时目录。
/// </summary>
public sealed class SnapshotPanelViewModelTests
{
    private static SnapshotPanelViewModel CreatePanel(AppTestHarness harness, out ToolsViewModel tools)
    {
        tools = harness.CreateToolsViewModel();
        return tools.Snapshots;
    }

    private static void SeedOwnedIfeo(AppTestHarness harness)
    {
        harness.PriorityStore.SetPriority("game1.exe", CpuPriority.High, IoPriority.High);
        harness.PriorityStore.SetCalls.Clear();
    }

    private static void RemoveIfeo(AppTestHarness harness)
    {
        harness.PriorityStore.RemovePriority("game1.exe");
        harness.PriorityStore.RemoveCalls.Clear();
    }

    [Fact]
    public async Task Refresh_EmptyDirectory_ShowsEmptyStateAndDisablesSelectionCommands()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(panel.Items);
        Assert.False(panel.HasSnapshots);
        Assert.True(panel.HasNoSnapshots);
        Assert.Equal(string.Empty, panel.StatusMessage);
        Assert.False(panel.CanUseSelection);
        Assert.False(panel.ViewDetailCommand.CanExecute(null));
        Assert.False(panel.VerifyCommand.CanExecute(null));
        Assert.False(panel.PreviewRestoreCommand.CanExecute(null));
        Assert.False(panel.RequestDeleteCommand.CanExecute(null));
    }

    [Fact]
    public async Task Create_ListsNewSnapshotAndSelectsIt()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);

        await panel.CreateSnapshotCommand.ExecuteAsync(null);

        var item = Assert.Single(panel.Items);
        Assert.Same(item, panel.SelectedItem);
        Assert.True(panel.HasSnapshots);
        Assert.False(panel.HasNoSnapshots);
        Assert.StartsWith("已创建快照：", panel.StatusMessage);
        Assert.Contains(item.FileName, panel.StatusMessage);
        // 文件名只有时间戳（不含用户名 / PID）。
        Assert.Matches(@"^state-\d{8}-\d{6}(-\d+)?\.json$", item.FileName);
        Assert.True(panel.ViewDetailCommand.CanExecute(null));
    }

    [Fact]
    public async Task ViewDetail_RendersSnapshotSummary()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);

        await panel.ViewDetailCommand.ExecuteAsync(null);

        Assert.True(panel.HasDetail);
        Assert.Contains("创建时间：", panel.DetailText);
        Assert.Contains("配置：已捕获（games.json 内容内嵌）", panel.DetailText);
        Assert.Contains("IFEO：", panel.DetailText);
        Assert.Contains("订阅", panel.DetailText);
        Assert.Contains("电源计划：未创建", panel.DetailText);
    }

    [Fact]
    public async Task Verify_ImmediatelyAfterCreate_ReportsConsistent()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);

        await panel.VerifyCommand.ExecuteAsync(null);

        Assert.True(panel.HasResult);
        Assert.Contains("结论：现网与快照一致", panel.ResultText);
        Assert.Equal("现网与快照一致", panel.StatusMessage);
    }

    [Fact]
    public async Task PreviewRestore_IsZeroWriteAndConfirmIsTheOnlyWriteEntry()
    {
        var harness = new AppTestHarness();
        SeedOwnedIfeo(harness);
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        RemoveIfeo(harness);
        harness.SettingsStore.Current = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "别的游戏", Process = "other.exe" }],
            AntiCheat = [],
        };

        Assert.False(panel.CanConfirmRestore);
        Assert.False(panel.ConfirmRestoreCommand.CanExecute(null));

        await panel.PreviewRestoreCommand.ExecuteAsync(null);

        Assert.True(panel.HasResult);
        Assert.Contains("恢复预览（dry-run，未写入系统）", panel.ResultText);
        Assert.Contains("[计划]", panel.ResultText);
        Assert.True(panel.CanConfirmRestore);
        Assert.True(panel.ConfirmRestoreCommand.CanExecute(null));
        Assert.Empty(harness.PriorityStore.SetCalls);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);

        await panel.ConfirmRestoreCommand.ExecuteAsync(null);

        Assert.False(panel.CanConfirmRestore);
        Assert.False(panel.ConfirmRestoreCommand.CanExecute(null));
        Assert.Contains("恢复结果：", panel.ResultText);
        Assert.Contains("[完成]", panel.ResultText);
        Assert.True(harness.PriorityStore.IsWritten("game1.exe"));
        Assert.Contains(harness.SettingsStore.Current.Games, game => game.Process == "game1.exe");
        Assert.DoesNotContain(harness.SettingsStore.Current.Games, game => game.Process == "other.exe");
    }

    [Fact]
    public async Task ConfirmRestore_WithoutPreview_DoesNothingAndExplains()
    {
        var harness = new AppTestHarness();
        SeedOwnedIfeo(harness);
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        RemoveIfeo(harness);

        await panel.ConfirmRestoreCommand.ExecuteAsync(null);

        Assert.Contains("没有待确认的恢复预览", panel.StatusMessage);
        Assert.Empty(harness.PriorityStore.SetCalls);
    }

    [Fact]
    public async Task IncludeForeign_ChangingAfterPreview_InvalidatesConfirmation()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.True(panel.CanConfirmRestore);

        panel.IncludeForeign = true;

        Assert.False(panel.CanConfirmRestore);
        Assert.False(panel.ConfirmRestoreCommand.CanExecute(null));
        Assert.Equal("恢复选项已修改，请重新预览后再确认恢复", panel.StatusMessage);
    }

    [Fact]
    public async Task SelectingAnotherSnapshot_InvalidatesPendingRestore()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        Assert.Equal(2, panel.Items.Count);
        var other = panel.Items[1];
        panel.Select(other);
        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.True(panel.CanConfirmRestore);

        panel.Select(panel.Items[0]);

        Assert.False(panel.CanConfirmRestore);
        Assert.False(panel.HasResult);
        Assert.False(panel.HasDetail);
    }

    [Fact]
    public async Task RestoreAndDelete_OnlyLatestRequestCanBeConfirmed()
    {
        using var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        var path = Assert.Single(panel.Items).Path;
        var changes = new List<string?>();
        panel.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        changes.Clear();
        await panel.RequestDeleteCommand.ExecuteAsync(null);
        Assert.False(panel.CanConfirmRestore);
        Assert.True(panel.CanConfirmDelete);
        Assert.Contains(nameof(panel.CanConfirmRestore), changes);
        Assert.Contains(nameof(panel.CanConfirmDelete), changes);
        Assert.Empty(panel.ResultText);
        await panel.ConfirmRestoreCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);

        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.False(panel.ConfirmDeleteCommand.CanExecute(null));
        Assert.True(panel.ConfirmRestoreCommand.CanExecute(null));
        await panel.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.True(File.Exists(path));

        await panel.VerifyCommand.ExecuteAsync(null);
        Assert.False(panel.CanConfirmRestore);
        Assert.Contains("现网与快照一致", panel.ResultText);
    }

    [Fact]
    public async Task RestoreOptionsChangedWhileQueued_InvalidatesThePreviewAndQueuedConfirmation()
    {
        using var harness = new AppTestHarness();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = new SnapshotPanelViewModel(harness.SnapshotLibrary, async (_, operation) =>
        {
            await gate.Task;
            await operation();
            return null;
        }, () => false, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        gate.SetResult();
        await panel.CreateSnapshotCommand.ExecuteAsync(null);

        gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preview = panel.PreviewRestoreCommand.ExecuteAsync(null);
        panel.IncludeForeign = true;
        gate.SetResult();
        await preview;
        Assert.False(panel.CanConfirmRestore);
        Assert.Contains("重新预览", panel.StatusMessage);

        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.True(panel.CanConfirmRestore);
        gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirm = panel.ConfirmRestoreCommand.ExecuteAsync(null);
        panel.IncludeForeign = false;
        gate.SetResult();
        await confirm;
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.False(panel.CanConfirmRestore);
    }

    [Fact]
    public async Task ConfirmRestore_WhenSnapshotReplacedAtSamePath_RequiresFreshPreview()
    {
        using var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        var path = Assert.Single(panel.Items).Path;
        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        harness.SettingsStore.Current = new OptimizerSettings { Games = [], AntiCheat = [] };
        Assert.True(harness.Snapshots.Export(path).Succeeded);

        await panel.ConfirmRestoreCommand.ExecuteAsync(null);

        Assert.Equal(0, harness.SettingsStore.SaveCalls);
        Assert.False(panel.CanConfirmRestore);
        Assert.Contains("重新预览", panel.StatusMessage);
    }

    [Fact]
    public async Task Refresh_InvalidatesPendingRestoreEvenWhenSelectionIsPreserved()
    {
        using var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        var selectedPath = Assert.Single(panel.Items).Path;
        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.True(panel.CanConfirmRestore);

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(selectedPath, panel.SelectedItem?.Path);
        Assert.False(panel.CanConfirmRestore);
        await panel.ConfirmRestoreCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task ViewDetail_SelectionChangeDuringQueuedReadDoesNotRenderStaleDetails()
    {
        using var harness = new AppTestHarness();
        Assert.True(harness.SnapshotLibrary.Create().Succeeded);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var panel = new SnapshotPanelViewModel(harness.SnapshotLibrary, async (name, operation) =>
        {
            if (name == "查看快照详情")
            {
                await gate.Task;
            }

            await operation();
            return null;
        }, () => false, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        await panel.RefreshCommand.ExecuteAsync(null);

        var view = panel.ViewDetailCommand.ExecuteAsync(null);
        panel.Select(null);
        gate.SetResult();
        await view;

        Assert.False(panel.HasDetail);
    }

    [Fact]
    public async Task Delete_RequiresSecondConfirmation()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        var path = Assert.Single(panel.Items).Path;

        Assert.False(panel.CanConfirmDelete);
        Assert.False(panel.ConfirmDeleteCommand.CanExecute(null));
        await panel.RequestDeleteCommand.ExecuteAsync(null);

        Assert.True(panel.CanConfirmDelete);
        Assert.True(File.Exists(path));

        await panel.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.False(panel.CanConfirmDelete);
        Assert.False(File.Exists(path));
        Assert.Empty(panel.Items);
        Assert.True(panel.HasNoSnapshots);
        Assert.StartsWith("已删除快照：", panel.StatusMessage);
    }

    [Fact]
    public async Task Refresh_CorruptSnapshot_DetailFailureIsReportedNotSwallowed()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out _);
        Directory.CreateDirectory(harness.SnapshotFiles.DirectoryPath);
        File.WriteAllText(
            Path.Combine(harness.SnapshotFiles.DirectoryPath, "state-20260101-000000.json"),
            "{ not json");

        await panel.RefreshCommand.ExecuteAsync(null);
        Assert.Single(panel.Items);
        await panel.ViewDetailCommand.ExecuteAsync(null);

        Assert.False(panel.HasDetail);
        Assert.StartsWith("无法读取快照：", panel.StatusMessage);
    }

    [Fact]
    public async Task ConfirmRestore_FailedItem_PresentsPerItemResultAndFailurePrompt()
    {
        var harness = new AppTestHarness();
        SeedOwnedIfeo(harness);
        var panel = CreatePanel(harness, out _);
        await panel.CreateSnapshotCommand.ExecuteAsync(null);
        RemoveIfeo(harness);
        harness.PriorityStore.SetError = "注入的写入失败";

        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        await panel.ConfirmRestoreCommand.ExecuteAsync(null);

        Assert.Contains("[失败]", panel.ResultText);
        Assert.Contains("注入的写入失败", panel.ResultText);
        Assert.Contains("失败", panel.StatusMessage);
        Assert.False(panel.CanConfirmRestore);
    }

    [Fact]
    public async Task Create_WhileBusy_DisablesAllSnapshotCommandsUntilDone()
    {
        var harness = new AppTestHarness();
        var panel = CreatePanel(harness, out var tools);
        var gate = new ManualResetEventSlim(false);
        harness.SettingsStore.LoadGate = gate;

        var execution = panel.CreateSnapshotCommand.ExecuteAsync(null);
        try
        {
            Assert.True(tools.IsBusy);
            Assert.True(panel.IsBusy);
            Assert.False(panel.RefreshCommand.CanExecute(null));
            Assert.False(panel.CreateSnapshotCommand.CanExecute(null));
        }
        finally
        {
            gate.Set();
        }

        await execution;

        Assert.False(panel.IsBusy);
        Assert.False(tools.IsBusy);
        Assert.True(panel.RefreshCommand.CanExecute(null));
        Assert.True(panel.CreateSnapshotCommand.CanExecute(null));
        Assert.Single(panel.Items);
    }
}
