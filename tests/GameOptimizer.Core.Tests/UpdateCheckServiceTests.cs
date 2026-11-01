using GameOptimizer.Core.Updates;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 只读更新检查（FEAT-10）：端口 fake 覆盖新版本 / 无更新 / 网络失败 / 超时 / 非 JSON 响应不解析，
/// 以及标签解析与结构化结局的边界。
/// </summary>
public sealed class UpdateCheckServiceTests
{
    private sealed class FakeReleaseFeed : IReleaseFeed
    {
        public ReleaseFeedResult Response { get; set; } =
            ReleaseFeedResult.Failed(ReleaseFeedFailure.NetworkFailure, "未设置");

        public Exception? Throw { get; set; }

        public int Calls { get; private set; }

        public Task<ReleaseFeedResult> QueryLatestReleaseAsync(CancellationToken cancellationToken)
        {
            Calls++;
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(Response);
        }
    }

    private static (UpdateCheckService Service, FakeReleaseFeed Feed) Create()
    {
        var feed = new FakeReleaseFeed();
        return (new UpdateCheckService(feed), feed);
    }

    [Fact]
    public async Task CheckAsync_NewerTag_ReportsNewVersionAndReleaseUrl()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Found(
            "v9.9.9",
            "https://github.com/vdavidyang/GameOptimizer/releases/tag/v9.9.9");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.NewVersionAvailable, result.Outcome);
        Assert.Equal("9.9.9", result.LatestVersion);
        Assert.Equal("1.0.0", result.CurrentVersion);
        Assert.Equal("https://github.com/vdavidyang/GameOptimizer/releases/tag/v9.9.9", result.ReleaseUrl);
        Assert.True(result.Succeeded);
        Assert.Equal(1, feed.Calls);
    }

    [Fact]
    public async Task CheckAsync_SameVersionWithoutPrefix_ReportsUpToDate()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Found("1.2.3", null);

        var result = await service.CheckAsync("1.2.3");

        Assert.Equal(UpdateCheckOutcome.UpToDate, result.Outcome);
        Assert.Equal("1.2.3", result.LatestVersion);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public async Task CheckAsync_OlderTag_ReportsUpToDate()
    {
        var (service, feed) = Create();
        // 字符串比较会把 1.9.9 判成"更新"，版本比较必须按数值段回退。
        feed.Response = ReleaseFeedResult.Found("v1.9.9", null);

        var result = await service.CheckAsync("1.10.0");

        Assert.Equal(UpdateCheckOutcome.UpToDate, result.Outcome);
    }

    [Fact]
    public async Task CheckAsync_FeedNetworkFailure_IsReportedStructurally()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.NetworkFailure, "connection refused");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.NetworkFailure, result.Outcome);
        Assert.Equal("connection refused", result.Error);
        Assert.Null(result.LatestVersion);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CheckAsync_FeedTimeout_IsReportedStructurally()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.Timeout, "请求超过 10 秒未完成");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.Timeout, result.Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CheckAsync_NonJsonResponse_IsNotParsed()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.InvalidResponse, "发布接口返回的不是 JSON");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.InvalidResponse, result.Outcome);
        Assert.Null(result.LatestVersion);
        Assert.Null(result.ReleaseUrl);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CheckAsync_UncomparableTag_IsInvalidResponseWithDetail()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Found("release-latest", "https://github.com/x");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.InvalidResponse, result.Outcome);
        Assert.Null(result.LatestVersion);
        Assert.Contains("release-latest", result.Error ?? string.Empty);
    }

    [Fact]
    public async Task CheckAsync_EmptyTag_IsInvalidResponse()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Found("  ", null);

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.InvalidResponse, result.Outcome);
    }

    [Fact]
    public async Task CheckAsync_UppercaseVTag_IsParsed()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Found("V2.0.0", null);

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.NewVersionAvailable, result.Outcome);
        Assert.Equal("2.0.0", result.LatestVersion);
    }

    [Fact]
    public async Task CheckAsync_FeedThrows_IsDowngradedToNetworkFailure()
    {
        var (service, feed) = Create();
        feed.Throw = new HttpRequestException("DNS 解析失败");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.NetworkFailure, result.Outcome);
        Assert.Contains("DNS", result.Error ?? string.Empty);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CheckAsync_UnparsableCurrentVersion_IsInvalidResponse()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Found("v1.0.0", null);

        var result = await service.CheckAsync("开发版");

        Assert.Equal(UpdateCheckOutcome.InvalidResponse, result.Outcome);
        Assert.Equal("开发版", result.CurrentVersion);
    }

    [Fact]
    public async Task CheckAsync_PreCanceledToken_DoesNotQueryFeed()
    {
        var (service, feed) = Create();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await service.CheckAsync("1.0.0", cancellation.Token);

        Assert.Equal(UpdateCheckOutcome.Canceled, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Equal(0, feed.Calls);
    }

    [Fact]
    public async Task CheckAsync_CanceledFeedResult_IsReportedAsCanceled()
    {
        var (service, feed) = Create();
        feed.Response = ReleaseFeedResult.Failed(ReleaseFeedFailure.Canceled, "检查已取消");

        var result = await service.CheckAsync("1.0.0");

        Assert.Equal(UpdateCheckOutcome.Canceled, result.Outcome);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task CheckAsync_TokenCanceledWhileFeedRuns_IsCanceledNotNetworkFailure()
    {
        var feed = new CancelOnQueryFeed();
        var service = new UpdateCheckService(feed);

        var result = await service.CheckAsync("1.0.0", feed.Token);

        Assert.Equal(UpdateCheckOutcome.Canceled, result.Outcome);
        Assert.False(result.Succeeded);
    }

    private sealed class CancelOnQueryFeed : IReleaseFeed
    {
        private readonly CancellationTokenSource _cancellation = new();

        public CancellationToken Token => _cancellation.Token;

        public Task<ReleaseFeedResult> QueryLatestReleaseAsync(CancellationToken cancellationToken)
        {
            _cancellation.Cancel();
            throw new OperationCanceledException(cancellationToken);
        }
    }
}
