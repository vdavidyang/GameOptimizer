using GameOptimizer.App.Tests.TestInfrastructure;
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
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent == "（日志文件尚不存在）", "GUI 日志缺失提示");

        Assert.Equal(_locations.GuiLogPath, vm.LogPathText);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);

        // 切到 Worker 日志只换路径来源（同样未创建）。
        vm.SelectedLogIndex = 1;
        await TestWait.UntilAsync(() => !vm.IsBusy && vm.LogContent.StartsWith("（日志文件尚不存在）"), "Worker 日志缺失提示");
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
