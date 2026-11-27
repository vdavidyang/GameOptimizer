using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 日志页交互回归（MAINT-02 新增覆盖）：日志来源切换、尾部读取与读取失败的文案折算，
/// 全部走共享独占执行样板；路径为用例自建的临时目录，不触碰 %ProgramData%。
/// </summary>
public sealed class LogViewModelTests : IDisposable
{
    private readonly FakeGameDataLocations _locations = new();

    [Fact]
    public async Task Load_WithoutSource_KeepsPlaceholderAndBusyReleased()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);

        await vm.LoadSelectedCommand.ExecuteAsync(null);

        Assert.Equal("选择日志来源后加载…", vm.LogContent);
        Assert.Empty(vm.LogPathText);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task Load_MissingLogFile_ReportsNotCreatedYet()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent == "日志文件尚不存在", "GUI 日志缺失提示");

        Assert.Equal(_locations.GuiLogPath, vm.LogPathText);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);

        // 切到 Worker 日志只换路径来源（同样未创建）。
        vm.SelectedLogIndex = 1;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.StartsWith("日志文件尚不存在"), "Worker 日志缺失提示");
        Assert.Equal(_locations.WorkerLogPath, vm.LogPathText);
    }

    [Fact]
    public async Task Load_ExistingLogs_ShowTailOfTheSelectedSource()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        Directory.CreateDirectory(_locations.LogsDirectory);
        File.WriteAllLines(_locations.GuiLogPath, ["GUI 第一行", "GUI 第二行"]);
        File.WriteAllLines(_locations.WorkerLogPath, ["Worker 第一行"]);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent == $"GUI 第一行{Environment.NewLine}GUI 第二行", "GUI 日志尾部");

        vm.SelectedLogIndex = 1;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent == "Worker 第一行", "Worker 日志尾部");

        Assert.Equal(_locations.WorkerLogPath, vm.LogPathText);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task Load_ReadFailure_FoldedIntoPageWordingAndReleasesGate()
    {
        var harness = new AppTestHarness();
        // 独占句柄占用日志文件（FileShare.None）：日志页的 FileShare.ReadWrite 打开必然失败（确定性故障注入）。
        Directory.CreateDirectory(_locations.LogsDirectory);
        File.WriteAllText(_locations.GuiLogPath, "占用中的日志");
        using var blocker = new FileStream(_locations.GuiLogPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var vm = harness.CreateLogViewModel(_locations);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.StartsWith("读取日志失败："), "读取失败折算");

        Assert.StartsWith("读取日志失败：", vm.LogContent);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.True(vm.LoadSelectedCommand.CanExecute(null));

        // FEAT-26：读取失败清空已读尾部，筛选状态行归零（不把失败文本伪装成筛选结果）。
        vm.KeywordFilter = "任意";
        Assert.Equal(string.Empty, vm.FilterSummaryText);
    }

    // ---- FEAT-26 级别 / 关键字过滤：纯客户端重画（不重读文件），哨兵单行不过滤 ----

    /// <summary>混合级别的行尾（WARN 块带异常堆栈延续行）：级别阈值重画即时完成（无 IO、无忙碌）。</summary>
    [Fact]
    public async Task LevelFilter_RedrawsImmediatelyFromTheLoadedTail_KeepingKeptBlocksStacks()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        Directory.CreateDirectory(_locations.LogsDirectory);
        var info = "[2026-11-20 14:30:00.000] [INFO] [GameOptimizer.Test] 常规";
        var warn = "[2026-11-20 14:30:01.000] [WARN] [GameOptimizer.Test] 轮转失败";
        var stack = "   at GameOptimizer.Core.Logging.FileLogger.Write()";
        var error = "[2026-11-20 14:30:02.000] [ERROR] [GameOptimizer.Test] 写入失败";
        File.WriteAllLines(_locations.GuiLogPath, [info, warn, stack, error]);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.Contains("常规", StringComparison.Ordinal), "GUI 日志尾部");

        vm.SelectedLevelIndex = 2; // [WARN] 及以上

        // 过滤是已读尾部上的纯重画：无 await、无忙碌、内容已变。
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.Equal($"{warn}{Environment.NewLine}{stack}{Environment.NewLine}{error}", vm.LogContent);
        Assert.Contains("已显示 3 / 4 行（[WARN] 及以上）", vm.FilterSummaryText, StringComparison.Ordinal);
        Assert.DoesNotContain(info, vm.LogContent, StringComparison.Ordinal);
    }

    /// <summary>关键字过滤：大小写不敏感的整行匹配；组合条件需要同时满足。</summary>
    [Fact]
    public async Task KeywordFilter_CaseInsensitive_WithSummaryShowingBothConditions()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        Directory.CreateDirectory(_locations.LogsDirectory);
        var first = "[2026-11-20 14:30:00.000] [INFO] [GameOptimizer.Test] 订阅核对完成";
        var second = "[2026-11-20 14:30:01.000] [ERROR] [GameOptimizer.Test] SUBSCRIPTION reconciled";
        File.WriteAllLines(_locations.WorkerLogPath, [first, second]);

        vm.SelectedLogIndex = 1;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.Contains("SUBSCRIPTION", StringComparison.Ordinal), "Worker 日志尾部");

        vm.KeywordFilter = "subscription";

        Assert.Equal(second, vm.LogContent);
        Assert.Contains("已显示 1 / 2 行", vm.FilterSummaryText, StringComparison.Ordinal);
        Assert.Contains("关键字 \"subscription\"", vm.FilterSummaryText, StringComparison.Ordinal);

        vm.SelectedLevelIndex = 1; // [INFO] 及以上 + 关键字（组合条件）
        Assert.Contains("已显示 1 / 2 行（[INFO] 及以上 · 关键字 \"subscription\"）", vm.FilterSummaryText, StringComparison.Ordinal);
        Assert.Equal(second, vm.LogContent);
    }

    /// <summary>清除关键字回到显示全部；无条件时状态行说明"显示全部"。</summary>
    [Fact]
    public async Task ClearingFilters_RestoresTheFullTailWithAnAllShownSummary()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        Directory.CreateDirectory(_locations.LogsDirectory);
        var info = "[2026-11-20 14:30:00.000] [INFO] [GameOptimizer.Test] 常规";
        File.WriteAllLines(_locations.GuiLogPath, [info]);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.Contains("常规", StringComparison.Ordinal), "GUI 日志尾部");
        Assert.Contains("已加载 1 / 400 行（显示全部）", vm.FilterSummaryText, StringComparison.Ordinal);

        vm.KeywordFilter = "不命中";
        Assert.Empty(vm.LogContent);

        vm.KeywordFilter = string.Empty;
        Assert.Equal(info, vm.LogContent);
        Assert.Contains("显示全部", vm.FilterSummaryText, StringComparison.Ordinal);
    }

    /// <summary>"日志文件尚不存在 / 为空"的哨兵单行不是日志行：设置了过滤也不过滤、如实呈现。</summary>
    [Fact]
    public async Task SentinelLines_BypassTheFilterAndStayVisible()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent == "日志文件尚不存在", "GUI 日志缺失提示");

        vm.SelectedLevelIndex = 3; // [ERROR] 及以上

        Assert.Equal("日志文件尚不存在", vm.LogContent);
    }

    // ---- TEST-07 命令矩阵补齐：尾部截断与读取失败折算 ----

    [Fact]
    public async Task Load_LogLargerThanMaxLines_ShowsOnlyTheLastTail()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        Directory.CreateDirectory(_locations.LogsDirectory);
        File.WriteAllLines(_locations.GuiLogPath,
            Enumerable.Range(1, LogViewModel.MaxLines + 5).Select(i => $"行{i}"));

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.Contains("行405"), "尾部加载完成");

        var lines = vm.LogContent.Split(Environment.NewLine);
        Assert.Equal(LogViewModel.MaxLines, lines.Length);
        Assert.Equal("行6", lines[0]);
        Assert.Equal("行405", lines[^1]);
        Assert.Contains($"已加载 {LogViewModel.MaxLines} / {LogViewModel.MaxLines} 行（显示全部）", vm.FilterSummaryText);
    }

    [Fact]
    public async Task Load_UnreadableLogPath_FoldsToFailureTextAndReleasesGate()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateLogViewModel(_locations);
        // 另一个写者以 FileShare.None 独占持有日志文件：File.Exists 为真，FileStream 打开必然
        // 共享冲突（确定性读取失败，与 ReliableFileAppender 的写者竞争用例同口径）。
        Directory.CreateDirectory(_locations.LogsDirectory);
        File.WriteAllText(_locations.GuiLogPath, "[2026-11-28 10:00:00.000] [INFO] [测试] 行");
        using var blocker = new FileStream(_locations.GuiLogPath, FileMode.Open, FileAccess.Read, FileShare.None);

        vm.SelectedLogIndex = 0;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.StartsWith("读取日志失败："), "读取失败折算");

        Assert.False(harness.Tracker.IsBusy);
        Assert.False(vm.IsBusy);
        Assert.Equal(string.Empty, vm.FilterSummaryText);
        Assert.Equal(_locations.GuiLogPath, vm.LogPathText);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_locations.DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响结论。
        }
    }
}
