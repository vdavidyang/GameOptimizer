using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 一条无人值守优化事件（FEAT-01 形态 B 定案）。字段全部是结构化事实：
/// <see cref="Operation"/> 用 Worker 回调命令名（<see cref="Domain.KnownIdentifiers"/>，字节稳定、与区域无关），
/// <see cref="Target"/> 用配置里的条目名，<see cref="Status"/> 用 <see cref="OperationStatus"/>；
/// **不含 Core 用例返回的中文消息**，呈现文案留在 App 侧（COPY-01 判据不成立的依据）。
/// </summary>
/// <param name="Timestamp">事件写入时刻（本地时区，含偏移）。</param>
/// <param name="Operation">产生事件的 Worker 回调命令名。</param>
/// <param name="Target">优化目标条目名；空串表示"本次回调整体"（结构性拒绝，未触碰任何进程）。</param>
/// <param name="ProcessId">目标进程 PID；未定位到进程时为 0。</param>
/// <param name="Status">该目标的结局。</param>
public sealed record OptimizationEvent(
    DateTimeOffset Timestamp,
    string Operation,
    string Target,
    int ProcessId,
    OperationStatus Status)
{
    /// <summary>缺失为历史五字段记录；未知版本只使用五个基础字段。</summary>
    public int? Version { get; init; }
    public OptimizationEventSource? Source { get; init; }
    public Guid? CorrelationId { get; init; }
    public OptimizationExplanation? Explanation { get; init; }
}

/// <summary>事件追加结果（诊断面写入失败如实报告，但从不打断回调流程）。</summary>
public sealed record OptimizationEventAppendResult(bool Succeeded, string? Error = null)
{
    public static OptimizationEventAppendResult Ok { get; } = new(true);
}

/// <summary>
/// 机器级优化事件记录面（FEAT-01）：Worker 回调逐目标追加，App 面板只读最近若干条。
/// 实现是机器级数据目录里的一行一条 JSON 文件；本接口不提供任何写入系统状态的入口。
/// </summary>
public interface IOptimizationEventLog
{
    /// <summary>追加一批事件（一次打开写完全部条目；写失败只返回原因、从不抛出，由调用方决定如何留痕）。</summary>
    OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events);

    /// <summary>
    /// 读取最近的 <paramref name="maxCount"/> 条，按写入先后（旧→新）返回，呈现顺序由调用方决定。
    /// 文件尚不存在与不可解析的行按"没有可呈现的事件"处理，不抛出；
    /// 打不开文件（如访问受阻）如实抛出 —— "读不到"不等于"没有事件"（ERR-01 同一口径）。
    /// </summary>
    IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount);
}
