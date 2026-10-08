using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 其他工具页 ViewModel（P5）：Cross 清理（自动探测 / 手动路径 / 进程占用阻断后经用户明确
/// 确认再忽略重试）与一键自检诊断报告（FEAT-04，只读聚合用例 → 可复制文本）。
/// 失败项与占用进程如实展示，不谎报成功。
/// </summary>
public partial class ToolsViewModel : ObservableObject
{
    private readonly CrossCacheService _crossCleaner;
    private readonly IDiagnosticsService _diagnostics;
    private readonly ILogger<ToolsViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;
    private DiagnosticsReport? _lastReport;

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

    /// <summary>Cross 清理（自动探测或使用手动路径）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: false);

    /// <summary>忽略运行中的 League 进程并重试（仅在用户点击该按钮时置位 IgnoreRunningProcesses）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossIgnoreRunningAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: true);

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

    /// <summary>两个命令只差"是否忽略占用"这一项用户确认，请求装配与结果呈现共用一份实现。</summary>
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
                ApplyCrossResult(result);
                return null;
            },
            NotifyCommands);

    private void NotifyCommands()
    {
        CleanCrossCommand.NotifyCanExecuteChanged();
        CleanCrossIgnoreRunningCommand.NotifyCanExecuteChanged();
        GenerateDiagnosticsCommand.NotifyCanExecuteChanged();
    }

    private void RenderReport() =>
        ReportText = _lastReport is null ? string.Empty : DiagnosticsReportText.Build(_lastReport, MaskSensitiveInfo);

    private void ApplyCrossResult(CrossCleanResult result)
    {
        if (result.Succeeded && result.WasEmpty)
        {
            LastMessage = $"Cross 目录已是空的，无需清理（{result.CrossPath}）";
            CanIgnoreRunning = false;
        }
        else if (result.Succeeded)
        {
            LastMessage = $"Cross 目录已清理完成：{result.CrossPath}";
            CanIgnoreRunning = false;
        }
        else if (result.RunningProcesses.Count > 0)
        {
            LastMessage = $"检测到英雄联盟相关进程正在运行，已取消清理：{string.Join("、", result.RunningProcesses)}。"
                + "请先关闭游戏/客户端，或点击“忽略占用并重试”。";
            CanIgnoreRunning = true;
        }
        else
        {
            LastMessage = $"清理失败：{result.Error}";
            if (result.FailedItems.Count > 0)
            {
                LastMessage += $"（失败项示例：{string.Join("；", result.FailedItems.Take(3))}…）";
            }

            CanIgnoreRunning = false;
        }

        _logger.LogInformation("Cross 清理完成：{Message}", LastMessage);
    }
}
