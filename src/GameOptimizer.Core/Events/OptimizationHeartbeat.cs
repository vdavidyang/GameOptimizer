namespace GameOptimizer.Core.Events;

/// <summary>
/// 一个回调命令的心跳状态（FEAT-37）：<see cref="Normal"/> = 最近一次成功在阈值内；
/// <see cref="Stale"/> = 有过成功但已超过阈值；<see cref="NeverSucceeded"/> = 已读记录内没有成功回调
/// （可能从未触发，也可能回调过但全部失败 —— <see cref="HeartbeatCommandStatus.Events"/> 区分）；
/// <see cref="NotExpected"/> = 当前配置下不应有该回调（订阅未开启 / 无目标）。
/// 命令名是事件记录里的原样命令名（<see cref="Domain.KnownIdentifiers"/>），呈现文案由调用方折算。
/// </summary>
public enum HeartbeatCommandState
{
    Normal,
    Stale,
    NeverSucceeded,
    NotExpected,
}

/// <summary>一个回调命令的期望性（FEAT-37）：命令名 + 当前配置下是否应有该回调。</summary>
/// <param name="Operation">回调命令名（记录原样，字节稳定）。</param>
/// <param name="IsExpected">当前配置与订阅状态下是否应收到该回调。</param>
public sealed record HeartbeatCommandExpectation(string Operation, bool IsExpected);

/// <summary>
/// 一个回调命令在已读事件尾部内的心跳事实（FEAT-37）：只含时间戳与计数，不含任何呈现文案。
/// <see cref="LastEventAt"/> / <see cref="LastSuccessAt"/> 为空表示"已读尾部内没有"，不是"从未发生"——
/// 尾部是有界的，呈现层必须按"已读记录内"措辞。
/// </summary>
/// <param name="Operation">回调命令名（记录原样）。</param>
/// <param name="State">按阈值判定的状态。</param>
/// <param name="LastEventAt">该命令最近一次事件（任何结局）的时刻；无事件为 null。</param>
/// <param name="LastSuccessAt">该命令最近一次成功事件的时刻；无成功为 null。</param>
/// <param name="Events">该命令在已读尾部内的事件总数。</param>
/// <param name="Succeeded">该命令在已读尾部内的成功事件数。</param>
public sealed record HeartbeatCommandStatus(
    string Operation,
    HeartbeatCommandState State,
    DateTimeOffset? LastEventAt,
    DateTimeOffset? LastSuccessAt,
    int Events,
    int Succeeded);

/// <summary>
/// 回调心跳汇总（FEAT-37）：纯派生事实 —— 不读文件、不写任何东西、不新增订阅或轮询。
/// 只有"应有回调"（<see cref="HeartbeatCommandExpectation.IsExpected"/>）的命令参与健康判定。
/// </summary>
/// <param name="EvaluatedAt">判定基准时刻（由调用方传入，可注入时钟）。</param>
/// <param name="StaleAfter">"长期未触发"的阈值。</param>
/// <param name="Commands">按调用方给定顺序排列的命令状态（含未期望命令）。</param>
public sealed record OptimizationHeartbeatSummary(
    DateTimeOffset EvaluatedAt,
    TimeSpan StaleAfter,
    IReadOnlyList<HeartbeatCommandStatus> Commands)
{
    /// <summary>
    /// 是否需要健康提醒（FEAT-24 通道）：<see cref="HeartbeatCommandState.Stale"/> 或
    /// "有回调但从未成功"。从未触发（<see cref="HeartbeatCommandState.NeverSucceeded"/> 且零事件）不提醒 ——
    /// 新安装 / 用户尚未启动游戏时没有可修复对象，健康中心也不提供心跳修复项。
    /// </summary>
    public bool NeedsAttention => Commands.Any(command =>
        command.State == HeartbeatCommandState.Stale
        || (command.State == HeartbeatCommandState.NeverSucceeded && command.Events > 0));
}

/// <summary>
/// 回调心跳聚合（FEAT-37）：对调用方传入的已读尾部做只读聚合，复用
/// <see cref="OptimizationEventStatistics"/> 的纯函数形态。不推测尾部之外的歷史：
/// 没有成功记录只说"已读记录内没有"，状态措辞由呈现层负责。
/// </summary>
public static class OptimizationHeartbeat
{
    /// <summary>
    /// 汇总心跳。<paramref name="now"/> 由调用方传入（可注入时钟）；命令按
    /// <paramref name="commands"/> 给定顺序输出。未知命令的事件被忽略（前向兼容）。
    /// 失败 / 枚举失败事件不计入 <see cref="HeartbeatCommandStatus.Succeeded"/>。
    /// </summary>
    /// <param name="events">已读尾部的事件（顺序不限；不修改输入）。</param>
    /// <param name="now">判定基准时刻。</param>
    /// <param name="commands">关心的命令及其期望性（含未期望命令时以 <see cref="HeartbeatCommandState.NotExpected"/> 呈现）。</param>
    /// <param name="staleAfter">"长期未触发"的阈值；必须为正。</param>
    public static OptimizationHeartbeatSummary Summarize(
        IReadOnlyList<OptimizationEvent> events,
        DateTimeOffset now,
        IReadOnlyList<HeartbeatCommandExpectation> commands,
        TimeSpan staleAfter)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(commands);
        if (staleAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(staleAfter), staleAfter, "心跳阈值必须为正。");
        }

        var facts = new Dictionary<string, Facts>(StringComparer.Ordinal);
        foreach (var expectation in commands)
        {
            facts.TryAdd(expectation.Operation, new Facts());
        }

        foreach (var entry in events)
        {
            if (!facts.TryGetValue(entry.Operation, out var fact))
            {
                continue;
            }

            fact.Events++;
            if (fact.LastEventAt is null || entry.Timestamp > fact.LastEventAt)
            {
                fact.LastEventAt = entry.Timestamp;
            }

            if (entry.Status == Operations.OperationStatus.Succeeded)
            {
                fact.Succeeded++;
                if (fact.LastSuccessAt is null || entry.Timestamp > fact.LastSuccessAt)
                {
                    fact.LastSuccessAt = entry.Timestamp;
                }
            }
        }

        var results = new List<HeartbeatCommandStatus>(commands.Count);
        foreach (var expectation in commands)
        {
            var fact = facts[expectation.Operation];
            results.Add(new HeartbeatCommandStatus(
                expectation.Operation,
                Classify(expectation.IsExpected, fact, now, staleAfter),
                fact.LastEventAt,
                fact.LastSuccessAt,
                fact.Events,
                fact.Succeeded));
        }

        return new OptimizationHeartbeatSummary(now, staleAfter, results);
    }

    private static HeartbeatCommandState Classify(
        bool expected, Facts fact, DateTimeOffset now, TimeSpan staleAfter) =>
        !expected ? HeartbeatCommandState.NotExpected
        : fact.LastSuccessAt is not { } lastSuccess ? HeartbeatCommandState.NeverSucceeded
        : now - lastSuccess > staleAfter ? HeartbeatCommandState.Stale
        : HeartbeatCommandState.Normal;

    private sealed class Facts
    {
        public int Events;
        public int Succeeded;
        public DateTimeOffset? LastEventAt;
        public DateTimeOffset? LastSuccessAt;
    }
}
