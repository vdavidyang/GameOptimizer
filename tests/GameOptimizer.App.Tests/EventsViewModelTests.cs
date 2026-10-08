using System.Globalization;
using GameOptimizer.App.ViewModels;
using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 优化事件面板交互回归（FEAT-01）：事件 → 面板条目的字段映射、最新在前的排序、脱敏开关、
/// 空记录与读取失败的呈现、忙碌门控，以及"本页只读"的边界。
/// 事件源是内存假件，不触碰真实 %ProgramData% 与真实记录文件。
/// </summary>
public sealed class EventsViewModelTests
{
    private static readonly DateTimeOffset Base = new(2026, 10, 8, 9, 0, 0, TimeSpan.FromHours(8));

    private static OptimizationEvent Entry(
        string operation,
        string target,
        int processId,
        OperationStatus status,
        int offsetSeconds = 0) =>
        new(Base.AddSeconds(offsetSeconds), operation, target, processId, status);

    /// <summary>期望文本与实现同一折算（本地墙钟 + 固定模式）；本用例锁的是"呈现的是这条事件的时刻"。</summary>
    private static string Local(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Refresh_MapsEveryFieldAndPutsTheNewestEventFirst()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.AddRange([
            Entry("optimize-anticheat", "反作弊", 100, OperationStatus.Succeeded, offsetSeconds: 0),
            Entry("optimize-game-affinity", "英雄联盟", 0, OperationStatus.Skipped, offsetSeconds: 40),
            Entry("optimize-anticheat", "SGuard", 300, OperationStatus.Failed, offsetSeconds: 20),
        ]);
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(
            [
                new OptimizationEventItem(Local(Base.AddSeconds(40)), "游戏相关性", "英雄联盟", "—", "跳过"),
                new OptimizationEventItem(Local(Base.AddSeconds(20)), "反作弊优化", "SGuard", "300", "失败"),
                new OptimizationEventItem(Local(Base), "反作弊优化", "反作弊", "100", "已应用"),
            ],
            vm.Events);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task Refresh_KeepsWriteOrderForEventsSharingOneTimestamp()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        // 同一次回调里多条事件的时刻可能相同（系统时钟精度低于逐条写入的速度）。
        events.Events.AddRange([
            Entry("optimize-anticheat", "先写的", 1, OperationStatus.Succeeded),
            Entry("optimize-anticheat", "后写的", 2, OperationStatus.Succeeded),
        ]);
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(["先写的", "后写的"], vm.Events.Select(e => e.Target));
    }

    [Fact]
    public async Task Refresh_AsksWithThePageCapacity()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal(EventsViewModel.MaxEvents, events.LastReadMaxCount);
    }

    [Fact]
    public async Task Refresh_EmptyRecord_ExplainsHowEventsAreProduced()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateEventsViewModel(new FakeOptimizationEventLog(), new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(vm.Events);
        Assert.Contains("尚无事件记录", vm.EventSourceText);
    }

    [Fact]
    public async Task RefusalEvent_RendersAsOneCallbackWideRow()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("optimize-anticheat", string.Empty, 0, OperationStatus.Failed));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        // 结构性拒绝在记录里没有目标与 PID；面板必须把它与"回调没跑"区分开。
        Assert.Equal(EventsViewModel.CallbackWideTarget, vm.Events.Single().Target);
        Assert.Equal("—", vm.Events.Single().ProcessId);
    }

    [Fact]
    public async Task EnumerationFailedEvent_RendersAsFailureNotNotFound()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("optimize-anticheat", "反作弊", 0, OperationStatus.EnumerationFailed));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        // ERR-01 同一口径在面板侧的延伸：无法判定不能写成"未找到"。
        Assert.Equal("进程枚举失败", vm.Events.Single().Result);
        Assert.DoesNotContain("未找到", vm.Events.Single().Result);
    }

    [Fact]
    public async Task UnknownOperationName_IsShownVerbatimInsteadOfBeingGuessed()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("future-callback-command", "反作弊", 5, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("future-callback-command", vm.Events.Single().Operation);
    }

    [Fact]
    public async Task MaskingSwitch_HidesProcessIdWithoutReadingAgain()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("optimize-anticheat", "反作弊", 4021, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("4021", vm.Events.Single().ProcessId);

        vm.MaskSensitiveInfo = true;

        Assert.Equal("已隐藏", vm.Events.Single().ProcessId);
        // 脱敏只重画，不再读文件；目标名与结局仍可见（面板要能用）。
        Assert.Equal(1, events.ReadCalls);
        Assert.Equal("反作弊", vm.Events.Single().Target);

        vm.MaskSensitiveInfo = false;

        Assert.Equal("4021", vm.Events.Single().ProcessId);
        Assert.Equal(1, events.ReadCalls);
    }

    [Fact]
    public async Task Refresh_WhileBusy_SecondRefreshDoesNotReadAgain()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog { ReadGate = new ManualResetEventSlim(false) };
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        var first = vm.RefreshCommand.ExecuteAsync(null);
        // IsBusy 在同步前缀就置位，早于 Task.Run 里的读取真正开始 —— 以"读取已进入"为同步点。
        await TestWait.UntilAsync(() => events.ReadCalls == 1, "读取已进入");

        Assert.True(vm.IsBusy);
        Assert.True(harness.Tracker.IsBusy);
        Assert.False(vm.RefreshCommand.CanExecute(null));
        vm.RefreshCommand.Execute(null);
        Assert.Equal(1, events.ReadCalls);

        events.ReadGate!.Set();
        await first;

        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
        Assert.Equal(1, events.ReadCalls);
    }

    [Fact]
    public async Task Refresh_ReadFailure_FoldedIntoPageWordingAndReleasesGate()
    {
        var harness = new AppTestHarness();
        // "读不到"不能折算成"没有事件"（ERR-01 同一口径）。
        var events = new FakeOptimizationEventLog { FailWith = new UnauthorizedAccessException("拒绝访问") };
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("读取优化事件失败：拒绝访问", vm.LastMessage);
        Assert.Empty(vm.Events);
        Assert.False(vm.IsBusy);
        Assert.False(harness.Tracker.IsBusy);
    }

    [Fact]
    public async Task Panel_NeverWritesTheEventRecord()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("optimize-anticheat", "反作弊", 1, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);
        vm.MaskSensitiveInfo = true;
        await vm.RefreshCommand.ExecuteAsync(null);

        // 边界：只读展示 —— 面板没有任何写事件记录（即写系统状态）的入口。
        Assert.Equal(0, events.AppendCalls);
    }
}
