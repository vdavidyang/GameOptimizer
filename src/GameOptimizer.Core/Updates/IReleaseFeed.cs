namespace GameOptimizer.Core.Updates;

/// <summary>
/// 发布源端口（FEAT-10）：查询公开 Releases API 的最新发布，只读、不下载、不安装。
/// 实现必须把网络失败 / 超时 / 响应异常折算为 <see cref="ReleaseFeedResult"/> 的结构化失败，不得抛出异常。
/// </summary>
public interface IReleaseFeed
{
    ReleaseFeedResult QueryLatestRelease();
}
