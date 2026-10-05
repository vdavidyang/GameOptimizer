namespace GameOptimizer.Core.Operations;

/// <summary>单个操作条目的结局：成功 / 失败 / 跳过（跳过不是失败，不算谎报成功）。</summary>
public enum OperationStatus
{
    Succeeded,
    Failed,
    Skipped,
}

/// <summary>操作条目结果：目标（进程/游戏名等）、结局与说明消息。</summary>
public sealed record OperationItemResult(string Target, OperationStatus Status, string? Message = null)
{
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
    public int SucceededCount => Count(OperationStatus.Succeeded);
    public int FailedCount => Count(OperationStatus.Failed);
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
