using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 会话内一组同目标事件（FEAT-09）：目标名相同的事件聚成一组，让界面能直接回答
/// "这次启动对哪个目标做了什么"。目标为空串表示"本次回调整体"（结构性拒绝、CFG-01 门禁、
/// 游戏退出还原），与逐目标条目的区分口径沿用事件记录本身。
/// </summary>
public sealed record OptimizationEventTargetGroup(string Target, IReadOnlyList<OptimizationEvent> Events);

/// <summary>
/// 一次"游戏启动"的近似会话（FEAT-09）：按事件空闲间隔切分出的连续事件段，外加段内的目标聚类。
/// 会话只陈述记录里的事实（起止时刻与事件），**不推断"游戏结束"等语义**——同一段记录里的
/// 间隔小于空闲窗口的回调都被视为同一次启动的近似。
/// </summary>
public sealed record OptimizationEventSession(
    DateTimeOffset StartedAt,
    DateTimeOffset EndedAt,
    IReadOnlyList<OptimizationEventTargetGroup> TargetGroups)
{
    /// <summary>会话内的全部事件（按目标聚类顺序展开，各组内保持时间先后）。</summary>
    public IEnumerable<OptimizationEvent> Events => TargetGroups.SelectMany(group => group.Events);

    /// <summary>
    /// 会话覆盖时长（FEAT-28）＝ 会话内首末事件的时间差 —— 这是"回调覆盖窗口"，
    /// 不是精确游玩时长（会话由事件驱动切分，FEAT-08"不做精确会话跟踪"的边界延伸）。
    /// 分组按事件时刻排序，首末必然有序，因此非负；单事件会话为 0
    /// （呈现层不展示，避免"约 0 分钟"的误导）。
    /// </summary>
    public TimeSpan CoverageDuration => EndedAt - StartedAt;
}

/// <summary>
/// 单个会话的结构化摘要（FEAT-30）：只聚合事件记录里已有的字段 —— 结局计数
/// （ERR-02 口径：成功 / 跳过 / 失败 + 枚举失败）、涉及目标数（非空目标，回调整体行不计）、
/// 涉及进程数（不同的非零 PID；同一进程的多次回调只计一次）与回调整体行数。
/// 不解析消息文本：跳过 / 失败的具体原因（如"进程未定位"）在事件记录里没有结构化字段，
/// 逐条原因由呈现层指引 worker.log —— 本摘要只陈述记录里可聚合的事实。
/// </summary>
/// <param name="Events">会话内事件总数。</param>
/// <param name="Succeeded">成功计数。</param>
/// <param name="Skipped">跳过计数。</param>
/// <param name="Failed">失败计数（枚举失败计入失败，ERR-02）。</param>
/// <param name="EnumerationFailed">失败中的进程枚举失败计数（结构性子类，"原因分布"里唯一可聚合的原因位）。</param>
/// <param name="Targets">涉及目标数（非空目标，按目标聚类数计；回调整体行不计）。</param>
/// <param name="CallbackWideEvents">回调整体行数（目标为空的事件；结构性拒绝、CFG-01 门禁、退出还原等）。</param>
/// <param name="Processes">涉及进程数（会话内不同的非零 PID 数；未定位到进程的事件不计）。</param>
public sealed record OptimizationEventSessionSummary(
    int Events,
    int Succeeded,
    int Skipped,
    int Failed,
    int EnumerationFailed,
    int Targets,
    int CallbackWideEvents,
    int Processes);

/// <summary>
/// 优化事件记录消费侧的会话分组（FEAT-09）：纯函数 —— 不读文件、不写任何东西、不改输入，
/// 只对调用方传入的事件分组（界面只传已读尾部，因此不回填历史）。分组规则版本化：
/// <list type="number">
/// <item>先按事件时刻稳定排序（并发写者可能让文件顺序与时间顺序交错；同刻事件保持写入顺序）。</item>
/// <item>相邻事件的间隔超过 <see cref="IdleWindowSeconds"/> 秒即切开一个新会话；恰好等于窗口仍属同一会话。</item>
/// <item>会话内按目标首次出现顺序聚类，回调整体行（目标为空）也作为一组归入它落入的会话。</item>
/// <item>不解析消息文本、不猜测"游戏结束"：会话按时间窗近似，界面须如实标注"约"。</item>
/// </list>
/// </summary>
public static class OptimizationEventSessions
{
    /// <summary>
    /// 分组规则版本（FEAT-09）：规则语义变化时递增，界面把版本与"约"一起展示，
    /// 让用户能分辨同一份记录在不同版本下的会话形状。
    /// </summary>
    public const int GroupingRulesVersion = 1;

    /// <summary>
    /// 会话空闲窗口（秒）：同一会话内相邻事件的最大间隔。取 2 分钟 —— 一次游戏启动触发的
    /// 游戏相关性 / 反作弊回调通常相隔数秒，而两次启动之间通常远大于此；
    /// 窗口值只影响会话边界，不改变事件内容。
    /// </summary>
    public const int IdleWindowSeconds = 120;

    /// <summary>空闲窗口的时间跨度（供呈现层标注"约 N 分钟"）。</summary>
    public static TimeSpan IdleWindow => TimeSpan.FromSeconds(IdleWindowSeconds);

    /// <summary>
    /// 把事件分成会话（按时间先后返回，最早的在前；呈现顺序由调用方决定）。
    /// 空输入返回空列表；输入为 null 抛出 <see cref="ArgumentNullException"/>。
    /// </summary>
    public static IReadOnlyList<OptimizationEventSession> Group(IReadOnlyList<OptimizationEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        if (events.Count == 0)
        {
            return [];
        }

        var ordered = events
            .Select((entry, index) => (Entry: entry, Index: index))
            .OrderBy(item => item.Entry.Timestamp)
            .ThenBy(item => item.Index)
            .Select(item => item.Entry)
            .ToList();

        var segments = new List<List<OptimizationEvent>> { new() { ordered[0] } };
        foreach (var entry in ordered.Skip(1))
        {
            var segment = segments[^1];
            if (entry.Timestamp - segment[^1].Timestamp > IdleWindow)
            {
                segments.Add(new() { entry });
            }
            else
            {
                segment.Add(entry);
            }
        }

        return segments.Select(BuildSession).ToList();
    }

    /// <summary>
    /// 汇总单个会话的结构化摘要（FEAT-30）：纯函数 —— 不读文件、不写任何东西、不改输入。
    /// 聚合与会话分组相互独立（只消费分组结果，不改分组规则），分组规则版本因此不因本摘要升级。
    /// 输入为 null 抛出 <see cref="ArgumentNullException"/>；空会话返回零计数
    ///（会话由 <see cref="Group"/> 产生时非空，零计数仅供直接构造的空会话）。
    /// </summary>
    public static OptimizationEventSessionSummary Summarize(OptimizationEventSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        var events = session.Events.ToList();
        var emptyTargetEvents = 0;
        var processes = new HashSet<int>();
        foreach (var entry in events)
        {
            if (string.IsNullOrEmpty(entry.Target))
            {
                emptyTargetEvents++;
                continue;
            }

            if (entry.ProcessId > 0)
            {
                processes.Add(entry.ProcessId);
            }
        }

        return new OptimizationEventSessionSummary(
            events.Count,
            events.Count(entry => entry.Status == OperationStatus.Succeeded),
            events.Count(entry => entry.Status == OperationStatus.Skipped),
            events.Count(entry => entry.Status.IsFailure()),
            events.Count(entry => entry.Status == OperationStatus.EnumerationFailed),
            session.TargetGroups.Count(group => group.Target.Length > 0),
            emptyTargetEvents,
            processes.Count);
    }

    private static OptimizationEventSession BuildSession(List<OptimizationEvent> events)
    {
        var groups = new List<(string Target, List<OptimizationEvent> Events)>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in events)
        {
            if (!positions.TryGetValue(entry.Target, out var position))
            {
                position = groups.Count;
                positions.Add(entry.Target, position);
                groups.Add((entry.Target, []));
            }

            groups[position].Events.Add(entry);
        }

        return new OptimizationEventSession(
            events[0].Timestamp,
            events[^1].Timestamp,
            groups.Select(group => new OptimizationEventTargetGroup(group.Target, group.Events)).ToList());
    }
}
