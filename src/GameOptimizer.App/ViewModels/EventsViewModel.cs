using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Operations;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 面板一行：全部是已折算好的呈现文本（时间、操作、目标、PID、结局），
/// 行内容随刷新整批重建，因此是不可变记录，不做逐格通知。
/// </summary>
public sealed record OptimizationEventItem(string Time, string Operation, string Target, string ProcessId, string Result);

/// <summary>
/// 会话卡片（FEAT-09）：一次"游戏启动"近似会话的呈现——时间范围、目标与结局汇总，
/// 以及会话内的逐条事件（最新在前）。卡片内容随刷新整批重建，因此是不可变记录。
/// </summary>
public sealed record OptimizationEventSessionCard(string TimeRange, string Summary, IReadOnlyList<OptimizationEventItem> Items);

/// <summary>
/// 优化事件面板 ViewModel（FEAT-01、FEAT-09）：把无人值守 WMI 回调的最近结局呈现出来 ——
/// 这些操作发生在用户看不见的 Session 0，此前只有 <c>worker.log</c> 的原始文本。
/// 事件先由 Core 的纯函数（<see cref="OptimizationEventSessions"/>）按时间窗 + 目标聚类归成会话，
/// 页面以会话卡片呈现"这次启动对哪些目标做了什么"；会话是按空闲间隔的近似，页头如实标注"约"。
/// 本页只读：唯一的动作是读取事件记录，没有任何写系统状态的入口；
/// 文案全部由结构化字段（<see cref="OperationStatus"/> 与命令名）在本页推导，
/// 事件记录不含 Core 用例的中文消息（COPY-01 取向）。
/// </summary>
public partial class EventsViewModel : ObservableObject
{
    /// <summary>一次读取并呈现的最大条数（记录文件按大小轮转，面板只取尾部）。</summary>
    public const int MaxEvents = 200;

    /// <summary>回调整体条目（事件记录里目标为空）的呈现文本：结构性拒绝、CFG-01 门禁与退出还原（FEAT-08）同形。</summary>
    public const string CallbackWideTarget = "本次回调整体";

    private readonly IOptimizationEventLog _eventLog;
    private readonly ExclusiveOperationRunner _runner;
    private readonly string _sourcePrefix;
    private IReadOnlyList<OptimizationEvent> _loaded = [];
    private IReadOnlyList<OptimizationEventSession> _sessions = [];

    public EventsViewModel(IOptimizationEventLog eventLog, IGameDataLocations locations, UiBusyTracker tracker, ILogger<EventsViewModel> logger)
    {
        _eventLog = eventLog;
        _sourcePrefix = $"记录文件：{locations.OptimizationEventsPath}";
        EventSourceText = _sourcePrefix;
        _runner = new ExclusiveOperationRunner(tracker, logger, () => IsBusy, value => IsBusy = value, message => LastMessage = message);
    }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>脱敏开关：隐藏 PID。事件记录里没有用户名与路径，PID 是本面板唯一的可识别字段。</summary>
    [ObservableProperty]
    public partial bool MaskSensitiveInfo { get; set; }

    [ObservableProperty]
    public partial string EventSourceText { get; set; }

    [ObservableProperty]
    public partial string LastMessage { get; set; } = "按「刷新」读取最近优化事件。";

    /// <summary>会话卡片（最新在前）；卡片摘要列出目标聚类，卡片内逐条事件也最新在前。</summary>
    public ObservableCollection<OptimizationEventSessionCard> Sessions { get; } = [];

    /// <summary>切换脱敏不重新读文件，只按已加载的事件重画。</summary>
    partial void OnMaskSensitiveInfoChanged(bool value) => Render();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await _runner.RunAsync("读取优化事件", async () =>
        {
            _loaded = await Task.Run(() => _eventLog.ReadRecent(MaxEvents));
            _sessions = OptimizationEventSessions.Group(_loaded);
            Render();
            return null;
        }, failureMessage: message => $"读取优化事件失败：{message}");
    }

    private void Render()
    {
        Sessions.Clear();
        // 会话最新在前；会话内逐条事件最新在前（同一批回调的时间戳可能相同，
        // 并列项保持写入顺序 —— OrderByDescending 是稳定排序）。
        // 目标聚类体现在卡片摘要里：一次启动涉及哪些目标、各自成败一跳可见。
        foreach (var session in _sessions.Reverse())
        {
            var items = session.Events
                .OrderByDescending(entry => entry.Timestamp)
                .Select(Map)
                .ToList();
            Sessions.Add(new OptimizationEventSessionCard(DescribeTimeRange(session), DescribeSummary(session), items));
        }

        EventSourceText = _sessions.Count == 0
            ? $"{_sourcePrefix} · 尚无事件记录"
            : $"{_sourcePrefix} · 最近 {_loaded.Count} 条事件，归为 {_sessions.Count} 个会话 · 约 {DescribeIdleWindow()} 分钟窗口归组，规则 v{OptimizationEventSessions.GroupingRulesVersion} · 逐条原因见 worker.log";
    }

    private OptimizationEventItem Map(OptimizationEvent entry) =>
        new(
            entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DescribeOperation(entry.Operation),
            string.IsNullOrEmpty(entry.Target) ? CallbackWideTarget : entry.Target,
            DescribeProcessId(entry.ProcessId),
            DescribeResult(entry));

    private static string DescribeTimeRange(OptimizationEventSession session)
    {
        var start = session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return session.StartedAt == session.EndedAt
            ? start
            : $"{start} ~ {session.EndedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// 会话摘要只汇总结构化字段（目标聚类 / 事件数 / 结局计数），不解析任何消息文本。
    /// 目标名直接列出，回答"这次启动对哪些目标做了什么"；回调整体行标为固定文案。
    /// </summary>
    private static string DescribeSummary(OptimizationEventSession session)
    {
        var events = session.Events.ToList();
        var targets = string.Join(
            " · ",
            session.TargetGroups.Select(group => string.IsNullOrEmpty(group.Target) ? CallbackWideTarget : group.Target));
        var summary = $"{targets} · 事件 {events.Count} 条 · 成功 {events.Count(entry => entry.Status == OperationStatus.Succeeded)}";
        var skipped = events.Count(entry => entry.Status == OperationStatus.Skipped);
        if (skipped > 0)
        {
            summary += $" · 跳过 {skipped}";
        }

        var failed = events.Count(entry => entry.Status.IsFailure());
        return failed > 0 ? $"{summary} · 失败 {failed}" : summary;
    }

    private static string DescribeIdleWindow() =>
        OptimizationEventSessions.IdleWindow.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture);

    private static string DescribeOperation(string operation) => operation switch
    {
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat => "反作弊优化",
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity => "游戏相关性",
        KnownIdentifiers.WorkerCommandRestorePowerPlan => "游戏退出还原",
        KnownIdentifiers.WorkerCommandActivatePowerPlan => "游戏启动激活",
        _ => operation,
    };

    /// <summary>退出还原的"成功"是"已还原电源方案"，与优化回调的"已应用"分开呈现（FEAT-08）；
    /// 启动激活的"成功"同形呈现为"已激活"（FEAT-13）。</summary>
    private static string DescribeResult(OptimizationEvent entry) =>
        entry.Status == OperationStatus.Succeeded
            && entry.Operation is KnownIdentifiers.WorkerCommandRestorePowerPlan
                or KnownIdentifiers.WorkerCommandActivatePowerPlan
            ? entry.Operation == KnownIdentifiers.WorkerCommandRestorePowerPlan ? "已还原" : "已激活"
            : DescribeStatus(entry.Status);

    private string DescribeProcessId(int processId) => processId <= 0
        ? "—"
        : MaskSensitiveInfo ? "已隐藏" : processId.ToString(CultureInfo.InvariantCulture);

    private static string DescribeStatus(OperationStatus status) => status switch
    {
        OperationStatus.Succeeded => "已应用",
        OperationStatus.Skipped => "跳过",
        // 枚举失败按失败呈现，且不能写成"未找到"（ERR-01）。
        OperationStatus.EnumerationFailed => "进程枚举失败",
        _ => "失败",
    };
}
