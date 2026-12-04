using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Optimization;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// Tools 页 WMI / Worker 恢复中心面板（MAINT-21）。面板状态和命令集中在这里；页面级
/// <see cref="ExclusiveOperationRunner"/>、忙碌跟踪和系统访问仍由宿主提供，不创建第二套并发门。
/// </summary>
public partial class RecoveryPanelViewModel : ObservableObject
{
    private readonly WmiRecoveryCenterService _recovery;
    private readonly ExclusiveOperationRunner _runner;
    private readonly Func<bool> _isPageBusy;
    private readonly Action _notifyPageCommands;
    private readonly Func<Func<string?, string?>> _buildMask;
    private readonly ILogger _logger;
    private WmiRecoveryCenterReport? _lastReport;

    internal RecoveryPanelViewModel(
        WmiRecoveryCenterService recovery,
        ExclusiveOperationRunner runner,
        Func<bool> isPageBusy,
        Action notifyPageCommands,
        Func<Func<string?, string?>> buildMask,
        ILogger logger)
    {
        _recovery = recovery;
        _runner = runner;
        _isPageBusy = isPageBusy;
        _notifyPageCommands = notifyPageCommands;
        _buildMask = buildMask;
        _logger = logger;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial string Text { get; set; } = string.Empty;

    public bool HasReport => Text.Length > 0;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task InspectRecoveryAsync() =>
        await _runner.RunAsync(
            "检查 WMI / Worker 恢复中心",
            async () =>
            {
                _lastReport = await Task.Run(_recovery.Inspect);
                Render();
                return null;
            },
            _notifyPageCommands,
            failureMessage: message => $"检查恢复中心失败：{message}");

    public Task<string?> ConfirmPauseAllAsync() =>
        _runner.RunAsync(
            "暂停全部自动化",
            async () =>
            {
                if (_lastReport is null)
                {
                    StatusText = "请先检查恢复中心，再确认暂停";
                    return "未检查现场";
                }

                var result = await Task.Run(_recovery.PauseAll);
                ApplyResult(result);
                return result.Succeeded ? null : "部分订阅暂停失败";
            },
            _notifyPageCommands,
            failureMessage: message => $"暂停自动化失败：{message}");

    public Task<string?> ConfirmRebuildAsync() =>
        _runner.RunAsync(
            "按当前配置重建订阅",
            async () =>
            {
                if (_lastReport is null)
                {
                    StatusText = "请先检查恢复中心，再确认重建";
                    return "未检查现场";
                }

                var result = await Task.Run(_recovery.Rebuild);
                ApplyResult(result);
                return result.Succeeded ? null : "部分订阅重建失败";
            },
            _notifyPageCommands,
            failureMessage: message => $"重建订阅失败：{message}");

    internal void NotifyCommands() => CommandRefresh.Notify(InspectRecoveryCommand);

    internal void Render()
    {
        if (_lastReport is not { } report)
        {
            Text = string.Empty;
            return;
        }

        var mask = _buildMask();
        var lines = new List<string>
        {
            $"配置：{report.SettingsOutcome}{(report.SettingsError is null ? string.Empty : $"（{mask(report.SettingsError)}）")}",
            "订阅：",
        };
        foreach (var subscription in report.Subscriptions)
        {
            var state = subscription.State;
            lines.Add($"- {subscription.Subject}：{subscription.ClassifiedCompleteness}，{state.DescribeParts()}，期望启用={subscription.IsExpectedToBeEnabled}");
            if (!state.QuerySucceeded)
            {
                lines.Add($"  查询失败：{mask(state.Error)}");
            }
        }

        if (report.LastOperation is { } lastOperation)
        {
            lines.Add($"最近操作：{lastOperation.Action}，成功={lastOperation.Succeeded}");
            foreach (var item in lastOperation.Items)
            {
                lines.Add($"- {item.Subject}：{item.OutcomeCode}");
                if (item.ReasonCode is { } reasonCode)
                {
                    lines.Add($"  原因：{WmiSubscriptionFailureText.Describe(reasonCode)}（{reasonCode}）");
                }

                foreach (var warning in item.CleanupWarnings)
                {
                    lines.Add($"  staging 清理警告：{warning.Part} {warning.Name}，{warning.Operation} 失败；残留={warning.Remains}");
                }

                if (item.Error is not null)
                {
                    lines.Add($"  详情：{mask(item.Error)}");
                }
            }
        }

        lines.Add($"staging 残留：{report.Evidence.StagingObjects.Count}");
        foreach (var residue in report.Evidence.StagingObjects)
        {
            lines.Add($"- {residue.Kind}：{residue.Name}");
        }

        lines.Add($"悬空 binding：{report.Evidence.DanglingBindings.Count}");
        foreach (var binding in report.Evidence.DanglingBindings)
        {
            lines.Add($"- Filter={binding.FilterReference}；Consumer={binding.ConsumerReference}");
        }

        lines.Add("Worker 回调：");
        if (!report.WorkerCallbacksQuerySucceeded)
        {
            lines.Add($"- 无法读取：{mask(report.WorkerCallbacksError)}");
        }
        else
        {
            lines.AddRange(report.WorkerCallbacks.Select(callback =>
                $"- {callback.Operation}：{callback.State}，事件 {callback.Events}，成功 {callback.Succeeded}"));
        }

        Text = string.Join(Environment.NewLine, lines);
        StatusText = report.Evidence.QuerySucceeded && report.WorkerCallbacksQuerySucceeded
            ? "检查完成：只读，没有修改 WMI。确认后可暂停或重建。"
            : $"检查完成，但证据读取失败：{mask(report.Evidence.Error ?? report.WorkerCallbacksError)}";
    }

    private void ApplyResult(WmiRecoveryActionResult result)
    {
        _lastReport = result.Verification;
        Render();
        var failed = result.Items.Count(item => !item.Succeeded);
        foreach (var item in result.Items.Where(item => !item.Succeeded))
        {
            _logger.LogWarning(
                "WMI 恢复操作失败：{Action} / {SubscriptionKind}；OutcomeCode={OutcomeCode}；ReasonCode={ReasonCode}；RestoreOutcome={RestoreOutcome}",
                result.Action,
                item.Kind,
                item.OutcomeCode,
                item.ReasonCode ?? WmiSubscriptionFailureReason.Unknown,
                item.RestoreOutcome);
        }

        StatusText = failed == 0
            ? (result.Action == WmiRecoveryAction.PauseAll ? "已暂停全部自动化，并完成复检。" : "已按当前配置完成订阅重建，并完成复检。")
            : $"操作完成：成功 {result.Items.Count - failed} 项，失败 {failed} 项。请查看逐项结果与结构化恢复结局。";
        if (result.HasRestoreUncertainty)
        {
            StatusText += " 部分失败项的旧订阅恢复未确认，自动化链路可能已断开。";
        }
    }

    private bool CanRun() => !_isPageBusy();
}
