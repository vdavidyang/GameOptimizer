using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using GameOptimizer.Core.Updates;

namespace GameOptimizer.Windows.Updates;

/// <summary>
/// FEAT-47 显式更新适配器。每次用户点击只查询一个 tag API、下载受信任 Release 的 Setup / 清单 / SBOM，
/// 先完成 SHA-256 和 Authenticode 校验，再以现有 Setup.exe 静默入口安装。所有文件先落在唯一临时目录，
/// 安装器退出非零或校验失败时不触碰当前版本。
/// </summary>
public sealed class GitHubExplicitUpdateInstaller : IExplicitUpdateInstaller, IDisposable
{
    private const string ApiPrefix = "https://api.github.com/repos/vdavidyang/GameOptimizer/releases/tags/";
    private const string UserAgent = "GameOptimizer-ExplicitUpdater";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);
    private readonly HttpClient _client;
    private readonly TimeSpan _timeout;
    private readonly Func<string, CancellationToken, Task<ExplicitUpdateSignatureVerification>> _authenticodeVerifier;
    private readonly Func<string, CancellationToken, Task<int>> _installerRunner;

    public GitHubExplicitUpdateInstaller()
        : this(new HttpClientHandler { UseProxy = true }, DefaultTimeout, VerifyAuthenticodeAsync, RunInstallerAsync)
    {
    }

    internal GitHubExplicitUpdateInstaller(
        HttpMessageHandler handler,
        TimeSpan timeout,
        Func<string, CancellationToken, Task<ExplicitUpdateSignatureVerification>> authenticodeVerifier,
        Func<string, CancellationToken, Task<int>> installerRunner)
    {
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
        _timeout = timeout;
        _authenticodeVerifier = authenticodeVerifier;
        _installerRunner = installerRunner;
    }

    public async Task<ExplicitUpdateResult> DownloadAndInstallAsync(
        string releaseUrl,
        string expectedVersion,
        CancellationToken cancellationToken)
    {
        if (!ExplicitUpdateService.IsTrustedReleaseUrl(releaseUrl))
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.InvalidRelease, "发布地址或版本号无效");
        }

        if (!ReleaseVersion.TryParseTag(expectedVersion, out var version))
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.InvalidRelease, "发布地址或版本号无效");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.Canceled, "更新已取消，当前版本未替换");
        }

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_timeout);
        var tag = $"v{version}";
        try
        {
            var metadata = await ReadReleaseMetadataAsync(tag, deadline.Token).ConfigureAwait(false);
            if (metadata is null)
            {
                return new ExplicitUpdateResult(ExplicitUpdateOutcome.DownloadFailed, "无法读取发布资产，当前版本未替换");
            }

            var setupName = $"GameOptimizer-{version}-Setup.exe";
            var setup = metadata.FirstOrDefault(asset => string.Equals(asset.Name, setupName, StringComparison.Ordinal));
            var sums = metadata.FirstOrDefault(asset => string.Equals(asset.Name, "SHA256SUMS.txt", StringComparison.Ordinal));
            var sbomAssets = metadata.Where(asset => asset.Name.EndsWith("-sbom.json", StringComparison.OrdinalIgnoreCase)).ToList();
            if (setup is null || sums is null)
            {
                return new ExplicitUpdateResult(ExplicitUpdateOutcome.ManifestMissing, "发布缺少安装包或 SHA256SUMS.txt，当前版本未替换");
            }

            if (sbomAssets.Count == 0)
            {
                return new ExplicitUpdateResult(ExplicitUpdateOutcome.SbomMissing, "发布缺少 SBOM，当前版本未替换");
            }

            var tempDirectory = Path.Combine(Path.GetTempPath(), "GameOptimizer-Update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDirectory);
            try
            {
                var setupPath = Path.Combine(tempDirectory, setup.Name);
                var sumsPath = Path.Combine(tempDirectory, sums.Name);
                await DownloadAsync(setup.DownloadUrl, setupPath, deadline.Token).ConfigureAwait(false);
                await DownloadAsync(sums.DownloadUrl, sumsPath, deadline.Token).ConfigureAwait(false);
                foreach (var sbom in sbomAssets)
                {
                    await DownloadAsync(sbom.DownloadUrl, Path.Combine(tempDirectory, sbom.Name), deadline.Token).ConfigureAwait(false);
                }

                var expectedHash = ReadExpectedHash(await File.ReadAllTextAsync(sumsPath, deadline.Token), setup.Name);
                if (expectedHash is null)
                {
                    return new ExplicitUpdateResult(ExplicitUpdateOutcome.HashMismatch, "SHA256SUMS.txt 没有安装包记录，当前版本未替换");
                }

                await using var setupStream = new FileStream(setupPath, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
                var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(setupStream, deadline.Token));
                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    return new ExplicitUpdateResult(ExplicitUpdateOutcome.HashMismatch, "安装包 SHA-256 校验不符，当前版本未替换");
                }

                var signature = await _authenticodeVerifier(setupPath, deadline.Token).ConfigureAwait(false);
                if (signature.Outcome == ExplicitUpdateSignatureOutcome.Missing)
                {
                    return new ExplicitUpdateResult(ExplicitUpdateOutcome.SignatureMissing, "安装包缺少 Authenticode 签名，当前版本未替换", Error: signature.Detail);
                }

                if (signature.Outcome != ExplicitUpdateSignatureOutcome.Valid)
                {
                    return new ExplicitUpdateResult(ExplicitUpdateOutcome.SignatureInvalid, "安装包 Authenticode 签名无效，当前版本未替换", Error: signature.Detail);
                }

                var exitCode = await _installerRunner(setupPath, deadline.Token).ConfigureAwait(false);
                return exitCode == 0
                    ? new ExplicitUpdateResult(ExplicitUpdateOutcome.Installed, "安装器已成功完成更新", version.ToString())
                    : new ExplicitUpdateResult(ExplicitUpdateOutcome.InstallerFailed, $"安装器退出码为 {exitCode}，当前版本未替换");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return new ExplicitUpdateResult(ExplicitUpdateOutcome.Canceled, "更新已取消，当前版本未替换");
            }
            catch (IOException ex) when (IsDiskFull(ex))
            {
                return new ExplicitUpdateResult(ExplicitUpdateOutcome.DiskFull, "磁盘空间不足，当前版本未替换", Error: ex.Message);
            }
            catch (IOException ex)
            {
                return new ExplicitUpdateResult(ExplicitUpdateOutcome.DownloadFailed, "下载或写入更新文件失败，当前版本未替换", Error: ex.Message);
            }
            finally
            {
                TryDeleteDirectory(tempDirectory);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.Canceled, "更新已取消，当前版本未替换");
        }
        catch (OperationCanceledException)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.DownloadFailed, "更新请求超时，当前版本未替换");
        }
        catch (HttpRequestException ex)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.DownloadFailed, "无法下载更新，当前版本未替换", Error: ex.Message);
        }
        catch (JsonException ex)
        {
            return new ExplicitUpdateResult(ExplicitUpdateOutcome.DownloadFailed, "发布元数据格式无效，当前版本未替换", Error: ex.Message);
        }
    }

    public void Dispose() => _client.Dispose();

    private async Task<IReadOnlyList<Asset>?> ReadReleaseMetadataAsync(string tag, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiPrefix + Uri.EscapeDataString(tag));
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        if (!document.RootElement.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<Asset>();
        foreach (var item in assets.EnumerateArray())
        {
            var name = ReadString(item, "name");
            var url = ReadString(item, "browser_download_url");
            if (!string.IsNullOrWhiteSpace(name) && IsTrustedDownloadUrl(url))
            {
                result.Add(new Asset(name!, url!));
            }
        }

        return result;
    }

    private async Task DownloadAsync(string url, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(UserAgent);
        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough);
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string? ReadExpectedHash(string text, string fileName)
    {
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && string.Equals(parts[^1], fileName, StringComparison.Ordinal))
            {
                return parts[0];
            }
        }

        return null;
    }

    private static bool IsTrustedDownloadUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)
        && uri.AbsolutePath.Contains("/releases/download/", StringComparison.OrdinalIgnoreCase);

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // Win32：ERROR_HANDLE_DISK_FULL = 39 (0x27)，ERROR_DISK_FULL = 112 (0x70)；
    // .NET IO 异常 HResult 通常为 HRESULT_FROM_WIN32 → 0x80070027 / 0x80070070。
    private const int ErrorHandleDiskFull = 0x27;
    private const int ErrorDiskFull = 0x70;
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);
    private const int HResultDiskFull = unchecked((int)0x80070070);

    /// <summary>磁盘空间不足判定（测试接缝）：识别标准 HRESULT、Win32 NativeErrorCode 以及嵌套 InnerException（防环上限 16 层）。</summary>
    internal static bool IsDiskFull(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var current = (Exception?)exception;
        for (var depth = 0; current is not null && depth < 16; depth++, current = current.InnerException)
        {
            if (current is Win32Exception win32
                && (win32.NativeErrorCode == ErrorDiskFull || win32.NativeErrorCode == ErrorHandleDiskFull))
            {
                return true;
            }

            if (current.HResult is HResultDiskFull or HResultHandleDiskFull
                || (current is IOException && (current.HResult == ErrorDiskFull || current.HResult == ErrorHandleDiskFull)))
            {
                return true;
            }
        }

        return false;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // The unique directory is never used as an installed path. Cleanup failure is left to the OS temp cleanup.
        }
    }

    private static async Task<ExplicitUpdateSignatureVerification> VerifyAuthenticodeAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var escaped = path.Replace("'", "''", StringComparison.Ordinal);
        var start = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            Arguments = $"-NoLogo -NoProfile -NonInteractive -Command \"$s = Get-AuthenticodeSignature -LiteralPath '{escaped}'; if ($null -eq $s.SignerCertificate -or $s.Status -eq 'NotSigned') {{ exit 2 }}; if ($s.Status -eq 'Valid' -and $null -ne $s.TimeStamperCertificate) {{ exit 0 }}; exit 1\"",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var process = Process.Start(start);
        if (process is null)
        {
            return new ExplicitUpdateSignatureVerification(ExplicitUpdateSignatureOutcome.Invalid, "无法启动签名验证器");
        }

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        }
        catch
        {
            TryKillProcessTree(process);
            throw;
        }

        return process.ExitCode switch
        {
            0 => new ExplicitUpdateSignatureVerification(ExplicitUpdateSignatureOutcome.Valid),
            2 => new ExplicitUpdateSignatureVerification(ExplicitUpdateSignatureOutcome.Missing, stderr.Result),
            _ => new ExplicitUpdateSignatureVerification(ExplicitUpdateSignatureOutcome.Invalid, stderr.Result),
        };
    }

    private static async Task<int> RunInstallerAsync(string setupPath, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = setupPath,
            Arguments = "/S",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("无法启动安装器");
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch
        {
            TryKillProcessTree(process);
            throw;
        }
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Cancellation / timeout already prevents installation success.
        }
    }

    private sealed record Asset(string Name, string DownloadUrl);
}
