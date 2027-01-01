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
    // ---- 开关操作（页面 Toggled 事件转发；回填/忙碌/无变化时不触发系统修改） ----

    public void ApplyAntiCheatToggle(bool enabled) =>
        DispatchToggle(enabled, AntiCheatOn, "反作弊自动优化订阅", () => ToggleAntiCheatCoreAsync(enabled));

    public void ApplyGameAffinityToggle(bool enabled) =>
        DispatchToggle(enabled, GameAffinityOn, "游戏相关性自动优化订阅", () => ToggleGameAffinityCoreAsync(enabled));

    public void ApplyPowerPlanToggle(bool enabled) =>
        DispatchToggle(enabled, PowerPlanOn, "游戏专用电源计划", () => TogglePowerPlanCoreAsync(enabled));

    /// <summary>FEAT-08：游戏退出还原开关（独于其余订阅；默认关，开启后才写入退出事件订阅）。</summary>
    public void ApplyGameExitToggle(bool enabled) =>
        DispatchToggle(enabled, GameExitOn, "游戏退出还原电源计划", () => ToggleGameExitCoreAsync(enabled));

    /// <summary>FEAT-13：游戏启动自动激活开关（独于其余订阅；默认关，开启后才写入创建事件订阅）。</summary>
    public void ApplyGameLaunchToggle(bool enabled) =>
        DispatchToggle(enabled, GameLaunchOn, "游戏启动自动激活电源计划", () => ToggleGameLaunchCoreAsync(enabled));

    /// <summary>FEAT-31：调度提示总开关事件转发（页面 Toggled → VM）。回填 / 忙碌 / 同值不触发写入。</summary>
    public void ApplySchedulingHintsToggle(bool enabled)
    {
        if (_schedulingHintsBackfillGuard.IsBackfilling || !SchedulingHintsEnabled || enabled == SchedulingHintsOn)
        {
            ForceSchedulingHintsBackfill(SchedulingHintsOn, AntiCheatSchedulingHintsOn);
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}进程调度提示",
            () => SaveSchedulingHintsCoreAsync(enabled, AntiCheatSchedulingHintsOn));
    }

    /// <summary>FEAT-31：反作弊子开关事件转发（同一份偏好记录的另一个字段）。</summary>
    public void ApplyAntiCheatSchedulingHintsToggle(bool enabled)
    {
        if (_schedulingHintsBackfillGuard.IsBackfilling || !SchedulingHintsEnabled || enabled == AntiCheatSchedulingHintsOn)
        {
            ForceSchedulingHintsBackfill(SchedulingHintsOn, AntiCheatSchedulingHintsOn);
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}反作弊进程调度提示",
            () => SaveSchedulingHintsCoreAsync(SchedulingHintsOn, enabled));
    }

    /// <summary>FEAT-31：保存偏好（机器级 HKLM 写入，需管理员权限）；失败回读真实偏好回填并如实提示。</summary>
    private async Task SaveSchedulingHintsCoreAsync(bool enabled, bool antiCheat)
    {
        if (await PreferenceSave.TrySaveAsync(_logger, "保存进程调度提示策略失败",
                () => _schedulingPolicy.SavePolicy(new ProcessSchedulingPolicy(enabled, antiCheat))) is { } error)
        {
            var stored = await Task.Run(_schedulingPolicy.GetPolicy);
            ForceSchedulingHintsBackfill(stored.Enabled, stored.ApplyToAntiCheat);
            LastMessage = $"进程调度提示保存失败（写入机器级设置需要管理员权限）：{error.Message}";
            return;
        }

        ForceSchedulingHintsBackfill(enabled, antiCheat);
        LastMessage = (enabled, antiCheat) switch
        {
            (true, true) => "已开启进程调度提示：回调将对已成功优化的游戏与反作弊进程关断电源节流并提升内存优先级。",
            (true, false) => "已开启进程调度提示：回调将对已成功优化的游戏进程关断电源节流并提升内存优先级（反作弊进程保持现状）。",
            _ => "已关闭进程调度提示（默认）：回调不触碰进程的电源节流与内存优先级。",
        };
        _logger.LogInformation("进程调度提示策略已保存：{Enabled}/{ApplyToAntiCheat}", enabled, antiCheat);
    }

    /// <summary>程序化回填调度提示开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceSchedulingHintsBackfill(bool enabled, bool antiCheat) =>
        _schedulingHintsBackfillGuard.Run(() =>
        {
            BackfillGuard.Set(enabled, () => SchedulingHintsOn, value => SchedulingHintsOn = value,
                OnPropertyChanged, nameof(SchedulingHintsOn));
            BackfillGuard.Set(antiCheat, () => AntiCheatSchedulingHintsOn, value => AntiCheatSchedulingHintsOn = value,
                OnPropertyChanged, nameof(AntiCheatSchedulingHintsOn));
        });

    /// <summary>FEAT-32：IFEO 漂移自愈开关事件转发（页面 Toggled → VM）。回填 / 忙碌 / 同值不触发写入。</summary>
    public void ApplyIfeoDriftRepairToggle(bool enabled)
    {
        if (_ifeoDriftRepairBackfillGuard.IsBackfilling || !IfeoDriftRepairEnabled || enabled == IfeoDriftRepairOn)
        {
            ForceIfeoDriftRepairBackfill(IfeoDriftRepairOn);
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}游戏优先级自动修复",
            () => SaveIfeoDriftRepairCoreAsync(enabled));
    }

    /// <summary>FEAT-32：保存自愈偏好（机器级 HKLM 写入，需管理员权限）；失败回读真实偏好回填并如实提示。</summary>
    private async Task SaveIfeoDriftRepairCoreAsync(bool enabled)
    {
        if (await PreferenceSave.TrySaveAsync(_logger, "保存游戏优先级自动修复设置失败",
                () => _ifeoDriftRepair.Save(enabled)) is { } error)
        {
            var stored = await Task.Run(_ifeoDriftRepair.GetEnabled);
            ForceIfeoDriftRepairBackfill(stored);
            LastMessage = $"游戏优先级自动修复设置保存失败（需要管理员权限）：{error.Message}";
            return;
        }

        ForceIfeoDriftRepairBackfill(enabled);
        LastMessage = enabled
            ? "已开启游戏优先级自动修复。启动时会按当前设置修复缺失或已变更的优先级，外部设置只报告，不会接管。"
            : "已关闭游戏优先级自动修复。启动时不会检查或修改优先级。";
        _logger.LogInformation("IFEO 漂移自愈偏好已保存：{Enabled}", enabled);
    }

    /// <summary>程序化回填自愈开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceIfeoDriftRepairBackfill(bool enabled) =>
        _ifeoDriftRepairBackfillGuard.Run(() =>
            BackfillGuard.Set(enabled, () => IfeoDriftRepairOn, value => IfeoDriftRepairOn = value,
                OnPropertyChanged, nameof(IfeoDriftRepairOn)));

    private void DispatchToggle(bool enabled, bool knownState, string displayName, Func<Task> operation)
    {
        if (!CanToggle || enabled == knownState)
        {
            // 回填或拒绝执行：强制 INPC 通知，让控件回到与系统一致的显示。
            OnPropertyChanged(nameof(AntiCheatOn));
            OnPropertyChanged(nameof(GameAffinityOn));
            OnPropertyChanged(nameof(PowerPlanOn));
            OnPropertyChanged(nameof(GameExitOn));
            OnPropertyChanged(nameof(GameLaunchOn));
            return;
        }

        _ = RunExclusiveAsync($"{(enabled ? "开启" : "关闭")}{displayName}", async () =>
        {
            await operation();
            await RefreshStatesCoreAsync();
        });
    }

    private async Task ToggleAntiCheatCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _antiCheatSubscriptions.Disable());
            SetOutcome("关闭反作弊自动优化订阅", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启反作弊自动优化订阅"))
        {
            return;
        }

        var result = await Task.Run(() => _antiCheatSubscriptions.Enable(
            load.Settings.AntiCheat, BuildCallback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("反作弊自动优化订阅", result, () => _antiCheatSubscriptions.Disable());
            return;
        }

        SetOutcome("开启反作弊自动优化订阅", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    private async Task ToggleGameAffinityCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _gameAffinitySubscriptions.Disable());
            SetOutcome("关闭游戏相关性自动优化订阅", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启游戏相关性自动优化订阅"))
        {
            return;
        }

        var result = await Task.Run(() => _gameAffinitySubscriptions.Enable(
            load.Settings.Games, BuildCallback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("游戏相关性自动优化订阅", result, () => _gameAffinitySubscriptions.Disable());
            return;
        }

        SetOutcome("开启游戏相关性自动优化订阅", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    /// <summary>
    /// FEAT-08：开关游戏退出还原订阅。开启时按当前游戏列表写 <c>__InstanceDeletionEvent</c> 订阅；
    /// 列表为空时与其余订阅同一口径（空列表拼不出合法查询 → 顺手收敛并如实提示，不谎报已开启）。
    /// </summary>
    private async Task ToggleGameExitCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _gameExitSubscriptions.Disable());
            SetOutcome("关闭游戏退出还原电源计划", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启游戏退出还原电源计划"))
        {
            return;
        }

        var result = await Task.Run(() => _gameExitSubscriptions.Enable(
            load.Settings.Games, BuildCallback(KnownIdentifiers.WorkerCommandRestorePowerPlan)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("游戏退出还原电源计划", result, () => _gameExitSubscriptions.Disable());
            return;
        }

        SetOutcome("开启游戏退出还原电源计划", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    /// <summary>
    /// FEAT-13：开关游戏启动激活订阅。开启时按当前游戏列表写 <c>__InstanceCreationEvent</c> 订阅；
    /// 列表为空时与其余订阅同一口径（空列表拼不出合法查询 → 顺手收敛并如实提示，不谎报已开启）。
    /// </summary>
    private async Task ToggleGameLaunchCoreAsync(bool enable)
    {
        if (!enable)
        {
            var disabled = await Task.Run(() => _gameLaunchSubscriptions.Disable());
            SetOutcome("关闭游戏启动自动激活电源计划", disabled.Succeeded, disabled.Error ?? "订阅已移除");
            return;
        }

        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, "开启游戏启动自动激活电源计划"))
        {
            return;
        }

        var result = await Task.Run(() => _gameLaunchSubscriptions.Enable(
            load.Settings.Games, BuildCallback(KnownIdentifiers.WorkerCommandActivatePowerPlan)));
        if (result.RequiresDisable)
        {
            await DisableEmptyTargetSubscriptionAsync("游戏启动自动激活电源计划", result, () => _gameLaunchSubscriptions.Disable());
            return;
        }

        SetOutcome("开启游戏启动自动激活电源计划", result.Succeeded, result.Error ?? "订阅三要素已确认完整", result.Baseline);
    }

    /// <summary>
    /// 目标列表为空时的开启请求（WMI-02）：空列表拼不出合法查询，订阅不应存在 ——
    /// 顺手收敛掉可能残留的旧订阅并如实提示，不谎报"已开启"。
    /// </summary>
    private async Task DisableEmptyTargetSubscriptionAsync(
        string displayName, WmiSubscriptionEnableResult enable, Func<WmiOperationResult> disable)
    {
        var removed = await Task.Run(disable);
        var reason = enable.Message ?? $"{displayName}的目标列表为空";
        LastMessage = removed.Succeeded
            ? $"{reason}（已禁用{displayName}）"
            : $"{reason}（禁用{displayName}失败：{removed.Error}）";
        _logger.LogInformation("开启{DisplayName}被拒绝（目标列表为空）：{Message}", displayName, LastMessage);
    }

    private async Task TogglePowerPlanCoreAsync(bool enable)
    {
        // 电源计划内容不消费游戏列表，但约束 7 的门禁字面覆盖电源计划写入 —— 配置不可读时一并暂停。
        var load = await Task.Run(() => _settingsService.Load());
        if (!CheckConfigGate(load, enable ? "创建游戏专用电源计划" : "删除游戏专用电源计划"))
        {
            return;
        }

        var result = enable
            ? await Task.Run(() => _powerPlans.CreateOrUpdate())
            : await Task.Run(() => _powerPlans.Remove());
        SetOutcome(enable ? "创建游戏专用电源计划" : "删除游戏专用电源计划",
            result.Succeeded, result.Error ?? result.Message ?? "已完成", result.Baseline);
    }

    // ---- 立即优化 ----

    [RelayCommand(CanExecute = nameof(CanRunImmediate))]
    private async Task OptimizeAntiCheatNowAsync()
    {
        await RunExclusiveAsync("立即优化反作弊进程", async () =>
        {
            // CFG-02 定案：立即优化按配置列表写进程优先级 / 亲和性，属"把配置变成系统状态"，纳入同一门禁。
            var load = await Task.Run(() => _settingsService.Load());
            if (!CheckConfigGate(load, "立即优化反作弊进程"))
            {
                return;
            }

            var result = await Task.Run(() => _runtimeOptimization.OptimizeAntiCheat(load.Settings.AntiCheat));
            LastMessage = DescribeRuntime("反作弊进程", result);
            _logger.LogInformation("立即优化反作弊进程完成：{Message}", LastMessage);
        }, refreshAfter: false);
    }

    [RelayCommand(CanExecute = nameof(CanRunImmediate))]
    private async Task OptimizeGameAffinityNowAsync()
    {
        await RunExclusiveAsync("立即优化游戏相关性", async () =>
        {
            // CFG-02 定案：同上，立即优化纳入 CFG-01 门禁。
            var load = await Task.Run(() => _settingsService.Load());
            if (!CheckConfigGate(load, "立即优化游戏相关性"))
            {
                return;
            }

            var result = await Task.Run(() => _gameAffinity.OptimizeRunningGames(load.Settings.Games));
            LastMessage = DescribeRuntime("游戏进程 CPU 相关性", result);
            _logger.LogInformation("立即优化游戏相关性完成：{Message}", LastMessage);
        }, refreshAfter: false);
    }

    private bool CanRunImmediate() => !IsBusy && SettingsApplicable;


}
