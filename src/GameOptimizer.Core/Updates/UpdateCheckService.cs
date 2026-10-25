namespace GameOptimizer.Core.Updates;

/// <summary>
/// 只读更新检查用例（FEAT-10）：查询发布源的最新标签并与当前版本比较，输出结构化结局。
/// 只读取版本号与发布页地址；不下载、不安装、不写任何系统状态，
/// 网络异常一律折算为"无法检查"的结局，不向界面抛出。
/// </summary>
public sealed class UpdateCheckService
{
    private readonly IReleaseFeed _feed;

    public UpdateCheckService(IReleaseFeed feed)
    {
        _feed = feed;
    }

    public UpdateCheckResult Check(string currentVersion)
    {
        ReleaseFeedResult feedResult;
        try
        {
            feedResult = _feed.QueryLatestRelease();
        }
        catch (Exception ex)
        {
            // 端口实现本应自行折算（见 IReleaseFeed）；这里兜底，保证界面永远不会因检查更新而抛异常。
            return Failure(UpdateCheckOutcome.NetworkFailure, currentVersion, ex.Message);
        }

        if (feedResult.Failure != ReleaseFeedFailure.None)
        {
            return Failure(MapFailure(feedResult.Failure), currentVersion, feedResult.Error);
        }

        if (!ReleaseVersion.TryParseTag(feedResult.TagName, out var latest))
        {
            return Failure(
                UpdateCheckOutcome.InvalidResponse,
                currentVersion,
                $"发布标签不是可比较的版本号：{feedResult.TagName ?? "(空)"}");
        }

        if (!ReleaseVersion.TryParseTag(currentVersion, out var current))
        {
            return Failure(UpdateCheckOutcome.InvalidResponse, currentVersion, "当前版本号无法解析");
        }

        return new UpdateCheckResult
        {
            Outcome = latest > current ? UpdateCheckOutcome.NewVersionAvailable : UpdateCheckOutcome.UpToDate,
            CurrentVersion = currentVersion,
            LatestVersion = latest.ToString(),
            ReleaseUrl = feedResult.ReleaseUrl,
        };
    }

    private static UpdateCheckOutcome MapFailure(ReleaseFeedFailure failure) => failure switch
    {
        ReleaseFeedFailure.Timeout => UpdateCheckOutcome.Timeout,
        ReleaseFeedFailure.InvalidResponse => UpdateCheckOutcome.InvalidResponse,
        _ => UpdateCheckOutcome.NetworkFailure,
    };

    private static UpdateCheckResult Failure(
        UpdateCheckOutcome outcome,
        string currentVersion,
        string? error) => new()
        {
            Outcome = outcome,
            CurrentVersion = currentVersion,
            Error = error,
        };
}
