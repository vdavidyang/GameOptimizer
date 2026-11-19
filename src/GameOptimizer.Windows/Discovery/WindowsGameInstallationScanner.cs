using System.Text.Json;
using System.Text.RegularExpressions;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Settings;
using Microsoft.Win32;

namespace GameOptimizer.Windows.Discovery;

/// <summary>
/// 本机游戏安装只读扫描（FEAT-16、FEAT-23）。数据源按固定优先级求值：
/// Epic 清单（<c>LaunchExecutable</c> 精确给出进程名）→ Steam 库（<c>appmanifest_*.acf</c> 的
/// <c>name</c> / <c>installdir</c> + 游戏目录内可执行文件）→ WeGame / Riot 目录约定 → 卸载注册表 →
/// Battle.net / GOG 厂商标记卸载项（FEAT-23）。
/// 卸载注册表无法判定"是否游戏"，只收进程名命中内置预设库（<see cref="GamePresetCatalog"/>）
/// 的条目——宁缺勿滥，预设库之外的非启动器游戏由启动器目录覆盖或手动录入。
/// Battle.net / GOG 卸载项靠厂商名（Publisher）确认"是游戏"，因此不再过预设库名单门；
/// Battle.net Agent 的产品数据库是 SQLite（解析需新运行时依赖，MAINT-01 红线），
/// 数据源定案走卸载注册表厂商标记（FEAT-23 档案）。
/// 目录扫描不跟随重解析点（与 CROSS-01 同口径）；来源级失败被隔离为结构化来源错误并继续其余来源，
/// 单份清单 / 单个候选的损坏或非法路径字段只跳过该条（SCAN-01），不把扫描失败伪装成"未发现"。
/// </summary>
/// <remarks>
/// 解析与筛选逻辑提取为 <c>internal</c> 纯函数 / 临时目录可测函数（沿 LoLPathProber 的 TEST-01 先例），
/// 由 WindowsGameInstallationScannerTests 在不访问真实注册表 / 安装状态的前提下锁定行为。
/// </remarks>
public sealed class WindowsGameInstallationScanner : IGameInstallationScanner
{
    /// <summary>游戏根目录内的最大递归深度（游戏根为第 0 层，即最多深入 4 级子目录）：
    /// 覆盖 <c>Game\</c>（LoL）、<c>Binaries\Win64\</c>（UE）与 <c>live\ShooterGame\Binaries\Win64\</c>
    /// （VALORANT）三类常见布局，同时限制扫描规模。</summary>
    internal const int MaxScanDepth = 4;

    /// <summary>单个游戏根目录最多产出多少个候选（按文件大小降序保留，主进程几乎总是最大的可执行文件）。</summary>
    internal const int MaxCandidatesPerGameRoot = 8;

    /// <summary>
    /// 七个来源按固定优先级聚合（SCAN-01）：来源级异常被隔离为结构化的来源错误 ——
    /// 一个来源失败（如注册表视图不可读）不中止其余来源，错误随结果返回供调用方如实呈现；
    /// 单份清单 / 单个候选的路径损坏只跳过该条（来源内部各自捕获）。
    /// </summary>
    public GameScanResult Scan() => AggregateSources(
        ("Epic 清单", ScanEpicManifests),
        ("Steam 库", ScanSteamLibraries),
        ("WeGame", ScanWeGameLibraries),
        ("Riot", ScanRiotGames),
        ("卸载注册表", ScanUninstallRegistry),
        ("Battle.net", ScanBattleNetGames),
        ("GOG", ScanGogGames));

    /// <summary>
    /// 来源聚合（internal：注入可测）：逐来源枚举，来源抛异常时记录来源级错误并继续其余来源
    /// （迭代器的延迟执行在枚举时才抛出，由本方法捕获），其余来源的结果照常返回。
    /// </summary>
    internal static GameScanResult AggregateSources(params (string Name, Func<IEnumerable<GameInstallCandidate>> Scan)[] sources)
    {
        var candidates = new List<GameInstallCandidate>();
        var errors = new List<string>();
        foreach (var (name, scan) in sources)
        {
            try
            {
                candidates.AddRange(scan());
            }
            catch (Exception ex)
            {
                // SCAN-01：来源失败不是"未发现"——结构化留痕，调用方把扫描失败与空结果分开呈现。
                errors.Add($"{name}来源扫描失败：{ex.Message}");
            }
        }

        return new GameScanResult(candidates, errors);
    }

    // ---- Epic：清单文件精确给出启动可执行文件 ----

    /// <summary>Epic 清单目录：<c>%ProgramData%\Epic\EpicGamesLauncher\Data\Manifests\*.item</c>。</summary>
    private static IEnumerable<GameInstallCandidate> ScanEpicManifests()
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

    // ---- Steam：库列表 + appmanifest ----

    private static IEnumerable<GameInstallCandidate> ScanSteamLibraries()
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
                foreach (var candidate in ScanSteamLibrary(library))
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
    /// <c>name</c> / <c>installdir</c>，对 <c>common\&lt;installdir&gt;</c> 做游戏目录扫描（internal：临时目录可直接测试）。</summary>
    internal static IReadOnlyList<GameInstallCandidate> ScanSteamLibrary(string library)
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
            catch (Exception)
            {
                // 单个清单损坏或路径字段非法只影响该清单：跳过继续。
                continue;
            }

            var displayName = string.IsNullOrWhiteSpace(name) ? installDir : name.Trim();
            foreach (var (directory, executable) in CollectGameExecutables(gameRoot))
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

    // ---- WeGame / Riot：目录约定 ----

    private static IEnumerable<GameInstallCandidate> ScanWeGameLibraries() =>
        ScanLauncherGameRoots(CollectLauncherRoots(
            fixedDriveRootName: "WeGameApps",
            registryProbes:
            [
                (Registry.LocalMachine, @"Software\WOW6432Node\Tencent\WeGame", "InstallPath"),
                (Registry.LocalMachine, @"Software\Tencent\WeGame", "InstallPath"),
            ],
            registryChild: "WeGameApps"),
            source: "WeGame");

    private static IEnumerable<GameInstallCandidate> ScanRiotGames()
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

        return ScanLauncherGameRoots(CollectLauncherRoots(extraRoots: extraRoots), source: "Riot");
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

    /// <summary>启动器根下的一级子目录即游戏根；对每个游戏根做统一目录扫描。</summary>
    private static IEnumerable<GameInstallCandidate> ScanLauncherGameRoots(IReadOnlyList<string> launcherRoots, string source)
    {
        foreach (var gameRoot in CollectGameRootDirectories(launcherRoots))
        {
            foreach (var (directory, executable) in CollectGameExecutables(gameRoot))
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

    // ---- 卸载注册表 ----

    /// <summary>卸载注册表候选：InstallLocation 目录扫描 / DisplayIcon 提取的可执行文件，
    /// 两者都只收进程名命中内置预设库的条目（卸载注册表本身无法判定"是否游戏"）。</summary>
    private static IEnumerable<GameInstallCandidate> ScanUninstallRegistry()
    {
        var presetBaseNames = GamePresetCatalog.Games
            .Select(game => GetExeBaseName(game.Process))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (rootKey, subKeyPath) in new[]
                 {
                     (Registry.LocalMachine, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"),
                     (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall"),
                 })
        {
            foreach (var candidate in ProbeUninstallView(rootKey, subKeyPath, presetBaseNames))
            {
                yield return candidate;
            }
        }
    }

    private static IEnumerable<GameInstallCandidate> ProbeUninstallView(
        RegistryKey rootKey, string subKeyPath, IReadOnlySet<string> presetBaseNames)
    {
        RegistryKey? uninstallRoot;
        try
        {
            uninstallRoot = rootKey.OpenSubKey(subKeyPath);
        }
        catch (Exception)
        {
            yield break;
        }

        if (uninstallRoot is null)
        {
            yield break;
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
                yield break;
            }

            foreach (var entryName in entryNames)
            {
                string? displayName;
                string? installLocation;
                string? displayIcon;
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
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var candidate in ProbeUninstallEntry(displayName, installLocation, displayIcon, presetBaseNames))
                {
                    yield return candidate;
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
    private static IEnumerable<GameInstallCandidate> ScanBattleNetGames() =>
        EnumerateMarkedUninstallEntries()
            .Where(entry => IsBattleNetEntry(entry.DisplayName, entry.Publisher))
            .SelectMany(entry => ProbeMarkedEntry("Battle.net", entry.DisplayName, entry.InstallLocation, entry.DisplayIcon));

    /// <summary>GOG 来源（FEAT-23）：卸载注册表里 Publisher 为 GOG.com 的条目（Inno Setup
    /// <c>{guid}_is1</c> 形态，Galaxy 与离线安装包都会登记）；同样靠厂商名确认、不过预设库门。</summary>
    private static IEnumerable<GameInstallCandidate> ScanGogGames() =>
        EnumerateMarkedUninstallEntries()
            .Where(entry => IsGogEntry(entry.Publisher))
            .SelectMany(entry => ProbeMarkedEntry("GOG", entry.DisplayName, entry.InstallLocation, entry.DisplayIcon));

    /// <summary>遍历三个卸载视图（与既有卸载来源同视图），逐条返回呈现四值；视图不可读 / 单条
    /// 读取失败只跳过（SCAN-01 与既有卸载来源同口径，不抛来源级异常）。</summary>
    private static IEnumerable<(string? DisplayName, string? InstallLocation, string? DisplayIcon, string? Publisher)> EnumerateMarkedUninstallEntries()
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

                    yield return (displayName, installLocation, displayIcon, publisher);
                }
            }
        }
    }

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

    // ---- 游戏目录扫描（各目录来源共用） ----

    /// <summary>
    /// 游戏根目录内的候选可执行文件：递归至 <see cref="MaxScanDepth"/>，跳过噪音名与重解析点，
    /// 按文件大小降序最多保留 <see cref="MaxCandidatesPerGameRoot"/> 个（主进程几乎总是最大的）。
    /// 返回 (可执行文件所在目录, 完整路径)，按大小降序。
    /// </summary>
    internal static IReadOnlyList<(string Directory, string Executable)> CollectGameExecutables(string gameRoot)
    {
        var found = new List<(string Directory, string Executable, long Size)>();
        try
        {
            CollectGameExecutablesRecursive(gameRoot, depth: 0, found);
        }
        catch (Exception)
        {
            // 根目录不可读即无候选。
        }

        return found
            .OrderByDescending(entry => entry.Size)
            .ThenBy(entry => entry.Executable, StringComparer.OrdinalIgnoreCase)
            .Take(MaxCandidatesPerGameRoot)
            .Select(entry => (entry.Directory, entry.Executable))
            .ToList();
    }

    private static void CollectGameExecutablesRecursive(
        string directory, int depth, List<(string Directory, string Executable, long Size)> found)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(directory, "*.exe");
        }
        catch (Exception)
        {
            return;
        }

        foreach (var file in files)
        {
            if (IsNoiseExecutable(Path.GetFileNameWithoutExtension(file)))
            {
                continue;
            }

            long size = 0;
            try
            {
                size = new FileInfo(file).Length;
            }
            catch (Exception)
            {
                // 大小不可得按 0 参与（排序时靠后）。
            }

            found.Add((directory, file, size));
        }

        if (depth >= MaxScanDepth)
        {
            return;
        }

        string[] children;
        try
        {
            children = Directory.GetDirectories(directory);
        }
        catch (Exception)
        {
            return;
        }

        foreach (var child in children)
        {
            try
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }
            }
            catch (Exception)
            {
                continue;
            }

            CollectGameExecutablesRecursive(child, depth + 1, found);
        }
    }

    /// <summary>噪音可执行文件名（不含扩展名）：安装器 / 运行库 / 崩溃报告 / 反作弊服务等
    /// 从不作为游戏进程加入列表的条目。前缀匹配（大小写不敏感）外，带两段以上点分版本号的
    /// 文件名（如 <c>nba_0.98.243.3070_...exe</c>、<c>QT3.0.0.4.exe</c>）按安装包 / 补丁包过滤，
    /// 以"卸载"结尾的文件名按卸载器过滤。</summary>
    internal static bool IsNoiseExecutable(string executableName)
    {
        if (string.IsNullOrWhiteSpace(executableName))
        {
            return true;
        }

        return NoiseExecutablePrefixes.Any(prefix =>
                   executableName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
               || executableName.EndsWith("卸载", StringComparison.Ordinal)
               || VersionedFileNamePattern.IsMatch(executableName);
    }

    /// <summary>"名字 + 两段以上点分版本号"形态：游戏主进程不用这种命名，安装包 / 补丁包常见。</summary>
    private static readonly Regex VersionedFileNamePattern =
        new(@"^[A-Za-z][A-Za-z0-9_ -]*\d+(\.\d+){2,}", RegexOptions.Compiled);

    private static readonly string[] NoiseExecutablePrefixes =
    [
        "unins", "setup", "install", "update", "patch", "crash", "debug", "bugreport", "report",
        "redist", "vcredist", "vc_redist", "dxsetup", "dxwebsetup", "directx", "dotnet", "prereq",
        "bootstrapper", "eula", "readme", "help", "7z", "winrar", "unrar",
        "easyanticheat", "eaceos", "beservice", "beclient", "sguard", "anticheat",
        "vgc", "vgtray", "riotclient", "unitycrashhandler", "launcher", "steamerror",
        // 实机扫描（FEAT-16）暴露的启动器运行库形态：依赖安装、修复工具、平台组件与反作弊辅助。
        "common", "dependencies", "dependency", "deploy", "diag", "dx_", "ndp", "kb",
        "microsoftedge", "tgp", "wegame", "zip", "ace-", "tguard", "tp3", "ffmpeg", "tinydl",
        "qqbrowser", "tphelper", "taslogin", "repair", "webhost",
    ];

    /// <summary>进程名归一化（预设匹配用）：去 <c>.exe</c> 后缀、去两端空白；大小写不敏感比较由调用方处理。</summary>
    internal static string GetExeBaseName(string process)
    {
        var trimmed = process.Trim();
        return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
    }

    private static string EnsureExeSuffix(string process) =>
        process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? process : $"{process}.exe";
}
