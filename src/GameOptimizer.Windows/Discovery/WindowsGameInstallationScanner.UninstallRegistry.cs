using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Settings;
using Microsoft.Win32;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// SCAN-02 分域：卸载注册表来源与 Battle.net / GOG 厂商标记来源（partial
/// <see cref="WindowsGameInstallationScanner"/>）。三个卸载注册表视图（64 位视图 + WOW6432Node 两个
/// Uninstall 根）统一枚举（MAINT-12），预设名门与厂商标记门消费同一枚举、各自保留谓词；
/// 视图不可读 / 单条读取失败只跳过（SCAN-01，不抛来源级异常）。
/// </summary>
public sealed partial class WindowsGameInstallationScanner
{
    /// <summary>卸载注册表候选：InstallLocation 目录扫描 / DisplayIcon 提取的可执行文件，
    /// 两者都只收进程名命中内置预设库的条目（卸载注册表本身无法判定"是否游戏"）。</summary>
    private static IEnumerable<GameInstallCandidate> ScanUninstallRegistry(CancellationToken cancellationToken)
    {
        var presetBaseNames = GamePresetCatalog.Games
            .Select(game => GetExeBaseName(game.Process))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in EnumerateUninstallEntries())
        {
            foreach (var candidate in ProbeUninstallEntry(
                entry.DisplayName, entry.InstallLocation, entry.DisplayIcon, presetBaseNames))
            {
                yield return candidate;
            }
        }
    }

    /// <summary>卸载注册表条目的呈现四值（共享枚举器的产出记录；MAINT-12 收敛两来源的克隆枚举）。</summary>
    private sealed record UninstallEntryValues(
        string? DisplayName, string? InstallLocation, string? DisplayIcon, string? Publisher);

    /// <summary>
    /// 三个卸载注册表视图（64 位视图 + WOW6432Node 两个 Uninstall 根）的统一条目枚举（MAINT-12）：
    /// 预设名来源与厂商标记来源（FEAT-23）消费同一枚举、各自保留门禁谓词（预设名单门 /
    /// Publisher 标记门），视图列表 / 值读取 / 失败隔离只在本文维护。视图不可读 / 单条读取
    /// 失败只跳过（SCAN-01 与既有卸载来源同口径，不抛来源级异常）。
    /// </summary>
    private static IEnumerable<UninstallEntryValues> EnumerateUninstallEntries()
    {
        foreach (var (rootKey, subKeyPath) in new[]
                 {
                     (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                 })
        {
            RegistryKey? uninstallRoot;
            try
            {
                uninstallRoot = rootKey.OpenSubKey(subKeyPath);
            }
            catch (Exception)
            {
                continue;
            }

            if (uninstallRoot is null)
            {
                continue;
            }

            using (uninstallRoot)
            {
                string[] entryNames;
                try
                {
                    entryNames = uninstallRoot.GetSubKeyNames();
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var entryName in entryNames)
                {
                    string? displayName;
                    string? installLocation;
                    string? displayIcon;
                    string? publisher;
                    try
                    {
                        using var entry = uninstallRoot.OpenSubKey(entryName);
                        if (entry is null)
                        {
                            continue;
                        }

                        displayName = entry.GetValue("DisplayName") as string;
                        installLocation = entry.GetValue("InstallLocation") as string;
                        displayIcon = entry.GetValue("DisplayIcon") as string;
                        publisher = entry.GetValue("Publisher") as string;
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    yield return new UninstallEntryValues(displayName, installLocation, displayIcon, publisher);
                }
            }
        }
    }

    /// <summary>单个卸载项的候选折算（internal：临时目录 + 预设名单可直接测试）。</summary>
    internal static IEnumerable<GameInstallCandidate> ProbeUninstallEntry(
        string? displayName,
        string? installLocation,
        string? displayIcon,
        IReadOnlySet<string> presetBaseNames)
    {
        if (Directory.Exists(installLocation))
        {
            foreach (var (directory, executable) in CollectGameExecutables(installLocation))
            {
                if (presetBaseNames.Contains(GetExeBaseName(Path.GetFileName(executable))))
                {
                    yield return new GameInstallCandidate(
                        string.IsNullOrWhiteSpace(displayName)
                            ? Path.GetFileName(installLocation.TrimEnd(Path.DirectorySeparatorChar))
                            : displayName.Trim(),
                        Path.GetFileName(executable), "卸载注册表", directory);
                }
            }

            yield break;
        }

        var iconExecutable = ExtractDisplayIconExecutable(displayIcon);
        if (iconExecutable is not null
            && File.Exists(iconExecutable)
            && presetBaseNames.Contains(GetExeBaseName(Path.GetFileName(iconExecutable))))
        {
            yield return new GameInstallCandidate(
                string.IsNullOrWhiteSpace(displayName)
                    ? Path.GetFileNameWithoutExtension(iconExecutable)
                    : displayName.Trim(),
                Path.GetFileName(iconExecutable), "卸载注册表", Path.GetDirectoryName(iconExecutable));
        }
    }

    // ---- Battle.net / GOG：厂商标记卸载项（FEAT-23） ----

    /// <summary>Blizzard 游戏卸载项的厂商名（Publisher）。</summary>
    internal const string BattleNetPublisher = "Blizzard Entertainment";

    /// <summary>GOG 游戏卸载项的厂商名（Publisher；Galaxy 与离线安装包同口径）。</summary>
    internal const string GogPublisher = "GOG.com";

    /// <summary>
    /// Battle.net 来源（FEAT-23）：卸载注册表里 Publisher 为 Blizzard Entertainment 的游戏条目。
    /// Battle.net Agent 的产品数据库（<c>product.db</c>）是 SQLite —— 解析它需要新的运行时依赖
    /// （MAINT-01 红线），数据源定案走卸载注册表厂商标记；Agent 本体的卸载项不是游戏，按固定
    /// 显示名排除。条目靠厂商名确认"是游戏"，不再过预设库名单门。
    /// </summary>
    private static IEnumerable<GameInstallCandidate> ScanBattleNetGames(CancellationToken cancellationToken) =>
        EnumerateUninstallEntries()
            .Where(entry => IsBattleNetEntry(entry.DisplayName, entry.Publisher))
            .SelectMany(entry => ProbeMarkedEntry("Battle.net", entry.DisplayName, entry.InstallLocation, entry.DisplayIcon));

    /// <summary>GOG 来源（FEAT-23）：卸载注册表里 Publisher 为 GOG.com 的条目（Inno Setup
    /// <c>{guid}_is1</c> 形态，Galaxy 与离线安装包都会登记）；同样靠厂商名确认、不过预设库门。</summary>
    private static IEnumerable<GameInstallCandidate> ScanGogGames(CancellationToken cancellationToken) =>
        EnumerateUninstallEntries()
            .Where(entry => IsGogEntry(entry.Publisher))
            .SelectMany(entry => ProbeMarkedEntry("GOG", entry.DisplayName, entry.InstallLocation, entry.DisplayIcon));

    /// <summary>Blizzard 条目判定（internal：标记矩阵可直接测试）：Publisher 为 Blizzard
    /// Entertainment 且不是 Battle.net Agent 本体（Agent 只管理游戏、不参与优化，按固定显示名排除）。</summary>
    internal static bool IsBattleNetEntry(string? displayName, string? publisher)
    {
        if (!string.Equals(publisher?.Trim(), BattleNetPublisher, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var name = displayName?.Trim() ?? string.Empty;
        return !string.Equals(name, "Battle.net", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(name, "Battle.net Agent", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>GOG 条目判定（internal）：Publisher 为 GOG.com（大小写不敏感、容忍首尾空白）。</summary>
    internal static bool IsGogEntry(string? publisher) =>
        string.Equals(publisher?.Trim(), GogPublisher, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 厂商标记条目的候选折算（internal：临时目录可直接测试）：条目本身已确认是游戏（厂商标记），
    /// 折算与既有卸载来源同形 —— InstallLocation 目录扫描（含噪音筛 / 深度 / 候选上限 /
    /// 重解析点不跟随）优先，缺失时回退 DisplayIcon 可执行文件；都没有则无候选。
    /// </summary>
    internal static IEnumerable<GameInstallCandidate> ProbeMarkedEntry(
        string source, string? displayName, string? installLocation, string? displayIcon)
    {
        if (Directory.Exists(installLocation))
        {
            foreach (var (directory, executable) in CollectGameExecutables(installLocation))
            {
                yield return new GameInstallCandidate(
                    string.IsNullOrWhiteSpace(displayName)
                        ? Path.GetFileName(installLocation.TrimEnd(Path.DirectorySeparatorChar))
                        : displayName.Trim(),
                    Path.GetFileName(executable), source, directory);
            }

            yield break;
        }

        var iconExecutable = ExtractDisplayIconExecutable(displayIcon);
        if (iconExecutable is not null && File.Exists(iconExecutable))
        {
            yield return new GameInstallCandidate(
                string.IsNullOrWhiteSpace(displayName)
                    ? Path.GetFileNameWithoutExtension(iconExecutable)
                    : displayName.Trim(),
                Path.GetFileName(iconExecutable), source, Path.GetDirectoryName(iconExecutable));
        }
    }

    /// <summary>
    /// <c>DisplayIcon</c> 值 → 可执行文件路径（仅解析，不做存在性检查）：
    /// 索引后缀 <c>,N</c> 可能在引号内（<c>"...\g.exe,0"</c>）或引号外，先剥尾引号再尝试剥离 <c>,N</c>，
    /// 最后去引号；不是 <c>.exe</c> 结尾返回 null（dll / ico 图标不是进程名候选）。
    /// 引号内路径含逗号时（<c>"C:\My, Game\g.exe"</c>）索引后缀解析失败、原样保留，引号剥离不受影响。
    /// </summary>
    internal static string? ExtractDisplayIconExecutable(string? displayIcon)
    {
        if (string.IsNullOrWhiteSpace(displayIcon))
        {
            return null;
        }

        var trimmed = displayIcon.Trim().TrimEnd('"');
        var comma = trimmed.LastIndexOf(',');
        if (comma > 0
            && trimmed[(comma + 1)..].Trim().Length > 0
            && int.TryParse(trimmed[(comma + 1)..].Trim(), out _))
        {
            trimmed = trimmed[..comma];
        }

        trimmed = trimmed.Trim().Trim('"');
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed : null;
    }
}
