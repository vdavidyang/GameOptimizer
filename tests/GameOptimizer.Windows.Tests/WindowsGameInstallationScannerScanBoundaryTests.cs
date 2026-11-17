using GameOptimizer.Core.Discovery;
using GameOptimizer.Windows.Discovery;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// 扫描器逐条 / 逐来源异常边界（SCAN-01）：合法 JSON 中的非法路径字段只跳过该条清单、
/// 其余条目与来源照常返回；单来源注入异常不中止整体扫描，结构化来源错误随结果返回
/// （不把"扫描失败"伪装成"未发现"）；注册表键句柄经 using 释放（代码级核对，
/// 与卸载注册表扫描的既有写法一致）。全部在临时目录上运行。
/// </summary>
public sealed class WindowsGameInstallationScannerScanBoundaryTests : IDisposable
{
    private readonly string _root;

    public WindowsGameInstallationScannerScanBoundaryTests()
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

    private string CreateExe(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, string.Empty);
        return fullPath;
    }

    // ---- Epic：非法路径字段只跳过该条 ----

    [Fact]
    public void ResolveEpicExecutable_PathFieldWithNul_FoldsToNullInsteadOfThrowing()
    {
        // 合法 JSON + 非法路径字段：Path.GetFullPath 对含 NUL 的输入抛异常 —— 折算为 null（跳过该条），
        // 而不是中止整个 Epic 来源。
        Assert.Null(WindowsGameInstallationScanner.ResolveEpicExecutable(
            _root, "Game\u0000Binaries\\game.exe"));
        Assert.Null(WindowsGameInstallationScanner.ResolveEpicExecutable(
            "bad\u0000root", "game.exe"));
    }

    [Fact]
    public void ResolveEpicExecutable_ValidRelativePath_ReturnsFullPathWhenFileExists()
    {
        var exe = CreateExe(@"Game\Binaries\game.exe");

        var resolved = WindowsGameInstallationScanner.ResolveEpicExecutable(_root, @"Game/Binaries/game.exe");

        Assert.Equal(exe, resolved);
        // 文件不存在时同样返回 null（不产生候选）。
        Assert.Null(WindowsGameInstallationScanner.ResolveEpicExecutable(_root, @"Game/Binaries/missing.exe"));
    }

    // ---- Steam：非法 installDir 只跳过该条 ----

    [Fact]
    public void ScanSteamLibrary_ManifestWithInvalidInstallDir_SkipsOnlyThatManifest()
    {
        var steamApps = Path.Combine(_root, "steamapps");
        Directory.CreateDirectory(steamApps);
        var goodExe = CreateExe(@"steamapps\common\GoodGame\GoodGame.exe");
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_1.acf"), "\"name\" \"坏清单\" \"installdir\" \"bad\u0000dir\"");
        File.WriteAllText(Path.Combine(steamApps, "appmanifest_2.acf"), "\"name\" \"好游戏\" \"installdir\" \"GoodGame\"");

        var candidates = WindowsGameInstallationScanner.ScanSteamLibrary(_root);

        // 非法清单只影响自己：好清单的候选照常返回（修复前坏清单会中止整个库的扫描）。
        var candidate = Assert.Single(candidates);
        Assert.Equal("GoodGame.exe", candidate.Process);
        Assert.Equal(Path.GetDirectoryName(goodExe), candidate.InstallLocation);
    }

    // ---- 来源聚合：单来源异常不中止其余来源 ----

    [Fact]
    public void AggregateSources_ThrowsInOneSource_ReturnsOtherSourcesAndCarriesSourceError()
    {
        static GameInstallCandidate Candidate(string process) => new("名称", process, "来源", null);

        var result = WindowsGameInstallationScanner.AggregateSources(
            ("来源一", () => new[] { Candidate("a.exe") }),
            ("来源二", () => throw new InvalidOperationException("注入的来源级失败")),
            ("来源三", () => new[] { Candidate("b.exe"), Candidate("c.exe") }),
            ("来源四", () => Enumerable.Empty<GameInstallCandidate>()),
            ("来源五", () => new[] { Candidate("d.exe") }));

        // 其余四源的候选全部保留、顺序不变；失败来源留下结构化错误（不是"未发现"，也不抛出）。
        Assert.Equal(["a.exe", "b.exe", "c.exe", "d.exe"], result.Candidates.Select(c => c.Process));
        var error = Assert.Single(result.SourceErrors);
        Assert.Contains("来源二", error);
        Assert.Contains("注入的来源级失败", error);
    }

    [Fact]
    public void AggregateSources_AllSourcesHealthy_ReturnsNoSourceErrors()
    {
        var result = WindowsGameInstallationScanner.AggregateSources(
            ("来源一", () => new[] { new GameInstallCandidate("名称", "a.exe", "来源", null) }));

        Assert.Single(result.Candidates);
        Assert.Empty(result.SourceErrors);
    }
}
