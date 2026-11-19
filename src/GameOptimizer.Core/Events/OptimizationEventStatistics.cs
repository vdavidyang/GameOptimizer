using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 一个时间窗内按回调命令分列的统计（FEAT-22）：命令名是事件记录里的原样命令名
/// （<see cref="Domain.KnownIdentifiers"/>），呈现文案由调用方折算 —— Core 不携带中文。
/// 结局计数口径与既有会话卡片一致（ERR-02）：<see cref="OperationStatus.Succeeded"/> 计成功、
/// <see cref="OperationStatus.Skipped"/> 计跳过、<see cref="OperationStatusExtensions.IsFailure"/>
/// （失败 + 枚举失败）计失败。
/// </summary>
/// <param name="Operation">回调命令名（记录原样，字节稳定）。</param>
/// <param name="Events">该命令在窗口内的事件总数。</param>
/// <param name="Succeeded">成功计数。</param>
/// <param name="Skipped">跳过计数。</param>
/// <param name="Failed">失败计数（枚举失败计入失败，ERR-02）。</param>
public sealed record OptimizationEventCommandStats(
    string Operation,
    int Events,
    int Succeeded,
    int Skipped,
    int Failed);

/// <summary>一个时间窗的统计（FEAT-22）：事件总数、结局计数与按回调命令的分列。</summary>
/// <param name="Events">窗口内事件总数。</param>
/// <param name="Succeeded">成功计数。</param>
/// <param name="Skipped">跳过计数。</param>
/// <param name="Failed">失败计数（枚举失败计入失败，ERR-02）。</param>
/// <param name="Commands">按回调命令的分列；命令按窗口内首次出现顺序排列，空窗为空列表。</param>
public sealed record OptimizationEventWindowStats(
    int Events,
    int Succeeded,
    int Skipped,
    int Failed,
    IReadOnlyList<OptimizationEventCommandStats> Commands);

/// <summary>
/// 优化效果统计摘要（FEAT-22）：近 7 / 30 天两个时间窗 + 最近一次会话。
/// 统计只覆盖调用方传入的事件（面板传已读尾部，因此不回填历史 —— 与会话卡片同源）。
/// <see cref="LastSession"/> 不含任何呈现文案，目标明细由界面层决定是否展示（统计卡不展示）。
/// </summary>
/// <param name="Last7Days">近 7 天窗口（边界含端点：事件时刻恰好等于窗口起点仍计入）。</param>
/// <param name="Last30Days">近 30 天窗口（同上）。</param>
/// <param name="LastSession">最近一次会话（<see cref="OptimizationEventSessions"/> 分组的最新段）；无事件为 null。</param>
public sealed record OptimizationEventStatisticsSummary(
    OptimizationEventWindowStats Last7Days,
    OptimizationEventWindowStats Last30Days,
    OptimizationEventSession? LastSession);

/// <summary>
/// 优化事件的时间窗统计（FEAT-22）：纯函数 —— 不读文件、不写任何东西、不改输入，
/// 只对调用方传入的事件做只读聚合。会话复用 <see cref="OptimizationEventSessions"/> 既有分组
/// （取最新段为"最近一次会话"），窗口统计与会话卡片因此永远同源。
/// </summary>
public static class OptimizationEventStatistics
{
    /// <summary>近端窗口跨度：一周。</summary>
    public static readonly TimeSpan SevenDays = TimeSpan.FromDays(7);

    /// <summary>远端窗口跨度：三十天。</summary>
    public static readonly TimeSpan ThirtyDays = TimeSpan.FromDays(30);

    /// <summary>
    /// 汇总统计。<paramref name="now"/> 由调用方传入（可注入时钟），窗口按事件时刻
    /// （<see cref="DateTimeOffset"/> 比较，即按绝对时刻）与 <c>now - 窗口</c> 的边界判定：
    /// 恰好等于边界的事件计入窗口。空输入返回零计数与 null 会话。
    /// </summary>
    /// <param name="events">已读尾部的事件（顺序不限，聚合前不依赖顺序；不修改输入）。</param>
    /// <param name="now">统计基准时刻。</param>
    public static OptimizationEventStatisticsSummary Summarize(IReadOnlyList<OptimizationEvent> events, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(events);
        return new OptimizationEventStatisticsSummary(
            WindowStats(events, now - SevenDays),
            WindowStats(events, now - ThirtyDays),
            LastSession(events));
    }

    private static OptimizationEventWindowStats WindowStats(IReadOnlyList<OptimizationEvent> events, DateTimeOffset cutoff)
    {
        // 保持输入顺序遍历：命令分列按窗口内首次出现顺序排列（与会话内目标聚类的口径一致）。
        var commands = new List<(string Operation, List<OptimizationEvent> Events)>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        var total = 0;
        var succeeded = 0;
        var skipped = 0;
        var failed = 0;
        foreach (var entry in events)
        {
            if (entry.Timestamp < cutoff)
            {
                continue;
            }

            total++;
            if (entry.Status == OperationStatus.Succeeded)
            {
                succeeded++;
            }
            else if (entry.Status == OperationStatus.Skipped)
            {
                skipped++;
            }
            else if (entry.Status.IsFailure())
            {
                failed++;
            }

            if (!positions.TryGetValue(entry.Operation, out var position))
            {
                position = commands.Count;
                positions.Add(entry.Operation, position);
                commands.Add((entry.Operation, []));
            }

            commands[position].Events.Add(entry);
        }

        return new OptimizationEventWindowStats(
            total,
            succeeded,
            skipped,
            failed,
            commands.Select(command => new OptimizationEventCommandStats(
                command.Operation,
                command.Events.Count,
                command.Events.Count(entry => entry.Status == OperationStatus.Succeeded),
                command.Events.Count(entry => entry.Status == OperationStatus.Skipped),
                command.Events.Count(entry => entry.Status.IsFailure()))).ToList());
    }

    private static OptimizationEventSession? LastSession(IReadOnlyList<OptimizationEvent> events)
    {
        var sessions = OptimizationEventSessions.Group(events);
        return sessions.Count == 0 ? null : sessions[^1];
    }
}
