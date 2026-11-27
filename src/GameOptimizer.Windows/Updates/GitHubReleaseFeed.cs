using System.Text.Json;
using GameOptimizer.Core.Updates;

namespace GameOptimizer.Windows.Updates;

/// <summary>
/// GitHub Releases 最新版本标签的只读查询适配器（FEAT-10）：单次 GET（最近若干条发布）、固定超时、
/// 沿用系统代理设置。请求只带 GitHub API 必需的 User-Agent（产品名 + 版本）与 Accept，
/// 不携带任何本机标识、Cookie 或遥测；不下载发布物，发布页地址只接受 https://github.com 的可信地址。
/// 选取口径是"最近发布中版本号最高的 vX.Y.Z 标签"（跳过 draft / prerelease / main 等分支标签）。
/// 查询全程原生异步：10 秒上限是可链接的取消令牌，调用方取消折算为
/// <see cref="ReleaseFeedFailure.Canceled"/>，超时折算为 <see cref="ReleaseFeedFailure.Timeout"/>，
/// 网络失败 / 响应异常都折算为结构化失败，不向用例抛异常。
/// </summary>
public sealed class GitHubReleaseFeed : IReleaseFeed, IDisposable
{
    internal const string ReleasesUrl =
        "https://api.github.com/repos/vdavidyang/GameOptimizer/releases?per_page=10";

    internal const string LatestReleaseAccept = "application/vnd.github+json";

    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private const int MaxResponseBytes = 512 * 1024;

    private readonly HttpClient _client;
    private readonly string _userAgent;
    private readonly TimeSpan _timeout;

    public GitHubReleaseFeed()
        : this(new HttpClientHandler { UseProxy = true }, DefaultTimeout, BuildUserAgent())
    {
    }

    internal GitHubReleaseFeed(HttpMessageHandler handler, TimeSpan timeout, string userAgent)
    {
        _timeout = timeout;
        _userAgent = userAgent;
        _client = new HttpClient(handler, disposeHandler: true)
        {
            // 超时由每次查询的可链接令牌承担，这样调用方取消与截止超时能被分别识别。
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = MaxResponseBytes,
        };
    }

    public async Task<ReleaseFeedResult> QueryLatestReleaseAsync(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return ReleaseFeedResult.Failed(ReleaseFeedFailure.Canceled, "检查已取消");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, ReleasesUrl);
            request.Headers.Accept.ParseAdd(LatestReleaseAccept);
            request.Headers.UserAgent.ParseAdd(_userAgent);
            request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

            using var response = await _client
                .SendAsync(request, HttpCompletionOption.ResponseContentRead, deadline.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return ReleaseFeedResult.Failed(
                    ReleaseFeedFailure.NetworkFailure,
                    $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }

            var body = await response.Content.ReadAsStringAsync(deadline.Token).ConfigureAwait(false);
            return ParseLatestVersionRelease(body);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ReleaseFeedResult.Failed(ReleaseFeedFailure.Canceled, "检查已取消");
        }
        catch (OperationCanceledException)
        {
            return ReleaseFeedResult.Failed(
                ReleaseFeedFailure.Timeout,
                $"请求超过 {_timeout.TotalSeconds:0.#} 秒未完成");
        }
        catch (HttpRequestException ex)
        {
            return ReleaseFeedResult.Failed(ReleaseFeedFailure.NetworkFailure, ex.Message);
        }
        catch (Exception ex)
        {
            return ReleaseFeedResult.Failed(ReleaseFeedFailure.NetworkFailure, ex.Message);
        }
    }

    public void Dispose() => _client.Dispose();

    /// <summary>
    /// 解析 Releases API 列表响应：非 JSON、响应不是数组时不解析；
    /// 在非 draft / 非 prerelease 的发布中取版本号最高的 vX.Y.Z 标签，没有可比较标签时返回结构化失败。
    /// </summary>
    internal static ReleaseFeedResult ParseLatestVersionRelease(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            return ReleaseFeedResult.Failed(
                ReleaseFeedFailure.InvalidResponse,
                $"发布接口返回的不是 JSON：{ex.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                return ReleaseFeedResult.Failed(
                    ReleaseFeedFailure.InvalidResponse,
                    "发布接口响应不是发布列表");
            }

            Version? bestVersion = null;
            string? bestTag = null;
            string? bestUrl = null;
            foreach (var release in root.EnumerateArray())
            {
                if (release.ValueKind != JsonValueKind.Object ||
                    IsTrue(release, "draft") ||
                    IsTrue(release, "prerelease") ||
                    !release.TryGetProperty("tag_name", out var tagElement) ||
                    tagElement.ValueKind != JsonValueKind.String ||
                    !ReleaseVersion.TryParseTag(tagElement.GetString(), out var version))
                {
                    continue;
                }

                if (bestVersion is null || version > bestVersion)
                {
                    bestVersion = version;
                    bestTag = tagElement.GetString()!.Trim();
                    bestUrl = ReadReleaseUrl(release);
                }
            }

            if (bestTag is null)
            {
                return ReleaseFeedResult.Failed(
                    ReleaseFeedFailure.InvalidResponse,
                    "最近发布中没有 vX.Y.Z 形式的版本标签");
            }

            return ReleaseFeedResult.Found(bestTag, bestUrl);
        }
    }

    private static bool IsTrue(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>只接受 https://github.com 的发布页地址；缺失或不信任时返回 null（不阻止版本展示）。</summary>
    private static string? ReadReleaseUrl(JsonElement release)
    {
        if (!release.TryGetProperty("html_url", out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var candidate = element.GetString();
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return null;
        }

        return uri.Scheme == Uri.UriSchemeHttps &&
               string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            ? candidate
            : null;
    }

    private static string BuildUserAgent()
    {
        // MAINT-16：版本格式规则收敛到 ProductVersion 单源（锁定 Windows 程序集语义）。
        var version = Core.ProductVersion.ResolveFor(typeof(GitHubReleaseFeed).Assembly);
        return $"GameOptimizer/{version}";
    }
}
