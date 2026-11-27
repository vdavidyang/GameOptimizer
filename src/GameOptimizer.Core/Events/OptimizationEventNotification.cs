using System.Globalization;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 优化事件通知文案（FEAT-25）：纯函数 —— 只含"操作 / 结果"粒度（命令名映射 + 结局计数），
/// 不含 PID 与目标名（对齐 FEAT-22 统计卡的隐私口径，比会话卡片呈现更保守）。
/// Worker 回调命令名 → 中文标签的映射从此单源，事件页的逐条呈现委托至此。
/// </summary>
public static class OptimizationEventNotification
{
    /// <summary>Worker 回调命令名 → 面板标签（FEAT-01 既有映射的单源化；未知命令名原样返回）。
    /// FEAT-32 的 IFEO 漂移自愈不是回调命令，但它写入同一份事件记录，标签映射在此单源。</summary>
    public static string DescribeOperation(string operation) => operation switch
    {
        KnownIdentifiers.WorkerCommandOptimizeAntiCheat => "反作弊优化",
        KnownIdentifiers.WorkerCommandOptimizeGameAffinity => "游戏相关性",
        KnownIdentifiers.WorkerCommandRestorePowerPlan => "游戏退出还原",
        KnownIdentifiers.WorkerCommandActivatePowerPlan => "游戏启动激活",
        KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair => "IFEO 漂移自愈",
        _ => operation,
    };

    /// <summary>
    /// 新会话通知正文：每个会话一行 —— "约 {HH:mm}：{操作列表}（{结局计数}）"，
    /// 多会话以"；"连接。会话是按空闲间隔的近似（FEAT-09），时间与"约"一起如实标注。
    /// </summary>
    public static string DescribeSessions(IReadOnlyList<OptimizationEventSession> sessions)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        return string.Join(
            "；",
            sessions.Select(DescribeSession));
    }

    private static string DescribeSession(OptimizationEventSession session)
    {
        // 操作按首次出现顺序聚合，只列命令名标签与次数；结局计数沿用会话卡片 / 统计卡
        // 的"成功 N · 跳过 N · 失败 N"口径（ERR-02：枚举失败计入失败），零值省略。
        var counts = new List<(string Label, int Count)>();
        var positions = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in session.Events)
        {
            if (!positions.TryGetValue(entry.Operation, out var position))
            {
                position = counts.Count;
                positions.Add(entry.Operation, position);
                counts.Add((DescribeOperation(entry.Operation), 0));
            }

            counts[position] = (counts[position].Label, counts[position].Count + 1);
        }

        var operationText = string.Join(
            "、",
            counts.Select(pair => $"{pair.Label} {pair.Count} 次"));

        var events = session.Events.ToList();
        var details = new List<string> { $"成功 {events.Count(entry => entry.Status == OperationStatus.Succeeded)}" };
        var skipped = events.Count(entry => entry.Status == OperationStatus.Skipped);
        if (skipped > 0)
        {
            details.Add($"跳过 {skipped}");
        }

        var failed = events.Count(entry => entry.Status.IsFailure());
        if (failed > 0)
        {
            details.Add($"失败 {failed}");
        }

        return $"约 {session.StartedAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}"
            + $"：{operationText}（{string.Join(" · ", details)}）";
    }
}
