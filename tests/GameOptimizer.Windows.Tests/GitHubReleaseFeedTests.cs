using System.Net;
using System.Text;
using GameOptimizer.Core.Updates;
using GameOptimizer.Windows.Updates;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// GitHub Releases 只读适配器（FEAT-10）：单次 GET 的目标与请求头（无本机标识）、
/// 版本标签选取口径（最高 vX.Y.Z、跳过 draft / prerelease / 分支标签）、
/// 非 JSON / 非列表 / 无可比较标签不解析，以及网络失败 / 截止超时 / 调用方取消的结构化折算。全部使用 fake handler，不访问网络。
/// </summary>
public sealed class GitHubReleaseFeedTests
{
    private const string UserAgent = "GameOptimizer/1.0.0";

    private const string ReleaseTagUrl =
        "https://github.com/vdavidyang/GameOptimizer/releases/tag/v1.2.3";

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : HttpMessageHandler
    {
        public string? Uri { get; private set; }

        public HttpMethod? Method { get; private set; }

        public string Accept { get; private set; } = string.Empty;

        public string UserAgent { get; private set; } = string.Empty;

        public bool HasAuthorization { get; private set; }

        public bool HasCookie { get; private set; }

        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Uri = request.RequestUri?.ToString();
            Method = request.Method;
            Accept = request.Headers.Accept.ToString();
            UserAgent = request.Headers.UserAgent.ToString();
            HasAuthorization = request.Headers.Authorization is not null;
            HasCookie = request.Headers.Contains("Cookie");

            try
            {
                return Task.FromResult(respond(request));
            }
            catch (Exception ex)
            {
                return Task.FromException<HttpResponseMessage>(ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = disposing;
            base.Dispose(disposing);
        }
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("不可达");
        }
    }

    private static GitHubReleaseFeed CreateFeed(
        Func<HttpRequestMessage, HttpResponseMessage> respond,
        TimeSpan? timeout = null) =>
        new(new FakeHandler(respond), timeout ?? TimeSpan.FromSeconds(5), UserAgent);

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task QueryLatestReleaseAsync_SendsSingleGetWithoutIdentifiers_AndPicksVersionTag()
    {
        var handler = new FakeHandler(_ => Json(
            $$"""
            [
              {"tag_name":"main","draft":false,"prerelease":false,"html_url":"https://github.com/vdavidyang/GameOptimizer/releases/tag/main"},
              {"tag_name":"v1.2.3","draft":false,"prerelease":false,"html_url":"{{ReleaseTagUrl}}"}
            ]
            """));
        var feed = new GitHubReleaseFeed(handler, TimeSpan.FromSeconds(5), UserAgent);

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("v1.2.3", result.TagName);
        Assert.Equal(ReleaseTagUrl, result.ReleaseUrl);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal(GitHubReleaseFeed.ReleasesUrl, handler.Uri);
        Assert.Equal(GitHubReleaseFeed.LatestReleaseAccept, handler.Accept);
        Assert.Equal(UserAgent, handler.UserAgent);
        Assert.False(handler.HasAuthorization);
        Assert.False(handler.HasCookie);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_PicksHighestNumericVersion_NotMostRecentEntry()
    {
        var feed = CreateFeed(_ => Json(
            """
            [
              {"tag_name":"v1.9.9","draft":false,"prerelease":false},
              {"tag_name":"v1.10.0","draft":false,"prerelease":false}
            ]
            """));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal("v1.10.0", result.TagName);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_SkipsDraftAndPrerelease()
    {
        var feed = CreateFeed(_ => Json(
            """
            [
              {"tag_name":"v2.0.0","draft":false,"prerelease":true},
              {"tag_name":"v1.5.0","draft":true,"prerelease":false},
              {"tag_name":"v1.4.0","draft":false,"prerelease":false}
            ]
            """));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal("v1.4.0", result.TagName);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_OnlyBranchTag_IsInvalidResponse()
    {
        var feed = CreateFeed(_ => Json(
            """[{"tag_name":"main","draft":false,"prerelease":false}]"""));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.InvalidResponse, result.Failure);
        Assert.Contains("vX.Y.Z", result.Error ?? string.Empty);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_NonJsonBody_IsInvalidResponse()
    {
        var feed = CreateFeed(_ => Json("<html>代理登录页</html>"));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.InvalidResponse, result.Failure);
        Assert.Null(result.TagName);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_EmptyBody_IsInvalidResponse()
    {
        var feed = CreateFeed(_ => Json(string.Empty));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.InvalidResponse, result.Failure);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_ObjectInsteadOfList_IsInvalidResponse()
    {
        var feed = CreateFeed(_ => Json("""{"tag_name":"v1.2.3"}"""));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.InvalidResponse, result.Failure);
        Assert.Contains("不是发布列表", result.Error ?? string.Empty);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_UntrustedReleaseUrl_IsDropped()
    {
        var feed = CreateFeed(_ => Json(
            """[{"tag_name":"v1.2.3","html_url":"http://evil.example/download"}]"""));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal("v1.2.3", result.TagName);
        Assert.Null(result.ReleaseUrl);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_HttpError_IsNetworkFailure()
    {
        var feed = CreateFeed(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            ReasonPhrase = "rate limited",
        });

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.NetworkFailure, result.Failure);
        Assert.Contains("403", result.Error ?? string.Empty);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_DeadlineElapsed_IsReportedAsTimeout()
    {
        var feed = new GitHubReleaseFeed(
            new HangingHandler(), TimeSpan.FromMilliseconds(100), UserAgent);

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.Timeout, result.Failure);
        Assert.Contains("秒未完成", result.Error ?? string.Empty);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_CallerCancellation_IsCanceledNotTimeout()
    {
        var handler = new HangingHandler();
        var feed = new GitHubReleaseFeed(handler, TimeSpan.FromSeconds(30), UserAgent);
        using var cancellation = new CancellationTokenSource();

        var query = feed.QueryLatestReleaseAsync(cancellation.Token);
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();

        var result = await query;

        Assert.Equal(ReleaseFeedFailure.Canceled, result.Failure);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_PreCanceledToken_SendsNoRequest()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("不应发送请求"));
        var feed = new GitHubReleaseFeed(handler, TimeSpan.FromSeconds(5), UserAgent);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var result = await feed.QueryLatestReleaseAsync(cancellation.Token);

        Assert.Equal(ReleaseFeedFailure.Canceled, result.Failure);
        Assert.Null(handler.Uri);
    }

    [Fact]
    public void Dispose_DisposesTheOwnedHttpHandler()
    {
        var handler = new FakeHandler(_ => Json("[]"));
        var feed = new GitHubReleaseFeed(handler, TimeSpan.FromSeconds(5), UserAgent);

        feed.Dispose();

        Assert.True(handler.Disposed);
    }

    [Fact]
    public async Task QueryLatestReleaseAsync_NetworkException_IsNetworkFailure()
    {
        var feed = CreateFeed(_ => throw new HttpRequestException("无法连接到代理"));

        var result = await feed.QueryLatestReleaseAsync(CancellationToken.None);

        Assert.Equal(ReleaseFeedFailure.NetworkFailure, result.Failure);
        Assert.Contains("代理", result.Error ?? string.Empty);
    }
}
