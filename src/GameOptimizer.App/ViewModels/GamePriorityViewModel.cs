using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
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

    /// <summary>开关显示的本工具 IFEO 写入状态；外部写入（Foreign）显示为关。</summary>
    [ObservableProperty]
    public partial bool PriorityOn { get; set; }

    /// <summary>最近一次状态回填的所有权归类（IFEO-01）：接管提示与状态文本的依据；仅由 ViewModel 回填。</summary>
    public IfeoPriorityOwnership Ownership { get; internal set; } = IfeoPriorityOwnership.Missing;

    /// <summary>回填被忽略时强制通知，让控件回到与系统一致的显示。</summary>
    public void RefreshBinding() => OnPropertyChanged(nameof(PriorityOn));

    /// <summary>行内开关与操作的无障碍名称（UI-02）：空内容的开关 / 通用文字按钮不能只靠列位置区分。</summary>
    public string ToggleAutomationName => $"{DisplayName} 优先级开关";

    public string EditAutomationName => $"编辑 {DisplayName}";

    public string DeleteAutomationName => $"删除 {DisplayName}";
}

/// <summary>
/// 游戏优先级页 ViewModel（P5）：列表与每个游戏开关展示系统真实状态；
/// 增删改经 GameSettingsService 统一校验（重名进程 / 空值 / 越界优先级返回明确错误并展示）；
/// 保存成功后经 <see cref="SubscriptionReconciliationCoordinator"/> 按变更分节核对订阅
/// （RECON-01：游戏列表变更核对游戏相关性 / 退出还原 / 启动激活三条订阅，反作弊列表变更核对反作弊订阅；
/// 未开启时只读零写入，绝不自动启用）。
/// 配置导出 / 导入（FEAT-03）经 <see cref="SettingsTransferService"/>：导出前先生成预览、导入先算差异预览，
/// 两条路径都不触碰电源计划，写入与订阅核对全部发生在 Core 用例内。
/// 全部耗时操作异步执行，忙碌门控与在途登记由 <see cref="ExclusiveOperationRunner"/> 单点负责。
/// </summary>
public partial class GamePriorityViewModel : ObservableObject, IOperationHost
{
    private readonly IOptimizerStatusService _statusService;
    private readonly GameSettingsService _settingsService;
    private readonly GamePriorityService _priorities;
    private readonly SubscriptionReconciliationCoordinator _reconciler;
    private readonly SettingsTransferService _transfer;
    private readonly GameDiscoveryService _discovery;
    private readonly RulePackageService? _rulePackages;
    private readonly ILogger<GamePriorityViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;

    public GamePriorityViewModel(
        IOptimizerStatusService statusService,
        GameSettingsService settingsService,
        GamePriorityService priorities,
        IPrivilegedBrokerClient broker,
        SubscriptionReconciliationCoordinator reconciler,
        SettingsTransferService transfer,
        GameDiscoveryService discovery,
        RuntimeVerificationService runtimeVerification,
        UiBusyTracker tracker,
        ILogger<GamePriorityViewModel> logger,
        RulePackageService? rulePackages = null,
        SystemWriteCoordinator? writeCoordinator = null)
    {
        _statusService = statusService;
        _settingsService = settingsService;
        _priorities = priorities;
        _reconciler = reconciler;
        _transfer = transfer;
        _discovery = discovery;
        _rulePackages = rulePackages;
        _logger = logger;
        _runner = new ExclusiveOperationRunner(tracker, logger, this, writeCoordinator);
        // FEAT-36：运行态核对区块与页面共用同一忙碌门与在途登记（只读查询，不进入系统写入路径）。
        RuntimeVerification = new RuntimeVerificationPanelViewModel(
            runtimeVerification,
            (operationName, operation) => _runner.RunAsync(operationName, async () =>
            {
                await operation();
                return null;
            }),
            logger);
    }

    /// <summary>运行中进程核对区块（FEAT-36，只读；由页面卡片绑定）。</summary>
    public RuntimeVerificationPanelViewModel RuntimeVerification { get; }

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
            item.Ownership = IfeoPriorityOwnership.Missing;
        }
        else if (!state.QuerySucceeded)
        {
            item.StateText = "查询失败";
            item.PriorityOn = false;
            item.Ownership = IfeoPriorityOwnership.Missing;
        }
        else
        {
            // IFEO-01：未归类的状态不应到达界面（状态用例已归类）；防御折算为未写入。
            item.Ownership = state.Ownership ?? IfeoPriorityOwnership.Missing;
            item.StateText = DescribeOwnership(item.Ownership);
            item.PriorityOn = state.On;
        }
    }

    /// <summary>IFEO 所有权状态文本（IFEO-01）：外部值不显示为"本工具已写入"，漂移明示与当前配置不一致。</summary>
    private static string DescribeOwnership(IfeoPriorityOwnership ownership) => ownership switch
    {
        IfeoPriorityOwnership.Owned => "已写入",
        IfeoPriorityOwnership.Drift => "已写入，与配置不一致",
        IfeoPriorityOwnership.Foreign => "外部写入",
        _ => "未写入",
    };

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
            OperationOutcome? outcome = null;
            if (enabled)
            {
                // App 已是 requireAdministrator 提升进程：启用、禁用、批量全部统一走同一个
                // GamePriorityService（含所有权备份、基线闸与回滚），不再为单开关额外拉起一次 UAC Broker，
                // 造成"开启弹两次 UAC、关闭/批量不弹"的不一致路径。
                var takeover = item.Ownership == IfeoPriorityOwnership.Foreign;
                var result = await Task.Run(() => _priorities.SetSingle(item.Definition));
                outcome = result.Status.ToOutcome();
                LastMessage = ViewModelText.WithBaselineNote(result.Status == OperationStatus.Succeeded
                    ? takeover
                        ? $"已接管 {item.DisplayName} 的进程优先级（外部原值已备份，可随时恢复）"
                        : $"已写入 {item.DisplayName} 的 CPU/I/O 优先级"
                    : $"写入失败：{item.DisplayName} —— {result.Message ?? "IFEO 写入未完成"}", result.Baseline);
            }
            else
            {
                var removal = await Task.Run(() => _priorities.RemoveSingle(item.Process));
                outcome = removal.ToOutcome();
                LastMessage = removal.Status switch
                {
                    PriorityRemovalStatus.Removed => $"已恢复 {item.DisplayName} 的原始优先级",
                    PriorityRemovalStatus.NotOwned => $"{item.DisplayName} 未由本工具写入过优先级，未做修改",
                    _ => $"恢复失败：{item.DisplayName} —— {removal.Error}",
                };
            }

            _logger.LogInformation("单游戏开关操作完成[{OutcomeStatus}]：{Message}", outcome.Status, LastMessage);
            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands, isSystemWrite: true);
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

    /// <summary>统一保存流程：设置保存 →（成功后）按变更分节核对订阅 → 刷新页面状态。返回错误消息或 null。</summary>
    private Task<string?> SaveAsync(string operation, Func<SettingsSaveResult> save) =>
        _runner.RunAsync(operation, async () =>
        {
            // UI-05：SET-03 写单元（games.json.lock 有界等待 + 备份 + 原子替换）经 Task.Run 执行，
            // 与同页批量路径（AddBatchAsync）同一纪律 —— 不在 UI 线程同步执行系统写入。
            var result = await Task.Run(save);
            if (!result.Succeeded)
            {
                // CFG-04 / UI-06：用例层拒绝（配置不可用、校验失败、写盘失败）必须让用户在提示条看到 ——
                // 删除确认对话框关闭后只剩这一处可见面；对话框路径同时把错误返回给对话框。
                var error = result.Error ?? "保存失败";
                LastMessage = $"{operation}失败：{error}";
                _logger.LogWarning("{Operation}未完成：{Error}", operation, error);
                return error;
            }

            // 保存成功后按新列表核对三条游戏相关订阅（RECON-01：相关性 / 退出还原 / 启动激活；
            // 未开启时只读零写入，一致时零写入，漂移才重建，列表为空禁用）。
            var load = await Task.Run(() => _settingsService.Load());
            var reconciliation = await Task.Run(() => _reconciler.ReconcileAfterSettingsChange(
                load, SettingsChangeSections.Games));
            if (!reconciliation.Succeeded)
            {
                foreach (var note in reconciliation.FailureNotes())
                {
                    _logger.LogError("保存后订阅核对失败：{Note}", note);
                }

                LastMessage = $"游戏列表已保存，但{string.Join("；", reconciliation.FailureNotes())}";
            }
            else if (reconciliation.ChangedSystem)
            {
                // WMI-02：修复不完整订阅、按新列表重建、列表清空后禁用订阅都要明确告诉用户（含删除最后一个游戏）。
                foreach (var note in reconciliation.ChangedNotes())
                {
                    _logger.LogInformation("保存后已调整订阅：{Note}", note);
                }

                // FEAT-14：补齐 / 重建属于系统写入，可能顺带触发首次基线快照（或其失败），一并提示。
                LastMessage = ViewModelText.WithBaselineNote(
                    $"游戏列表已保存；{string.Join("；", reconciliation.ChangedNotes())}",
                    reconciliation.Baseline);
            }
            else
            {
                _logger.LogInformation("保存后已确认订阅与当前配置一致（订阅未开启时为只读无操作）");
            }

            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands, isSystemWrite: true);

    /// <summary>
    /// 批量添加预设（FEAT-02；SET-01 定案）：一次经 <see cref="GameSettingsService.AddGamesAndAntiCheats"/>
    /// 校验、去重并原子落盘（一次读盘 + 至多一次写盘，与单项保存同一用例语义），逐条折算结果并在提示条汇总
    /// （重复项按"已存在跳过"列出目标名，失败项列出原因）。文件 IO 与订阅核对都在工作线程执行，不占用 UI 线程。
    /// 有条目新增后按"已开启才核对"的规则按变更分节核对订阅（RECON-01：游戏条目核对三条游戏相关订阅，
    /// 反作弊条目核对反作弊订阅；一致零写入 / 漂移重建 / 空列表禁用；未开启时只读无操作，绝不自动启用）；
    /// 核对失败不回滚已写入的配置，下次启动的既有一致性核对继续收敛。
    /// 返回值：仅当有条目失败时返回汇总（供对话框保持打开并展示原因），否则 null（调用方关闭对话框）。
    /// </summary>
    public async Task<string?> AddPresetsAsync(
        IReadOnlyList<GameDefinition> games,
        IReadOnlyList<AntiCheatDefinition> antiCheat) =>
        await AddBatchAsync("添加预设条目", "预设添加完成", "未选择任何预设条目", games, antiCheat);

    /// <summary>
    /// 批量添加扫描发现的游戏（FEAT-16）：与预设添加同一条批量用例
    /// （<see cref="GameSettingsService.AddGamesAndAntiCheats"/> 统一校验 + 去重 + 原子落盘 + 订阅核对），
    /// 仅操作名称与汇总前缀不同。
    /// 返回值：仅当有条目失败时返回汇总（供对话框保持打开并展示原因），否则 null（调用方关闭对话框）。
    /// </summary>
    public async Task<string?> AddDiscoveredGamesAsync(IReadOnlyList<GameDefinition> games) =>
        await AddBatchAsync("添加扫描发现的游戏", "扫描添加完成", "未选择任何发现的游戏", games, []);

    /// <summary>批量添加的共同实现（预设与扫描发现共用；一次折算、至多一次落盘、之后核对订阅）。</summary>
    private async Task<string?> AddBatchAsync(
        string operation,
        string summaryPrefix,
        string emptyMessage,
        IReadOnlyList<GameDefinition> games,
        IReadOnlyList<AntiCheatDefinition> antiCheat) =>
        await _runner.RunAsync(operation, async () =>
        {
            if (games.Count == 0 && antiCheat.Count == 0)
            {
                return emptyMessage;
            }

            var batch = await Task.Run(() => _settingsService.AddGamesAndAntiCheats(games, antiCheat));
            var summary = DescribeBatchOutcome(summaryPrefix, batch.Items);
            if (batch.Items.Any(item => item.Status == OperationStatus.Succeeded))
            {
                // RECON-01：按本次实际写入的分节选择核对对象（传入了哪段就核对消费它的订阅）。
                var sections = SettingsChangeSections.None;
                if (games.Count > 0)
                {
                    sections |= SettingsChangeSections.Games;
                }

                if (antiCheat.Count > 0)
                {
                    sections |= SettingsChangeSections.AntiCheat;
                }

                summary = await ReconcileSubscriptionsAfterBatchAddAsync(summary, sections);
            }

            LastMessage = summary;
            _logger.LogInformation("{Operation}完成：{Summary}", operation, summary);

            await ReloadCoreAsync();
            return batch.Items.Any(item => item.Status.IsFailure()) ? summary : null;
        }, NotifyBatchCommands, isSystemWrite: true);

    /// <summary>
    /// 扫描本机已安装游戏（FEAT-16，只读）：经 <see cref="GameDiscoveryService.Discover"/> 折算为准入合规、
    /// 按进程名去重、排除已在列表后的候选。整条链路零系统写入——确认前的任何结果都不修改配置。
    /// 返回 null 表示忙碌被拒；其余按 <see cref="GameDiscoveryResult"/> 返回（失败时提示条已给出原因，
    /// 由页面决定不弹候选对话框）。
    /// </summary>
    public async Task<GameDiscoveryResult?> ScanLocalGamesAsync()
    {
        GameDiscoveryResult? result = null;
        var failure = await _runner.RunAsync("扫描本机游戏", async () =>
        {
            result = await Task.Run(() => _discovery.Discover());
            LastMessage = DescribeScanOutcome(result);
            _logger.LogInformation("本机游戏扫描完成：{Message}", LastMessage);
            return (string?)null;
        }, NotifyBatchCommands);

        return failure is null ? result : null;
    }

    /// <summary>扫描折算的用户可读口径：可加入 / 已在列表 / 准入拒绝三组分开计数，不把拒绝说成发现。</summary>
    private static string DescribeScanOutcome(GameDiscoveryResult result)
    {
        if (!result.Succeeded)
        {
            return result.Error ?? "扫描未执行";
        }

        var parts = new List<string>();
        if (result.Addable.Count > 0)
        {
            var sources = result.Addable.Select(candidate => candidate.Source).Distinct().ToList();
            parts.Add($"发现 {result.Addable.Count} 项可加入的候选（来源：{string.Join("、", sources)}）");
        }
        else
        {
            parts.Add("未发现可加入的游戏");
        }

        if (result.AlreadyListed.Count > 0)
        {
            parts.Add($"{result.AlreadyListed.Count} 项已在列表");
        }

        if (result.Rejected.Count > 0)
        {
            parts.Add($"{result.Rejected.Count} 项不符合加入条件（{string.Join("、", result.Rejected)}）");
        }

        // SCAN-01：来源级失败不吞掉 —— "扫描失败"与"未发现"分开呈现（候选为空但带来源警告时不误报"没有游戏"）。
        if (result.SourceWarnings.Count > 0)
        {
            parts.Add(string.Join("；", result.SourceWarnings));
        }

        return $"扫描完成：{string.Join("；", parts)}";
    }

    /// <summary>
    /// 预设写入后按新配置核对订阅（SET-01 + RECON-01）：与手动保存同一条协调路径，按变更分节选择订阅；
    /// 失败与实际改动如实追加到提示条（核对失败的条目自带"下次启动会再次核对"）。
    /// </summary>
    private async Task<string> ReconcileSubscriptionsAfterBatchAddAsync(string summary, SettingsChangeSections sections)
    {
        var load = await Task.Run(() => _settingsService.Load());
        var reconciliation = await Task.Run(() => _reconciler.ReconcileAfterSettingsChange(load, sections));
        var notes = new List<string>();
        notes.AddRange(reconciliation.FailureNotes());
        notes.AddRange(reconciliation.ChangedNotes());

        // FEAT-14：核对补齐 / 重建可能顺带触发首次基线快照（或其失败），一并留进提示条。
        if (BaselineNoteText(reconciliation.Baseline) is { } baseline)
        {
            notes.Add(baseline);
        }

        return notes.Count == 0 ? summary : $"{summary}；{string.Join("；", notes)}";
    }

    /// <summary>核对路径触发的基线快照说明（FEAT-14）：仅首次创建 / 失败需要提示，返回 null 表示无需加入备注。</summary>
    private static string? BaselineNoteText(BaselineSnapshotEnsureResult? baseline) =>
        baseline is { } result && (result.Created || result.Failed)
            ? ViewModelText.BaselineNote(result)
            : null;

    private static string DescribeBatchOutcome(string prefix, IReadOnlyList<OperationItemResult> items)
    {
        var parts = new List<string>();
        var succeeded = items.Count(item => item.Status == OperationStatus.Succeeded);
        var skipped = items.Where(item => item.Status == OperationStatus.Skipped).ToList();
        var failed = items.Where(item => item.Status.IsFailure()).ToList();

        if (succeeded > 0)
        {
            parts.Add($"新增 {succeeded} 项");
        }

        if (skipped.Count > 0)
        {
            parts.Add($"已存在跳过 {skipped.Count} 项（{string.Join("、", skipped.Select(item => item.Target))}）");
        }

        if (failed.Count > 0)
        {
            parts.Add($"失败 {failed.Count} 项（{ViewModelText.FailureDetails(failed)}）");
        }

        return $"{prefix}：{string.Join("；", parts)}";
    }

    // ---- 配置导出 / 导入（FEAT-03；文件选择器在页面代码后置，View 侧不触碰配置本身） ----

    /// <summary>
    /// 生成导出内容供预览（不写盘）。返回 null 表示未生成（忙碌被拒或配置不可读，提示条已更新）。
    /// UI-06：配置损坏 / 读取失败时拒绝导出 —— 此时的列表只是内置默认的展示兜底（CFG-01），
    /// 导出它会把默认值伪装成用户保存的配置；文件不存在（Missing）时允许导出，但预览携带
    /// "内置默认列表"警示（来源经 <see cref="SettingsExportContent.Source"/> 传递）。
    /// </summary>
    public async Task<SettingsExportContent?> PrepareExportAsync()
    {
        SettingsExportContent? content = null;
        var error = await _runner.RunAsync("准备导出内容", async () =>
        {
            var load = await Task.Run(() => _settingsService.Load());
            if (!load.CanApplyToSystem)
            {
                LastMessage = ViewModelText.ExportBlocked(load);
                _logger.LogWarning("配置导出被拒绝（{Outcome}）：{Message}", load.Outcome, LastMessage);
                return LastMessage;
            }

            content = _transfer.BuildExportContent(load.Settings, load.Source);
            LastMessage = ViewModelText.ExportPreviewMessage(content);
            _logger.LogInformation("配置导出预览：游戏 {Games} 项，反作弊 {AntiCheat} 项（来源 {Source}）",
                content.GamesExported, content.AntiCheatExported, content.Source);
            return null;
        }, NotifyBatchCommands);

        return error is null ? content : null;
    }

    /// <summary>把已预览的导出内容写入用户选定路径；返回值仅供页面日志（null = 已写入）。</summary>
    public async Task<string?> WriteExportAsync(string targetPath, SettingsExportContent content)
    {
        var error = await _runner.RunAsync("导出配置", async () =>
        {
            var result = await Task.Run(() => _transfer.WriteExport(targetPath, content));
            LastMessage = result.Succeeded
                ? ViewModelText.ExportWritten(content, targetPath)
                : result.Error!;
            return result.Succeeded ? null : result.Error;
        }, NotifyBatchCommands);

        _logger.LogInformation("配置导出：{Target} → {Message}", targetPath, LastMessage);
        return error;
    }

    /// <summary>
    /// 读取候选文件并计算差异（不写盘）。返回 null 表示未得到预览（忙碌被拒）。
    /// 预览不可用时提示条展示原因，调用方不应再打开确认对话框。
    /// </summary>
    public async Task<SettingsImportPreview?> PreviewImportAsync(string sourcePath)
    {
        SettingsImportPreview? preview = null;
        var error = await _runner.RunAsync("读取导入文件并计算差异", async () =>
        {
            preview = await Task.Run(() => _transfer.PreviewImport(sourcePath));
            LastMessage = preview.Succeeded ? DescribeImportPreview(preview) : preview.Error!;
            _logger.LogInformation("配置导入预览 {Source}：{Message}", sourcePath, LastMessage);
            return null;
        }, NotifyBatchCommands);

        return error is null ? preview : null;
    }

    /// <summary>
    /// 应用已确认的导入：备份现文件 → 按进程名合并写回 → 按新列表核对三类订阅 → 刷新页面状态。
    /// 返回值仅供确认对话框展示（null = 已写入，可关闭；非 null = 未写入及其原因）。
    /// </summary>
    public async Task<string?> ApplyImportAsync(SettingsImportPreview preview)
    {
        var error = await _runner.RunAsync("导入配置", async () =>
        {
            var result = await Task.Run(() => _transfer.ApplyImport(preview));
            LastMessage = DescribeImportResult(result);
            foreach (var note in result.Notes)
            {
                _logger.LogWarning("配置导入备注：{Note}", note);
            }

            _logger.LogInformation("配置导入结局：{Message}", LastMessage);
            await ReloadCoreAsync();
            return result.Performed ? null : result.Reason;
        }, NotifyBatchCommands, isSystemWrite: true);

        return error;
    }

    /// <summary>Reads and previews a signed rule package. The package file is never written.</summary>
    public async Task<RulePackagePreview?> PreviewRulePackageAsync(string sourcePath)
    {
        if (_rulePackages is null)
        {
            LastMessage = LocalizedText.Get("RulePackage.ServiceUnavailable");
            return null;
        }

        RulePackagePreview? preview = null;
        var error = await _runner.RunAsync("读取签名规则包并计算差异", async () =>
        {
            preview = await Task.Run(() => _rulePackages.PreviewFile(sourcePath));
            LastMessage = LocalizedText.Get(
                "RulePackage.PreviewMessage",
                DescribeRulePackageOutcome(preview.OutcomeCode),
                preview.Added.Count,
                preview.Overwritten.Count,
                preview.Deleted.Count,
                preview.Unchanged.Count,
                preview.Invalid.Count,
                preview.Duplicates.Count,
                preview.ProtectedProcesses.Count,
                preview.Unsupported.Count,
                preview.SignatureFailures.Count,
                preview.UnsafePaths.Count);
            _logger.LogInformation("Signed rule package preview [{OutcomeCode}] from {Path}", preview.OutcomeCode, sourcePath);
            return null;
        }, NotifyBatchCommands);

        return error is null ? preview : null;
    }

    /// <summary>Applies an unchanged signed rule package after the user confirms its preview.</summary>
    public async Task<string?> ApplyRulePackageAsync(RulePackagePreview preview)
    {
        if (_rulePackages is null)
        {
            return LocalizedText.Get("RulePackage.ServiceUnavailable");
        }

        var error = await _runner.RunAsync("导入签名规则包", async () =>
        {
            var result = await Task.Run(() => _rulePackages.Import(preview, confirmed: true));
            LastMessage = result.Succeeded
                ? LocalizedText.Get("RulePackage.ImportSucceeded")
                : LocalizedText.Get("RulePackage.ImportFailed", DescribeRulePackageOutcome(result.OutcomeCode));
            _logger.LogInformation("Signed rule package import [{OutcomeCode}] failed with {ReasonCode}: {Error}",
                result.OutcomeCode, result.ReasonCode, result.Error);
            if (result.Succeeded)
            {
                await ReloadCoreAsync();
                return null;
            }

            return LastMessage;
        }, NotifyBatchCommands, isSystemWrite: true);

        return error;
    }

    private static string DescribeRulePackageOutcome(string outcomeCode)
    {
        var key = $"RulePackage.Outcome.{outcomeCode}";
        var text = LocalizedText.Get(key);
        return string.Equals(text, key, StringComparison.Ordinal) ? outcomeCode : text;
    }

    /// <summary>预览汇总（"同值跳过"与"覆盖"分开计数，避免把冲突数说成会改动的数量）。</summary>
    private static string DescribeImportPreview(SettingsImportPreview preview) =>
        $"导入预览：新增 {preview.AddedCount} 项，覆盖 {preview.OverwriteCount} 项，"
        + $"同名同值跳过 {preview.UnchangedCount} 项，无效 {preview.InvalidCount} 项 —— 确认前不会修改任何数据";

    private static string DescribeImportResult(SettingsImportResult result)
    {
        if (!result.Performed)
        {
            return result.Reason ?? "导入未执行（未修改任何数据）";
        }

        var backup = result.BackupPath is null ? "原配置不存在，无需备份" : $"原配置已备份为 {result.BackupPath}";
        // SET-02：计数是本次导入的新增 / 覆盖条目数（与确认过的差异预览同口径），不再把合并后的配置总数说成"本次导入数"。
        var text = $"配置已导入：新增 {result.AddedCount} 项，覆盖 {result.OverwrittenCount} 项"
            + $"（按进程名合并，列表外的现有条目保持不变）；{backup}";
        return result.Notes.Count == 0 ? text : $"{text}；{string.Join("；", result.Notes)}";
    }

    // ---- 全部写入 / 全部恢复 ----

    [RelayCommand(CanExecute = nameof(CanModifyAll))]
    private async Task SetAllPrioritiesAsync()
    {
        await _runner.RunAsync("写入全部游戏优先级", async () =>
        {
            var games = Games.Select(g => g.Definition).ToList();
            var batch = await Task.Run(() => _priorities.SetAll(games));
            // FEAT-14：批量写入前可能触发首次基线快照（或其失败），随汇总一并提示。
            LastMessage = ViewModelText.WithBaselineNote(batch.HasFailures
                ? $"写入完成：成功 {batch.SucceededCount} 项，失败 {batch.FailedCount} 项（{ViewModelText.FailureDetails(batch.Items)}）"
                : $"写入完成：成功 {batch.SucceededCount} 项", batch.Baseline);
            _logger.LogInformation("全部写入完成：{Message}", LastMessage);
            await ReloadCoreAsync();
            return null;
        }, NotifyBatchCommands, isSystemWrite: true);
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
        }, NotifyBatchCommands, isSystemWrite: true);
    }

    private bool CanModifyAll() => CanModify;

    private void NotifyBatchCommands() =>
        CommandRefresh.Notify(
            SetAllPrioritiesCommand,
            RemoveAllPrioritiesCommand);

    partial void OnIsBusyChanged(bool value) => RuntimeVerification.NotifyBusyChanged(value);
}
