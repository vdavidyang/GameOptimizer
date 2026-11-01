namespace GameOptimizer.Core.Updates;

/// <summary>
/// 发布源查询的失败类别（FEAT-10）；<see cref="None"/> 表示查询成功。
/// <see cref="Canceled"/> 专指调用方通过取消令牌主动结束查询，与超时分开呈现。
/// </summary>
public enum ReleaseFeedFailure
{
    None = 0,
    NetworkFailure,
    Timeout,
    InvalidResponse,
    Canceled,
}

/// <summary>
/// 发布源（公开 Releases API）最新发布的结构化查询结果（FEAT-10）：
/// 成功携带标签与发布页地址，失败携带类别与技术详情。端口实现以此返回失败，不向用例抛异常。
/// </summary>
public sealed record ReleaseFeedResult
{
    public required ReleaseFeedFailure Failure { get; init; }

    public string? TagName { get; init; }

    public string? ReleaseUrl { get; init; }

    public string? Error { get; init; }

    public bool Succeeded => Failure == ReleaseFeedFailure.None;

    public static ReleaseFeedResult Found(string tagName, string? releaseUrl) => new()
    {
        Failure = ReleaseFeedFailure.None,
        TagName = tagName,
        ReleaseUrl = releaseUrl,
    };

    public static ReleaseFeedResult Failed(ReleaseFeedFailure failure, string error) => new()
    {
        Failure = failure,
        Error = error,
    };
}
