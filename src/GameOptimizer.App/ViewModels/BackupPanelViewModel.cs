using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Backup;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>备份列表条目（UI 模型）：界面只展示文件名 / 原因 / 时间 / 大小，不展示数据目录的绝对路径。</summary>
public sealed record BackupFileItem(
    string Path,
    string FileName,
    string ReasonLabel,
    DateTimeOffset Timestamp,
    long SizeBytes,
    bool Recognized)
{
    public string DisplayName => $"{FileName}（{Timestamp:yyyy-MM-dd HH:mm:ss}，{FormatSize(SizeBytes)}）";

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}

/// <summary>
/// 工具页的“配置急救与备份管理”区块（FEAT-35）：列出 <c>games.json</c> 的既有备份（保存 / 导入 /
/// 配置档切换 / 快照恢复 / 旧格式迁移 / 损坏文件），只读预览与当前配置的差异，经配置写入工作单元恢复，
/// 并支持按原因保留 N 份与手动清理。
/// <para>两阶段恢复：预览只产出差异摘要（零写入），确认后才调用 Core 恢复；切换选中项会作废待确认操作。
/// 删除与清理同样两阶段（先登记再确认），且只删备份，绝不触碰现网配置。</para>
/// <para>忙碌门控复用页面的 <see cref="ExclusiveOperationRunner"/>（宿主注入执行委托），
/// 因此备份操作与清理 / 诊断 / 健康修复 / 快照互斥。</para>
/// </summary>
public partial class BackupPanelViewModel : ObservableObject
{
    private readonly SettingsBackupService _service;
    private readonly Func<string, Func<Task>, Task<string?>> _runExclusive;
    private readonly ILogger _logger;

    private abstract record PendingAction;
    private sealed record Previewing(string Path) : PendingAction;
    private sealed record PendingRestore(SettingsBackupPreview Preview) : PendingAction;
    private sealed record PendingDelete(string Path) : PendingAction;
    private sealed record PendingPrune : PendingAction;

    public BackupPanelViewModel(
        SettingsBackupService service,
        Func<string, Func<Task>, Task<string?>> runExclusive,
        Func<bool> isPageBusy,
        ILogger logger)
    {
        _service = service;
        _runExclusive = runExclusive;
        _logger = logger;
        IsBusy = isPageBusy();
    }

    public ObservableCollection<BackupFileItem> Items { get; } = [];

    [ObservableProperty]
    public partial BackupFileItem? SelectedItem { get; set; }

    /// <summary>预览摘要（文件名 / 时间 / 条目数 / 与当前配置的差异；不展示绝对路径与 InstallRoot）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial string PreviewText { get; set; } = string.Empty;

    public bool HasPreview => PreviewText.Length > 0;

    /// <summary>恢复 / 清理的逐项结果（只有真正执行过才显示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string ResultText { get; set; } = string.Empty;

    public bool HasResult => ResultText.Length > 0;

    /// <summary>本区块最近一次操作的说明（读取失败 / 预览完成 / 恢复失败都在这里如实呈现）。</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBackups))]
    [NotifyPropertyChangedFor(nameof(HasNoBackups))]
    private partial int? ListedCount { get; set; }

    public bool HasBackups => ListedCount > 0;
    public bool HasNoBackups => ListedCount == 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmRestore))]
    [NotifyPropertyChangedFor(nameof(CanConfirmDelete))]
    [NotifyPropertyChangedFor(nameof(CanConfirmPrune))]
    private partial PendingAction? Pending { get; set; }

    public bool CanConfirmRestore => Pending is PendingRestore;
    public bool CanConfirmDelete => Pending is PendingDelete;
    public bool CanConfirmPrune => Pending is PendingPrune;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool CanRefresh => !IsBusy;
    public bool CanUseSelection => !IsBusy && SelectedItem is not null;
    public bool CanConfirmRestoreNow => !IsBusy && CanConfirmRestore;
    public bool CanConfirmDeleteNow => !IsBusy && CanConfirmDelete;
    public bool CanConfirmPruneNow => !IsBusy && CanConfirmPrune;

    /// <summary>清理按钮文案（保留份数来自 Core 常量，界面不复制数字）。</summary>
    public string PruneButtonText => $"清理旧备份（每类保留 {SettingsBackupService.DefaultKeepPerReason} 份）";

    /// <summary>页面 ListView 的选择转发（单向绑定 + SelectionChanged，避免重建列表时双向回写打环）。</summary>
    public void Select(BackupFileItem? item) => SelectedItem = item;

    /// <summary>宿主忙碌状态变化时通知本区块（由 <see cref="ToolsViewModel"/> 转发）。</summary>
    public void NotifyBusyChanged(bool isBusy)
    {
        IsBusy = isBusy;
        NotifyCommandStates();
    }

    /// <summary>宿主命令刷新时一并通知本区块（忙碌结束 / 开始时按钮状态同步）。</summary>
    public void NotifyCommands() => NotifyCommandStates();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        await _runExclusive("读取配置备份列表", async () =>
        {
            RenderItems(await Task.Run(_service.List));
        });
    }

    /// <summary>预览恢复（第一阶段）：只读解析备份并计算差异，零写入；确认入口从此打开。</summary>
    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task PreviewRestoreAsync()
    {
        if (IsBusy || SelectedItem is not { } item)
        {
            return;
        }

        var pending = new Previewing(item.Path);
        Pending = pending;
        PreviewText = string.Empty;
        ResultText = string.Empty;
        var error = await _runExclusive("预览配置备份恢复", async () =>
        {
            if (!ReferenceEquals(Pending, pending) || SelectedItem?.Path != pending.Path)
            {
                return;
            }

            var preview = await Task.Run(() => _service.Preview(item.Path));
            if (!ReferenceEquals(Pending, pending) || SelectedItem?.Path != pending.Path)
            {
                return;
            }

            if (!preview.CanRestore)
            {
                Pending = null;
                StatusMessage = $"无法恢复该备份：{preview.Error}";
                return;
            }

            PreviewText = ViewModelText.DescribeBackupPreview(preview);
            Pending = new PendingRestore(preview);
            StatusMessage = "预览完成：未修改任何文件。确认无误后点击“确认恢复”。";
            _logger.LogInformation("配置备份预览完成：{FileName}", item.FileName);
        });

        if (ReferenceEquals(Pending, pending))
        {
            Pending = null;
            if (error is not null)
            {
                StatusMessage = $"预览失败：{error}";
            }
        }
    }

    /// <summary>确认恢复（唯一写入口）：恢复经配置写入工作单元（锁内先备份当前文件），随后按新配置核对订阅。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmRestoreNow))]
    private async Task ConfirmRestoreAsync()
    {
        if (Pending is not PendingRestore pending)
        {
            StatusMessage = "没有待确认的恢复预览，请先点击“预览恢复”";
            return;
        }

        await _runExclusive("确认恢复配置备份", async () =>
        {
            // 等待跨页面写锁期间仍可能切换选中项，在进入写入路径前消费当前确认。
            if (!ReferenceEquals(Pending, pending))
            {
                StatusMessage = "恢复预览已失效，请重新预览后再确认";
                return;
            }

            Pending = null;
            PreviewText = string.Empty;
            var result = await Task.Run(() => _service.Restore(pending.Preview));
            if (!result.Restored)
            {
                StatusMessage = $"恢复失败：{result.Error}";
                _logger.LogWarning("配置备份恢复失败：{Error}", result.Error);
                return;
            }

            var listed = await Task.Run(_service.List);
            RenderItems(listed, $"恢复完成：写入游戏 {result.GamesWritten} 项、反作弊 {result.AntiCheatWritten} 项"
                + (result.Notes.Count == 0 ? string.Empty : $"；{result.Notes.Count} 条备注见结果区"));
            ResultText = ViewModelText.DescribeBackupRestore(result);
            _logger.LogInformation(
                "配置备份恢复完成：游戏 {Games} 项、反作弊 {AntiCheat} 项、备注 {Notes} 条",
                result.GamesWritten, result.AntiCheatWritten, result.Notes.Count);
        });
    }

    /// <summary>删除第一步：只登记待确认目标，不删文件。</summary>
    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private Task RequestDeleteAsync()
    {
        if (IsBusy || SelectedItem is not { } item)
        {
            return Task.CompletedTask;
        }

        PreviewText = string.Empty;
        Pending = new PendingDelete(item.Path);
        StatusMessage = $"将删除备份 {item.FileName}（只删备份，不影响当前配置；删除后不可恢复），请点击“确认删除”";
        return Task.CompletedTask;
    }

    /// <summary>删除第二步：删除选中的备份文件并刷新列表。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmDeleteNow))]
    private async Task ConfirmDeleteAsync()
    {
        if (Pending is not PendingDelete pending)
        {
            StatusMessage = "没有待确认的删除操作";
            return;
        }

        await _runExclusive("删除配置备份", async () =>
        {
            if (!ReferenceEquals(Pending, pending))
            {
                StatusMessage = "删除确认已失效，请重新选择备份";
                return;
            }

            var result = await Task.Run(() => _service.Delete([pending.Path]));
            if (!result.Succeeded)
            {
                StatusMessage = $"删除失败：{string.Join("；", result.Failures)}";
                return;
            }

            ResultText = string.Empty;
            RenderItems(await Task.Run(_service.List), $"已删除备份：{string.Join("、", result.DeletedFileNames)}");
            _logger.LogInformation("已删除配置备份：{FileName}", string.Join("、", result.DeletedFileNames));
        });
    }

    /// <summary>清理旧备份第一步：登记“按原因保留 N 份”的计划，不删文件。</summary>
    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private Task RequestPruneAsync()
    {
        if (IsBusy)
        {
            return Task.CompletedTask;
        }

        PreviewText = string.Empty;
        Pending = new PendingPrune();
        StatusMessage = $"将按命名原因各保留最近 {SettingsBackupService.DefaultKeepPerReason} 份备份，删除更旧的备份"
            + "（只删备份，不影响当前配置），请点击“确认清理旧备份”";
        return Task.CompletedTask;
    }

    /// <summary>清理旧备份第二步：按原因保留最近 N 份并刷新列表。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmPruneNow))]
    private async Task ConfirmPruneAsync()
    {
        if (Pending is not PendingPrune pending)
        {
            StatusMessage = "没有待确认的清理操作，请先点击“清理旧备份”";
            return;
        }

        await _runExclusive("清理旧配置备份", async () =>
        {
            if (!ReferenceEquals(Pending, pending))
            {
                StatusMessage = "没有待确认的清理操作，请先点击“清理旧备份”";
                return;
            }

            Pending = null;
            var result = await Task.Run(() => _service.Prune());
            if (!result.Succeeded)
            {
                RenderItems(await Task.Run(_service.List), $"清理旧备份失败：{string.Join("；", result.Failures)}");
                _logger.LogWarning("清理旧配置备份失败：{Failures}", string.Join("；", result.Failures));
                return;
            }

            RenderItems(await Task.Run(_service.List), result.Deleted == 0
                ? $"没有需要清理的旧备份（每类保留最近 {SettingsBackupService.DefaultKeepPerReason} 份）"
                : $"已清理旧备份 {result.Deleted} 份（每类保留最近 {SettingsBackupService.DefaultKeepPerReason} 份）");
            _logger.LogInformation("已清理旧配置备份 {Deleted} 份", result.Deleted);
        });
    }

    /// <summary>刷新使旧确认失效，即使同一路径的条目仍然被选中。</summary>
    private void RenderItems(SettingsBackupListResult listed, string? message = null)
    {
        Pending = null;
        PreviewText = string.Empty;
        var previousPath = SelectedItem?.Path;
        Items.Clear();
        foreach (var backup in listed.Backups)
        {
            Items.Add(new BackupFileItem(
                backup.Path,
                backup.FileName,
                ViewModelText.DescribeBackupReason(backup.Reason, backup.Recognized),
                backup.Timestamp,
                backup.SizeBytes,
                backup.Recognized));
        }

        ListedCount = listed.Succeeded ? Items.Count : null;
        SelectedItem = Items.FirstOrDefault(item => item.Path == previousPath) ?? Items.FirstOrDefault();
        if (!listed.Succeeded)
        {
            StatusMessage = (message is null ? string.Empty : message + "；") + $"读取备份列表失败：{listed.Error}";
            _logger.LogWarning("读取配置备份列表失败：{Error}", listed.Error);
            return;
        }

        StatusMessage = message ?? (Items.Count == 0 ? string.Empty : $"已有 {Items.Count} 份配置备份");
    }

    private void NotifyCommandStates()
    {
        CommandRefresh.Notify(
            RefreshCommand,
            PreviewRestoreCommand,
            ConfirmRestoreCommand,
            RequestDeleteCommand,
            ConfirmDeleteCommand,
            RequestPruneCommand,
            ConfirmPruneCommand);

        // 这些属性被 XAML 直接绑定（可见性 / 可用性），命令刷新不会替它们发通知。
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanUseSelection));
        OnPropertyChanged(nameof(CanConfirmRestoreNow));
        OnPropertyChanged(nameof(CanConfirmDeleteNow));
        OnPropertyChanged(nameof(CanConfirmPruneNow));
    }

    partial void OnIsBusyChanged(bool value) => NotifyCommandStates();

    partial void OnPendingChanged(PendingAction? value) => NotifyCommandStates();

    /// <summary>切换选中项：旧预览 / 结果与待确认操作全部作废（对另一份备份的确认不再成立）。</summary>
    partial void OnSelectedItemChanged(BackupFileItem? value)
    {
        PreviewText = string.Empty;
        ResultText = string.Empty;
        if (Pending is not null)
        {
            Pending = null;
            StatusMessage = "已切换备份，请重新选择操作";
        }

        NotifyCommandStates();
    }
}
