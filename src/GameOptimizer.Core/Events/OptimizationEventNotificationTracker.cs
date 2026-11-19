namespace GameOptimizer.Core.Events;

/// <summary>
/// 优化事件新会话检测（FEAT-25）：纯状态机 —— 以会话 <see cref="OptimizationEventSession.StartedAt"/>
/// 为身份的水位线。同一会话后续追加事件不改变 StartedAt，因此不会重复通知（计划的去抖验收面）；
/// 两次会话的分隔必然超过空闲窗口，故不同会话的 StartedAt 必不相同，身份无歧义。
/// 构造时传入的基线会话（App 启动时的已读尾部）只抬高水位线、不产生通知 —— 通知只针对
/// 运行期间的新增。轮转 / 截断后时间戳变旧的会话不再提醒（保守方向，不重放历史）。
/// </summary>
public sealed class OptimizationEventNotificationTracker
{
    private DateTimeOffset _watermark;

    public OptimizationEventNotificationTracker()
        : this([])
    {
    }

    /// <summary>以既有会话做基线（通常是监视启动时的一次尾读分组）。</summary>
    public OptimizationEventNotificationTracker(IReadOnlyList<OptimizationEventSession> baselineSessions)
    {
        ArgumentNullException.ThrowIfNull(baselineSessions);
        _watermark = baselineSessions.Count == 0
            ? DateTimeOffset.MinValue
            : baselineSessions.Max(session => session.StartedAt);
    }

    /// <summary>
    /// 返回本次分组里尚未通知过的会话（StartedAt 严格晚于水位线），并把水位线推进到
    /// 已看到的最新会话；没有新会话时返回空列表且水位线不变。
    /// </summary>
    public IReadOnlyList<OptimizationEventSession> DetectNew(IReadOnlyList<OptimizationEventSession> currentSessions)
    {
        ArgumentNullException.ThrowIfNull(currentSessions);
        var found = currentSessions
            .Where(session => session.StartedAt > _watermark)
            .ToList();
        if (currentSessions.Count > 0)
        {
            var newest = currentSessions.Max(session => session.StartedAt);
            if (newest > _watermark)
            {
                _watermark = newest;
            }
        }

        return found;
    }
}
