using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.App.EventNotifications;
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
public sealed record OptimizationEventItem(string Time, string Operation, string Target, string ProcessId, string Result)
{
    public string Details { get; init; } = string.Empty;
}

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
    private readonly IEventNotificationPreferences _eventNotificationPreferences;
    private readonly IEventNotificationWatcher _eventNotificationWatcher;
    private readonly SessionReportExporter _sessionReportExport;
    private readonly ExclusiveOperationRunner _runner;
    private readonly ILogger<EventsViewModel> _logger;
    private readonly string _sourcePrefix;
    private bool _suppressEventNotificationWrite;
    private IReadOnlyList<OptimizationEvent> _loaded = [];
    private IReadOnlyList<OptimizationEventSession> _sessions = [];
    private OptimizationEventStatisticsSummary? _stats;

    public EventsViewModel(
        IOptimizationEventLog eventLog,
        IGameDataLocations locations,
        UiBusyTracker tracker,
        IEventNotificationPreferences eventNotificationPreferences,
        IEventNotificationWatcher eventNotificationWatcher,
        SessionReportExporter sessionReportExport,
        ILogger<EventsViewModel> logger)
    {
        _eventLog = eventLog;
        _eventNotificationPreferences = eventNotificationPreferences;
        _eventNotificationWatcher = eventNotificationWatcher;
        _sessionReportExport = sessionReportExport;
        _sourcePrefix = $"记录文件：{locations.OptimizationEventsPath}";
        EventSourceText = _sourcePrefix;
        _logger = logger;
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

    /// <summary>统计卡在首次成功读取后出现（读取失败不出现 —— 不假装有统计）。</summary>
    [ObservableProperty]
    public partial bool HasStats { get; set; }

    /// <summary>统计卡逐行文本（FEAT-22）；内容随刷新整批重建。</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> StatsLines { get; set; } = [];

    /// <summary>切换脱敏不重新读文件，只按已加载的事件重画。</summary>
    partial void OnMaskSensitiveInfoChanged(bool value) => Render();

    [ObservableProperty]
    public partial string FilterText { get; set; } = string.Empty;

    partial void OnFilterTextChanged(string value) => Render();

    private IEnumerable<OptimizationEventSession> VisibleSessions() => _sessions
        .Select(session => session with
        {
            TargetGroups = session.TargetGroups.Select(group => group with
            {
                Events = group.Events.Where(MatchesFilter).ToList(),
            }).Where(group => group.Events.Count > 0).ToList(),
        }).Where(session => session.TargetGroups.Count > 0);

    private bool MatchesFilter(OptimizationEvent entry)
    {
        var query = FilterText.Trim();
        if (query.Length == 0)
        {
            return true;
        }
        var item = Map(entry);
        return $"{item.Operation} {item.Target} {item.Result} {item.Details}"
            .Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>新会话通知开关（FEAT-25，opt-in 默认关）：程序化回填经 <see cref="ForceEventNotificationToggle"/>，不注册为用户编辑。</summary>
    [ObservableProperty]
    public partial bool EventNotificationsEnabled { get; set; }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        await _runner.RunAsync("读取优化事件", async () =>
        {
            _loaded = await Task.Run(() => _eventLog.ReadRecent(MaxEvents));
            _stats = OptimizationEventStatistics.Summarize(_loaded, DateTimeOffset.Now);
            _sessions = OptimizationEventSessions.Group(_loaded);
            // 通知开关随刷新回填真实偏好（FEAT-15 / FEAT-21 同型）：读取失败按关折算（默认关）。
            var notificationEnabled = await Task.Run(_eventNotificationPreferences.GetEnabled);
            ForceEventNotificationToggle(notificationEnabled);
            Render();
            return null;
        }, failureMessage: message => $"读取优化事件失败：{message}");
    }

    /// <summary>
    /// 页面通知开关事件转发（FEAT-25）：程序化回填 / 忙碌期间不触发写回；偏好即选即存
    /// （机器级 HKLM 写入，需管理员权限）经独占执行器执行，失败回退开关并在页头消息如实提示；
    /// 监视器的启停与偏好写入是两个失败域 —— 保存成功后监视器启停失败只留痕（通知静默停用，
    /// 偏好保持新状态，下次启动重试）。
    /// </summary>
    public void ApplyEventNotificationToggle(bool enabled)
    {
        if (_suppressEventNotificationWrite)
        {
            return;
        }

        if (enabled == EventNotificationsEnabled || IsBusy)
        {
            ForceEventNotificationToggle(EventNotificationsEnabled);
            return;
        }

        _ = SaveEventNotificationAsync(enabled);
    }

    private Task SaveEventNotificationAsync(bool enabled) =>
        _runner.RunAsync(
            "保存新会话通知偏好",
            async () =>
            {
                try
                {
                    await Task.Run(() => _eventNotificationPreferences.Save(enabled));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "保存新会话通知偏好失败");
                    ForceEventNotificationToggle(!enabled);
                    LastMessage = $"新会话通知保存失败（写入机器级设置需要管理员权限），已恢复为{(enabled ? "关闭" : "开启")}：{ex.Message}";
                    return null;
                }

                try
                {
                    if (enabled)
                    {
                        _eventNotificationWatcher.Start();
                    }
                    else
                    {
                        _eventNotificationWatcher.Stop();
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "新会话通知监视器启停失败（偏好已保存，下次启动重试）");
                }

                ForceEventNotificationToggle(enabled);
                LastMessage = enabled
                    ? "已开启新会话通知：本应用运行期间检测到新的优化会话时，将在窗口顶部提醒（同一会话不重复提醒；应用未运行时不会有通知）。"
                    : "已关闭新会话通知。";
                _logger.LogInformation("新会话通知偏好已保存：{Enabled}", enabled);
                return null;
            });

    /// <summary>程序化回填通知开关：同值也强制通知，保证控件从用户误选回退且不注册为用户编辑。</summary>
    private void ForceEventNotificationToggle(bool value)
    {
        _suppressEventNotificationWrite = true;
        if (EventNotificationsEnabled == value)
        {
            OnPropertyChanged(nameof(EventNotificationsEnabled));
        }
        else
        {
            EventNotificationsEnabled = value;
        }

        _suppressEventNotificationWrite = false;
    }

    /// <summary>
    /// 导出会话报告（FEAT-30）：把当前已读尾部按会话导出为 Markdown / CSV 证据文件，写入用户
    /// 选定路径，内容与页面所见同源同折算（操作 / 结局文案、PID 脱敏状态跟随页面开关）。
    /// 尚无事件记录（未读取或零事件）时不落盘，如实提示；取消（未选位置）零写入；
    /// 写入失败经独占执行模板折算为页面提示。返回值仅供页面日志（null = 已写入）。
    /// </summary>
    public async Task<string?> SaveSessionReportAsync(string? targetPath, bool asMarkdown)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            LastMessage = "未选择保存位置，未写入任何文件";
            _logger.LogInformation("会话报告导出取消：未选择保存位置（未写入任何文件）");
            return "取消";
        }

        var error = await _runner.RunAsync(
            asMarkdown ? "导出会话报告（Markdown）" : "导出会话报告（CSV）",
            async () =>
            {
                if (_sessions.Count == 0)
                {
                    LastMessage = _loaded.Count == 0 ? "尚无事件记录，未导出" : "没有匹配筛选的事件，未导出";
                    return "无事件";
                }

                var text = await Task.Run(() => asMarkdown ? BuildMarkdownReport() : BuildCsvReport());
                await Task.Run(() =>
                {
                    if (asMarkdown)
                    {
                        _sessionReportExport.SaveMarkdown(targetPath, text);
                    }
                    else
                    {
                        _sessionReportExport.SaveCsv(targetPath, text);
                    }
                });
                LastMessage = $"会话报告已保存：{targetPath}";
                return null;
            },
            failureMessage: message => $"导出会话报告失败：{message}");

        _logger.LogInformation("会话报告导出（{Format}）{Target}：{Message}", asMarkdown ? "Markdown" : "CSV", targetPath, LastMessage);
        return error;
    }

    /// <summary>
    /// Markdown 报告（FEAT-30）：文件头（生成时刻 / 记录来源 / 总计数 / 归组口径）+ 按时间先后
    /// 的逐会话小节（摘要行与页面卡片同源，事件表为该会话内旧→新的逐条行）。
    /// 表格单元格内的竖线转义为 <c>\|</c>，避免目标名破坏表格结构。
    /// </summary>
    internal string BuildMarkdownReport()
    {
        var builder = new StringBuilder();
        builder.AppendLine("# 游戏优化会话报告");
        builder.AppendLine();
        builder.AppendLine($"- 生成时刻：{DateTimeOffset.Now.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"- 记录来源：{_sourcePrefix}（最近 {_loaded.Count} 条事件）");
        builder.AppendLine($"- 汇总：{VisibleSessions().Count()} 个会话 · {DescribeOutcomeCounts(VisibleSessions().SelectMany(session => session.Events).ToList())}");
        builder.AppendLine(
            $"- 会话归组口径：约 {DescribeIdleWindow()} 分钟空闲窗口，规则 v{OptimizationEventSessions.GroupingRulesVersion}"
            + "；会话按事件间隔近似，不推断游戏结束（不做精确游玩时长）。");
        foreach (var (session, index) in VisibleSessions().Select((session, index) => (session, index + 1)))
        {
            builder.AppendLine();
            builder.AppendLine($"## 会话 {index} · {DescribeTimeRange(session)}");
            builder.AppendLine();
            builder.AppendLine($"摘要：{DescribeSummary(session)}");
            builder.AppendLine();
            builder.AppendLine("| 时间 | 操作 | 目标 | PID | 结局 | 详情 |");
            builder.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var entry in session.Events.OrderBy(entry => entry.Timestamp))
            {
                var item = Map(entry);
                builder.AppendLine(
                    $"| {Md(item.Time)} | {Md(item.Operation)} | {Md(item.Target)} | {Md(item.ProcessId)} | {Md(item.Result)} | {Md(item.Details)} |");
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// CSV 报告（FEAT-30）：一行一条事件，会话号与会话起止作为前两列（供按会话筛选）。
    /// 含逗号 / 引号 / 换行的字段按 RFC 4180 加引号转义；行序与会话顺序同 Markdown（旧→新）。
    /// </summary>
    internal string BuildCsvReport()
    {
        var builder = new StringBuilder();
        builder.AppendLine("会话,会话起止,时间,操作,目标,PID,结局,详情");
        foreach (var (session, index) in VisibleSessions().Select((session, index) => (session, index + 1)))
        {
            var timeRange = DescribeTimeRange(session);
            foreach (var entry in session.Events.OrderBy(entry => entry.Timestamp))
            {
                var item = Map(entry);
                builder.AppendLine(string.Join(
                    ",",
                    CsvField(index.ToString(CultureInfo.InvariantCulture)),
                    CsvField(timeRange),
                    CsvField(item.Time),
                    CsvField(item.Operation),
                    CsvField(item.Target),
                    CsvField(item.ProcessId),
                    CsvField(item.Result),
                    CsvField(item.Details)));
            }
        }

        return builder.ToString();
    }

    /// <summary>CSV 字段转义（RFC 4180）：含逗号 / 引号 / 换行时整体加引号，内部引号翻倍。</summary>
    private static string CsvField(string value) =>
        value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value;

    /// <summary>Markdown 表格单元格转义：竖线改转义形式（目标名出现竖线时不破坏表格）。</summary>
    private static string Md(string value) => value.Replace("|", "\\|");

    private void Render()
    {
        Sessions.Clear();
        // 会话最新在前；会话内逐条事件最新在前（同一批回调的时间戳可能相同，
        // 并列项保持写入顺序 —— OrderByDescending 是稳定排序）。
        // 目标聚类体现在卡片摘要里：一次启动涉及哪些目标、各自成败一跳可见。
        foreach (var session in VisibleSessions().Reverse())
        {
            var items = session.Events
                .OrderByDescending(entry => entry.Timestamp)
                .Select(Map)
                .ToList();
            Sessions.Add(new OptimizationEventSessionCard(DescribeTimeRange(session), DescribeSummary(session), items));
        }

        EventSourceText = _sessions.Count == 0
            ? $"{_sourcePrefix} · 尚无事件记录"
            : $"{_sourcePrefix} · 最近 {_loaded.Count} 条事件，归为 {_sessions.Count} 个会话 · 约 {DescribeIdleWindow()} 分钟窗口归组，规则 v{OptimizationEventSessions.GroupingRulesVersion} · 展开事件查看原因与调用关联；动作耗时不是游戏时长";

        if (_loaded.Count > 0 && Sessions.Count == 0)
        {
            EventSourceText += " · 没有匹配筛选的事件";
        }

        // 统计卡（FEAT-22）：与上方会话卡片同源（同一批已读尾部），只在成功读取后出现；
        // 文件缺失按"尚无事件记录"折算（IOptimizationEventLog 契约），读取失败不动本卡
        //（失败折算在页头消息里，不把"读不到"伪装成"没有事件"，ERR-01 同口径）。
        if (_stats is { } stats)
        {
            StatsLines = BuildStatsLines(stats);
            HasStats = true;
        }
    }

    private IReadOnlyList<string> BuildStatsLines(OptimizationEventStatisticsSummary stats)
    {
        if (_loaded.Count == 0)
        {
            return ["尚无事件记录：近 7 天 / 30 天暂无统计数据"];
        }

        var lines = new List<string>
        {
            DescribeStatsWindow("近 7 天", stats.Last7Days),
            DescribeStatsWindow("近 30 天", stats.Last30Days),
        };
        if (stats.LastSession is { } session)
        {
            var coverage = DescribeCoverage(session);
            lines.Add($"最近一次会话：{DescribeTimeRange(session)} · {DescribeOutcomeCounts(session.Events.ToList())}"
                + (coverage is null ? string.Empty : $" · {coverage}"));
        }

        // 隐私口径（FEAT-22）：统计卡只含计数与命令名，PID 与目标明细保留在下方的会话卡片层。
        lines.Add($"统计口径：基于最近 {_loaded.Count} 条事件（读取上限 {MaxEvents} 条）；PID 与目标明细只在下方会话卡片中呈现。");
        return lines;
    }

    private static string DescribeStatsWindow(string label, OptimizationEventWindowStats window)
    {
        if (window.Events == 0)
        {
            return $"{label}：无事件";
        }

        var line = $"{label}：事件 {window.Events} · 成功 {window.Succeeded}";
        if (window.Skipped > 0)
        {
            line += $" · 跳过 {window.Skipped}";
        }

        if (window.Failed > 0)
        {
            line += $" · 失败 {window.Failed}";
        }

        var commands = string.Join(" · ", window.Commands.Select(DescribeCommandStats));
        return $"{line}（{commands}）";
    }

    private static string DescribeCommandStats(OptimizationEventCommandStats command)
    {
        var details = new List<string>();
        if (command.Succeeded > 0)
        {
            details.Add($"成功 {command.Succeeded}");
        }

        if (command.Skipped > 0)
        {
            details.Add($"跳过 {command.Skipped}");
        }

        if (command.Failed > 0)
        {
            details.Add($"失败 {command.Failed}");
        }

        var label = $"{DescribeOperation(command.Operation)} {command.Events}";
        return details.Count == 0 ? label : $"{label}（{string.Join(" · ", details)}）";
    }

    /// <summary>
    /// 结局计数（事件数 / 成功 / 跳过 / 失败，失败里单列进程枚举失败）的共用折算：
    /// 会话卡片摘要与统计卡同口径（ERR-02）。FEAT-34 的具体原因在事件详情中呈现。
    /// </summary>
    private static string DescribeOutcomeCounts(IReadOnlyList<OptimizationEvent> events)
    {
        var summary = $"事件 {events.Count} 条 · 成功 {events.Count(entry => entry.Status == OperationStatus.Succeeded)}";
        var skipped = events.Count(entry => entry.Status == OperationStatus.Skipped);
        if (skipped > 0)
        {
            summary += $" · 跳过 {skipped}";
        }

        var failed = events.Count(entry => entry.Status.IsFailure());
        if (failed == 0)
        {
            return summary;
        }

        var enumerationFailed = events.Count(entry => entry.Status == OperationStatus.EnumerationFailed);
        return enumerationFailed > 0
            ? $"{summary} · 失败 {failed}（进程枚举失败 {enumerationFailed}）"
            : $"{summary} · 失败 {failed}";
    }

    private OptimizationEventItem Map(OptimizationEvent entry) =>
        new(
            entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DescribeOperation(entry.Operation),
            string.IsNullOrEmpty(entry.Target) ? CallbackWideTarget : entry.Target,
            DescribeProcessId(entry.ProcessId),
            DescribeResult(entry)) { Details = OptimizationExplanationText.Build(entry) };

    private static string DescribeTimeRange(OptimizationEventSession session)
    {
        var start = session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        return session.StartedAt == session.EndedAt
            ? start
            : $"{start} ~ {session.EndedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// 会话摘要只汇总结构化字段（目标聚类 / 事件数 / 结局计数与原因分布 / 涉及进程数），
    /// 不解析任何消息文本。目标名直接列出，回答"这次启动对哪些目标做了什么"；
    /// 回调整体行标为固定文案；进程数是"不同的非零 PID"（Core 聚合），一个都没定位到时不显示
    ///（涉及进程 0 是事实但无信息量，宁可不显示）。具体跳过 / 失败原因逐条见卡片行与 worker.log。
    /// </summary>
    private static string DescribeSummary(OptimizationEventSession session)
    {
        var targets = string.Join(
            " · ",
            session.TargetGroups.Select(group => string.IsNullOrEmpty(group.Target) ? CallbackWideTarget : group.Target));
        var summary = $"{targets} · {DescribeOutcomeCounts(session.Events.ToList())}";
        var processes = OptimizationEventSessions.Summarize(session).Processes;
        if (processes > 0)
        {
            summary += $" · 涉及进程 {processes}";
        }

        var coverage = DescribeCoverage(session);
        return coverage is null ? summary : $"{summary} · {coverage}";
    }

    /// <summary>
    /// 会话覆盖时长文案（FEAT-28）：多事件会话显示"覆盖约 N 分钟"（分钟数向下取整，不夸大），
    /// 不足 1 分钟显示"覆盖不足 1 分钟"；单事件会话没有覆盖窗口可言，不显示
    ///（开工定案：宁可不显示，不出"约 0 分钟"的误导）。
    /// 分组按事件时刻排序（时钟回拨的乱序输入也被排序），时长非负，负差不存在崩溃面。
    /// </summary>
    private static string? DescribeCoverage(OptimizationEventSession session)
    {
        if (session.Events.Count() == 1)
        {
            return null;
        }

        var minutes = (int)session.CoverageDuration.TotalMinutes;
        return minutes >= 1 ? $"覆盖约 {minutes} 分钟" : "覆盖不足 1 分钟";
    }

    private static string DescribeIdleWindow() =>
        OptimizationEventSessions.IdleWindow.TotalMinutes.ToString("0.#", CultureInfo.InvariantCulture);

    private static string DescribeOperation(string operation) =>
        OptimizationEventNotification.DescribeOperation(operation);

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
