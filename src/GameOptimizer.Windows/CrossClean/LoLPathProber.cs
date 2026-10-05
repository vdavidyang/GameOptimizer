using System.Text.RegularExpressions;
using GameOptimizer.Core.CrossClean;
using Microsoft.Win32;

namespace GameOptimizer.Windows.CrossClean;

/// <summary>
/// 英雄联盟安装路径探测（多源，顺序与 PS 版 Find-LoLPath 一致）：
/// 本地固定盘 WeGame 目录 → Riot 默认路径 → WeGame 注册表 → WeGame config.json →
/// WeGameApp 注册表 → 系统卸载项。候选逐一经 <see cref="ResolveCrossFolderRoot"/> 验证，返回首个命中。
/// 探测失败不抛异常（记录失败继续下一个数据源），与 PS 版一致。
/// </summary>
public sealed class LoLPathProber : ILoLPathProber
{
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

    private static IEnumerable<string> CollectCandidates()
    {
        var candidates = new List<string>();

        // 常见驱动器下的 WeGame 安装目录（仅本地固定磁盘，排除网络盘/光驱）。
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                var root = drive.Name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                candidates.Add(Path.Combine(root, "WeGameApps", "英雄联盟"));
                candidates.Add(Path.Combine(root, "WeGameApps", "英雄联盟", "英雄联盟"));
            }
        }
        catch (Exception)
        {
            // 枚举磁盘失败继续后续数据源。
        }

        // Riot 官方默认路径。
        candidates.Add(@"C:\Riot Games\League of Legends");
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

        // WeGame 本体安装路径（注册表 InstallPath/Path → 推导游戏库 WeGameApps 目录）。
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
                    candidates.Add(Path.Combine(installPath, "WeGameApps", "英雄联盟"));
                    candidates.Add(Path.Combine(installPath, "WeGameApps", "英雄联盟", "英雄联盟"));
                }
            }
            catch (Exception)
            {
                // 读取失败继续。
            }
        }

        // WeGame 配置文件中的自定义游戏库目录。
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var config = Path.Combine(localAppData, "Tencent", "WeGame", "config", "config.json");
            if (File.Exists(config))
            {
                var raw = File.ReadAllText(config);
                foreach (Match match in Regex.Matches(raw, @"[A-Za-z]:\\(?:[^""\\]+\\)*WeGameApps"))
                {
                    candidates.Add(Path.Combine(match.Value, "英雄联盟"));
                    candidates.Add(Path.Combine(match.Value, "英雄联盟", "英雄联盟"));
                }
            }
        }
        catch (Exception)
        {
            // 解析失败继续。
        }

        // WeGameApp 注册表（精确匹配安装路径类属性名，避免误命中 UninstallString/DisplayIcon）。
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
                    var looksLikeInstallPath = valueName == "InstallLocation"
                        || Regex.IsMatch(valueName, @"League|英雄联盟|安装路径");
                    if (!looksLikeInstallPath || key.GetValue(valueName) is not string value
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

        // "卸载"注册表项中 League of Legends / 英雄联盟 的 InstallLocation。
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
                    if (displayName is null
                        || !Regex.IsMatch(displayName, @"League of Legends|英雄联盟"))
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

        // 去重（顺序无关大小写，与 PS Select-Object -Unique 一致），保留首次出现顺序。
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate) && seen.Add(candidate))
            {
                yield return candidate;
            }
        }
    }
}
