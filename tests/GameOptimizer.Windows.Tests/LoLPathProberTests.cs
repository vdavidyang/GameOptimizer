using GameOptimizer.Windows.CrossClean;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// LoL 路径探测的确定性行为测试（评审 TEST-01）：锁定 Cross 根目录解析、游戏库两级候选展开、
/// config.json 解析与读取容错、注册表值名 / 卸载项 DisplayName 筛选、多源优先级合并与去重。
/// 全部在临时目录上运行，不访问当前机器的注册表或安装状态；真实多源探测仍由
/// GAMEOPTIMIZER_ITEST=1 门控的只读冒烟测试覆盖（SystemIntegrationTests.LoLPathProber_ProbesWithoutThrowing）。
/// </summary>
public sealed class LoLPathProberTests : IDisposable
{
    private readonly string _root;

    public LoLPathProberTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "go-win-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    // ---- ResolveCrossFolderRoot：候选目录 → 实际含 Cross 的根目录 ----

    [Fact]
    public void ResolveCrossFolderRoot_NullBlankOrMissing_ReturnsNull()
    {
        var prober = new LoLPathProber();

        Assert.Null(prober.ResolveCrossFolderRoot(null));
        Assert.Null(prober.ResolveCrossFolderRoot(""));
        Assert.Null(prober.ResolveCrossFolderRoot("   "));
        Assert.Null(prober.ResolveCrossFolderRoot(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void ResolveCrossFolderRoot_DirectCrossFolder_ReturnsCandidateItself()
    {
        var install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(install, "Cross"));

        Assert.Equal(install, new LoLPathProber().ResolveCrossFolderRoot(install));
    }

    [Fact]
    public void ResolveCrossFolderRoot_LeagueSubdirectoryWithCross_ReturnsLeagueChild()
    {
        var install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(install, "英雄联盟", "Cross"));

        var resolved = new LoLPathProber().ResolveCrossFolderRoot(install);

        Assert.Equal(Path.Combine(install, "英雄联盟"), resolved);
    }

    /// <summary>直接 Cross 与子目录 Cross 同时存在时，候选本身（父目录）优先。</summary>
    [Fact]
    public void ResolveCrossFolderRoot_DirectCrossPreferredOverChild()
    {
        var install = Path.Combine(_root, "install");
        Directory.CreateDirectory(Path.Combine(install, "Cross"));
        Directory.CreateDirectory(Path.Combine(install, "英雄联盟", "Cross"));

        Assert.Equal(install, new LoLPathProber().ResolveCrossFolderRoot(install));
    }

    [Fact]
    public void ResolveCrossFolderRoot_NoCrossFolder_ReturnsNull()
    {
        var install = Path.Combine(_root, "install");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(Path.Combine(install, "英雄联盟"));

        Assert.Null(new LoLPathProber().ResolveCrossFolderRoot(install));
    }

    // ---- ExpandWeGameLibraryCandidates：游戏库两级候选 ----

    /// <summary>每个 WeGameApps 库根展开为两个候选，父目录（英雄联盟）先于子目录（英雄联盟\英雄联盟）。</summary>
    [Fact]
    public void ExpandWeGameLibraryCandidates_ProducesParentBeforeChild()
    {
        Assert.Equal(
            [@"D:\WeGameApps\英雄联盟", @"D:\WeGameApps\英雄联盟\英雄联盟"],
            LoLPathProber.ExpandWeGameLibraryCandidates(@"D:\WeGameApps"));
    }

    // ---- ParseWeGameConfigLibraries：config.json 原文解析 ----

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not a config at all")]
    [InlineData("""{ "installPath": "D:\\Tencent\\WeGame" }""")]
    public void ParseWeGameConfigLibraries_NoWeGameAppsRoot_ReturnsEmpty(string? configText)
    {
        Assert.Empty(LoLPathProber.ParseWeGameConfigLibraries(configText));
    }

    [Fact]
    public void ParseWeGameConfigLibraries_MultipleRoots_KeepsOrderAndAllowsSpaces()
    {
        const string configText = """
            { "default": "D:\\Program Files\\WeGameApps", "child": "E:\\Games\\WeGameApps" }
            """;

        Assert.Equal(
            [@"D:\Program Files\WeGameApps", @"E:\Games\WeGameApps"],
            LoLPathProber.ParseWeGameConfigLibraries(configText));
    }

    /// <summary>匹配止于 WeGameApps 边界，不吞并其后的路径段。</summary>
    [Fact]
    public void ParseWeGameConfigLibraries_StopsAtWeGameAppsBoundary()
    {
        const string configText = """{ "path": "D:\\Lib\\WeGameApps\\英雄联盟" }""";

        Assert.Equal([@"D:\Lib\WeGameApps"], LoLPathProber.ParseWeGameConfigLibraries(configText));
    }

    /// <summary>非盘符开头的 WeGameApps（相对 / UNC 网络）不视为本地库根。</summary>
    [Theory]
    [InlineData(@"\WeGameApps")]
    [InlineData(@"\\server\share\WeGameApps")]
    [InlineData(@"D:WeGameApps")]
    public void ParseWeGameConfigLibraries_NonDrivePrefixedText_NotMatched(string configText)
    {
        var escaped = configText.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
        Assert.Empty(LoLPathProber.ParseWeGameConfigLibraries($"{{ \"path\": \"{escaped}\" }}"));
    }

    // ---- ReadWeGameConfigCandidates：config.json 文件源（缺失 / 不可读 / 乱码不抛异常） ----

    [Fact]
    public void ReadWeGameConfigCandidates_MissingFile_ReturnsEmpty()
    {
        Assert.Empty(LoLPathProber.ReadWeGameConfigCandidates(Path.Combine(_root, "absent.json")));
    }

    [Fact]
    public void ReadWeGameConfigCandidates_WeGameAppsRoots_ExpandsTwoCandidatesPerRoot()
    {
        var config = WriteFile("config.json", """{ "path": "D:\\Lib\\WeGameApps" }""");

        Assert.Equal(
            [@"D:\Lib\WeGameApps\英雄联盟", @"D:\Lib\WeGameApps\英雄联盟\英雄联盟"],
            LoLPathProber.ReadWeGameConfigCandidates(config));
    }

    [Fact]
    public void ParseWeGameConfigLibraries_EscapedPathInsideNestedJson_IsDecodedBeforeMatching()
    {
        const string configText = """
            { "libraries": [ { "root": "D:\\Games\\WeGameApps\\英雄联盟" } ] }
            """;

        Assert.Equal([@"D:\Games\WeGameApps"], LoLPathProber.ParseWeGameConfigLibraries(configText));
    }

    [Fact]
    public void ReadWeGameConfigCandidates_UnreadableFile_ReturnsEmptyWithoutThrowing()
    {
        var config = WriteFile("locked.json", @"D:\Lib\WeGameApps");
        using (new FileStream(config, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Empty(LoLPathProber.ReadWeGameConfigCandidates(config));
        }
    }

    [Fact]
    public void ReadWeGameConfigCandidates_GarbageContent_ReturnsEmpty()
    {
        var config = WriteFile("garbage.json", "no path in here");

        Assert.Empty(LoLPathProber.ReadWeGameConfigCandidates(config));
    }

    // ---- IsLoLInstallValueName / IsLoLDisplayName：注册表筛选 ----

    [Theory]
    [InlineData("InstallLocation", true)]
    [InlineData("League", true)]
    [InlineData("英雄联盟安装路径", true)]
    [InlineData("安装路径", true)]
    [InlineData("UninstallString", false)]
    [InlineData("DisplayIcon", false)]
    [InlineData("EstimatedSize", false)]
    [InlineData("安装位置", false)]
    [InlineData("", false)]
    public void IsLoLInstallValueName_MatchesInstallPathValueNames(string valueName, bool expected)
    {
        Assert.Equal(expected, LoLPathProber.IsLoLInstallValueName(valueName));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("League of Legends", true)]
    [InlineData("英雄联盟", true)]
    [InlineData("英雄联盟（WeGame版）", true)]
    [InlineData("League of Legends (Riot Games)", true)]
    [InlineData("LeagueClient", false)]
    [InlineData("WeGame", false)]
    [InlineData("穿越火线", false)]
    public void IsLoLDisplayName_MatchesLeagueDisplayNames(string? displayName, bool expected)
    {
        Assert.Equal(expected, LoLPathProber.IsLoLDisplayName(displayName));
    }

    // ---- MergeCandidatesByPriority：多源优先级合并与去重 ----

    /// <summary>六个探测源按给定参数顺序依次合并（固定盘 WeGame → Riot → WeGame 注册表 → config.json → WeGameApp 注册表 → 卸载项）。</summary>
    [Fact]
    public void MergeCandidatesByPriority_ConsumesSourcesInPriorityOrder()
    {
        var merged = LoLPathProber.MergeCandidatesByPriority(
            [@"D:\WeGameApps\英雄联盟"],
            [@"C:\Riot Games\League of Legends"],
            [@"D:\WeGame\WeGameApps\英雄联盟"],
            [@"D:\Lib\WeGameApps\英雄联盟"],
            [@"E:\WeGameApp\LoL"],
            [@"E:\Uninstall\LoL"]).ToList();

        Assert.Equal(
        [
            @"D:\WeGameApps\英雄联盟",
            @"C:\Riot Games\League of Legends",
            @"D:\WeGame\WeGameApps\英雄联盟",
            @"D:\Lib\WeGameApps\英雄联盟",
            @"E:\WeGameApp\LoL",
            @"E:\Uninstall\LoL",
        ], merged);
    }

    /// <summary>跨源 / 源内重复按大小写不敏感去重，保留首次出现的写法与位置。</summary>
    [Fact]
    public void MergeCandidatesByPriority_EarlierSourceWinsDuplicatesCaseInsensitive()
    {
        var merged = LoLPathProber.MergeCandidatesByPriority(
            [@"D:\Games\LoL"],
            [],
            [@"d:\games\lol"],
            [],
            [@"D:\Games\LoL"],
            []).ToList();

        Assert.Equal([@"D:\Games\LoL"], merged);
    }

    /// <summary>null / 空白 / 纯空格等无效候选被跳过，不进入结果也不打断后续合并。</summary>
    [Fact]
    public void MergeCandidatesByPriority_SkipsNullOrWhitespaceEntries()
    {
        string?[] withInvalidEntries = [null, "", "   ", @"D:\Games\LoL"];

        var merged = LoLPathProber.MergeCandidatesByPriority(
            withInvalidEntries, [], [], [], [], []).ToList();

        Assert.Equal([@"D:\Games\LoL"], merged);
    }

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);
        return path;
    }
}
