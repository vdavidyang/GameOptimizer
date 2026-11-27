using GameOptimizer.Core.Discovery;
using Microsoft.Win32;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// SCAN-02 分域：WeGame / Riot 目录约定来源（partial <see cref="WindowsGameInstallationScanner"/>）。
/// 启动器根目录收集（固定盘根 / 显式候选 / 注册表 InstallPath 子目录）后，根下一级子目录即游戏根
/// （WeGame 的 <c>rail_apps</c> 库布局向下展开一级），对每个游戏根做统一目录扫描。
/// </summary>
public sealed partial class WindowsGameInstallationScanner
{
    private static IEnumerable<GameInstallCandidate> ScanWeGameLibraries(CancellationToken cancellationToken) =>
        ScanLauncherGameRoots(CollectLauncherRoots(
            fixedDriveRootName: "WeGameApps",
            registryProbes:
            [
                (Registry.LocalMachine, @"Software\WOW6432Node\Tencent\WeGame", "InstallPath"),
                (Registry.LocalMachine, @"Software\Tencent\WeGame", "InstallPath"),
            ],
            registryChild: "WeGameApps"),
            source: "WeGame",
            cancellationToken);

    private static IEnumerable<GameInstallCandidate> ScanRiotGames(CancellationToken cancellationToken)
    {
        var extraRoots = new List<string> { @"C:\Riot Games" };
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            extraRoots.Add(Path.Combine(programFiles, "Riot Games"));
        }

        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            extraRoots.Add(Path.Combine(programFilesX86, "Riot Games"));
        }

        return ScanLauncherGameRoots(CollectLauncherRoots(extraRoots: extraRoots), source: "Riot", cancellationToken);
    }

    /// <summary>
    /// 启动器根目录收集：固定盘根目录（WeGameApps）、显式候选（Riot Games 的默认路径）、
    /// 注册表 InstallPath 的子目录（WeGame）。只保留真实存在的目录，按出现顺序去重。
    /// </summary>
    private static IReadOnlyList<string> CollectLauncherRoots(
        string? fixedDriveRootName = null,
        IEnumerable<string>? extraRoots = null,
        (RegistryKey Key, string SubKey, string ValueName)[]? registryProbes = null,
        string? registryChild = null)
    {
        var candidates = new List<string>();
        if (extraRoots is not null)
        {
            candidates.AddRange(extraRoots);
        }

        if (fixedDriveRootName is not null)
        {
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                    {
                        continue;
                    }

                    var driveRoot = drive.Name.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    candidates.Add(Path.Combine(driveRoot, fixedDriveRootName));
                }
            }
            catch (Exception)
            {
                // 磁盘枚举失败继续其他来源。
            }
        }

        if (registryProbes is not null && registryChild is not null)
        {
            foreach (var (key, subKey, valueName) in registryProbes)
            {
                try
                {
                    // SCAN-01：读取后立即释放键句柄（与卸载注册表扫描的既有写法一致）。
                    using var opened = key.OpenSubKey(subKey);
                    if (opened?.GetValue(valueName) is string installPath
                        && !string.IsNullOrWhiteSpace(installPath))
                    {
                        candidates.Add(Path.Combine(installPath, registryChild));
                    }
                }
                catch (Exception)
                {
                    // 注册表不可读继续。
                }
            }
        }

        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in candidates)
        {
            if (Directory.Exists(candidate) && seen.Add(candidate))
            {
                roots.Add(candidate);
            }
        }

        return roots;
    }

    /// <summary>启动器根下的一级子目录即游戏根；对每个游戏根做统一目录扫描（SCAN-02：目录遍历响应取消）。</summary>
    private static IEnumerable<GameInstallCandidate> ScanLauncherGameRoots(
        IReadOnlyList<string> launcherRoots, string source, CancellationToken cancellationToken)
    {
        foreach (var gameRoot in CollectGameRootDirectories(launcherRoots))
        {
            foreach (var (directory, executable) in CollectGameExecutables(gameRoot, cancellationToken))
            {
                yield return new GameInstallCandidate(
                    Path.GetFileName(gameRoot.TrimEnd(Path.DirectorySeparatorChar)),
                    Path.GetFileName(executable), source, directory);
            }
        }
    }

    /// <summary>WeGame 的 rail 库布局目录名：其一级子目录（每款游戏一个 <c>游戏名(平台ID)</c> 目录）才是游戏根。</summary>
    internal const string RailAppsDirectoryName = "rail_apps";

    /// <summary>
    /// 启动器根下存在的游戏根，按出现顺序去重；根 / 枚举失败返回空。
    /// 名字命中噪音筛（如 WeGame 的 <c>common_apps</c> 共享运行库目录）的子目录不是游戏根，跳过；
    /// WeGame 的 <c>rail_apps</c> 库布局向下展开一级（每个 <c>游戏名(平台ID)</c> 子目录是一个游戏根，
    /// 否则多款游戏共享同一个候选上限、显示名也只显示 rail_apps）。
    /// </summary>
    internal static IReadOnlyList<string> CollectGameRootDirectories(IEnumerable<string> launcherRoots)
    {
        var gameRoots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var launcherRoot in launcherRoots)
        {
            string[] children;
            try
            {
                children = Directory.Exists(launcherRoot) ? Directory.GetDirectories(launcherRoot) : [];
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var child in children)
            {
                var childName = Path.GetFileName(child.TrimEnd(Path.DirectorySeparatorChar));
                if (IsNoiseExecutable(childName))
                {
                    continue;
                }

                if (string.Equals(childName, RailAppsDirectoryName, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var railGameRoot in CollectGameRootDirectories([child]))
                    {
                        if (seen.Add(railGameRoot))
                        {
                            gameRoots.Add(railGameRoot);
                        }
                    }

                    continue;
                }

                if (seen.Add(child))
                {
                    gameRoots.Add(child);
                }
            }
        }

        return gameRoots;
    }
}
