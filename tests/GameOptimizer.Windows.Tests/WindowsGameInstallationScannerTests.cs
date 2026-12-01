using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.Discovery;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 本机游戏安装扫描（FEAT-16）的确定性行为测试：Epic 清单 JSON 解析、Steam libraryfolders.vdf /
/// appmanifest.acf 解析与转义还原、DisplayIcon 可执行文件提取、噪音可执行文件名筛选、
/// 游戏目录扫描（深度 / 噪音 / 上限 / 重解析点）、卸载项的预设库匹配折算与库 / 游戏根收集。
/// 全部在临时目录上运行，不访问当前机器的注册表或安装状态；真实多源探测由
/// GAMEOPTIMIZER_ITEST=1 门控的只读冒烟测试覆盖（SystemIntegrationTests.GameInstallationScanner_ProbesWithoutThrowing）。
/// </summary>
[Trait("Category", "Process")]
public sealed class WindowsGameInstallationScannerTests : IDisposable
{
    private readonly string _root;

    /// <summary>junction 用例创建的重解析点（先摘除再删树，悬空 junction 会让递归删除中断）。</summary>
    private string? _junction;

    public WindowsGameInstallationScannerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "go-win-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (_junction is not null)
        {
            try
            {
                Directory.Delete(_junction, recursive: false);
            }
            catch (DirectoryNotFoundException)
            {
            }
        }

        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    // ---- ParseEpicManifest：清单 JSON 三字段 ----

    [Fact]
    public void ParseEpicManifest_ReadsDisplayNameInstallLocationAndLaunchExecutable()
    {
        const string json = """
            {
              "DisplayName": "Fortnite",
              "InstallLocation": "D:/Epic Games/Fortnite/",
              "LaunchExecutable": "FortniteGame/Binaries/Win64/FortniteClient-Win64-Shipping.exe",
              "bIsApplication": true
            }
            """;

        var (name, installLocation, launchExecutable) = WindowsGameInstallationScanner.ParseEpicManifest(json);

        Assert.Equal("Fortnite", name);
        Assert.Equal("D:/Epic Games/Fortnite/", installLocation);
        Assert.Equal("FortniteGame/Binaries/Win64/FortniteClient-Win64-Shipping.exe", launchExecutable);
    }

    [Fact]
    public void ParseEpicManifest_MissingFields_ReturnNulls()
    {
        var (name, installLocation, launchExecutable) = WindowsGameInstallationScanner.ParseEpicManifest("{}");

        Assert.Null(name);
        Assert.Null(installLocation);
        Assert.Null(launchExecutable);
    }

    // ---- ParseSteamLibraryFolders / ParseSteamAppManifest：VDF 解析 ----

    [Fact]
    public void ParseSteamLibraryFolders_ExtractsPathEntriesAndUnescapes()
    {
        const string vdf = """
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"C:\\Program Files (x86)\\Steam"
            	}
            	"1"
            	{
            		"path"		"D:\\SteamLibrary"
            	}
            }
            """;

        Assert.Equal(
            [@"C:\Program Files (x86)\Steam", @"D:\SteamLibrary"],
            WindowsGameInstallationScanner.ParseSteamLibraryFolders(vdf));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void ParseSteamLibraryFolders_EmptyText_ReturnsEmpty(string? vdfText) =>
        Assert.Empty(WindowsGameInstallationScanner.ParseSteamLibraryFolders(vdfText));

    [Fact]
    public void ParseSteamAppManifest_ReadsTopLevelNameAndInstallDir()
    {
        const string acf = """
            "AppState"
            {
            	"appid"		"570"
            	"Universe"		"1"
            	"name"		"Dota 2"
            	"StateFlags"		"4"
            	"installdir"		"dota 2 beta"
            	"LastUpdated"		"1700000000"
            	"InstalledDepots"
            	{
            		"571"
            		{
            			"name"		"Dota 2 Content"
            		}
            	}
            }
            """;

        var (name, installDir) = WindowsGameInstallationScanner.ParseSteamAppManifest(acf);

        Assert.Equal("Dota 2", name);
        Assert.Equal("dota 2 beta", installDir);
    }

    [Fact]
    public void ParseSteamAppManifest_MissingFields_ReturnNulls() =>
        Assert.Equal((null, null), WindowsGameInstallationScanner.ParseSteamAppManifest("{}"));

    // ---- ExtractDisplayIconExecutable：卸载项图标值 → 可执行文件 ----

    [Theory]
    [InlineData(@"""C:\Games\Game\game.exe,0""", @"C:\Games\Game\game.exe")]
    [InlineData(@"C:\Games\Game\game.exe,0", @"C:\Games\Game\game.exe")]
    [InlineData(@"C:\Games\Game\game.exe", @"C:\Games\Game\game.exe")]
    [InlineData(@"""C:\Games\My, Game\game.exe""", @"C:\Games\My, Game\game.exe")]
    public void ExtractDisplayIconExecutable_ExeValuesAreUnwrapped(string displayIcon, string expected) =>
        Assert.Equal(expected, WindowsGameInstallationScanner.ExtractDisplayIconExecutable(displayIcon));

    [Theory]
    [InlineData(@"C:\Games\Game\icon.dll,0")]
    [InlineData(@"C:\Games\Game\icon.ico")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ExtractDisplayIconExecutable_NonExeOrEmpty_ReturnsNull(string? displayIcon) =>
        Assert.Null(WindowsGameInstallationScanner.ExtractDisplayIconExecutable(displayIcon));

    // ---- IsNoiseExecutable / GetExeBaseName ----

    [Theory]
    [InlineData("unins000")]
    [InlineData("Setup")]
    [InlineData("vcredist_x64")]
    [InlineData("UnityCrashHandler64")]
    [InlineData("EasyAntiCheat_EOS")]
    [InlineData("vgtray")]
    [InlineData("launcher")]
    [InlineData("")]
    // 实机扫描（FEAT-16）暴露的启动器运行库形态。
    [InlineData("NDP451-KB2858728-x86-x64-AllOS-ENU")]
    [InlineData("MicrosoftEdgeWebview2Setup")]
    [InlineData("dx_repair")]
    [InlineData("Deploy-Application")]
    [InlineData("DiagTool")]
    [InlineData("WeGameSetup")]
    [InlineData("TGPMiniLoader")]
    [InlineData("zip")]
    [InlineData("nba_0.98.243.3070_0.98.244.3081_manual")]
    [InlineData("QT3.0.0.4")]
    [InlineData("ACE-Helper")]
    [InlineData("TGuard")]
    [InlineData("TP3Helper")]
    [InlineData("NBA2K Online卸载")]
    [InlineData("ffmpeg")]
    [InlineData("TinyDL")]
    [InlineData("QQBrowserLoader")]
    [InlineData("TPHelper.Installer")]
    [InlineData("TASLogin")]
    [InlineData("Repair")]
    [InlineData("WebHostComponent")]
    public void IsNoiseExecutable_NoiseNamesAreExcluded(string name) =>
        Assert.True(WindowsGameInstallationScanner.IsNoiseExecutable(name));

    [Theory]
    [InlineData("cs2")]
    [InlineData("FortniteClient-Win64-Shipping")]
    [InlineData("League of Legends")]
    [InlineData("crossfire")]
    [InlineData("b1-Win64-Shipping")]
    [InlineData("SC2_x64")]
    public void IsNoiseExecutable_PlainGameNamesAreKept(string name) =>
        Assert.False(WindowsGameInstallationScanner.IsNoiseExecutable(name));

    [Fact]
    public void CollectGameRootDirectories_InfrastructureDirectoryNames_AreNotGameRoots()
    {
        var launcherRoot = Path.Combine(_root, "launcher");
        Directory.CreateDirectory(Path.Combine(launcherRoot, "common_apps"));
        Directory.CreateDirectory(Path.Combine(launcherRoot, "Real Game"));

        var gameRoots = WindowsGameInstallationScanner.CollectGameRootDirectories([launcherRoot]);

        Assert.Equal([Path.Combine(launcherRoot, "Real Game")], gameRoots);
    }

    /// <summary>WeGame rail 库布局：rail_apps 本身不是游戏根，其一级子目录（每游戏一个）才是。</summary>
    [Fact]
    public void CollectGameRootDirectories_RailAppsLibrary_ExpandsToPerGameRoots()
    {
        var launcherRoot = Path.Combine(_root, "WeGameApps");
        var rail = Path.Combine(launcherRoot, "rail_apps");
        Directory.CreateDirectory(Path.Combine(rail, "DeltaForce(2001918)"));
        Directory.CreateDirectory(Path.Combine(rail, "无畏契约(2001715)"));
        Directory.CreateDirectory(Path.Combine(launcherRoot, "NBA2KOL"));

        var gameRoots = WindowsGameInstallationScanner.CollectGameRootDirectories([launcherRoot]);

        // 子目录按名称序枚举（大写字母先于小写），rail_apps 的展开保持其内部顺序。
        Assert.Equal(
            new[]
            {
                Path.Combine(launcherRoot, "NBA2KOL"),
                Path.Combine(rail, "DeltaForce(2001918)"),
                Path.Combine(rail, "无畏契约(2001715)"),
            },
            gameRoots);
    }

    [Theory]
    [InlineData("cs2.exe", "cs2")]
    [InlineData("CS2.EXE", "CS2")]
    [InlineData("game", "game")]
    public void GetExeBaseName_StripsSuffix(string process, string expected) =>
        Assert.Equal(expected, WindowsGameInstallationScanner.GetExeBaseName(process));

    // ---- CollectGameExecutables：目录扫描深度 / 噪音 / 上限 / 重解析点 ----

    private string CreateExe(string relativePath, long size = 1024)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllBytes(fullPath, new byte[size]);
        return fullPath;
    }

    [Fact]
    public void CollectGameExecutables_FindsExesWithinDepthAndSortsBySize()
    {
        var small = CreateExe(@"game\game_small.exe", 100);
        var big = CreateExe(@"game\Binaries\Win64\game-Win64-Shipping.exe", 10_000);
        var nested = CreateExe(@"game\a\b\c\d\e\game_too_deep.exe", 20_000);

        var found = WindowsGameInstallationScanner.CollectGameExecutables(Path.Combine(_root, "game"));

        // 深度上限内的按大小降序（Binaries\Win64 在深度 2）；超过最大深度的深层目录不进入候选。
        Assert.Equal([big, small], found.Select(entry => entry.Executable));
        Assert.DoesNotContain(found, entry => entry.Executable == nested);
        Assert.Equal(Path.GetDirectoryName(big)!, found[0].Directory);
    }

    [Fact]
    public void CollectGameExecutables_NoiseFilesAreExcluded()
    {
        CreateExe(@"game\game.exe");
        CreateExe(@"game\unins000.exe");
        CreateExe(@"game\UnityCrashHandler64.exe");
        CreateExe(@"game\EasyAntiCheat_EOS.exe");

        var found = WindowsGameInstallationScanner.CollectGameExecutables(Path.Combine(_root, "game"));

        Assert.Equal([Path.Combine(_root, "game", "game.exe")], found.Select(entry => entry.Executable));
    }

    [Fact]
    public void CollectGameExecutables_CapsCandidatesPerGameRootBySize()
    {
        for (var index = 0; index < 12; index++)
        {
            CreateExe($@"game\title_{index:D2}.exe", (index + 1) * 100);
        }

        var found = WindowsGameInstallationScanner.CollectGameExecutables(Path.Combine(_root, "game"));

        Assert.Equal(WindowsGameInstallationScanner.MaxCandidatesPerGameRoot, found.Count);
        // 保留的是最大的 8 个（title_11 … title_04）。
        Assert.Equal("title_11.exe", Path.GetFileName(found[0].Executable));
        Assert.Equal("title_04.exe", Path.GetFileName(found[^1].Executable));
    }

    /// <summary>目录来源不跟随重解析点：junction 指向的目录内容不进入候选（与 CROSS-01 同口径）。</summary>
    [Fact]
    public void CollectGameExecutables_ReparsePointDirectoriesAreNotFollowed()
    {
        CreateExe(@"game\game.exe");
        CreateExe(@"elsewhere\linked.exe");

        _junction = Path.Combine(_root, "game", "linked");
        RunCmd($"/c mklink /J \"{_junction}\" \"{Path.Combine(_root, "elsewhere")}\"");

        var found = WindowsGameInstallationScanner.CollectGameExecutables(Path.Combine(_root, "game"));

        Assert.Equal([Path.Combine(_root, "game", "game.exe")], found.Select(entry => entry.Executable));
    }

    [Fact]
    public void CollectGameExecutables_MissingRoot_ReturnsEmpty() =>
        Assert.Empty(WindowsGameInstallationScanner.CollectGameExecutables(Path.Combine(_root, "missing")));

    private static void RunCmd(string arguments)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo("cmd.exe", arguments)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        using var process = System.Diagnostics.Process.Start(startInfo);
        process?.WaitForExit(10_000);
    }

    // ---- CollectSteamLibraries / CollectGameRootDirectories：根目录收集 ----

    [Fact]
    public void CollectSteamLibraries_RootPlusExistingRegisteredLibrariesInOrder()
    {
        var steamRoot = Path.Combine(_root, "steam");
        Directory.CreateDirectory(Path.Combine(steamRoot, "steamapps"));
        var otherLibrary = Path.Combine(_root, "other-library");
        Directory.CreateDirectory(otherLibrary);
        File.WriteAllText(
            Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"),
            $$"""{ "0" { "path" "{{steamRoot.Replace("\\", "\\\\")}}" } "1" { "path" "{{otherLibrary.Replace("\\", "\\\\")}}" } "2" { "path" "X:\\Missing" } } """);

        var libraries = WindowsGameInstallationScanner.CollectSteamLibraries(steamRoot);

        // 根库在前，注册库按出现顺序；不存在的库不收。
        Assert.Equal([steamRoot, otherLibrary], libraries);
    }

    [Fact]
    public void CollectSteamLibraries_MissingVdfFile_ReturnsRootOnly()
    {
        var steamRoot = Path.Combine(_root, "steam2");
        Directory.CreateDirectory(steamRoot);

        Assert.Equal([steamRoot], WindowsGameInstallationScanner.CollectSteamLibraries(steamRoot));
    }

    [Fact]
    public void CollectGameRootDirectories_EnumeratesFirstLevelChildrenAndDedups()
    {
        var rootA = Path.Combine(_root, "launcherA");
        var rootB = Path.Combine(_root, "launcherB");
        Directory.CreateDirectory(Path.Combine(rootA, "game1"));
        Directory.CreateDirectory(Path.Combine(rootA, "game2"));
        Directory.CreateDirectory(Path.Combine(rootB, "game1"));
        Directory.CreateDirectory(rootB); // 空根

        var gameRoots = WindowsGameInstallationScanner.CollectGameRootDirectories([rootA, rootB, Path.Combine(_root, "missing")]);

        Assert.Equal(
            [Path.Combine(rootA, "game1"), Path.Combine(rootA, "game2"), Path.Combine(rootB, "game1")],
            gameRoots);
    }

    // ---- ProbeUninstallEntry：卸载项折算（预设库匹配闸） ----

    private static readonly HashSet<string> PresetBaseNames =
        [.. GamePresetCatalog.Games
            .Select(game => WindowsGameInstallationScanner.GetExeBaseName(game.Process))
            .ToHashSet(StringComparer.OrdinalIgnoreCase)];

    [Fact]
    public void ProbeUninstallEntry_PresetProcessInInstallLocation_ProducesCandidateWithDisplayName()
    {
        var install = Path.Combine(_root, "uninstall-game");
        Directory.CreateDirectory(install);
        File.WriteAllBytes(Path.Combine(install, "cs2.exe"), [1, 2, 3]);

        var candidates = WindowsGameInstallationScanner.ProbeUninstallEntry(
            "CSGO2", install, null, PresetBaseNames).ToList();

        var candidate = Assert.Single(candidates);
        Assert.Equal("CSGO2", candidate.Name);
        Assert.Equal("cs2.exe", candidate.Process);
        Assert.Equal("卸载注册表", candidate.Source);
        Assert.Equal(install, candidate.InstallLocation);
    }

    [Fact]
    public void ProbeUninstallEntry_NonPresetProcessesOnly_ProduceNothing()
    {
        var install = Path.Combine(_root, "non-preset");
        Directory.CreateDirectory(install);
        File.WriteAllBytes(Path.Combine(install, "someutility.exe"), [1]);

        Assert.Empty(WindowsGameInstallationScanner.ProbeUninstallEntry(
            "Some Utility", install, null, PresetBaseNames));
    }

    [Fact]
    public void ProbeUninstallEntry_DisplayIconExeWithoutInstallLocation_UsesIconExecutable()
    {
        var iconDir = Path.Combine(_root, "icon-only");
        Directory.CreateDirectory(iconDir);
        var iconExe = Path.Combine(iconDir, "TslGame.exe");
        File.WriteAllBytes(iconExe, [1]);

        var candidates = WindowsGameInstallationScanner.ProbeUninstallEntry(
            "绝地求生", null, $@"""{iconExe}"",0", PresetBaseNames).ToList();

        var candidate = Assert.Single(candidates);
        Assert.Equal("绝地求生", candidate.Name);
        Assert.Equal("TslGame.exe", candidate.Process);
        Assert.Equal(iconDir, candidate.InstallLocation);
    }

    [Fact]
    public void ProbeUninstallEntry_InstallLocationPresent_TakesPrecedenceOverDisplayIcon()
    {
        var install = Path.Combine(_root, "install-dir");
        Directory.CreateDirectory(install);
        File.WriteAllBytes(Path.Combine(install, "cs2.exe"), [1]);

        var candidates = WindowsGameInstallationScanner.ProbeUninstallEntry(
            "CSGO2", install, @"C:\elsewhere\other.exe,0", PresetBaseNames).ToList();

        _ = Assert.Single(candidates);
        Assert.DoesNotContain(candidates, candidate => candidate.Process == "other.exe");
    }

    [Fact]
    public void ProbeUninstallEntry_MissingEverything_ProducesNothing() =>
        Assert.Empty(WindowsGameInstallationScanner.ProbeUninstallEntry(null, null, null, PresetBaseNames));

    // ---- ScanSteamLibrary：临时布置的 Steam 库端到端（清单 + 目录扫描 + 噪音过滤） ----

    [Fact]
    public void ScanSteamLibrary_TempLayout_FindsManifestGameWithFilteredExes()
    {
        var library = Path.Combine(_root, "scan-steam");
        var gameRoot = Path.Combine(library, "steamapps", "common", "Sample Game");
        Directory.CreateDirectory(gameRoot);
        File.WriteAllBytes(Path.Combine(gameRoot, "SampleGame.exe"), [1]);
        File.WriteAllBytes(Path.Combine(gameRoot, "unins000.exe"), [1]);
        File.WriteAllText(
            Path.Combine(library, "steamapps", "appmanifest_480.acf"),
            """
            "AppState"
            {
            	"appid"		"480"
            	"name"		"Sample Game"
            	"installdir"		"Sample Game"
            }
            """);

        var candidates = WindowsGameInstallationScanner.ScanSteamLibrary(library);

        var candidate = Assert.Single(candidates);
        Assert.Equal("Sample Game", candidate.Name);
        Assert.Equal("SampleGame.exe", candidate.Process);
        Assert.Equal("Steam", candidate.Source);
        Assert.Equal(gameRoot, candidate.InstallLocation);
    }

    [Fact]
    public void ScanSteamLibrary_MissingLibrary_ReturnsEmpty() =>
        Assert.Empty(WindowsGameInstallationScanner.ScanSteamLibrary(Path.Combine(_root, "no-such-library")));

    // ---- FEAT-23：Battle.net / GOG 厂商标记卸载项 ----

    [Theory]
    [InlineData("GOG.com", true)]
    [InlineData(" gog.com ", true)]
    [InlineData("GOG", false)]
    [InlineData("Steam", false)]
    [InlineData(null, false)]
    public void IsGogEntry_PublisherMatrix(string? publisher, bool expected) =>
        Assert.Equal(expected, WindowsGameInstallationScanner.IsGogEntry(publisher));

    [Theory]
    [InlineData("Diablo IV", "Blizzard Entertainment", true)]
    [InlineData("Overwatch", "blizzard entertainment ", true)]
    [InlineData("Some Game", "GOG.com", false)]
    [InlineData("Some Game", null, false)]
    // 无 DisplayName 的 Blizzard 条目仍按厂商确认（折算回退目录名 / 图标名）。
    [InlineData(null, "Blizzard Entertainment", true)]
    // Battle.net Agent 本体不是游戏（Agent 只管理游戏、不参与优化）。
    [InlineData("Battle.net", "Blizzard Entertainment", false)]
    [InlineData("Battle.net Agent", "Blizzard Entertainment", false)]
    [InlineData(" battle.net ", "Blizzard Entertainment", false)]
    public void IsBattleNetEntry_PublisherAndAgentMatrix(string? displayName, string? publisher, bool expected) =>
        Assert.Equal(expected, WindowsGameInstallationScanner.IsBattleNetEntry(displayName, publisher));

    [Fact]
    public void ProbeMarkedEntry_GogInstallLocation_YieldsCandidatesWithoutPresetGate()
    {
        // 进程名不在预设库（Cyberpunk2077）也能产出候选 —— 厂商标记即游戏确认，不过预设库门。
        var install = Path.Combine(_root, "gog-game");
        Directory.CreateDirectory(install);
        File.WriteAllBytes(Path.Combine(install, "Cyberpunk2077.exe"), [2, 1]);
        File.WriteAllBytes(Path.Combine(install, "vcredist_x64.exe"), [1]);

        var candidates = WindowsGameInstallationScanner.ProbeMarkedEntry(
            "GOG", "赛博朋克 2077", install, null).ToList();

        var candidate = Assert.Single(candidates);
        Assert.Equal("赛博朋克 2077", candidate.Name);
        Assert.Equal("Cyberpunk2077.exe", candidate.Process);
        Assert.Equal("GOG", candidate.Source);
        Assert.Equal(install, candidate.InstallLocation);
    }

    [Fact]
    public void ProbeMarkedEntry_BattleNetDisplayIconFallbackWithoutInstallLocation()
    {
        var iconDir = Path.Combine(_root, "bnet-icon-only");
        Directory.CreateDirectory(iconDir);
        var iconExe = Path.Combine(iconDir, "Diablo IV.exe");
        File.WriteAllBytes(iconExe, [1]);

        var candidates = WindowsGameInstallationScanner.ProbeMarkedEntry(
            "Battle.net", "Diablo IV", null, $@"""{iconExe}"",0").ToList();

        var candidate = Assert.Single(candidates);
        Assert.Equal("Diablo IV", candidate.Name);
        Assert.Equal("Diablo IV.exe", candidate.Process);
        Assert.Equal("Battle.net", candidate.Source);
        Assert.Equal(iconDir, candidate.InstallLocation);
    }

    [Fact]
    public void ProbeMarkedEntry_MissingDisplayName_FallsBackToFolderOrIconName()
    {
        var install = Path.Combine(_root, "Unnamed GOG Game");
        Directory.CreateDirectory(install);
        File.WriteAllBytes(Path.Combine(install, "Game.exe"), [1]);

        var candidates = WindowsGameInstallationScanner.ProbeMarkedEntry("GOG", null, install, null).ToList();
        Assert.Equal("Unnamed GOG Game", Assert.Single(candidates).Name);

        // 没有 InstallLocation 时回退 DisplayIcon 的可执行文件名（不带扩展名）。
        var iconDir = Path.Combine(_root, "unnamed-icon");
        Directory.CreateDirectory(iconDir);
        var iconExe = Path.Combine(iconDir, "IconGame.exe");
        File.WriteAllBytes(iconExe, [1]);
        var iconCandidates = WindowsGameInstallationScanner.ProbeMarkedEntry("GOG", null, null, iconExe).ToList();
        Assert.Equal("IconGame", Assert.Single(iconCandidates).Name);
    }

    [Fact]
    public void ProbeMarkedEntry_MissingEverything_ProducesNothing() =>
        Assert.Empty(WindowsGameInstallationScanner.ProbeMarkedEntry("GOG", "某游戏", null, null));
}
