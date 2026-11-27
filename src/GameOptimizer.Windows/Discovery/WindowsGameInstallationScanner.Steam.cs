using System.Text.RegularExpressions;
using GameOptimizer.Core.Discovery;
using Microsoft.Win32;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// SCAN-02 分域：Steam 库来源（partial <see cref="WindowsGameInstallationScanner"/>）。
/// 根目录候选（HKCU SteamPath → HKLM InstallPath → ProgramFiles(x86) 默认值）+
/// <c>libraryfolders.vdf</c> 其余库，逐库解析 <c>appmanifest_*.acf</c> 的
/// <c>name</c> / <c>installdir</c> 后对 <c>common\&lt;installdir&gt;</c> 做游戏目录扫描；
/// 单份清单损坏或路径字段非法只跳过该条（SCAN-01）。
/// </summary>
public sealed partial class WindowsGameInstallationScanner
{
    private static IEnumerable<GameInstallCandidate> ScanSteamLibraries(CancellationToken cancellationToken)
    {
        var seenRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in GetSteamRootCandidates())
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root) || !seenRoots.Add(root))
            {
                continue;
            }

            foreach (var library in CollectSteamLibraries(root))
            {
                foreach (var candidate in ScanSteamLibrary(library, cancellationToken))
                {
                    yield return candidate;
                }
            }
        }
    }

    /// <summary>Steam 根目录候选：HKCU SteamPath（正斜杠写法）→ HKLM InstallPath → ProgramFiles(x86) 默认值。</summary>
    private static IReadOnlyList<string> GetSteamRootCandidates()
    {
        var roots = new List<string>();
        try
        {
            // SCAN-01：OpenSubKey 的键句柄在读取后立即释放（using），不留未关闭的注册表句柄。
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string steamPath
                && !string.IsNullOrWhiteSpace(steamPath))
            {
                roots.Add(steamPath.Replace('/', '\\'));
            }
        }
        catch (Exception)
        {
            // 注册表不可读继续下一来源。
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"Software\WOW6432Node\Valve\Steam");
            if (key?.GetValue("InstallPath") is string installPath
                && !string.IsNullOrWhiteSpace(installPath))
            {
                roots.Add(installPath);
            }
        }
        catch (Exception)
        {
            // 同上。
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            roots.Add(Path.Combine(programFilesX86, "Steam"));
        }

        return roots;
    }

    /// <summary>一个 Steam 库的候选：该库 <c>steamapps\appmanifest_*.acf</c> 逐个解析出
    /// <c>name</c> / <c>installdir</c>，对 <c>common\&lt;installdir&gt;</c> 做游戏目录扫描（internal：临时目录可直接测试；
    /// SCAN-02：目录遍历响应取消 —— 取消异常原样上抛，不被"跳过该条"吞掉）。</summary>
    internal static IReadOnlyList<GameInstallCandidate> ScanSteamLibrary(string library, CancellationToken cancellationToken = default)
    {
        var steamApps = Path.Combine(library, "steamapps");
        string[] manifests;
        try
        {
            manifests = Directory.Exists(steamApps) ? Directory.GetFiles(steamApps, "appmanifest_*.acf") : [];
        }
        catch (Exception)
        {
            return [];
        }

        var candidates = new List<GameInstallCandidate>();
        foreach (var manifest in manifests)
        {
            string? name;
            string? installDir;
            string gameRoot;
            try
            {
                (name, installDir) = ParseSteamAppManifest(File.ReadAllText(manifest));
                if (string.IsNullOrWhiteSpace(installDir))
                {
                    continue;
                }

                // 非法 installDir 字段（含 NUL 等不可转换值）与解析失败同待遇：只跳过该条清单（SCAN-01）。
                gameRoot = Path.Combine(library, "steamapps", "common", installDir);
                if (!Directory.Exists(gameRoot))
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 单个清单损坏或路径字段非法只影响该清单：跳过继续（取消除外，原样上抛）。
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(name) ? installDir : name.Trim();
            foreach (var (directory, executable) in CollectGameExecutables(gameRoot, cancellationToken))
            {
                candidates.Add(new GameInstallCandidate(
                    displayName, Path.GetFileName(executable), "Steam", directory));
            }
        }

        return candidates;
    }

    /// <summary>Steam 根 + <c>steamapps\libraryfolders.vdf</c> 中登记的其余库（存在才收，保持出现顺序去重）。</summary>
    internal static IReadOnlyList<string> CollectSteamLibraries(string steamRoot)
    {
        var libraries = new List<string> { steamRoot };
        try
        {
            var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
            {
                foreach (var path in ParseSteamLibraryFolders(File.ReadAllText(vdf)))
                {
                    if (Directory.Exists(path) && !libraries.Contains(path, StringComparer.OrdinalIgnoreCase))
                    {
                        libraries.Add(path);
                    }
                }
            }
        }
        catch (Exception)
        {
            // 库列表不可读时根库仍可用。
        }

        return libraries;
    }

    /// <summary>解析 <c>libraryfolders.vdf</c> 的 <c>"path"</c> 条目；<c>\\</c> 转义还原为真实路径。</summary>
    internal static IReadOnlyList<string> ParseSteamLibraryFolders(string? vdfText)
    {
        if (string.IsNullOrEmpty(vdfText))
        {
            return [];
        }

        var paths = new List<string>();
        foreach (Match match in Regex.Matches(vdfText, "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\""))
        {
            paths.Add(UnescapeVdfValue(match.Groups[1].Value));
        }

        return paths;
    }

    /// <summary>解析 <c>appmanifest_*.acf</c> 顶层的 <c>name</c> 与 <c>installdir</c>（首个匹配：
    /// 两字段都在 AppState 顶层且先于嵌套段出现，嵌套段的同名字段不受影响）。</summary>
    internal static (string? Name, string? InstallDir) ParseSteamAppManifest(string? acfText)
    {
        if (string.IsNullOrEmpty(acfText))
        {
            return (null, null);
        }

        var name = Regex.Match(acfText, "\"name\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"");
        var installDir = Regex.Match(acfText, "\"installdir\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"");
        return (
            name.Success ? UnescapeVdfValue(name.Groups[1].Value) : null,
            installDir.Success ? UnescapeVdfValue(installDir.Groups[1].Value) : null);
    }

    /// <summary>VDF 值的 <c>\\</c> 转义还原。</summary>
    internal static string UnescapeVdfValue(string value) => value.Replace("\\\\", "\\");
}
