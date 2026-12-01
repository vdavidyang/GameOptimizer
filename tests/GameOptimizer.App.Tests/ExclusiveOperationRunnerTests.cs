using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 独占执行样板回归（MAINT-02）：四个页面 ViewModel 共用的忙碌门控、在途登记、异常折算与
/// 命令可用性刷新在此直接锁定；各页自己的文案仍由 <c>*ViewModelTests</c> 逐字锁定。
/// 全部经委托与内存计数观察，不触碰系统状态。
/// </summary>
public sealed class ExclusiveOperationRunnerTests
{
    /// <summary>样板的观察面：忙碌标志、用户提示文案与命令刷新次数。</summary>
    private sealed class Gate
    {
        public bool Busy { get; set; }

        public string? Message { get; set; }

        public int Notifies { get; private set; }

        public void Notify() => Notifies++;
    }

    [Fact]
    public async Task Busy_RejectsWithoutEnteringOperationOrRegisteringInFlight()
    {
        var tracker = new UiBusyTracker();
        var gate = new Gate { Busy = true };
        var runner = NewRunner(tracker, gate, () => true);

        var result = await runner.RunAsync("测试操作", async () =>
        {
            Assert.Fail("忙碌时不得进入操作体");
            return null;
        }, gate.Notify);

        Assert.Equal(ExclusiveOperationRunner.BusyRejectionMessage, result);
        Assert.True(gate.Busy);
        // UI-06：忙碌拒绝写入页面提示条（不再静默），由运行器的唯一实现负责。
        Assert.Equal(ExclusiveOperationRunner.BusyRejectionMessage, gate.Message);
        Assert.Equal(0, gate.Notifies);
        Assert.False(tracker.IsBusy);
    }

    [Fact]
    public async Task Success_GatesBusyAndRegistersInFlightOnlyForTheOperationBody()
    {
        var tracker = new UiBusyTracker();
        var gate = new Gate();
        var runner = NewRunner(tracker, gate, () => false);

        var result = await runner.RunAsync("测试操作", async () =>
        {
            Assert.True(gate.Busy);
            Assert.True(tracker.IsBusy);
            await Task.Yield();
            return "操作自报的错误";
        }, gate.Notify);

        // 操作自报的错误原样返回给调用方（对话框呈现），不写页面提示条。
        Assert.Equal("操作自报的错误", result);
        Assert.Null(gate.Message);
        Assert.False(gate.Busy);
        Assert.False(tracker.IsBusy);
        Assert.Equal(2, gate.Notifies);
    }

    [Fact]
    public async Task Exception_FoldedIntoSharedWordingAndReleasesGate()
    {
        var tracker = new UiBusyTracker();
        var gate = new Gate();
        var runner = NewRunner(tracker, gate, () => false);

        var result = await runner.RunAsync("测试操作", async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("boom");
        }, gate.Notify);

        Assert.Equal("boom", result);
        Assert.Equal("操作失败：测试操作 —— boom", gate.Message);
        Assert.False(gate.Busy);
        Assert.False(tracker.IsBusy);
        Assert.Equal(2, gate.Notifies);
    }

    [Fact]
    public async Task FailureMessageOverride_KeepsThePageOwnWording()
    {
        var tracker = new UiBusyTracker();
        var gate = new Gate();
        var runner = NewRunner(tracker, gate, () => false);

        var result = await runner.RunAsync("状态刷新", async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException("boom");
        }, failureMessage: message => $"状态刷新失败：{message}");

        Assert.Equal("状态刷新失败：boom", gate.Message);
        Assert.Equal("boom", result);
        Assert.False(gate.Busy);
        Assert.False(tracker.IsBusy);
        // 未传刷新回调的调用点（状态刷新 / 日志读取）保持原样：不刷新命令可用性。
        Assert.Equal(0, gate.Notifies);
    }

    [Fact]
    public async Task RejectedOperation_LeavesTheInFlightCounterForTheWindowCloseGate()
    {
        // 忙碌拒绝不登记在途：MainWindow 的延迟关闭只等真正在执行的操作。
        var tracker = new UiBusyTracker();
        var scope = tracker.Begin();
        var gate = new Gate { Busy = true };
        var runner = NewRunner(tracker, gate, () => true);

        var result = await runner.RunAsync("测试操作", () => throw new InvalidOperationException("不得进入"));

        Assert.Equal(ExclusiveOperationRunner.BusyRejectionMessage, result);
        Assert.True(gate.Busy);
        Assert.Equal(ExclusiveOperationRunner.BusyRejectionMessage, gate.Message);
        // 拒绝路径不额外登记在途：仍只有本用例自己登记的那一个。
        Assert.True(tracker.IsBusy);
        scope.Dispose();
        Assert.False(tracker.IsBusy);
    }

    private static ExclusiveOperationRunner NewRunner(UiBusyTracker tracker, Gate gate, Func<bool> isBusy) =>
        new(tracker, NullLogger.Instance, isBusy, value => gate.Busy = value, text => gate.Message = text);
}
