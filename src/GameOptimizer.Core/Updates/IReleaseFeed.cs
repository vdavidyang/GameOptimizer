namespace GameOptimizer.Core.Updates;

/// <summary>
/// 发布源端口（FEAT-10）：查询公开 Releases API 的最新发布，只读、不下载、不安装。
/// 实现必须原生异步执行，把网络失败 / 超时 / 响应异常折算为 <see cref="ReleaseFeedResult"/> 的结构化失败，
/// 不得抛出异常；<paramref name="cancellationToken"/> 触发时返回 <see cref="ReleaseFeedFailure.Canceled"/>，
/// 不得与超时混为一谈。
/// </summary>
public interface IReleaseFeed
{
    Task<ReleaseFeedResult> QueryLatestReleaseAsync(CancellationToken cancellationToken);
}
