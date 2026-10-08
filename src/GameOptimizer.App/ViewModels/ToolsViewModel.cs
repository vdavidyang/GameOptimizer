using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.CrossClean;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 其他工具页 ViewModel（P5）：Cross 清理（自动探测 / 手动路径 / 进程占用阻断后经用户明确
/// 确认再忽略重试）。失败项与占用进程如实展示，不谎报成功。
/// </summary>
public partial class ToolsViewModel : ObservableObject
{
    private readonly CrossCacheService _crossCleaner;
    private readonly ILogger<ToolsViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;

    public ToolsViewModel(
        CrossCacheService crossCleaner,
        UiBusyTracker tracker,
        ILogger<ToolsViewModel> logger)
    {
        _crossCleaner = crossCleaner;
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

    /// <summary>Cross 清理（自动探测或使用手动路径）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: false);

    /// <summary>忽略运行中的 League 进程并重试（仅在用户点击该按钮时置位 IgnoreRunningProcesses）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossIgnoreRunningAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: true);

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
            NotifyCleanCommands);

    private void NotifyCleanCommands()
    {
        CleanCrossCommand.NotifyCanExecuteChanged();
        CleanCrossIgnoreRunningCommand.NotifyCanExecuteChanged();
    }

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
