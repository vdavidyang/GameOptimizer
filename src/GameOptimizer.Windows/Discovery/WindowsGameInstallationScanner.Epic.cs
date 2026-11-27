using System.Text.Json;
using GameOptimizer.Core.Discovery;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// SCAN-02 分域：Epic 清单来源（partial <see cref="WindowsGameInstallationScanner"/>）。
/// <c>%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item</c> 逐个解析
/// <c>DisplayName</c> / <c>InstallLocation</c> / <c>LaunchExecutable</c>，
/// 启动可执行文件相对路径折算 + 存在性检查；单份清单损坏或路径字段非法只跳过该条（SCAN-01）。
/// </summary>
public sealed partial class WindowsGameInstallationScanner
{
    /// <summary>Epic 清单目录：<c>%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item</c>。</summary>
    private static IEnumerable<GameInstallCandidate> ScanEpicManifests(CancellationToken cancellationToken)
    {
        var manifests = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "Epic", "EpicGamesLauncher", "Data", "Manifests");

        string[] files;
        try
        {
            files = Directory.Exists(manifests) ? Directory.GetFiles(manifests, "*.item") : [];
        }
        catch (Exception)
        {
            yield break;
        }

        foreach (var file in files)
        {
            GameInstallCandidate? candidate;
            try
            {
                var (name, installLocation, launchExecutable) = ParseEpicManifest(File.ReadAllText(file));
                if (string.IsNullOrWhiteSpace(launchExecutable))
                {
                    continue;
                }

                // LaunchExecutable 是相对 InstallLocation 的路径（可含子目录，正斜杠写法）；
                // 非法路径字段（含 NUL 等不可转换值）与不可读的解析失败同待遇：只跳过该条清单（SCAN-01）。
                var executable = ResolveEpicExecutable(installLocation, launchExecutable);
                if (executable is null)
                {
                    continue;
                }

                candidate = new GameInstallCandidate(
                    string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(executable) : name.Trim(),
                    EnsureExeSuffix(Path.GetFileName(executable)),
                    "Epic",
                    Path.GetDirectoryName(executable));
            }
            catch (Exception)
            {
                // 单个清单损坏或路径字段非法只影响该清单：跳过继续。
                continue;
            }

            yield return candidate;
        }
    }

    /// <summary>
    /// Epic 清单的启动可执行文件折算（internal：路径字段注入可直接测试）：相对路径转全路径 + 存在性检查。
    /// 路径字段非法（含 NUL 等无法转换的值）或文件不存在返回 null —— 单条清单的非法路径字段不中止来源。
    /// </summary>
    internal static string? ResolveEpicExecutable(string? installLocation, string launchExecutable)
    {
        try
        {
            // Path.Combine / GetFullPath 对含 NUL 等非法字符的输入抛异常，由本方法折算为 null。
            var executable = Path.GetFullPath(Path.Combine(
                installLocation ?? string.Empty, launchExecutable.Replace('/', '\\')));
            return File.Exists(executable) ? executable : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>解析 Epic 清单 JSON 的三个字段（非应用条目不在此过滤：该类条目通常没有可执行文件，
    /// 由文件存在性检查兜住）。</summary>
    internal static (string? Name, string? InstallLocation, string? LaunchExecutable) ParseEpicManifest(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return (
            root.TryGetProperty("DisplayName", out var displayName) ? displayName.GetString() : null,
            root.TryGetProperty("InstallLocation", out var installLocation) ? installLocation.GetString() : null,
            root.TryGetProperty("LaunchExecutable", out var launchExecutable) ? launchExecutable.GetString() : null);
    }

    private static string EnsureExeSuffix(string process) =>
        process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process : $"{process}.exe";
}
