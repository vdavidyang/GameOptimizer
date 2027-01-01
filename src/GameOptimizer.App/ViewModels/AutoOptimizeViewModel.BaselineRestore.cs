using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

public partial class AutoOptimizeViewModel
{
    // ---- 恢复到一键前（FEAT-20：消费 FEAT-14 基线快照；两段式确认与快照库 FEAT-12 同型） ----

    /// <summary>存在基线快照时"恢复到一键前状态"入口可见（随状态刷新读取；恢复目标以基线内容为准）。</summary>
    [ObservableProperty]
    public partial bool BaselineRestoreAvailable { get; set; }

    /// <summary>恢复预览 / 恢复结果的逐项结局（只有真正预览或执行过才显示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBaselinePreviewText))]
    public partial string BaselinePreviewText { get; set; } = string.Empty;

    public bool HasBaselinePreviewText => BaselinePreviewText.Length > 0;

    /// <summary>存在待确认的基线恢复预览（预览与确认之间基线变化会作废它）。</summary>
    [ObservableProperty]
    public partial bool HasBaselineRestorePreview { get; set; }

    public bool CanConfirmBaselineRestore => !IsBusy && HasBaselineRestorePreview;

    /// <summary>恢复预览（第一段）：dry-run 只产出逐项计划，零系统写入。</summary>
    [RelayCommand(CanExecute = nameof(CanPreviewBaselineRestore))]
    private async Task PreviewBaselineRestoreAsync()
    {
        var previewVersion = Interlocked.Increment(ref _baselinePreviewVersion);
        ClearBaselineRestorePreview();
        await RunExclusiveAsync("预览恢复到一键前状态", async () =>
        {
            if (previewVersion != Volatile.Read(ref _baselinePreviewVersion))
            {
                return;
            }

            var outcome = await Task.Run(() => _snapshots.RestoreBaseline(new StateRestoreOptions(DryRun: true)));
            if (previewVersion != Volatile.Read(ref _baselinePreviewVersion))
            {
                return;
            }

            if (!outcome.SnapshotLoaded || outcome.Restore is null)
            {
                BaselinePreviewText = string.Empty;
                ClearBaselineRestorePreview();
                LastMessage = $"恢复预览失败：{outcome.LoadError}";
                _logger.LogWarning("恢复到一键前预览失败：{Error}", outcome.LoadError);
                return;
            }

            if (outcome.Confirmation is null)
            {
                BaselinePreviewText = string.Empty;
                ClearBaselineRestorePreview();
                LastMessage = "无法固定预览的基线版本，请重新预览后再确认恢复";
                return;
            }

            BaselinePreviewText = ViewModelText.DescribeRestore(outcome.Restore, dryRun: true);
            _pendingBaselineRestore = outcome.Confirmation;
            HasBaselineRestorePreview = true;
            LastMessage = $"预览完成：{outcome.Restore.PlannedCount} 项待执行，未写入任何系统状态；确认无误后点击“确认恢复”。";
            _logger.LogInformation("恢复到一键前预览完成：计划 {Planned} 项", outcome.Restore.PlannedCount);
        });
    }

    /// <summary>确认恢复（第二段，唯一真实写入口）：基线路径与预览时不一致即作废（上下文失效与快照库同型）。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmBaselineRestore))]
    private async Task ConfirmBaselineRestoreAsync()
    {
        if (_pendingBaselineRestore is not { } pendingRestore)
        {
            LastMessage = "没有待确认的恢复预览，请先点击“恢复到一键前状态”";
            return;
        }

        await RunExclusiveAsync("确认恢复到一键前状态", async () =>
        {
            if (!ReferenceEquals(_pendingBaselineRestore, pendingRestore))
            {
                LastMessage = "基线恢复预览已失效，请重新预览后再确认";
                return;
            }

            // 预览与确认之间基线被删除或重新捕获（其他操作触发了新的首次写入），旧确认不再成立，必须重新预览。
            var currentPath = _snapshots.FindBaselinePath();
            if (!string.Equals(currentPath, pendingRestore.Path, StringComparison.Ordinal))
            {
                BaselinePreviewText = string.Empty;
                ClearBaselineRestorePreview();
                LastMessage = "基线快照在预览后发生了变化，请重新预览后再确认恢复";
                _logger.LogWarning("基线恢复确认被拒绝：基线路径已变化（{Previewed} → {Current}）", pendingRestore.Path, currentPath);
                return;
            }

            ClearBaselineRestorePreview();
            BaselinePreviewText = string.Empty;
            var outcome = await Task.Run(() => _snapshots.ConfirmRestore(pendingRestore));
            if (!outcome.SnapshotLoaded || outcome.Restore is null)
            {
                LastMessage = $"恢复失败：{outcome.LoadError}";
                _logger.LogWarning("恢复到一键前失败：{Error}", outcome.LoadError);
                return;
            }

            var result = outcome.Restore;
            BaselinePreviewText = ViewModelText.DescribeRestore(result, dryRun: false);
            ClearBaselineRestorePreview();
            LastMessage = result.Succeeded
                ? $"已恢复到基线快照记录的状态：执行 {result.ExecutedCount} 项，跳过 {result.SkippedCount} 项"
                : $"恢复完成，但有 {result.FailedCount} 项失败（其余条目已按计划处理）；可重新预览后重试";
            _logger.LogInformation("恢复到一键前完成：执行 {Executed}，跳过 {Skipped}，失败 {Failed}",
                result.ExecutedCount, result.SkippedCount, result.FailedCount);
        });
    }

    /// <summary>取消待确认的恢复预览（只清除登记，零写入）。</summary>
    [RelayCommand]
    private void CancelBaselineRestore()
    {
        Interlocked.Increment(ref _baselinePreviewVersion);
        BaselinePreviewText = string.Empty;
        ClearBaselineRestorePreview();
        LastMessage = "已取消恢复预览";
    }

    private bool CanPreviewBaselineRestore() => !IsBusy;

    private void ClearBaselineRestorePreview()
    {
        _pendingBaselineRestore = null;
        HasBaselineRestorePreview = false;
    }

}
