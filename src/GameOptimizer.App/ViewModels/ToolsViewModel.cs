using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 其他工具页 ViewModel（P5）：Cross 清理（自动探测 / 手动路径 / 进程占用阻断后经用户明确
/// 确认再忽略重试 / 删除前预览条目数与大小并要求确认）与一键自检诊断报告（FEAT-04，
/// 只读聚合用例 → 可复制文本）。失败项与占用进程如实展示，不谎报成功。
/// </summary>
/// <remarks>
/// Cross 清理是两阶段的（CROSS-01）：两个清理命令都只跑预览（目标校验 + 统计，零删除），
/// 只有"确认清理"才带 <see cref="CrossCleanRequest.Confirmed"/> 调用 Core 用例真正删除；
/// 手动路径一改，待确认的预览立即作废（预览显示的条目数不能再代表另一个目录）。
/// </remarks>
public partial class ToolsViewModel : ObservableObject
{
    private readonly CrossCacheService _crossCleaner;
    private readonly IDiagnosticsService _diagnostics;
    private readonly ILogger<ToolsViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;
    private DiagnosticsReport? _lastReport;
    private CrossCleanRequest? _pendingCrossRequest;

    public ToolsViewModel(
        CrossCacheService crossCleaner,
        IDiagnosticsService diagnostics,
        UiBusyTracker tracker,
        ILogger<ToolsViewModel> logger)
    {
        _crossCleaner = crossCleaner;
        _diagnostics = diagnostics;
        _logger = logger;
        _runner = new ExclusiveOperationRunner(tracker, logger, () => IsBusy, value => IsBusy = value, message => LastMessage = message);
    }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>手动指定的英雄联盟安装目录（留空 = 自动探测）。</summary>
    [ObservableProperty]
    public partial string ManualPathInput { get; set; } = string.Empty;

    /// <summary>最近一次操作的用户可读结果。</summary>
    [ObservableProperty]
    public partial string LastMessage { get; set; } = string.Empty;

    /// <summary>上次清理被进程占用阻断时置位，提供"忽略占用并重试"入口（用户明确确认后执行）。</summary>
    [ObservableProperty]
    public partial bool CanIgnoreRunning { get; set; }

    /// <summary>已有预览结果待确认（"确认清理"按钮可见）；确认前不会删除任何文件。</summary>
    [ObservableProperty]
    public partial bool CanConfirmClean { get; set; }

    /// <summary>诊断报告文本（生成后可复制；尚未生成为空字符串）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial string ReportText { get; set; } = string.Empty;

    /// <summary>报告区是否可见（已生成过报告）。</summary>
    public bool HasReport => !string.IsNullOrEmpty(ReportText);

    /// <summary>脱敏开关：隐藏运行用户名与绝对路径。只按已生成的报告重画，不重新查询。</summary>
    [ObservableProperty]
    public partial bool MaskSensitiveInfo { get; set; }

    /// <summary>切换脱敏不重新查询，只按最后一次生成的报告重画。</summary>
    partial void OnMaskSensitiveInfoChanged(bool value) => RenderReport();

    /// <summary>手动路径改了，之前的预览（目标 / 条目数 / 大小）不再代表要删的东西。</summary>
    partial void OnManualPathInputChanged(string value)
    {
        if (_pendingCrossRequest is null)
        {
            return;
        }

        ClearPendingConfirmation();
        LastMessage = "手动路径已修改，请重新预览后再确认清理";
    }

    /// <summary>Cross 清理预览（自动探测或使用手动路径）：只统计，不删除。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: false);

    /// <summary>忽略运行中的 League 进程并重新预览（仅在用户点击该按钮时置位 IgnoreRunningProcesses）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossIgnoreRunningAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: true);

    /// <summary>确认执行删除：只有这里会把 Confirmed 置位，Core 用例因而会真正删除文件。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task ConfirmCleanAsync() =>
        _runner.RunAsync(
            "确认清理英雄联盟 Cross 文件夹",
            async () =>
            {
                if (_pendingCrossRequest is null)
                {
                    LastMessage = "没有待确认的清理操作，请先点击“自动探测并清理”预览目标";
                    return null;
                }

                var request = _pendingCrossRequest with { Confirmed = true };
                var result = await Task.Run(() => _crossCleaner.Clean(request));
                ApplyCrossResult(result, request);
                return null;
            },
            NotifyCommands);

    /// <summary>生成自检诊断报告（FEAT-04）：只读聚合用例 → 可复制文本；不写盘、不改任何系统状态。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task GenerateDiagnosticsAsync() =>
        await _runner.RunAsync(
            "生成自检诊断报告",
            async () =>
            {
                _lastReport = await Task.Run(_diagnostics.GetReport);
                RenderReport();
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"生成诊断报告失败：{message}");

    private bool CanRun() => !IsBusy;

    private bool CanConfirm() => CanConfirmClean && !IsBusy;

    /// <summary>两个清理命令只差"是否忽略占用"这一项用户确认；两者都只预览，删除需另行确认。</summary>
    private Task CleanCrossCoreAsync(bool ignoreRunningProcesses) =>
        _runner.RunAsync(
            ignoreRunningProcesses ? "清理 Cross（忽略占用重试）" : "清理英雄联盟 Cross 文件夹",
            async () =>
            {
                var manual = string.IsNullOrWhiteSpace(ManualPathInput) ? null : ManualPathInput.Trim();
                var request = new CrossCleanRequest
                {
                    ManualInstallPath = manual,
                    IgnoreRunningProcesses = ignoreRunningProcesses,
                };
                var result = await Task.Run(() => _crossCleaner.Clean(request));
                ApplyCrossResult(result, request);
                return null;
            },
            NotifyCommands);

    private void NotifyCommands()
    {
        CleanCrossCommand.NotifyCanExecuteChanged();
        CleanCrossIgnoreRunningCommand.NotifyCanExecuteChanged();
        ConfirmCleanCommand.NotifyCanExecuteChanged();
        GenerateDiagnosticsCommand.NotifyCanExecuteChanged();
    }

    private void RenderReport() =>
        ReportText = _lastReport is null ? string.Empty : DiagnosticsReportText.Build(_lastReport, MaskSensitiveInfo);

    private void ApplyCrossResult(CrossCleanResult result, CrossCleanRequest request)
    {
        if (result.RequiresConfirmation)
        {
            _pendingCrossRequest = request;
            CanConfirmClean = true;
            CanIgnoreRunning = false;
            LastMessage = DescribePreview(result);
        }
        else if (result.Succeeded)
        {
            ClearPendingConfirmation();
            CanIgnoreRunning = false;
            LastMessage = DescribeSuccess(result);
        }
        else if (result.RunningProcesses.Count > 0)
        {
            ClearPendingConfirmation();
            LastMessage = $"检测到英雄联盟相关进程正在运行，已取消清理：{string.Join("、", result.RunningProcesses)}。"
                + "请先关闭游戏/客户端，或点击“忽略占用并重试”。";
            CanIgnoreRunning = true;
        }
        else
        {
            ClearPendingConfirmation();
            LastMessage = $"清理失败：{result.Error}";
            if (result.FailedItems.Count > 0)
            {
                LastMessage += $"（失败项示例：{string.Join("；", result.FailedItems.Take(3))}…）";
            }

            CanIgnoreRunning = false;
        }

        _logger.LogInformation("Cross 清理完成：{Message}", LastMessage);
    }

    private void ClearPendingConfirmation()
    {
        _pendingCrossRequest = null;
        CanConfirmClean = false;
    }

    /// <summary>预览文案：目标 / 条目数 / 大小 + 会被跳过的链接，并说明尚未删除。</summary>
    private static string DescribePreview(CrossCleanResult result)
    {
        var message = $"准备清理：{result.CrossPath}（共 {result.EntryCount} 项，约 {FormatSize(result.TotalBytes)}）";
        if (SkippedSummary(result) is { } skipped)
        {
            message += $"；另有 {skipped}会被跳过";
        }

        return message + "。删除不可恢复，请点击“确认清理”继续。";
    }

    private static string DescribeSuccess(CrossCleanResult result)
    {
        if (result.WasEmpty)
        {
            return $"Cross 目录已是空的，无需清理（{result.CrossPath}）";
        }

        if (result.DeletedCount == 0)
        {
            return $"Cross 目录没有可删除的项目：{result.CrossPath}（{SkippedSummary(result) ?? "无可删内容"}）";
        }

        var message = $"Cross 目录已清理完成：{result.CrossPath}";
        if (SkippedSummary(result) is { } skipped)
        {
            message += $"（已删除 {result.DeletedCount} 项，另跳过 {skipped}）";
        }

        return message;
    }

    /// <summary>被跳过内容的摘要（链接 / 属性不可读），没有跳过项时返回 null。</summary>
    private static string? SkippedSummary(CrossCleanResult result)
    {
        var parts = new List<string>();
        if (result.SkippedReparsePoints.Count > 0)
        {
            parts.Add($"{result.SkippedReparsePoints.Count} 个链接");
        }

        if (result.UnreadableItems.Count > 0)
        {
            parts.Add($"{result.UnreadableItems.Count} 项无法读取属性");
        }

        return parts.Count == 0 ? null : string.Join("、", parts);
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
    };
}
