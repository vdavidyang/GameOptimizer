using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>快照列表条目（UI 模型）：文件名 / 写入时间 / 大小；列表每次读取后整表重建。</summary>
public sealed record SnapshotFileItem(string Path, string FileName, DateTimeOffset LastWriteTime, long SizeBytes)
{
    public string DisplayName => $"{FileName}（{LastWriteTime:yyyy-MM-dd HH:mm:ss}，{FormatSize(SizeBytes)}）";

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}

/// <summary>
/// 工具页的“状态快照与回滚”区块（FEAT-12）：创建 / 列表 / 详情 / 核对 / 预览恢复 / 确认恢复 / 删除。
/// <para>系统访问全部经 Core 的 <see cref="StateSnapshotLibraryService"/>；恢复没有第三种语义，
/// 预览是 <see cref="StateRestoreOptions.DryRun"/>，确认后才执行真实恢复。预演与删除都是两阶段：
/// 切换选中项或修改“包含外部写入”会立即作废待确认操作。</para>
/// <para>忙碌门控复用页面的 <see cref="ExclusiveOperationRunner"/>（宿主注入执行委托），
/// 因此快照操作与清理 / 诊断 / 健康修复互斥。宿主忙碌标志是唯一真相，这里只维护镜像用于命令门控。</para>
/// </summary>
public partial class SnapshotPanelViewModel : ObservableObject
{
    private readonly StateSnapshotLibraryService _service;
    private readonly Func<string, Func<Task>, Task<string?>> _runExclusive;
    private readonly ILogger _logger;

    private abstract record PendingAction;
    private sealed record PreviewingRestore(string Path, bool IncludeForeign, long SelectionVersion) : PendingAction;
    private sealed record PendingRestore(string Path, SnapshotRestoreConfirmation Confirmation) : PendingAction;
    private sealed record PendingDelete(string Path) : PendingAction;

    private PendingAction? _pendingAction;
    private long _selectionVersion;
    private bool _listLoaded;

    public SnapshotPanelViewModel(
        StateSnapshotLibraryService service,
        Func<string, Func<Task>, Task<string?>> runExclusive,
        Func<bool> isPageBusy,
        ILogger logger)
    {
        _service = service;
        _runExclusive = runExclusive;
        _logger = logger;
        IsBusy = isPageBusy();
    }

    public ObservableCollection<SnapshotFileItem> Items { get; } = [];

    [ObservableProperty]
    public partial SnapshotFileItem? SelectedItem { get; set; }

    /// <summary>选中快照的内容摘要（文件名 / 时间 / 配置 / IFEO / 订阅 / 电源计划）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDetail))]
    public partial string DetailText { get; set; } = string.Empty;

    public bool HasDetail => DetailText.Length > 0;

    /// <summary>核对结论或恢复的逐项结局（只有真正执行过才显示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    public partial string ResultText { get; set; } = string.Empty;

    public bool HasResult => ResultText.Length > 0;

    /// <summary>本区块最近一次操作的说明（读取失败 / 预览完成 / 恢复失败都在这里如实呈现）。</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoSnapshots))]
    public partial bool HasSnapshots { get; set; }

    /// <summary>列表成功读取过且为空时的空态提示（尚未读取 / 读取失败都不下“没有快照”的结论）。</summary>
    public bool HasNoSnapshots => _listLoaded && !HasSnapshots;

    /// <summary>恢复时是否包含外部写入的 IFEO 值（默认关：外部值默认跳过）。</summary>
    [ObservableProperty]
    public partial bool IncludeForeign { get; set; }

    public bool CanConfirmRestore => _pendingAction is PendingRestore;

    public bool CanConfirmDelete => _pendingAction is PendingDelete;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    public bool CanRefresh => !IsBusy;
    public bool CanCreate => !IsBusy;
    public bool CanUseSelection => !IsBusy && SelectedItem is not null;
    public bool CanConfirmRestoreNow => !IsBusy && CanConfirmRestore;
    public bool CanConfirmDeleteNow => !IsBusy && CanConfirmDelete;

    /// <summary>页面 ListView 的选择转发（单向绑定 + SelectionChanged，避免重建列表时双向回写打环）。</summary>
    public void Select(SnapshotFileItem? item) => SelectedItem = item;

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
        SetPendingAction(null);
        DetailText = string.Empty;
        ResultText = string.Empty;
        await _runExclusive("读取状态快照列表", async () =>
        {
            var listed = await Task.Run(_service.List);
            if (!listed.Succeeded)
            {
                RenderItems([], listReadable: false);
                StatusMessage = $"读取快照列表失败：{listed.Error}";
                _logger.LogWarning("读取状态快照列表失败：{Error}", listed.Error);
                return;
            }

            RenderItems(listed.Files);
            StatusMessage = Items.Count == 0
                ? string.Empty
                : $"已有 {Items.Count} 个快照（自动保留最近 {StateSnapshotFileStore.RetentionCount} 份）";
        });
    }

    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateSnapshotAsync()
    {
        await _runExclusive("创建状态快照", async () =>
        {
            SetPendingAction(null);
            var result = await Task.Run(_service.Create);
            LogRetention(result.PrunedPaths, result.RetentionFailures);
            if (!result.Succeeded)
            {
                StatusMessage = $"创建快照失败：{result.Error}";
                _logger.LogWarning("创建状态快照失败：{Error}", result.Error);
                return;
            }

            var listed = await Task.Run(_service.List);
            RenderItems(listed.Succeeded ? listed.Files : [], selectPath: result.Path, listReadable: listed.Succeeded);
            var pruned = result.PrunedPaths?.Count ?? 0;
            StatusMessage = $"已创建快照：{Path.GetFileName(result.Path)}"
                + (pruned == 0 ? string.Empty : $"；已按保留策略删除 {pruned} 个最旧快照");
            _logger.LogInformation("已创建状态快照：{Path}（清理最旧快照 {Pruned} 份）", result.Path, pruned);
        });
    }

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task ViewDetailAsync()
    {
        await WithSelectionAsync(
            "查看快照详情",
            async (item, selectionVersion) =>
            {
                if (!IsCurrentSelection(item, selectionVersion))
                {
                    return;
                }

                SetPendingAction(null);
                var read = await Task.Run(() => _service.Read(item.Path));
                if (!IsCurrentSelection(item, selectionVersion))
                {
                    return;
                }

                if (read.Outcome != StateSnapshotReadOutcome.Ok || read.Snapshot is null)
                {
                    DetailText = string.Empty;
                    StatusMessage = $"无法读取快照：{read.Error ?? read.Outcome.ToString()}";
                    return;
                }

                DetailText = DescribeSnapshot(read.Snapshot);
                StatusMessage = $"已读取快照 {item.FileName}";
            });
    }

    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task VerifyAsync()
    {
        await WithSelectionAsync(
            "与现网核对快照",
            async (item, selectionVersion) =>
            {
                if (!IsCurrentSelection(item, selectionVersion))
                {
                    return;
                }

                SetPendingAction(null);
                var outcome = await Task.Run(() => _service.Verify(item.Path));
                if (!IsCurrentSelection(item, selectionVersion))
                {
                    return;
                }

                if (!outcome.SnapshotLoaded || outcome.Verification is null)
                {
                    ResultText = string.Empty;
                    StatusMessage = $"核对失败：{outcome.LoadError}";
                    return;
                }

                var verification = outcome.Verification;
                ResultText = DescribeVerification(verification);
                StatusMessage = verification.IsConsistent
                    ? "现网与快照一致"
                    : $"现网与快照不一致：发现 {verification.DifferCount} 处差异，{verification.UnverifiableCount} 处无法核对";
                _logger.LogInformation("状态快照核对：{Status}", StatusMessage);
            });
    }

    /// <summary>预览恢复（dry-run）：只产出逐项计划，零系统写入；确认入口从此打开。</summary>
    [RelayCommand(CanExecute = nameof(CanUseSelection))]
    private async Task PreviewRestoreAsync()
    {
        if (IsBusy || SelectedItem is not { } item)
        {
            return;
        }

        var selectionVersion = Volatile.Read(ref _selectionVersion);
        var pending = new PreviewingRestore(item.Path, IncludeForeign, selectionVersion);
        SetPendingAction(pending);
        ResultText = string.Empty;

        var error = await _runExclusive("预览快照恢复", async () =>
        {
            if (!ReferenceEquals(_pendingAction, pending) || !IsCurrentSelection(item, pending.SelectionVersion))
            {
                return;
            }

            var options = new StateRestoreOptions(DryRun: true, pending.IncludeForeign);
            var outcome = await Task.Run(() => _service.Restore(pending.Path, options));
            if (!ReferenceEquals(_pendingAction, pending)
                || !IsCurrentSelection(item, pending.SelectionVersion)
                || IncludeForeign != pending.IncludeForeign)
            {
                return;
            }

            if (!outcome.SnapshotLoaded || outcome.Restore is null || outcome.Confirmation is null)
            {
                SetPendingAction(null);
                StatusMessage = $"预览恢复失败：{outcome.LoadError ?? "未能固定预览的快照版本，请重新预览"}";
                return;
            }

            ResultText = ViewModelText.DescribeRestore(outcome.Restore, dryRun: true);
            SetPendingAction(new PendingRestore(pending.Path, outcome.Confirmation));
            StatusMessage = $"预览完成：{outcome.Restore.PlannedCount} 项待执行，未写入任何系统状态。"
                + "确认无误后点击“确认恢复”。";
        });

        if (ReferenceEquals(_pendingAction, pending))
        {
            SetPendingAction(null);
            StatusMessage = error is null ? "预览未完成，请重新预览后再确认恢复" : $"预览恢复失败：{error}";
        }
    }

    /// <summary>确认恢复（唯一的真实写入口）：再次调用 Core 恢复，使用预览时的外部写入选项。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmRestoreNow))]
    private async Task ConfirmRestoreAsync()
    {
        if (_pendingAction is not PendingRestore pending)
        {
            StatusMessage = "没有待确认的恢复预览，请先点击“预览恢复”";
            return;
        }

        await _runExclusive("确认恢复状态快照", async () =>
        {
            if (!ReferenceEquals(_pendingAction, pending))
            {
                StatusMessage = "恢复预览已失效，请重新预览后再确认";
                return;
            }

            SetPendingAction(null);
            var outcome = await Task.Run(() => _service.ConfirmRestore(pending.Confirmation));
            if (!outcome.SnapshotLoaded || outcome.Restore is null)
            {
                StatusMessage = $"恢复失败：{outcome.LoadError}";
                _logger.LogWarning("恢复状态快照失败：{Error}", outcome.LoadError);
                return;
            }

            var result = outcome.Restore;
            ResultText = ViewModelText.DescribeRestore(result, dryRun: false);
            StatusMessage = result.Succeeded
                ? $"恢复完成：执行 {result.ExecutedCount} 项，跳过 {result.SkippedCount} 项"
                : $"恢复完成，但有 {result.FailedCount} 项失败（其余条目已按计划处理）；可重新预览后重试失败项";
            _logger.LogInformation(
                "状态快照恢复完成：执行 {Executed}，跳过 {Skipped}，失败 {Failed}",
                result.ExecutedCount, result.SkippedCount, result.FailedCount);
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

        DetailText = string.Empty;
        ResultText = string.Empty;
        SetPendingAction(new PendingDelete(item.Path));
        StatusMessage = $"将删除快照 {item.FileName}（删除后不可恢复），请点击“确认删除”";
        return Task.CompletedTask;
    }

    /// <summary>删除第二步：删除托管目录内的快照并刷新列表。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmDeleteNow))]
    private async Task ConfirmDeleteAsync()
    {
        if (_pendingAction is not PendingDelete pending)
        {
            StatusMessage = "没有待确认的删除操作";
            return;
        }

        await _runExclusive("删除状态快照", async () =>
        {
            if (!ReferenceEquals(_pendingAction, pending))
            {
                StatusMessage = "删除确认已失效，请重新选择快照";
                return;
            }

            SetPendingAction(null);
            var deletedName = Path.GetFileName(pending.Path);
            var result = await Task.Run(() => _service.Delete(pending.Path));
            if (!result.Succeeded)
            {
                StatusMessage = $"删除失败：{result.Error}";
                return;
            }
            var listed = await Task.Run(_service.List);
            RenderItems(listed.Succeeded ? listed.Files : [], listReadable: listed.Succeeded);
            DetailText = string.Empty;
            ResultText = string.Empty;
            StatusMessage = $"已删除快照：{deletedName}";
            _logger.LogInformation("已删除状态快照：{Path}", pending.Path);
        });
    }

    private Task WithSelectionAsync(string operationName, Func<SnapshotFileItem, long, Task> operation)
    {
        if (IsBusy || SelectedItem is not { } item)
        {
            return Task.CompletedTask;
        }

        var selectionVersion = Volatile.Read(ref _selectionVersion);
        return _runExclusive(operationName, () => operation(item, selectionVersion));
    }

    private bool IsCurrentSelection(SnapshotFileItem item, long selectionVersion) =>
        selectionVersion == Volatile.Read(ref _selectionVersion) && ReferenceEquals(SelectedItem, item);

    /// <summary>整表重建（保持原选中项，否则按指定路径，最后落在第一项）。</summary>
    private void RenderItems(IReadOnlyList<StateSnapshotFileInfo> files, string? selectPath = null, bool listReadable = true)
    {
        SetPendingAction(null);
        var previousPath = SelectedItem?.Path;
        Items.Clear();
        foreach (var file in files)
        {
            Items.Add(new SnapshotFileItem(file.Path, file.FileName, file.LastWriteTime, file.SizeBytes));
        }

        if (listReadable && !_listLoaded)
        {
            _listLoaded = true;
            OnPropertyChanged(nameof(HasNoSnapshots));
        }

        HasSnapshots = Items.Count > 0;
        SelectedItem = Items.FirstOrDefault(item => item.Path == selectPath)
            ?? Items.FirstOrDefault(item => item.Path == previousPath)
            ?? Items.FirstOrDefault();
        NotifyCommandStates();
    }

    private void SetPendingAction(PendingAction? action)
    {
        if (ReferenceEquals(_pendingAction, action))
        {
            return;
        }

        _pendingAction = action;
        OnPropertyChanged(nameof(CanConfirmRestore));
        OnPropertyChanged(nameof(CanConfirmDelete));
        NotifyCommandStates();
    }

    private void NotifyCommandStates()
    {
        CommandRefresh.Notify(
            RefreshCommand,
            CreateSnapshotCommand,
            ViewDetailCommand,
            VerifyCommand,
            PreviewRestoreCommand,
            ConfirmRestoreCommand,
            RequestDeleteCommand,
            ConfirmDeleteCommand);

        // 这些属性被 XAML 直接绑定（可见性 / 可用性），命令刷新不会替它们发通知。
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanCreate));
        OnPropertyChanged(nameof(CanUseSelection));
        OnPropertyChanged(nameof(CanConfirmRestoreNow));
        OnPropertyChanged(nameof(CanConfirmDeleteNow));
    }

    partial void OnIsBusyChanged(bool value) => NotifyCommandStates();

    /// <summary>切换选中项：旧详情 / 结果与两类待确认操作全部作废（对另一个快照的确认不再成立）。</summary>
    partial void OnSelectedItemChanged(SnapshotFileItem? value)
    {
        Interlocked.Increment(ref _selectionVersion);
        DetailText = string.Empty;
        ResultText = string.Empty;
        if (_pendingAction is not null)
        {
            SetPendingAction(null);
            StatusMessage = "已切换快照，请重新选择操作";
        }
        NotifyCommandStates();
    }

    /// <summary>修改“包含外部写入”后旧预览不再代表当前选项，必须重新预览。</summary>
    partial void OnIncludeForeignChanged(bool value)
    {
        if (_pendingAction is not (PreviewingRestore or PendingRestore))
        {
            return;
        }

        SetPendingAction(null);
        StatusMessage = "恢复选项已修改，请重新预览后再确认恢复";
    }

    private void LogRetention(IReadOnlyList<string>? prunedPaths, IReadOnlyList<string>? failures)
    {
        foreach (var path in prunedPaths ?? [])
        {
            _logger.LogInformation("快照保留策略：已删除最旧快照 {Path}", path);
        }

        foreach (var failure in failures ?? [])
        {
            _logger.LogWarning("快照保留策略：删除最旧快照失败 {Failure}", failure);
        }
    }

    private static string DescribeSnapshot(StateSnapshot snapshot)
    {
        var text = new StringBuilder();
        text.AppendLine($"创建时间：{snapshot.CreatedAt:yyyy-MM-dd HH:mm:ss}");
        text.AppendLine($"工具版本：{snapshot.ToolVersion}");
        text.AppendLine($"配置：{DescribeSettings(snapshot.Settings)}");
        text.AppendLine($"IFEO：{DescribeIfeo(snapshot.Ifeo)}");
        foreach (var subscription in snapshot.WmiSubscriptions)
        {
            text.AppendLine($"订阅 {subscription.FilterName}：{DescribeSubscription(subscription)}");
        }

        text.Append($"电源计划：{DescribePowerPlan(snapshot.PowerPlan)}");
        return text.ToString();
    }

    private static string DescribeSettings(SnapshotSettingsSection settings) => settings.Outcome switch
    {
        SettingsLoadOutcome.Ok => "已捕获（games.json 内容内嵌）",
        SettingsLoadOutcome.Missing => "未捕获内容（快照时配置文件不存在）",
        SettingsLoadOutcome.Corrupt => $"未捕获内容（快照时配置损坏：{settings.FallbackReason}）",
        _ => $"未捕获内容（快照时配置读取失败：{settings.FallbackReason}）",
    };

    private static string DescribeIfeo(IReadOnlyList<SnapshotIfeoEntry> entries)
    {
        if (entries.Count == 0)
        {
            return "0 个进程";
        }

        var owned = entries.Count(entry => entry.Ownership == IfeoPriorityOwnership.Owned);
        var foreign = entries.Count(entry => entry.Ownership == IfeoPriorityOwnership.Foreign);
        var failed = entries.Count(entry => !entry.QuerySucceeded);
        return $"{entries.Count} 个进程（本工具写入 {owned}，外部写入 {foreign}"
            + (failed == 0 ? "）" : $"，查询失败 {failed}）");
    }

    private static string DescribeSubscription(SnapshotWmiSubscription subscription) =>
        !subscription.QuerySucceeded
            ? $"查询失败：{subscription.Error}"
            : subscription.Completeness switch
            {
                WmiSubscriptionCompleteness.Complete => "三要素齐全",
                WmiSubscriptionCompleteness.Partial => "三要素不完整",
                WmiSubscriptionCompleteness.Absent => "未创建",
                _ => "状态未知",
            };

    private static string DescribePowerPlan(SnapshotPowerPlan powerPlan)
    {
        if (!powerPlan.QuerySucceeded)
        {
            return $"查询失败：{powerPlan.Error}";
        }

        if (!powerPlan.Exists)
        {
            return "未创建";
        }

        return powerPlan.IsActive switch
        {
            true => $"{powerPlan.Name ?? "已创建"}（快照时为活动方案）",
            false => $"{powerPlan.Name ?? "已创建"}（快照时未激活）",
            null => $"{powerPlan.Name ?? "已创建"}（快照时激活状态未知）",
        };
    }

    private static string DescribeVerification(StateSnapshotVerification verification)
    {
        var text = new StringBuilder();
        text.AppendLine(verification.IsConsistent
            ? "结论：现网与快照一致"
            : $"结论：发现 {verification.DifferCount} 处差异，{verification.UnverifiableCount} 处无法核对");
        text.AppendLine($"配置：{DescribeVerificationStatus(verification.Settings)}");
        foreach (var entry in verification.Ifeo)
        {
            text.AppendLine($"IFEO {entry.Process}：{DescribeVerificationStatus(entry.Status)}");
        }

        foreach (var entry in verification.Wmi)
        {
            text.AppendLine($"订阅 {entry.FilterName}：{DescribeVerificationStatus(entry.Status)}");
        }

        text.Append($"电源计划：{DescribeVerificationStatus(verification.PowerPlan)}");
        return text.ToString();
    }

    private static string DescribeVerificationStatus(StateVerificationStatus status) => status switch
    {
        StateVerificationStatus.Match => "一致",
        StateVerificationStatus.Differs => "不一致",
        StateVerificationStatus.SnapshotUnknown => "快照未捕获（无法核对）",
        StateVerificationStatus.LiveQueryFailed => "现网查询失败（无法核对）",
        _ => status.ToString(),
    };
}
