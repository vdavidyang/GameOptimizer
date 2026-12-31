using System.Net;
using System.Security.Cryptography;
using System.Text;
using GameOptimizer.Core.Updates;
using GameOptimizer.Windows.Updates;
using Xunit;

namespace GameOptimizer.Windows.Tests;

public sealed class GitHubExplicitUpdateInstallerTests
{
    private const string ReleaseUrl =
        "https://github.com/vdavidyang/GameOptimizer/releases/tag/v1.2.3";

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Requests.Add(request.RequestUri?.ToString() ?? string.Empty);
            return Task.FromResult(responder(request));
        }
    }

    [Fact]
    public async Task DownloadAndInstallAsync_VerifiesAssetsAndRunsInstallerAfterSignature()
    {
        var setup = Encoding.UTF8.GetBytes("setup bytes");
        var handler = CreateHandler(setup, includeManifest: true, includeSbom: true);
        string? installerPath = null;
        using var installer = new GitHubExplicitUpdateInstaller(
            handler,
            TimeSpan.FromSeconds(5),
            (path, _) => Task.FromResult(new ExplicitUpdateSignatureVerification(ExplicitUpdateSignatureOutcome.Valid)),
            (path, _) =>
            {
                installerPath = path;
                return Task.FromResult(0);
            });

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.Installed, result.Outcome);
        Assert.Equal("1.2.3", result.InstalledVersion);
        Assert.NotNull(installerPath);
        Assert.False(File.Exists(installerPath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(installerPath)!));
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_RejectsUntrustedReleaseBeforeNetwork()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("不应联网"));
        using var installer = CreateInstaller(handler);

        var result = await installer.DownloadAndInstallAsync(
            "https://github.com/other/GameOptimizer/releases/tag/v1.2.3",
            "1.2.3",
            CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.InvalidRelease, result.Outcome);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_RejectsMissingManifestOrSbomWithoutInstaller()
    {
        var noManifest = CreateHandler(Encoding.UTF8.GetBytes("setup"), includeManifest: false, includeSbom: true);
        var runnerCalls = 0;
        using (var installer = new GitHubExplicitUpdateInstaller(
            noManifest, TimeSpan.FromSeconds(5), ValidSignature, (_, _) =>
            {
                runnerCalls++;
                return Task.FromResult(0);
            }))
        {
            var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);
            Assert.Equal(ExplicitUpdateOutcome.ManifestMissing, result.Outcome);
        }

        var noSbom = CreateHandler(Encoding.UTF8.GetBytes("setup"), includeManifest: true, includeSbom: false);
        using var missingSbomInstaller = new GitHubExplicitUpdateInstaller(
            noSbom, TimeSpan.FromSeconds(5), ValidSignature, (_, _) =>
            {
                runnerCalls++;
                return Task.FromResult(0);
            });
        var missingSbom = await missingSbomInstaller.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.SbomMissing, missingSbom.Outcome);
        Assert.Equal(0, runnerCalls);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_HashMismatchDoesNotVerifySignatureOrRunInstaller()
    {
        var setup = Encoding.UTF8.GetBytes("setup");
        var handler = CreateHandler(setup, includeManifest: true, includeSbom: true, hashOverride: new string('0', 64));
        var signatureCalls = 0;
        var installerCalls = 0;
        using var installer = new GitHubExplicitUpdateInstaller(
            handler, TimeSpan.FromSeconds(5), (path, token) =>
            {
                signatureCalls++;
                return ValidSignature(path, token);
            }, (path, token) =>
            {
                installerCalls++;
                return Task.FromResult(0);
            });

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.HashMismatch, result.Outcome);
        Assert.Equal(0, signatureCalls);
        Assert.Equal(0, installerCalls);
    }

    [Theory]
    [InlineData(ExplicitUpdateSignatureOutcome.Missing, ExplicitUpdateOutcome.SignatureMissing)]
    [InlineData(ExplicitUpdateSignatureOutcome.Invalid, ExplicitUpdateOutcome.SignatureInvalid)]
    public async Task DownloadAndInstallAsync_SignatureFailureDoesNotRunInstaller(
        ExplicitUpdateSignatureOutcome signatureOutcome, ExplicitUpdateOutcome expectedOutcome)
    {
        var handler = CreateHandler(Encoding.UTF8.GetBytes("setup"), includeManifest: true, includeSbom: true);
        var installerCalls = 0;
        using var installer = new GitHubExplicitUpdateInstaller(
            handler, TimeSpan.FromSeconds(5),
            (path, token) => Task.FromResult(new ExplicitUpdateSignatureVerification(signatureOutcome, "签名检查注入失败")),
            (path, token) =>
            {
                installerCalls++;
                return Task.FromResult(0);
            });

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(expectedOutcome, result.Outcome);
        Assert.Equal(0, installerCalls);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_InstallerFailureKeepsFailureOutcome()
    {
        var handler = CreateHandler(Encoding.UTF8.GetBytes("setup"), includeManifest: true, includeSbom: true);
        using var installer = new GitHubExplicitUpdateInstaller(
            handler, TimeSpan.FromSeconds(5), ValidSignature, (_, _) => Task.FromResult(23));

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.InstallerFailed, result.Outcome);
        Assert.Null(result.InstalledVersion);
        Assert.Contains("23", result.Message);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_PreCanceledTokenDoesNotDownloadOrInstall()
    {
        var handler = new FakeHandler(_ => throw new InvalidOperationException("不应联网"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        using var installer = CreateInstaller(handler);

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", cancellation.Token);

        Assert.Equal(ExplicitUpdateOutcome.Canceled, result.Outcome);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ExplicitUpdateService_NotConfirmedAndInvalidVersionDoNotCallInstaller()
    {
        var fake = new FakeExplicitInstaller();
        var service = new ExplicitUpdateService(fake);

        var notConfirmed = await service.InstallAsync(ReleaseUrl, "1.2.3", confirmed: false);
        var invalidVersion = await service.InstallAsync(ReleaseUrl, "main", confirmed: true);

        Assert.Equal(ExplicitUpdateOutcome.NotConfirmed, notConfirmed.Outcome);
        Assert.Equal(ExplicitUpdateOutcome.InvalidRelease, invalidVersion.Outcome);
        Assert.Equal(0, fake.Calls);
    }

    [Theory]
    [InlineData(unchecked((int)0x80070070), true)]  // HRESULT_FROM_WIN32(ERROR_DISK_FULL = 112)
    [InlineData(unchecked((int)0x80070027), true)]  // HRESULT_FROM_WIN32(ERROR_HANDLE_DISK_FULL = 39)
    [InlineData(0x70, true)]                        // 直接以 Win32 码构造的 IOException.HResult
    [InlineData(0x27, true)]
    [InlineData(unchecked((int)0x80070005), false)] // ERROR_ACCESS_DENIED
    [InlineData(unchecked((int)0x80070002), false)] // ERROR_FILE_NOT_FOUND
    [InlineData(unchecked((int)0x80004005), false)] // E_FAIL
    public void IsDiskFull_RecognizesHResultCodesOnlyForDiskFull(int hresult, bool expected)
    {
        var ex = new IOException("io failure", hresult);
        Assert.Equal(expected, GitHubExplicitUpdateInstaller.IsDiskFull(ex));
    }

    [Fact]
    public void IsDiskFull_RecognizesWin32ExceptionAndNestedInnerExceptions()
    {
        Assert.True(GitHubExplicitUpdateInstaller.IsDiskFull(new System.ComponentModel.Win32Exception(112)));
        Assert.True(GitHubExplicitUpdateInstaller.IsDiskFull(new System.ComponentModel.Win32Exception(39)));
        Assert.True(GitHubExplicitUpdateInstaller.IsDiskFull(
            new IOException("outer", new InvalidOperationException("mid", new System.ComponentModel.Win32Exception(112)))));
        Assert.True(GitHubExplicitUpdateInstaller.IsDiskFull(
            new IOException("outer", new IOException("inner", unchecked((int)0x80070027)))));
        Assert.False(GitHubExplicitUpdateInstaller.IsDiskFull(
            new IOException("outer", new System.ComponentModel.Win32Exception(5))));
    }

    [Fact]
    public async Task DownloadAndInstallAsync_DiskFullIOException_MapsToDiskFullOutcomeAndCodes()
    {
        var handler = CreateHandler(Encoding.UTF8.GetBytes("setup bytes"), includeManifest: true, includeSbom: true);
        var installerCalls = 0;
        using var installer = new GitHubExplicitUpdateInstaller(
            handler, TimeSpan.FromSeconds(5), (_, _) =>
                throw new IOException("磁盘空间不足（测试注入）", unchecked((int)0x80070070)), (_, _) =>
            {
                installerCalls++;
                return Task.FromResult(0);
            });

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.DiskFull, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Equal("disk-full", result.OutcomeCode);
        Assert.Equal("disk-full", result.ReasonCode);
        Assert.Equal("磁盘空间不足，当前版本未替换", result.Message);
        Assert.Equal(0, installerCalls);
    }

    [Fact]
    public async Task DownloadAndInstallAsync_NonDiskFullIOException_StillMapsToDownloadFailed()
    {
        var handler = CreateHandler(Encoding.UTF8.GetBytes("setup bytes"), includeManifest: true, includeSbom: true);
        using var installer = new GitHubExplicitUpdateInstaller(
            handler, TimeSpan.FromSeconds(5), (_, _) =>
                throw new IOException("拒绝访问（测试注入）", unchecked((int)0x80070005)), (_, _) => Task.FromResult(0));

        var result = await installer.DownloadAndInstallAsync(ReleaseUrl, "1.2.3", CancellationToken.None);

        Assert.Equal(ExplicitUpdateOutcome.DownloadFailed, result.Outcome);
    }

    private static GitHubExplicitUpdateInstaller CreateInstaller(FakeHandler handler) =>
        new(handler, TimeSpan.FromSeconds(5), ValidSignature, (_, _) => Task.FromResult(0));

    private static Task<ExplicitUpdateSignatureVerification> ValidSignature(string path, CancellationToken token) =>
        Task.FromResult(new ExplicitUpdateSignatureVerification(ExplicitUpdateSignatureOutcome.Valid));

    private static FakeHandler CreateHandler(
        byte[] setup,
        bool includeManifest,
        bool includeSbom,
        string? hashOverride = null)
    {
        const string setupName = "GameOptimizer-1.2.3-Setup.exe";
        const string setupUrl = "https://github.com/vdavidyang/GameOptimizer/releases/download/v1.2.3/GameOptimizer-1.2.3-Setup.exe";
        const string sumsUrl = "https://github.com/vdavidyang/GameOptimizer/releases/download/v1.2.3/SHA256SUMS.txt";
        const string sbomName = "GameOptimizer-1.2.3-app-sbom.json";
        const string sbomUrl = "https://github.com/vdavidyang/GameOptimizer/releases/download/v1.2.3/GameOptimizer-1.2.3-app-sbom.json";
        var hash = hashOverride ?? Convert.ToHexString(SHA256.HashData(setup)).ToLowerInvariant();
        var assets = new List<string>();
        if (includeManifest)
        {
            assets.Add($$"""{"name":"{{setupName}}","browser_download_url":"{{setupUrl}}"}""");
            assets.Add($$"""{"name":"SHA256SUMS.txt","browser_download_url":"{{sumsUrl}}"}""");
        }

        if (includeSbom)
        {
            assets.Add($$"""{"name":"{{sbomName}}","browser_download_url":"{{sbomUrl}}"}""");
        }

        var api = $$"""{"assets":[{{string.Join(",", assets)}}]}""";
        return new FakeHandler(request =>
        {
            var uri = request.RequestUri?.ToString() ?? string.Empty;
            if (uri.EndsWith("/releases/tags/v1.2.3", StringComparison.Ordinal))
            {
                return Json(api);
            }

            return uri switch
            {
                setupUrl => Bytes(setup),
                sumsUrl => Bytes(Encoding.UTF8.GetBytes($"{hash}  {setupName}\n")),
                sbomUrl => Bytes(Encoding.UTF8.GetBytes("{}")),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            };
        });
    }

    private static HttpResponseMessage Json(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private sealed class FakeExplicitInstaller : IExplicitUpdateInstaller
    {
        public int Calls { get; private set; }

        public Task<ExplicitUpdateResult> DownloadAndInstallAsync(
            string releaseUrl, string expectedVersion, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ExplicitUpdateResult(ExplicitUpdateOutcome.Installed, "ok"));
        }
    }
}
