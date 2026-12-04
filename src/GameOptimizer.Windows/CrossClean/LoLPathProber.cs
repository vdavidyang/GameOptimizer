using System.Text.Json;
using System.Text.RegularExpressions;
using GameOptimizer.Core.CrossClean;
using Microsoft.Win32;

namespace GameOptimizer.Windows.CrossClean;

/// <summary>
/// 英雄联盟安装路径探测（多源，顺序沿用旧版实现的探测顺序）：
/// 本地固定盘 WeGame 目录 → Riot 默认路径 → WeGame 注册表 → WeGame config.json →
/// WeGameApp 注册表 → 系统卸载项。候选逐一经 <see cref="ResolveCrossFolderRoot"/> 验证，返回首个命中。
/// 探测失败不抛异常（记录失败继续下一个数据源），沿用旧版实现。
/// </summary>
/// <remarks>
/// 候选解析与排序提取为 <c>internal</c> 纯函数（评审 TEST-01），由 LoLPathProberTests
/// 在不访问真实注册表 / 安装状态的前提下锁定行为；各探测源的系统读取保持原样。
/// </remarks>
public sealed class LoLPathProber : ILoLPathProber
{
    private static readonly Regex WeGameAppsPathRegex = new(
        @"[A-Za-z]:\\(?:[^\\/:*?""<>|]+\\)*WeGameApps(?=$|\\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public string? FindInstallPathWithCross()
    {
        foreach (var candidate in CollectCandidates())
        {
            if (ResolveCrossFolderRoot(candidate) is { } resolved)
            {
                return resolved;
            }
        }

        return null;
    }

    public string? ResolveCrossFolderRoot(string? candidatePath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || !Directory.Exists(candidatePath))
        {
            return null;
        }

        if (Directory.Exists(Path.Combine(candidatePath, "Cross")))
        {
            return candidatePath;
        }

        var child = Path.Combine(candidatePath, "英雄联盟");
        if (Directory.Exists(Path.Combine(child, "Cross")))
        {
            return child;
        }

        return null;
    }

    /// <summary>
    /// 按固定顺序求值六个探测源（实参按书写顺序求值，各源返回已物化列表，故探测副作用顺序与原实现一致），
    /// 再以形参名绑定交给合并器——优先级由形参决定，实参位置调换已不可能，
    /// 而"哪个探测源接哪个形参"因同名可逐行核对。
    /// </summary>
    private static IEnumerable<string> CollectCandidates() =>
        MergeCandidatesByPriority(
            weGameDriveCandidates: ProbeFixedDriveWeGameLibraries(),
            riotDefaultCandidates: ProbeRiotDefaultInstallPaths(),
            weGameRegistryCandidates: ProbeWeGameRegistryLibraries(),
            weGameConfigCandidates: ProbeWeGameConfigLibraries(),
            weGameAppRegistryCandidates: ProbeWeGameAppRegistryInstallPaths(),
            uninstallRegistryCandidates: ProbeUninstallRegistryInstallLocations());

    /// <summary>探测源①：本地固定盘（排除网络盘 / 光驱）下的 <c>\WeGameApps\英雄联盟</c> 两级候选。</summary>
    private static IReadOnlyList<string> ProbeFixedDriveWeGameLibraries()
    {
        var candidates = new List<string>();
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                var root = drive.Name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                candidates.AddRange(ExpandWeGameLibraryCandidates(Path.Combine(root, "WeGameApps")));
            }
        }
        catch (Exception)
        {
            // 枚举磁盘失败继续后续数据源。
        }

        return candidates;
    }

    /// <summary>探测源②：Riot 官方默认安装路径（固定路径 + ProgramFiles / ProgramFilesX86 推导）。</summary>
    private static IReadOnlyList<string> ProbeRiotDefaultInstallPaths()
    {
        var candidates = new List<string> { @"C:\Riot Games\League of Legends" };
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            candidates.Add(Path.Combine(programFiles, "Riot Games", "League of Legends"));
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            candidates.Add(Path.Combine(programFilesX86, "Riot Games", "League of Legends"));
        }

        return candidates;
    }

    /// <summary>探测源③：WeGame 本体安装路径（注册表 InstallPath/Path → 推导游戏库 WeGameApps 目录）。</summary>
    private static IReadOnlyList<string> ProbeWeGameRegistryLibraries()
    {
        var candidates = new List<string>();
        foreach (var root in new[]
                 {
                     (Registry.CurrentUser, @"Software\Tencent\WeGame"),
                     (Registry.LocalMachine, @"Software\Tencent\WeGame"),
                     (Registry.LocalMachine, @"Software\WOW6432Node\Tencent\WeGame"),
                 })
        {
            try
            {
                using var key = root.Item1.OpenSubKey(root.Item2);
                var installPath = (key?.GetValue("InstallPath") ?? key?.GetValue("Path")) as string;
                if (!string.IsNullOrEmpty(installPath) && Directory.Exists(installPath))
                {
                    candidates.AddRange(ExpandWeGameLibraryCandidates(Path.Combine(installPath, "WeGameApps")));
                }
            }
            catch (Exception)
            {
                // 读取失败继续。
            }
        }

        return candidates;
    }

    /// <summary>探测源④：WeGame 配置文件中的自定义游戏库目录。</summary>
    private static IReadOnlyList<string> ProbeWeGameConfigLibraries()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return ReadWeGameConfigCandidates(
            Path.Combine(localAppData, "Tencent", "WeGame", "config", "config.json"));
    }

    /// <summary>探测源⑤：WeGameApp 注册表（精确匹配安装路径类属性名，避免误命中 UninstallString/DisplayIcon）。</summary>
    private static IReadOnlyList<string> ProbeWeGameAppRegistryInstallPaths()
    {
        var candidates = new List<string>();
        foreach (var root in new[]
                 {
                     (Registry.CurrentUser, @"Software\Tencent\WeGameApp"),
                     (Registry.CurrentUser, @"Software\Tencent\WeGame"),
                     (Registry.LocalMachine, @"Software\Tencent\WeGameApp"),
                     (Registry.LocalMachine, @"Software\WOW6432Node\Tencent\WeGameApp"),
                 })
        {
            try
            {
                using var key = root.Item1.OpenSubKey(root.Item2);
                if (key is null)
                {
                    continue;
                }

                foreach (var valueName in key.GetValueNames())
                {
                    if (!IsLoLInstallValueName(valueName)
                        || key.GetValue(valueName) is not string value
                        || !Directory.Exists(value))
                    {
                        continue;
                    }

                    candidates.Add(value);
                }
            }
            catch (Exception)
            {
                // 读取失败继续。
            }
        }

        return candidates;
    }

    /// <summary>探测源⑥："卸载"注册表项中 League of Legends / 英雄联盟 的 InstallLocation。</summary>
    private static IReadOnlyList<string> ProbeUninstallRegistryInstallLocations()
    {
        var candidates = new List<string>();
        foreach (var uninstallRoot in new[]
                 {
                     (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                 })
        {
            try
            {
                using var rootKey = uninstallRoot.Item1.OpenSubKey(uninstallRoot.Item2);
                if (rootKey is null)
                {
                    continue;
                }

                foreach (var subKeyName in rootKey.GetSubKeyNames())
                {
                    using var subKey = rootKey.OpenSubKey(subKeyName);
                    var displayName = subKey?.GetValue("DisplayName") as string;
                    if (!IsLoLDisplayName(displayName))
                    {
                        continue;
                    }

                    if (subKey?.GetValue("InstallLocation") is string installLocation
                        && Directory.Exists(installLocation))
                    {
                        candidates.Add(installLocation);
                    }
                }
            }
            catch (Exception)
            {
                // 读取失败继续。
            }
        }

        return candidates;
    }

    /// <summary>WeGame 游戏库目录的两级候选：<c>库\英雄联盟</c> 优先于 <c>库\英雄联盟\英雄联盟</c>（父目录先于子目录）。</summary>
    internal static IReadOnlyList<string> ExpandWeGameLibraryCandidates(string weGameAppsDirectory)
    {
        var library = Path.Combine(weGameAppsDirectory, "英雄联盟");
        return [library, Path.Combine(library, "英雄联盟")];
    }

    /// <summary>
    /// 从合法 WeGame config.json 的字符串值解析自定义游戏库 WeGameApps 目录（保持出现顺序）。
    /// 先由 JSON 解码反斜杠，再在字符串值中提取盘符路径；不把原始 JSON 文本当作路径解析。
    /// </summary>
    internal static IReadOnlyList<string> ParseWeGameConfigLibraries(string? configText)
    {
        if (string.IsNullOrEmpty(configText))
        {
            return [];
        }

        var roots = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(configText, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            CollectWeGameRoots(document.RootElement, roots);
        }
        catch (JsonException)
        {
            // 配置不是合法 JSON：该数据源不参与候选发现。
        }

        return roots;
    }

    private static void CollectWeGameRoots(JsonElement element, List<string> roots)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                foreach (Match match in WeGameAppsPathRegex.Matches(element.GetString() ?? string.Empty))
                {
                    roots.Add(match.Value);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    CollectWeGameRoots(property.Value, roots);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectWeGameRoots(item, roots);
                }

                break;
        }
    }

    /// <summary>读取 WeGame config.json 并展开库候选；文件缺失 / 不可读 / 解析失败返回空（不抛异常）。</summary>
    internal static IReadOnlyList<string> ReadWeGameConfigCandidates(string configFilePath)
    {
        try
        {
            if (!File.Exists(configFilePath))
            {
                return [];
            }

            var candidates = new List<string>();
            foreach (var root in ParseWeGameConfigLibraries(File.ReadAllText(configFilePath)))
            {
                candidates.AddRange(ExpandWeGameLibraryCandidates(root));
            }

            return candidates;
        }
        catch (Exception)
        {
            // 读取 / 解析失败继续。
            return [];
        }
    }

    /// <summary>WeGameApp 注册表值名筛选：仅 InstallLocation 或名称含 League / 英雄联盟 / 安装路径 的值视为安装路径。</summary>
    internal static bool IsLoLInstallValueName(string valueName) =>
        valueName == "InstallLocation" || Regex.IsMatch(valueName, @"League|英雄联盟|安装路径");

    /// <summary>卸载项 DisplayName 筛选：仅接受含 League of Legends / 英雄联盟 的显示名。</summary>
    internal static bool IsLoLDisplayName(string? displayName) =>
        displayName is not null && Regex.IsMatch(displayName, @"League of Legends|英雄联盟");

    /// <summary>
    /// 按探测源优先级合并候选（固定盘 WeGame → Riot 默认 → WeGame 注册表 → config.json →
    /// WeGameApp 注册表 → 卸载项），跳过空白项，按大小写不敏感去重并保留首次出现顺序（与 PS Select-Object -Unique 一致）。
    /// </summary>
    internal static IEnumerable<string> MergeCandidatesByPriority(
        IEnumerable<string?> weGameDriveCandidates,
        IEnumerable<string?> riotDefaultCandidates,
        IEnumerable<string?> weGameRegistryCandidates,
        IEnumerable<string?> weGameConfigCandidates,
        IEnumerable<string?> weGameAppRegistryCandidates,
        IEnumerable<string?> uninstallRegistryCandidates)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in weGameDriveCandidates
                     .Concat(riotDefaultCandidates)
                     .Concat(weGameRegistryCandidates)
                     .Concat(weGameConfigCandidates)
                     .Concat(weGameAppRegistryCandidates)
                     .Concat(uninstallRegistryCandidates))
        {
            if (!string.IsNullOrWhiteSpace(candidate) && seen.Add(candidate))
            {
                yield return candidate;
            }
        }
    }
}
