using GameOptimizer.Core.Discovery;
using GameOptimizer.Windows.Discovery;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// SCAN-02 取消与进度契约（合成来源 / 临时目录，不触碰真实注册表与安装状态）：取消在来源之间
/// 与目录遍历中生效，<see cref="OperationCanceledException"/> 原样上抛 —— 既不进来源错误列表，
/// 也不被"根不可读即空"的逐条兜底吞掉；进度按固定来源顺序逐来源上报，失败来源也上报
/// （候选数 0），进度不缺段。
/// </summary>
public sealed class WindowsGameInstallationScannerScanCancellationTests : IDisposable
{
    private readonly string _root;

    public WindowsGameInstallationScannerScanCancellationTests()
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

    private static GameInstallCandidate Candidate(string process) => new("名称", process, "来源", null);

    /// <summary>同步进度记录（IProgress 直接回调，测试内确定性；可选在每次上报时执行动作）。</summary>
    private sealed class RecordingProgress(Action<GameScanProgress>? onReport = null) : IProgress<GameScanProgress>
    {
        public List<GameScanProgress> Reports { get; } = [];

        public void Report(GameScanProgress value)
        {
            Reports.Add(value);
            onReport?.Invoke(value);
        }
    }

    // ---- 来源之间的取消 ----

    [Fact]
    public void AggregateSources_PreCancelledToken_ThrowsBeforeFirstSourceRuns()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var invoked = new List<string>();

        Assert.Throws<OperationCanceledException>(() => WindowsGameInstallationScanner.AggregateSources(
            cts.Token,
            null,
            ("来源一", _ => { invoked.Add("来源一"); return new[] { Candidate("a.exe") }; })));

        // 取消发生在来源之间：第一个来源都未开始（SCAN-02 修复前来源间无取消点）。
        Assert.Empty(invoked);
    }

    [Fact]
    public void AggregateSources_CancelledAfterFirstProgressReport_StopsBeforeNextSource()
    {
        using var cts = new CancellationTokenSource();
        var invoked = new List<string>();
        var progress = new RecordingProgress(_ => cts.Cancel());

        Assert.Throws<OperationCanceledException>(() => WindowsGameInstallationScanner.AggregateSources(
            cts.Token,
            progress,
            ("来源一", _ => new[] { Candidate("a.exe") }),
            ("来源二", _ => { invoked.Add("来源二"); return new[] { Candidate("b.exe") }; })));

        // 第一来源的进度已上报且仍有效；第二个来源不再开始。
        var report = Assert.Single(progress.Reports);
        Assert.Equal("来源一", report.Source);
        Assert.Equal(1, report.TotalCandidates);
        Assert.Empty(invoked);
    }

    [Fact]
    public void AggregateSources_SourceThrowsOperationCanceled_RethrowsInsteadOfRecordingSourceError()
    {
        var invoked = new List<string>();
        var progress = new RecordingProgress();

        Assert.Throws<OperationCanceledException>(() => WindowsGameInstallationScanner.AggregateSources(
            CancellationToken.None,
            progress,
            ("来源一", _ => new[] { Candidate("a.exe") }),
            ("来源二", _ => throw new OperationCanceledException("令牌在来源枚举中触发")),
            ("来源三", _ => { invoked.Add("来源三"); return Array.Empty<GameInstallCandidate>(); })));

        // 取消不是来源级失败：不上报进度、不写错误列表、后续来源不再开始
        // （没有 OCE 例外分支时这里会被通用 catch 吞进来源错误并"正常返回"）。
        var report = Assert.Single(progress.Reports);
        Assert.Equal("来源一", report.Source);
        Assert.Empty(invoked);
    }

    // ---- 进度顺序 ----

    [Fact]
    public void AggregateSources_AllSourcesHealthy_ReportsProgressOncePerSourceInOrder()
    {
        var progress = new RecordingProgress();

        var result = WindowsGameInstallationScanner.AggregateSources(
            CancellationToken.None,
            progress,
            ("来源一", _ => new[] { Candidate("a.exe"), Candidate("b.exe") }),
            ("来源二", _ => Array.Empty<GameInstallCandidate>()),
            ("来源三", _ => new[] { Candidate("c.exe") }));

        Assert.Equal(["a.exe", "b.exe", "c.exe"], result.Candidates.Select(c => c.Process));
        Assert.Empty(result.SourceErrors);
        Assert.Equal(3, progress.Reports.Count);
        Assert.Equal(("来源一", 2, 2),
            (progress.Reports[0].Source, progress.Reports[0].CandidatesFromSource, progress.Reports[0].TotalCandidates));
        Assert.Equal(("来源二", 0, 2),
            (progress.Reports[1].Source, progress.Reports[1].CandidatesFromSource, progress.Reports[1].TotalCandidates));
        Assert.Equal(("来源三", 1, 3),
            (progress.Reports[2].Source, progress.Reports[2].CandidatesFromSource, progress.Reports[2].TotalCandidates));
    }

    [Fact]
    public void AggregateSources_FailingSourceBetweenHealthyOnes_ContinuesAndReportsZeroCandidates()
    {
        var progress = new RecordingProgress();

        var result = WindowsGameInstallationScanner.AggregateSources(
            CancellationToken.None,
            progress,
            ("来源一", _ => new[] { Candidate("a.exe") }),
            ("来源二", _ => throw new InvalidOperationException("注入的来源级失败")),
            ("来源三", _ => new[] { Candidate("b.exe") }));

        // 来源失败照旧隔离（SCAN-01 语义不变），其余来源继续；进度不缺段：失败来源也上报。
        Assert.Equal(["a.exe", "b.exe"], result.Candidates.Select(c => c.Process));
        var error = Assert.Single(result.SourceErrors);
        Assert.Contains("来源二", error);
        Assert.Equal(3, progress.Reports.Count);
        Assert.Equal(0, progress.Reports[1].CandidatesFromSource);
        Assert.Equal(1, progress.Reports[1].TotalCandidates);
        Assert.Equal(2, progress.Reports[2].TotalCandidates);
    }

    // ---- 目录遍历中的取消（公共 Scan 与逐来源原语） ----

    [Fact]
    public void Scan_PreCancelledToken_ThrowsBeforeTouchingRealSources()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // 聚合器的取消检查先于第一个真实来源（Epic 清单）执行：不触碰文件系统 / 注册表即中止。
        Assert.Throws<OperationCanceledException>(() => new WindowsGameInstallationScanner().Scan(cts.Token));
    }

    [Fact]
    public void CollectGameExecutables_PreCancelledToken_ThrowsInsteadOfReturningEmpty()
    {
        CreateExe(@"GameRoot\Binaries\Win64\Game.exe");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // 目录遍历的取消异常原样上抛：不被"根目录不可读即无候选"的兜底 catch 吞成空列表。
        Assert.Throws<OperationCanceledException>(() =>
            WindowsGameInstallationScanner.CollectGameExecutables(Path.Combine(_root, "GameRoot"), cts.Token));
    }

    [Fact]
    public void ScanSteamLibrary_CancelledDuringGameDirectoryWalk_ThrowsOutOfTheSource()
    {
        var steamApps = Path.Combine(_root, "steamapps");
        Directory.CreateDirectory(steamApps);
        CreateExe(@"steamapps\common\GoodGame\GoodGame.exe");
        File.WriteAllText(
            Path.Combine(steamApps, "appmanifest_1.acf"),
            "\"name\" \"好游戏\" \"installdir\" \"GoodGame\"");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // 清单解析的逐条兜底 catch 不得吞掉取消：目录扫描的 OCE 穿出 Steam 来源。
        Assert.Throws<OperationCanceledException>(() =>
            WindowsGameInstallationScanner.ScanSteamLibrary(_root, cts.Token));
    }

    private string CreateExe(string relativePath)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, string.Empty);
        return fullPath;
    }
}
