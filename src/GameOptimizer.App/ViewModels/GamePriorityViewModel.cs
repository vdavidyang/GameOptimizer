using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>游戏优先级列表条目（UI 模型；Definition 供操作用例使用）。</summary>
public sealed partial class GamePriorityItem : ObservableObject
{
    public required GameDefinition Definition { get; init; }

    public string DisplayName => Definition.Name;

    public string Process => Definition.Process;

    public string CpuText => PriorityNames.Cpu(Definition.Cpu);

    public string IoText => PriorityNames.Io(Definition.Io);

    /// <summary>IFEO 写入状态文本（Pending=未查询 Normal=已写入 Caution=未写入 Error=查询失败）。</summary>
    [ObservableProperty]
    public partial string StateText { get; set; } = "未查询";

    /// <summary>开关显示的 IFEO 真实写入状态；回填由 ViewModel 比对后忽略。</summary>
    [ObservableProperty]
    public partial bool PriorityOn { get; set; }

    /// <summary>回填被忽略时强制通知，让控件回到与系统一致的显示。</summary>
    public void RefreshBinding() => OnPropertyChanged(nameof(PriorityOn));
}

/// <summary>
/// 游戏优先级页 ViewModel（P5）：列表与每个游戏开关展示系统真实状态；
/// 增删改经 GameSettingsService 统一校验（重名进程 / 空值 / 越界优先级返回明确错误并展示）；
/// 保存后经 GameAffinitySubscriptionRefresher 刷新订阅所用配置（订阅开启时以新列表重建）。
/// 全部耗时操作异步执行，忙碌门控与在途登记由 <see cref="ExclusiveOperationRunner"/> 单点负责。
/// </summary>
public partial class GamePriorityViewModel : ObservableObject
{
    private readonly IOptimizerStatusService _statusService;
    private readonly GameSettingsService _settingsService;
    private readonly GamePriorityService _priorities;
    private readonly GameAffinitySubscriptionRefresher _subscriptionRefresher;
    private readonly WorkerInstallation _worker;
    private readonly ILogger<GamePriorityViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;

    public GamePriorityViewModel(
        IOptimizerStatusService statusService,
        GameSettingsService settingsService,
        GamePriorityService priorities,
        GameAffinitySubscriptionRefresher subscriptionRefresher,
        WorkerInstallation worker,
        UiBusyTracker tracker,
        ILogger<GamePriorityViewModel> logger)
    {
        _statusService = statusService;
        _settingsService = settingsService;
        _priorities = priorities;
        _subscriptionRefresher = subscriptionRefresher;
        _worker = worker;
        _logger = logger;
        _runner = new ExclusiveOperationRunner(tracker, logger, () => IsBusy, value => IsBusy = value, message => LastMessage = message);
    }

    public ObservableCollection<GamePriorityItem> Games { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanModify))]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial string SettingsSummary { get; set; } = string.Empty;

    /// <summary>最近一次操作的用户可读结果。</summary>
    [ObservableProperty]
    public partial string LastMessage { get; set; } = string.Empty;

    /// <summary>开关仅在"加载完成且无在途操作"时可操作。</summary>
    public bool CanModify => !IsLoading && !IsBusy;

    // ---- 列表与状态 ----

    [RelayCommand]
    private async Task ReloadAsync()
    {
        await _runner.RunAsync("游戏优先级页加载", async () =>
        {
            await ReloadCoreAsync();
            return null;
        }, failureMessage: message => $"加载失败：{message}");
    }

    private async Task ReloadCoreAsync()
    {
        IsLoading = true;
        try
        {
            var status = await Task.Run(() => _statusService.GetStatus(new StatusRequest { IncludeGamePriorities = true }));

            Games.Clear();
            foreach (var game in status.Games)
            {
                var item = new GamePriorityItem { Definition = game };
                ApplyPriorityState(item, status.GamePriorities.FirstOrDefault(p =>
                    string.Equals(p.Process, game.Process, StringComparison.OrdinalIgnoreCase)));
                Games.Add(item);
            }

            SettingsSummary = ViewModelText.SettingsSummary(status, "配置来源");

            _logger.LogInformation("游戏优先级页刷新完成：{Count} 项", status.GameListCount);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private static void ApplyPriorityState(GamePriorityItem item, GamePriorityStatus? state)
    {
        if (state is null)
        {
            item.StateText = "未查询";
            item.PriorityOn = false;
        }
        else if (!state.QuerySucceeded)
        {
            item.StateText = "查询失败";
            item.PriorityOn = false;
        }
        else
        {
            item.StateText = state.On ? "已写入 IFEO" : "未写入";
            item.PriorityOn = state.On;
        }
    }

    // ---- 单游戏开关（页面 Toggled 事件转发；回填期间忽略） ----

    public void ApplyItemToggle(GamePriorityItem item, bool enabled)
    {
        if (!CanModify || enabled == item.PriorityOn)
        {
            // 回填或忙碌：恢复显示（强制 INPC 通知使控件回到与系统一致的值）。
            item.RefreshBinding();
            return;
        }

        _ = _runner.RunAsync($"{(enabled ? "写入" : "恢复")} {item.DisplayName} 的 IFEO 优先级", async () =>
        {
            if (enabled)
            {
                var result = await Task.Run(() => _priorities.SetSingle(item.Definition));
                LastMessage = result.Status == OperationStatus.Succeeded
                    ? $"已写入 {item.DisplayName} 的 CPU/I/O 优先级"
                    : $"写入失败：{item.DisplayName} —— {result.Message}";
            }
            else
            {
                var removal = await Task.Run(() => _priorities.RemoveSingle(item.Process));
                LastMessage = removal.Status switch
                {
                    PriorityRemovalStatus.Removed => $"已恢复 {item.DisplayName} 的原始优先级",
                    PriorityRemovalStatus.NotOwned => $"{item.DisplayName} 未由本工具写入过优先级，未做修改",
                    _ => $"恢复失败：{item.DisplayName} —— {removal.Error}",
                };
            }

            _logger.LogInformation("单游戏开关操作完成：{Message}", LastMessage);
            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands);
    }

    // ---- 增删改（由页面输入对话框调用；返回错误消息供对话框展示，null = 成功） ----

    public async Task<string?> AddGameAsync(GameDefinition game)
    {
        var error = await SaveAsync("新增游戏", () => _settingsService.AddGame(game));
        if (error is null)
        {
            _logger.LogInformation("新增游戏：{Name}（{Process}）", game.Name, game.Process);
        }

        return error;
    }

    public async Task<string?> UpdateGameAsync(string originalProcess, GameDefinition updated)
    {
        var error = await SaveAsync("更新游戏", () => _settingsService.UpdateGame(originalProcess, updated));
        if (error is null)
        {
            _logger.LogInformation("更新游戏：{Original} → {Name}（{Process}）", originalProcess, updated.Name, updated.Process);
        }

        return error;
    }

    public async Task<string?> RemoveGameAsync(string process)
    {
        var error = await SaveAsync("删除游戏", () => _settingsService.RemoveGame(process));
        if (error is null)
        {
            _logger.LogInformation("删除游戏：{Process}", process);
        }

        return error;
    }

    /// <summary>统一保存流程：设置保存 →（成功后）刷新订阅所用配置 → 刷新页面状态。返回错误消息或 null。</summary>
    private Task<string?> SaveAsync(string operation, Func<SettingsSaveResult> save) =>
        _runner.RunAsync(operation, async () =>
        {
            var result = save();
            if (!result.Succeeded)
            {
                return result.Error ?? "保存失败";
            }

            // 保存成功后刷新订阅所用配置（相关性订阅开启时以新列表幂等重建，WQL 与配置不漂移）。
            var settings = _settingsService.Load().Settings;
            var refresh = await Task.Run(() => _subscriptionRefresher.RefreshIfEnabled(
                settings.Games,
                WorkerCallbackCommand.Create(_worker.ExePath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity)));
            if (!refresh.Succeeded)
            {
                _logger.LogError("保存后刷新相关性订阅失败：{Error}", refresh.Error);
                LastMessage = $"游戏列表已保存，但刷新相关性订阅失败：{refresh.Error}";
            }
            else
            {
                _logger.LogInformation("保存后已确认相关性订阅配置为最新（订阅未开启时为无操作）");
            }

            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands);

    // ---- 全部写入 / 全部恢复 ----

    [RelayCommand(CanExecute = nameof(CanModifyAll))]
    private async Task SetAllPrioritiesAsync()
    {
        await _runner.RunAsync("写入全部游戏优先级", async () =>
        {
            var games = Games.Select(g => g.Definition).ToList();
            var batch = await Task.Run(() => _priorities.SetAll(games));
            LastMessage = batch.HasFailures
                ? $"写入完成：成功 {batch.SucceededCount} 项，失败 {batch.FailedCount} 项（{ViewModelText.FailureDetails(batch.Items)}）"
                : $"写入完成：成功 {batch.SucceededCount} 项";
            _logger.LogInformation("全部写入完成：{Message}", LastMessage);
            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands);
    }

    [RelayCommand(CanExecute = nameof(CanModifyAll))]
    private async Task RemoveAllPrioritiesAsync()
    {
        await _runner.RunAsync("恢复全部游戏优先级", async () =>
        {
            var games = Games.Select(g => g.Definition).ToList();
            var batch = await Task.Run(() => _priorities.RemoveAll(games));
            LastMessage = batch.HasFailures
                ? $"恢复完成：成功 {batch.SucceededCount} 项，跳过 {batch.SkippedCount} 项，失败 {batch.FailedCount} 项"
                : $"恢复完成：成功 {batch.SucceededCount} 项，跳过 {batch.SkippedCount} 项（未写入项无需恢复）";
            _logger.LogInformation("全部恢复完成：{Message}", LastMessage);
            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands);
    }

    private bool CanModifyAll() => CanModify;

    private void NotifyBatchCommands()
    {
        SetAllPrioritiesCommand.NotifyCanExecuteChanged();
        RemoveAllPrioritiesCommand.NotifyCanExecuteChanged();
    }
}
