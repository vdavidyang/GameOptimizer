using GameOptimizer.Core.Snapshot;

namespace GameOptimizer.Core.Operations;

/// <summary>
/// 单个操作条目的结局：成功 / 失败 / 跳过（跳过不是失败，不算谎报成功）/
/// 进程枚举失败（无法判定目标是否存在，不是"未找到"，呈现为失败）。
/// </summary>
public enum OperationStatus
{
    Succeeded,
    Failed,
    Skipped,

    /// <summary>进程枚举本身失败（访问受阻）：既不能确认目标在运行，也不能报告"未找到"（ERR-01）。</summary>
    EnumerationFailed,
}

/// <summary>
/// 结局的呈现口径（ERR-01）：枚举失败按失败呈现——它的含义是"无法判定"，
/// 而"跳过"保留给"确认无事可做"（进程确实未运行、仅绑定核心 0、已取消等）。
/// </summary>
public static class OperationStatusExtensions
{
    public static bool IsFailure(this OperationStatus status) =>
        status is OperationStatus.Failed or OperationStatus.EnumerationFailed;
}

/// <summary>操作条目结果：目标（进程/游戏名等）、结局与说明消息。</summary>
public sealed record OperationItemResult(string Target, OperationStatus Status, string? Message = null)
{
    /// <summary>FEAT-14：条目写入前自动基线快照的结局（未接线基线闸 / 恢复类条目为 null）。</summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }

    public static OperationItemResult Success(string target, string? message = null) =>
        new(target, OperationStatus.Succeeded, message);

    public static OperationItemResult Failure(string target, string message) =>
        new(target, OperationStatus.Failed, message);

    public static OperationItemResult Skipped(string target, string? message = null) =>
        new(target, OperationStatus.Skipped, message);
}

/// <summary>批量操作结果：逐项结果 + 汇总计数（供 UI 统计"成功 X 项 / 失败 Y 项"）。</summary>
public sealed record BatchOperationResult(IReadOnlyList<OperationItemResult> Items)
{
    /// <summary>FEAT-14：本次批量写入前自动基线快照的结局（批量写入前整批只确保一次；恢复类批量为 null）。</summary>
    public BaselineSnapshotEnsureResult? Baseline { get; init; }

    public int SucceededCount => Count(OperationStatus.Succeeded);

    /// <summary>失败条目数（ERR-02）：与 <see cref="OperationStatusExtensions.IsFailure"/> 同一口径，枚举失败计入失败。</summary>
    public int FailedCount => Items.Count(i => i.Status.IsFailure());

    /// <summary>失败条目中的枚举失败数（ERR-02）：是 <see cref="FailedCount"/> 的子集，供呈现细分。</summary>
    public int EnumerationFailedCount => Count(OperationStatus.EnumerationFailed);

    public int SkippedCount => Count(OperationStatus.Skipped);
    public bool HasFailures => FailedCount > 0;

    private int Count(OperationStatus status) => Items.Count(i => i.Status == status);
}

/// <summary>单一操作结果（成功 / 失败 + 错误说明；失败时 Error 非空）。</summary>
public sealed record OperationResult(bool Succeeded, string? Error = null)
{
    public static OperationResult Ok { get; } = new(true);

    public static OperationResult Fail(string error) => new(false, error);
}
