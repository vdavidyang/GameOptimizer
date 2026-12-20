namespace GameOptimizer.Core.Updates;

public enum ExplicitUpdateOutcome
{
    Installed,
    NotConfirmed,
    InvalidRelease,
    DownloadFailed,
    HashMismatch,
    SignatureMissing,
    SignatureInvalid,
    ManifestMissing,
    SbomMissing,
    Canceled,
    DiskFull,
    InstallerFailed,
}

public enum ExplicitUpdateSignatureOutcome
{
    Valid,
    Missing,
    Invalid,
}

public sealed record ExplicitUpdateSignatureVerification(
    ExplicitUpdateSignatureOutcome Outcome,
    string? Detail = null);

public sealed record ExplicitUpdateResult(
    ExplicitUpdateOutcome Outcome,
    string Message,
    string? InstalledVersion = null,
    string? Error = null)
{
    public bool Succeeded => Outcome == ExplicitUpdateOutcome.Installed;

    public string OutcomeCode => Outcome switch
    {
        ExplicitUpdateOutcome.Installed => "installed",
        ExplicitUpdateOutcome.NotConfirmed => "not-confirmed",
        ExplicitUpdateOutcome.Canceled => "canceled",
        ExplicitUpdateOutcome.InvalidRelease => "invalid-release",
        ExplicitUpdateOutcome.HashMismatch => "hash-mismatch",
        ExplicitUpdateOutcome.SignatureMissing => "signature-missing",
        ExplicitUpdateOutcome.SignatureInvalid => "signature-invalid",
        ExplicitUpdateOutcome.ManifestMissing => "manifest-missing",
        ExplicitUpdateOutcome.SbomMissing => "sbom-missing",
        ExplicitUpdateOutcome.DiskFull => "disk-full",
        ExplicitUpdateOutcome.InstallerFailed => "installer-failed",
        _ => "download-failed",
    };

    public string ReasonCode => Outcome switch
    {
        ExplicitUpdateOutcome.Installed => "success",
        ExplicitUpdateOutcome.NotConfirmed => "confirmation-required",
        ExplicitUpdateOutcome.InvalidRelease => "release-invalid",
        ExplicitUpdateOutcome.DownloadFailed => "download-failed",
        ExplicitUpdateOutcome.HashMismatch => "asset-hash-mismatch",
        ExplicitUpdateOutcome.SignatureMissing => "signature-missing",
        ExplicitUpdateOutcome.SignatureInvalid => "signature-invalid",
        ExplicitUpdateOutcome.ManifestMissing => "manifest-missing",
        ExplicitUpdateOutcome.SbomMissing => "sbom-missing",
        ExplicitUpdateOutcome.Canceled => "canceled",
        ExplicitUpdateOutcome.DiskFull => "disk-full",
        ExplicitUpdateOutcome.InstallerFailed => "installer-failed",
        _ => "unknown",
    };

    public IReadOnlyDictionary<string, string?> Parameters =>
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["installedVersion"] = InstalledVersion,
            ["error"] = Error,
        };
}

/// <summary>FEAT-47 显式更新安装端口。实现负责临时目录、资产下载、清单 / SBOM / Authenticode 校验和安装器启动。</summary>
public interface IExplicitUpdateInstaller
{
    Task<ExplicitUpdateResult> DownloadAndInstallAsync(
        string releaseUrl,
        string expectedVersion,
        CancellationToken cancellationToken);
}

public sealed class ExplicitUpdateService
{
    private readonly IExplicitUpdateInstaller _installer;

    public ExplicitUpdateService(IExplicitUpdateInstaller installer) => _installer = installer;

    public Task<ExplicitUpdateResult> InstallAsync(
        string? releaseUrl,
        string expectedVersion,
        bool confirmed,
        CancellationToken cancellationToken = default)
    {
        if (!confirmed)
        {
            return Task.FromResult(new ExplicitUpdateResult(
                ExplicitUpdateOutcome.NotConfirmed,
                "更新尚未确认，未下载或替换当前版本"));
        }

        if (!IsTrustedReleaseUrl(releaseUrl))
        {
            return Task.FromResult(new ExplicitUpdateResult(
                ExplicitUpdateOutcome.InvalidRelease,
                "发布地址不是受信任的 GitHub Releases 地址"));
        }

        if (!ReleaseVersion.TryParseTag(expectedVersion, out _))
        {
            return Task.FromResult(new ExplicitUpdateResult(
                ExplicitUpdateOutcome.InvalidRelease,
                "发布版本号无效"));
        }

        return RunAsync(releaseUrl!, expectedVersion, cancellationToken);
    }

    private async Task<ExplicitUpdateResult> RunAsync(string releaseUrl, string expectedVersion, CancellationToken cancellationToken)
    {
        try
        {
            return await _installer.DownloadAndInstallAsync(releaseUrl, expectedVersion, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.Canceled, "更新已取消");
        }
        catch (Exception ex)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.DownloadFailed, "更新流程失败，当前版本未替换", Error: ex.Message);
        }
    }

    public static bool IsTrustedReleaseUrl(string? value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
            && IsRepositoryReleasePath(uri.AbsolutePath);
    }

    private static bool IsRepositoryReleasePath(string path)
    {
        var segments = path.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length == 5
            && string.Equals(segments[0], "vdavidyang", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[1], "GameOptimizer", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[2], "releases", StringComparison.OrdinalIgnoreCase)
            && string.Equals(segments[3], "tag", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(segments[4]);
    }
}
