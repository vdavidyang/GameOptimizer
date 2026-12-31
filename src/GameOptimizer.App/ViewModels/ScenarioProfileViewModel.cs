using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 档位列表条目（UI 模型）：名称 + 该档记住的五个开关与配置规模的只读摘要。
/// 列表在每次操作后整表重建，条目本身不需要变更通知。
/// </summary>
public sealed record ScenarioProfileItem
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public required string Detail { get; init; }

    public bool IsActive { get; init; }

    /// <summary>当前档在名称后加标记（ComboBox 只显示一行文本，标记必须进显示名）。</summary>
    public string DisplayName => IsActive ? $"{Name} · 当前档" : Name;
}

/// <summary>
/// 自动优化页的"场景配置档"区块（FEAT-11）：列出已保存的档案、把当前状态保存为新档案、
/// 一键切换、以及半切换后的重试与删除。
/// <para>MAINT-01 联动：档案方向的状态与命令拆在本类型里，不继续把 <see cref="AutoOptimizeViewModel"/>
/// 撑大；系统访问全部经 Core 用例（<see cref="ScenarioProfileService"/>），这里不碰注册表 / WMI / 电源 API。
/// 忙碌门控复用页面的 <see cref="ExclusiveOperationRunner"/>（由宿主注入执行委托），
/// 因此档位切换与开关 / 一键全开互斥，不会并发写系统。</para>
/// </summary>
public partial class ScenarioProfileViewModel : ObservableObject
{
    private readonly ScenarioProfileService _service;
    private readonly Func<string, Func<Task>, Task<string?>> _runExclusive;
    private readonly ILogger _logger;

    private string? _failedTargetId;
    private string? _failedTargetName;

    public ScenarioProfileViewModel(
        ScenarioProfileService service,
        Func<string, Func<Task>, Task<string?>> runExclusive,
        Func<bool> isPageBusy,
        ILogger logger)
    {
        _service = service;
        _runExclusive = runExclusive;
        _logger = logger;

        // 宿主的忙碌标志是唯一真相：本区块的镜像只用于命令门控。
        IsBusy = isPageBusy();
    }

    public ObservableCollection<ScenarioProfileItem> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSaveCurrent))]
    public partial string NewProfileName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ScenarioProfileItem? SelectedItem { get; set; }

    /// <summary>本区块最近一次操作的说明（读取失败 / 切换半成功 / 保存成功都在这里如实呈现）。</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "尚未读取配置档";

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>最近一次切换没有完整成功：界面显示"重试切换"（重试幂等，不会重复写已一致的对象）。</summary>
    [ObservableProperty]
    public partial bool HasFailedSwitch { get; set; }

    [ObservableProperty]
    public partial bool HasProfiles { get; set; }

    public bool CanRefresh => !IsBusy;

    public bool CanSaveCurrent => !IsBusy && !string.IsNullOrWhiteSpace(NewProfileName);

    public bool CanSwitch => !IsBusy && SelectedItem is not null;

    public bool CanRetry => !IsBusy && HasFailedSwitch;

    public bool CanDeleteSelected => !IsBusy && SelectedItem is not null;

    /// <summary>页面下拉选择转发（单向绑定 + SelectionChanged，避免重建列表时双向回写打环）。</summary>
    public void Select(ScenarioProfileItem? item) => SelectedItem = item;

    /// <summary>宿主忙碌状态变化时通知本区块（由 <see cref="AutoOptimizeViewModel"/> 转发）。</summary>
    public void NotifyBusyChanged(bool isBusy)
    {
        IsBusy = isBusy;
        NotifyCommandStates();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        await _runExclusive("读取场景配置档", LoadCoreAsync);
    }

    [RelayCommand(CanExecute = nameof(CanSaveCurrent))]
    private async Task SaveCurrentAsync()
    {
        var name = NewProfileName;
        await _runExclusive("保存场景配置档", async () =>
        {
            var result = await Task.Run(() => _service.SaveCurrent(name));
            if (!result.Succeeded)
            {
                StatusMessage = $"保存失败：{result.Error}";
                _logger.LogWarning("保存场景配置档失败：{Error}", result.Error);
                return;
            }

            NewProfileName = string.Empty;
            ClearFailedSwitch();
            await LoadCoreAsync();
            StatusMessage = result.Message ?? "已保存场景配置档";
            _logger.LogInformation("保存场景配置档：{Message}", StatusMessage);
        });
    }

    [RelayCommand(CanExecute = nameof(CanSwitch))]
    private Task SwitchAsync() => SelectedItem is { } item
        ? SwitchToAsync(item.Id, item.Name)
        : Task.CompletedTask;

    /// <summary>按同一档案重走一次切换（幂等）：半切换状态下用来把剩余步骤收敛到位。</summary>
    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync() => _failedTargetId is { } id
        ? SwitchToAsync(id, _failedTargetName ?? id, isRetry: true)
        : Task.CompletedTask;

    /// <summary>删除选中档案（只动 <c>profiles.json</c>，零系统写入）；页面在确认对话框之后调用。</summary>
    public async Task DeleteSelectedAsync()
    {
        if (!CanDeleteSelected || SelectedItem is not { } item)
        {
            return;
        }

        await _runExclusive($"删除配置档“{item.Name}”", async () =>
        {
            var result = await Task.Run(() => _service.Delete(item.Id));
            if (!result.Succeeded)
            {
                StatusMessage = $"删除失败：{result.Error}";
                return;
            }

            if (string.Equals(_failedTargetId, item.Id, StringComparison.Ordinal))
            {
                ClearFailedSwitch();
            }

            await LoadCoreAsync();
            StatusMessage = result.Message ?? "已删除配置档";
        });
    }

    /// <summary>
    /// 切换：Core 负责"上一档 + 写前备份 + 逐步骤应用"。这里只把结构化结局翻译成用户可读的
    /// 三种口径——未执行（前置条件失败，系统未按档案改动）/ 完整成功 / 半切换（部分步骤失败，可重试）。
    /// </summary>
    private async Task SwitchToAsync(string profileId, string profileName, bool isRetry = false)
    {
        await _runExclusive($"切换到配置档“{profileName}”", async () =>
        {
            // 只有显式重试才复用首次 previous 槽；普通切换按现网重拍 previous，避免覆盖中途配置修改。
            var result = await Task.Run(() => _service.SwitchTo(profileId, new ScenarioProfileSwitchOptions { IsRetry = isRetry }));
            await LoadCoreAsync();

            // 仅半切换（部分执行）提供重试；前置失败系统未改动，不显示重试按钮。
            HasFailedSwitch = result.IsPartialSwitch;
            _failedTargetId = result.IsPartialSwitch ? profileId : null;
            _failedTargetName = result.IsPartialSwitch ? profileName : null;
            StatusMessage = DescribeSwitch(result, profileName);
            _logger.LogInformation("场景配置档切换：{Message}", StatusMessage);
        });
    }

    private async Task LoadCoreAsync()
    {
        var loaded = await Task.Run(() => _service.List());
        Render(loaded);

        if (!loaded.CanApplyToSystem)
        {
            StatusMessage = $"配置档不可用，切换已暂停：{loaded.FallbackReason ?? "文件读取失败"}";
            return;
        }

        StatusMessage = Items.Count == 0
            ? "尚未保存任何配置档"
            : $"已读取 {Items.Count} 个配置档"
              + (loaded.Warnings.Count > 0 ? $"；{loaded.Warnings.Count} 条条目已跳过" : string.Empty);
    }

    /// <summary>整表重建（保持原选中项；没有选中过时落在当前档，其次第一项）。</summary>
    private void Render(ScenarioProfileLoadResult loaded)
    {
        var selectedId = SelectedItem?.Id;
        Items.Clear();
        foreach (var profile in loaded.Catalog.Profiles)
        {
            Items.Add(new ScenarioProfileItem
            {
                Id = profile.Id,
                Name = profile.Name,
                Detail = DescribeProfile(profile),
                IsActive = string.Equals(profile.Id, loaded.Catalog.ActiveProfileId, StringComparison.Ordinal),
            });
        }

        HasProfiles = Items.Count > 0;
        SelectedItem = Items.FirstOrDefault(item => item.Id == selectedId)
            ?? Items.FirstOrDefault(item => item.IsActive)
            ?? Items.FirstOrDefault();
        NotifyCommandStates();
    }

    private static string DescribeProfile(ScenarioProfile profile) =>
        $"反作弊 {(profile.Switches.AntiCheatSubscription ? "开" : "关")} · "
        + $"相关性 {(profile.Switches.GameAffinitySubscription ? "开" : "关")} · "
        + $"退出还原 {(profile.Switches.GameExitSubscription ? "开" : "关")} · "
        + $"启动激活 {(profile.Switches.GameLaunchSubscription ? "开" : "关")} · "
        + $"电源计划 {(profile.Switches.PowerPlan ? "开" : "关")} · "
        + $"{profile.Settings.Games.Count} 个游戏 / {profile.Settings.AntiCheat.Count} 个反作弊";

    private static string DescribeSwitch(ScenarioProfileSwitchResult result, string profileName)
    {
        if (result.Error is not null)
        {
            return $"切换未执行：{result.Error}";
        }

        if (result.Succeeded)
        {
            var previous = result.PreviousProfile is not null
                ? "；切换前的状态已保存为“上一档”，可随时切回"
                : string.Empty;
            return $"已切换到“{profileName}”：配置与 {result.Steps.Count} 个步骤均已完成{previous}";
        }

        var failures = result.Steps.Where(step => step.Status.IsFailure()).ToList();
        var details = string.Join("；", failures.Select(step => $"{step.Target}：{step.Message}"));
        return $"切换未完成：{failures.Count} 个步骤失败（{details}）。系统处于半切换状态，已应用的步骤保留；"
            + "可点击“重试切换”按同一档案再走一遍，或切回“上一档”";
    }

    private void ClearFailedSwitch()
    {
        HasFailedSwitch = false;
        _failedTargetId = null;
        _failedTargetName = null;
    }

    private void NotifyCommandStates()
    {
        CommandRefresh.Notify(
            RefreshCommand,
            SaveCurrentCommand,
            SwitchCommand,
            RetryCommand);

        // 这些属性被 XAML 直接绑定（IsEnabled / 可见性），命令刷新不会替它们发通知。
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanSaveCurrent));
        OnPropertyChanged(nameof(CanSwitch));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanDeleteSelected));
    }

    partial void OnIsBusyChanged(bool value) => NotifyCommandStates();

    partial void OnSelectedItemChanged(ScenarioProfileItem? value) => NotifyCommandStates();

    partial void OnHasFailedSwitchChanged(bool value) => NotifyCommandStates();
}
