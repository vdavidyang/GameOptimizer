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
    // ---- 一键全开（步骤进度 + 取消 + 撤销） ----

    [RelayCommand(CanExecute = nameof(CanStartOneClick))]
    private async Task RunOneClickAsync()
    {
        if (IsBusy)
        {
            return;
        }

        OneClickRunning = true;
        _oneClickCancellation = new CancellationTokenSource();
        NotifyOperationCommands();

        // Progress<T> 在 UI 线程回调；Enable 在线程池执行，逐步上报。
        var progress = new Progress<OneClickStepResult>(ApplyStepResult);
        var cancellation = _oneClickCancellation.Token;
        try
        {
            await _runner.RunAsync("一键全开", async () =>
            {
                // CFG-02：一键全开的首步就是按当前列表重建两条订阅 —— 门禁拒绝时整个流程不执行
                // 任何步骤（UI 状态已进入运行态并随后立即收敛，提示条给出暂停原因）。
                var load = await Task.Run(() => _settingsService.Load());
                if (!CheckConfigGate(load, "一键全开"))
                {
                    return null;
                }

                ResetOneClickSteps();
                var result = await Task.Run(() => _oneClick.Enable(BuildOneClickRequest(load.Settings), cancellation, progress));
                var effectiveResult = result with { RevertPlan = MergeRevertPlans(_lastOneClick?.RevertPlan, result.RevertPlan) };
                _lastOneClick = effectiveResult;
                RenderOneClickOutcome(effectiveResult);
                return null;
            }, NotifyOperationCommands, failureMessage: message => $"一键全开执行异常：{message}", isSystemWrite: true);
        }
        finally
        {
            OneClickRunning = false;
            _oneClickCancellation?.Dispose();
            _oneClickCancellation = null;
            NotifyOperationCommands();
        }
    }

    /// <summary>一键全开请求：游戏 / 反作弊列表取自当前配置，两条订阅回调指向本机 Worker。</summary>
    private OneClickRequest BuildOneClickRequest(OptimizerSettings settings) => new()
    {
        Games = settings.Games,
        AntiCheat = settings.AntiCheat,
        AntiCheatCallback = BuildCallback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat),
        GameAffinityCallback = BuildCallback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity),
    };

    /// <summary>把全部计划步骤先呈现为"等待中…"，随执行进度逐个更新结局。</summary>
    private void ResetOneClickSteps()
    {
        OneClickSteps.Clear();
        foreach (var step in OneClickOptimizationService.PlannedSteps)
        {
            OneClickSteps.Add(new OneClickStepItem { Name = step.Name });
        }
    }

    /// <summary>按最终结果重绘步骤并给出汇总（Progress 回调可能与返回次序交错，故以最终结果为准）。</summary>
    private void RenderOneClickOutcome(OneClickResult result)
    {
        foreach (var step in result.Steps)
        {
            ApplyStepResult(step);
        }

        HasRevertableSteps = result.RevertPlan is not null;
        if (result.Baseline is { } baseline)
        {
            BaselineRestoreAvailable = baseline.Succeeded;
        }

        // FEAT-14：一键若触发了首次基线快照（或其失败），随汇总一并提示（已存在时静默不重复打扰）。
        var outcome = result.WasCancelled ? "一键全开已取消" : "一键全开完成";
        var summary = $"{outcome}：成功 {result.SucceededCount} 项，跳过 {result.SkippedCount} 项，失败 {result.FailedCount} 项";
        if (result.HasFailures)
        {
            summary += "；已成功应用的步骤可点击“撤销已应用步骤”恢复";
        }

        LastMessage = ViewModelText.WithBaselineNote(summary, result.Baseline);
        _logger.LogInformation("一键全开完成：{Summary}", string.Join("；", result.Steps.Select(s => $"{s.Name}={s.Status}")));
    }

    private static OneClickRevertPlan? MergeRevertPlans(OneClickRevertPlan? previous, OneClickRevertPlan? current)
    {
        if (previous is null)
        {
            return current;
        }

        if (current is null)
        {
            return previous;
        }

        return new OneClickRevertPlan(
            previous.StepIds.Concat(current.StepIds).Distinct(StringComparer.Ordinal).ToArray(),
            previous.Games.Concat(current.Games).DistinctBy(game => game.Process, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    /// <summary>取消一键全开：令牌只在步骤之间检查，进行中步骤的内部系统写入会完整执行。</summary>
    [RelayCommand(CanExecute = nameof(CanCancelOneClick))]
    private void CancelOneClick()
    {
        var cancellation = _oneClickCancellation;
        if (cancellation is null || cancellation.IsCancellationRequested)
        {
            return;
        }

        cancellation.Cancel();
        NotifyOperationCommands();
        _logger.LogInformation("一键全开取消请求已提交（在当前步骤结束后生效）");
        LastMessage = "已请求取消：当前步骤完成后停止，剩余步骤记为跳过。";
    }

    /// <summary>恢复入口：撤销一键全开中本次真正创建的步骤（OC-01 撤销计划：一键前已开启的订阅 / 已存在的计划不在其中）。</summary>
    [RelayCommand(CanExecute = nameof(CanRevertOneClick))]
    private async Task RevertOneClickAsync()
    {
        if (_lastOneClick?.RevertPlan is not { } plan)
        {
            return;
        }

        await RunExclusiveAsync("撤销一键全开已应用步骤", async () =>
        {
            // 撤销只消费一键时捕获的计划：不重新读当前配置，一键后新增的游戏不在恢复范围（OC-01）。
            var result = await Task.Run(() => _oneClick.Revert(plan));
            LastMessage = $"撤销完成：成功 {result.SucceededCount} 项，失败 {result.FailedCount} 项"
                + (result.HasFailures ? $"（{ViewModelText.FailureDetails(result.Items)}）" : string.Empty);
            _logger.LogInformation("一键全开撤销完成：{Message}", LastMessage);
            _lastOneClick = null;
            HasRevertableSteps = false;
        });
    }

    private bool CanStartOneClick() => !IsBusy && !OneClickRunning && SettingsApplicable;
    private bool CanCancelOneClick() => OneClickRunning && _oneClickCancellation is { IsCancellationRequested: false };
    private bool CanRevertOneClick() => !IsBusy && HasRevertableSteps;

    /// <summary>刷新全部受门控 / 门禁影响的命令可用性（一键、取消、撤销、基线恢复与两个立即优化）。</summary>
    private void NotifyOperationCommands() =>
        CommandRefresh.Notify(
            OptimizeAntiCheatNowCommand,
            OptimizeGameAffinityNowCommand,
            RunOneClickCommand,
            CancelOneClickCommand,
            RevertOneClickCommand,
            PreviewBaselineRestoreCommand,
            ConfirmBaselineRestoreCommand);

    private void ApplyStepResult(OneClickStepResult step)
    {
        var item = OneClickSteps.FirstOrDefault(i => i.Name == step.Name);
        if (item is null)
        {
            return;
        }

        item.StateLevel = step.Status switch
        {
            OperationStatus.Succeeded => "Normal",
            OperationStatus.Skipped => "Caution",
            _ => "Error",
        };
        item.StateText = step.Status switch
        {
            OperationStatus.Succeeded => "成功",
            OperationStatus.Skipped => step.Detail ?? "跳过",
            _ => "失败",
        };
    }

}
