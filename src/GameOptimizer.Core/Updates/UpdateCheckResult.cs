namespace GameOptimizer.Core.Updates;

/// <summary>
/// 更新检查的结局（FEAT-10）：新版本 / 无更新 / 网络失败 / 超时 / 发布信息不可解析 / 调用方取消。
/// 取消是调用方的主动选择，与超时分列，界面不得把它呈现为失败。
/// </summary>
public enum UpdateCheckOutcome
{
    NewVersionAvailable = 0,
    UpToDate,
    NetworkFailure,
    Timeout,
    InvalidResponse,
    Canceled,
}

/// <summary>
/// 只读更新检查的结构化结果（FEAT-10）：调用方按结局呈现文案，
/// 失败详情 <see cref="Error"/> 只面向日志，不作界面文案。
/// </summary>
public sealed record UpdateCheckResult
{
    public required UpdateCheckOutcome Outcome { get; init; }

    public required string CurrentVersion { get; init; }

    public string? LatestVersion { get; init; }

    public string? ReleaseUrl { get; init; }

    public string? Error { get; init; }

    public bool Succeeded => Outcome is UpdateCheckOutcome.NewVersionAvailable or UpdateCheckOutcome.UpToDate;
}
