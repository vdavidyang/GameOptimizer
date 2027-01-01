using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Settings;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 工具页"配置急救与备份管理"区块（FEAT-35）：清单 / 预览 / 两阶段恢复 / 删除 / 按原因清理。
/// 断言重点是"预览确认前零写入、切换选中项作废确认、只删备份不碰现网配置"。
/// </summary>
public sealed class BackupPanelViewModelTests
{
    [Fact]
    public async Task Refresh_ListsBackupsAndShowsEmptyStateOnlyAfterReading()
    {
        using var harness = new AppTestHarness();
        var panel = CreatePanel(harness);
        Assert.False(panel.HasNoBackups); // 尚未读取，不下"没有备份"的结论。

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.False(panel.HasBackups);
        Assert.Empty(panel.Items);
        Assert.True(panel.HasNoBackups);

        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        await panel.RefreshCommand.ExecuteAsync(null);

        var item = Assert.Single(panel.Items);
        Assert.Equal("普通保存前备份", item.ReasonLabel);
        Assert.True(item.Recognized);
        Assert.Equal(item, panel.SelectedItem);
        Assert.Contains("已有 1 份配置备份", panel.StatusMessage);
        Assert.False(panel.HasNoBackups);
    }

    [Fact]
    public async Task PreviewRestore_ComputesDiffWithoutWriting()
    {
        using var harness = new AppTestHarness();
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);

        await panel.PreviewRestoreCommand.ExecuteAsync(null);

        Assert.Contains("恢复后新增", panel.PreviewText);
        Assert.Contains("游戏 1 项", panel.PreviewText);
        Assert.True(panel.CanConfirmRestore);
        Assert.Equal(0, harness.SettingsStore.SaveCalls); // 预览零写入。
        Assert.Contains("未修改任何文件", panel.StatusMessage);
    }

    [Fact]
    public async Task ConfirmRestore_WritesThroughStoreAndRefreshesList()
    {
        using var harness = new AppTestHarness();
        File.WriteAllText(harness.SettingsStore.FilePath, ValidBackupJson());
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);
        await panel.PreviewRestoreCommand.ExecuteAsync(null);

        await panel.ConfirmRestoreCommand.ExecuteAsync(null);

        Assert.Equal(1, harness.SettingsStore.SaveCalls);
        Assert.Contains(harness.SettingsStore.Current.Games, game => game.Process == "backup-game.exe");
        Assert.Contains("恢复完成", panel.ResultText);
        Assert.Contains("恢复前的配置已备份", panel.ResultText);
        // 恢复前的当前文件被写入单元备份（FirstAid），列表随刷新出现该备份。
        Assert.Contains(panel.Items, item => item.Path.Contains(".FirstAid-"));
        Assert.False(panel.CanConfirmRestore);
    }

    [Fact]
    public async Task SelectionChange_InvalidatesPendingPreviewAndDelete()
    {
        using var harness = new AppTestHarness();
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        WriteBackup(harness, "Import", new DateTime(2026, 12, 1, 11, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);
        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.True(panel.CanConfirmRestore);
        panel.RequestDeleteCommand.Execute(null);
        // 同一时间只允许一个待确认动作：登记删除会作废恢复确认。
        Assert.False(panel.CanConfirmRestore);
        Assert.True(panel.CanConfirmDelete);

        panel.Select(panel.Items.First(item => item.Path != panel.SelectedItem!.Path));

        Assert.False(panel.CanConfirmRestore);
        Assert.False(panel.CanConfirmDelete);
        Assert.Empty(panel.PreviewText);
        await panel.ConfirmRestoreCommand.ExecuteAsync(null);
        Assert.Contains("没有待确认", panel.StatusMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task CorruptBackup_PreviewFailsAndKeepsRestoreClosed()
    {
        using var harness = new AppTestHarness();
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), "{ not json");
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);

        await panel.PreviewRestoreCommand.ExecuteAsync(null);

        Assert.False(panel.CanConfirmRestore);
        Assert.Empty(panel.PreviewText);
        Assert.Contains("无法恢复该备份", panel.StatusMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task Delete_TwoPhaseRemovesOnlyTheBackup()
    {
        using var harness = new AppTestHarness();
        File.WriteAllText(harness.SettingsStore.FilePath, ValidBackupJson());
        var backup = WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);

        panel.RequestDeleteCommand.Execute(null);
        Assert.True(panel.CanConfirmDelete);
        Assert.True(File.Exists(backup)); // 第一步不删文件。

        await panel.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.False(File.Exists(backup));
        Assert.True(File.Exists(harness.SettingsStore.FilePath));
        Assert.Empty(panel.Items);
        Assert.Contains("已删除备份", panel.StatusMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task ConfirmPrune_RequiresCurrentRequest_EvenWhenInvokedDirectly()
    {
        using var harness = new AppTestHarness();
        for (var minute = 0; minute <= SettingsBackupService.DefaultKeepPerReason; minute++)
        {
            WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, minute, 0), ValidBackupJson());
        }

        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);
        var oldest = panel.Items.Last().Path;
        await panel.ConfirmPruneCommand.ExecuteAsync(null);
        Assert.True(File.Exists(oldest));

        await panel.RequestPruneCommand.ExecuteAsync(null);
        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        Assert.True(panel.CanConfirmRestore);
        Assert.False(panel.CanConfirmPrune);
        Assert.False(panel.ConfirmPruneCommand.CanExecute(null));
        await panel.ConfirmPruneCommand.ExecuteAsync(null);
        Assert.True(File.Exists(oldest));

        await panel.RequestPruneCommand.ExecuteAsync(null);
        Assert.False(panel.CanConfirmRestore);
        Assert.Empty(panel.PreviewText);
        await panel.RequestDeleteCommand.ExecuteAsync(null);
        Assert.False(panel.CanConfirmPrune);
        Assert.True(panel.CanConfirmDelete);
        await panel.RefreshCommand.ExecuteAsync(null);
        await panel.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.Equal(SettingsBackupService.DefaultKeepPerReason + 1, harness.SettingsBackups.List().Backups.Count);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task SelectionChangedDuringPreview_DiscardsEvenALateSuccess()
    {
        using var harness = new AppTestHarness();
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        WriteBackup(harness, "Import", new DateTime(2026, 12, 1, 11, 0, 0), ValidBackupJson());
        var panel = harness.CreateToolsViewModel().Backups;
        await panel.RefreshCommand.ExecuteAsync(null);
        using var gate = new ManualResetEventSlim(false);
        harness.SettingsStore.LoadGate = gate;

        var preview = panel.PreviewRestoreCommand.ExecuteAsync(null);
        panel.Select(panel.Items[1]);
        gate.Set();
        await preview;

        Assert.Empty(panel.PreviewText);
        Assert.False(panel.CanConfirmRestore);
        await panel.ConfirmRestoreCommand.ExecuteAsync(null);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task Prune_TwoPhaseKeepsConfiguredCountPerReason()
    {
        using var harness = new AppTestHarness();
        for (var minute = 0; minute < SettingsBackupService.DefaultKeepPerReason + 2; minute++)
        {
            WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, minute, 0), ValidBackupJson());
        }

        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(SettingsBackupService.DefaultKeepPerReason + 2, panel.Items.Count);

        panel.RequestPruneCommand.Execute(null);
        Assert.True(panel.CanConfirmPrune);
        Assert.Equal(SettingsBackupService.DefaultKeepPerReason + 2, panel.Items.Count); // 第一步不删。

        await panel.ConfirmPruneCommand.ExecuteAsync(null);

        Assert.Equal(SettingsBackupService.DefaultKeepPerReason, panel.Items.Count);
        Assert.Contains("已清理旧备份 2 份", panel.StatusMessage);
        Assert.False(panel.CanConfirmPrune);
    }

    [Fact]
    public async Task Busy_BlocksEveryCommandUntilReleased()
    {
        using var harness = new AppTestHarness();
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);

        panel.NotifyBusyChanged(true);

        Assert.False(panel.CanRefresh);
        Assert.False(panel.CanUseSelection);
        Assert.False(panel.RefreshCommand.CanExecute(null));
        Assert.False(panel.PreviewRestoreCommand.CanExecute(null));

        panel.NotifyBusyChanged(false);

        Assert.True(panel.RefreshCommand.CanExecute(null));
        Assert.True(panel.PreviewRestoreCommand.CanExecute(null));
    }

    [Fact]
    public async Task MissingDataDirectory_IsAnEmptyCatalogNotAFailure()
    {
        using var harness = new AppTestHarness();
        // 数据目录不存在时按"没有备份"处理（全新安装的正常结局），不是读取失败。
        Directory.Delete(harness.TransferDirectory, recursive: true);
        var panel = CreatePanel(harness);

        await panel.RefreshCommand.ExecuteAsync(null);

        Assert.True(panel.HasNoBackups);
        Assert.Empty(panel.Items);
    }

    [Fact]
    public async Task ConfirmRestore_StoreFailure_ReportsFailureAndKeepsNoResult()
    {
        using var harness = new AppTestHarness();
        File.WriteAllText(harness.SettingsStore.FilePath, ValidBackupJson());
        harness.SettingsStore.OnSave = _ => SettingsSaveResult.Fail("注入的保存失败");
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);
        await panel.PreviewRestoreCommand.ExecuteAsync(null);

        await panel.ConfirmRestoreCommand.ExecuteAsync(null);

        Assert.Contains("恢复失败", panel.StatusMessage);
        Assert.Contains("注入的保存失败", panel.StatusMessage);
        Assert.Empty(panel.ResultText);
        Assert.False(panel.CanConfirmRestore);
    }

    [Fact]
    public async Task NoSelectionOrNoPendingConfirmation_IsANoOp()
    {
        using var harness = new AppTestHarness();
        WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);
        panel.SelectedItem = null;

        await panel.PreviewRestoreCommand.ExecuteAsync(null);
        panel.RequestDeleteCommand.Execute(null);
        await panel.ConfirmRestoreCommand.ExecuteAsync(null);
        await panel.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.False(panel.CanConfirmRestore);
        Assert.False(panel.CanConfirmDelete);
        Assert.Contains("没有待确认的删除操作", panel.StatusMessage);
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    [Fact]
    public async Task Prune_WithNothingToDelete_SaysSoWithoutDeleting()
    {
        using var harness = new AppTestHarness();
        var backup = WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);

        panel.RequestPruneCommand.Execute(null);
        await panel.ConfirmPruneCommand.ExecuteAsync(null);

        Assert.True(File.Exists(backup));
        Assert.Single(panel.Items);
        Assert.Contains("没有需要清理的旧备份", panel.StatusMessage);
        Assert.False(panel.CanConfirmPrune);
    }

    [Fact]
    public async Task ConfirmDelete_WithoutPending_IsANoOp()
    {
        using var harness = new AppTestHarness();
        var backup = WriteBackup(harness, "Save", new DateTime(2026, 12, 1, 10, 0, 0), ValidBackupJson());
        var panel = CreatePanel(harness);
        await panel.RefreshCommand.ExecuteAsync(null);

        await panel.ConfirmDeleteCommand.ExecuteAsync(null);

        Assert.True(File.Exists(backup));
        Assert.Contains("没有待确认的删除操作", panel.StatusMessage);
    }

    private static BackupPanelViewModel CreatePanel(AppTestHarness harness) => new(
        harness.SettingsBackups,
        async (_, operation) =>
        {
            await operation();
            return null;
        },
        () => false,
        NullLogger.Instance);

    private static string WriteBackup(AppTestHarness harness, string reason, DateTime stamp, string json)
    {
        var path = Path.Combine(harness.TransferDirectory, $"games.json.{reason}-{stamp:yyyyMMdd-HHmmss}.bak");
        File.WriteAllText(path, json);
        return path;
    }

    private static string ValidBackupJson() =>
        """{"schemaVersion":1,"games":[{"Name":"备份游戏","Process":"backup-game.exe","Cpu":3,"Io":3}],"antiCheat":[{"Name":"备份反作弊","Process":"backup-ac.exe","Priority":"Idle"}]}""";
}
