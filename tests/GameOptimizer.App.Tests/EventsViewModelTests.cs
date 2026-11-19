using System.Globalization;
using GameOptimizer.App.ViewModels;
using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 优化事件面板交互回归（FEAT-01、FEAT-09）：事件 → 会话卡片 → 面板条目的字段映射、
/// 会话与目标组的排序、脱敏开关、空记录与读取失败的呈现、忙碌门控，以及"本页只读"的边界。
/// 会话分组本身由 Core 纯函数用例锁定；这里锁定视图模型对分组模型的消费与呈现文本。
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

    private static string LocalClock(DateTimeOffset timestamp) =>
        timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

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

        // 三条都在空闲窗口内：一张会话卡片，会话内逐条最新在前；摘要列出目标聚类与结局计数。
        var card = Assert.Single(vm.Sessions);
        Assert.Equal(
            [
                new OptimizationEventItem(Local(Base.AddSeconds(40)), "游戏相关性", "英雄联盟", "—", "跳过"),
                new OptimizationEventItem(Local(Base.AddSeconds(20)), "反作弊优化", "SGuard", "300", "失败"),
                new OptimizationEventItem(Local(Base), "反作弊优化", "反作弊", "100", "已应用"),
            ],
            card.Items);
        Assert.Equal($"{Local(Base)} ~ {LocalClock(Base.AddSeconds(40))}", card.TimeRange);
        Assert.Equal("反作弊 · SGuard · 英雄联盟 · 事件 3 条 · 成功 1 · 跳过 1 · 失败 1", card.Summary);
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

        Assert.Equal(["先写的", "后写的"], Assert.Single(vm.Sessions).Items.Select(e => e.Target));
    }

    [Fact]
    public async Task Refresh_GroupsSessionsByTheIdleWindowAndPutsTheNewestFirst()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.AddRange([
            Entry("optimize-game-affinity", "游戏一", 1, OperationStatus.Succeeded, offsetSeconds: 0),
            Entry("optimize-anticheat", "SGuard", 2, OperationStatus.Succeeded, offsetSeconds: 10),
            Entry("restore-power-plan", string.Empty, 0, OperationStatus.Succeeded, offsetSeconds: 600),
        ]);
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        // 会话最新在前：相隔 10 分钟的游戏退出还原是独立会话，不并回启动会话。
        Assert.Equal(2, vm.Sessions.Count);
        var restore = vm.Sessions[0];
        Assert.Equal(Local(Base.AddSeconds(600)), restore.TimeRange);
        Assert.Equal($"{EventsViewModel.CallbackWideTarget} · 事件 1 条 · 成功 1", restore.Summary);
        Assert.Equal(EventsViewModel.CallbackWideTarget, restore.Items.Single().Target);
        Assert.Equal("已还原", restore.Items.Single().Result);

        var launch = vm.Sessions[1];
        Assert.Equal($"{Local(Base)} ~ {LocalClock(Base.AddSeconds(10))}", launch.TimeRange);
        Assert.Equal("游戏一 · SGuard · 事件 2 条 · 成功 2", launch.Summary);
        Assert.Equal(["SGuard", "游戏一"], launch.Items.Select(e => e.Target));
    }

    /// <summary>FEAT-13：启动激活回调按回调整体呈现，"成功"映射为"已激活"（与退出还原的"已还原"分开）。</summary>
    [Fact]
    public async Task Refresh_ActivatePowerPlanEntry_ShowsCallbackWideRowWithActivatedResult()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("activate-power-plan", string.Empty, 0, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        var session = Assert.Single(vm.Sessions);
        var item = Assert.Single(session.Items);
        Assert.Equal("游戏启动激活", item.Operation);
        Assert.Equal("已激活", item.Result);
    }

    [Fact]
    public async Task Refresh_ActivatePowerPlanSkippedEntry_ShowsSkippedResult()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("activate-power-plan", string.Empty, 0, OperationStatus.Skipped));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("跳过", Assert.Single(Assert.Single(vm.Sessions).Items).Result);
    }

    [Fact]
    public async Task Refresh_WithinOneSessionPutsRowsNewestFirstAndListsTargetsInTheSummary()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.AddRange([
            Entry("optimize-game-affinity", "游戏一", 1, OperationStatus.Succeeded, offsetSeconds: 0),
            Entry("optimize-anticheat", "SGuard", 2, OperationStatus.Succeeded, offsetSeconds: 10),
            Entry("optimize-game-affinity", "游戏一", 3, OperationStatus.Succeeded, offsetSeconds: 20),
        ]);
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        // 会话内逐条最新在前；目标聚类在摘要里列名，同一进程的两次回调各占一行。
        var card = Assert.Single(vm.Sessions);
        Assert.Equal(
            [Local(Base.AddSeconds(20)), Local(Base.AddSeconds(10)), Local(Base)],
            card.Items.Select(e => e.Time));
        Assert.Equal(["游戏一", "SGuard", "游戏一"], card.Items.Select(e => e.Target));
        Assert.Equal("游戏一 · SGuard · 事件 3 条 · 成功 3", card.Summary);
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
    public async Task Refresh_EmptyRecord_ShowsNoEvents()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateEventsViewModel(new FakeOptimizationEventLog(), new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Empty(vm.Sessions);
        Assert.Contains("尚无事件记录", vm.EventSourceText);
    }

    [Fact]
    public async Task EventSourceText_StatesTheApproximateWindowAndRuleVersion()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("optimize-anticheat", "反作弊", 1, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        // 会话按时间窗近似 —— 页头必须如实标注"约"与规则版本，不能让用户以为精确定位了游戏会话。
        Assert.Contains("归为 1 个会话", vm.EventSourceText);
        Assert.Contains("约 2 分钟", vm.EventSourceText);
        Assert.Contains("规则 v1", vm.EventSourceText);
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
        var item = Assert.Single(Assert.Single(vm.Sessions).Items);
        Assert.Equal(EventsViewModel.CallbackWideTarget, item.Target);
        Assert.Equal("—", item.ProcessId);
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
        var item = Assert.Single(Assert.Single(vm.Sessions).Items);
        Assert.Equal("进程枚举失败", item.Result);
        Assert.DoesNotContain("未找到", item.Result);
    }

    [Fact]
    public async Task UnknownOperationName_IsShownVerbatimInsteadOfBeingGuessed()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("future-callback-command", "反作弊", 5, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.Equal("future-callback-command", Assert.Single(vm.Sessions).Items.Single().Operation);
    }

    [Fact]
    public async Task MaskingSwitch_HidesProcessIdWithoutReadingAgain()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        events.Events.Add(Entry("optimize-anticheat", "反作弊", 4021, OperationStatus.Succeeded));
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());
        await vm.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("4021", vm.Sessions.Single().Items.Single().ProcessId);

        vm.MaskSensitiveInfo = true;

        Assert.Equal("已隐藏", vm.Sessions.Single().Items.Single().ProcessId);
        // 脱敏只重画，不再读文件；目标名与结局仍可见（面板要能用）。
        Assert.Equal(1, events.ReadCalls);
        Assert.Equal("反作弊", vm.Sessions.Single().Items.Single().Target);

        vm.MaskSensitiveInfo = false;

        Assert.Equal("4021", vm.Sessions.Single().Items.Single().ProcessId);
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
        Assert.Empty(vm.Sessions);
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

    // ---- FEAT-22 优化效果摘要卡：与既有会话卡片同源（同一批已读尾部），统计行只含计数与命令名 ----

    /// <summary>统计窗口以"现在"为基准，用相对时刻构造事件（Entry 的固定 Base 已落在 30 天窗口外）。</summary>
    private static OptimizationEvent RecentEntry(
        string operation,
        string target,
        int processId,
        OperationStatus status,
        TimeSpan beforeNow) =>
        new(DateTimeOffset.Now - beforeNow, operation, target, processId, status);

    [Fact]
    public async Task Refresh_StatsCardSummarizesWindowsAndLastSession_WithoutTargetsOrPids()
    {
        var harness = new AppTestHarness();
        var events = new FakeOptimizationEventLog();
        // 记录顺序（旧→新）：一条 20 天前的退出还原 + 近 7 天的四条（30 秒内同属一次会话）。
        events.Events.AddRange(
        [
            RecentEntry("restore-power-plan", string.Empty, 0, OperationStatus.Succeeded, TimeSpan.FromDays(20)),
            RecentEntry("optimize-anticheat", "SGuard", 4242, OperationStatus.Succeeded, TimeSpan.FromSeconds(30)),
            RecentEntry("optimize-anticheat", "反作弊", 0, OperationStatus.EnumerationFailed, TimeSpan.FromSeconds(20)),
            RecentEntry("optimize-game-affinity", "英雄联盟", 0, OperationStatus.Skipped, TimeSpan.FromSeconds(10)),
            RecentEntry("optimize-anticheat", "SGuard", 0, OperationStatus.Succeeded, TimeSpan.Zero),
        ]);
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.HasStats);
        Assert.Equal(4, vm.StatsLines.Count);
        // 近 7 天：枚举失败计入失败（ERR-02），命令按首次出现顺序分列，命令名用本页既有映射。
        Assert.Equal("近 7 天：事件 4 · 成功 2 · 跳过 1 · 失败 1（反作弊优化 3（成功 2 · 失败 1） · 游戏相关性 1（跳过 1））", vm.StatsLines[0]);
        Assert.Equal("近 30 天：事件 5 · 成功 3 · 跳过 1 · 失败 1（游戏退出还原 1（成功 1） · 反作弊优化 3（成功 2 · 失败 1） · 游戏相关性 1（跳过 1））", vm.StatsLines[1]);
        // 最近一次会话是近 7 天的四条（20 天前那条是更早的独立会话）；只有计数，不列目标。
        Assert.Matches("^最近一次会话：.+ · 事件 4 条 · 成功 2 · 跳过 1 · 失败 1$", vm.StatsLines[2]);
        Assert.Contains("统计口径：基于最近 5 条事件（读取上限 200 条）", vm.StatsLines[3]);
        // 隐私口径：统计卡不含 PID 与目标名明细（保留在会话卡片层）。
        Assert.DoesNotContain(vm.StatsLines, line => line.Contains("4242") || line.Contains("SGuard") || line.Contains("英雄联盟"));
        // 会话卡片层照旧携带明细（"数字与既有会话卡片同源"的另一面）。
        Assert.Contains(vm.Sessions.Select(card => card.Summary), summary => summary.Contains("SGuard"));
    }

    [Fact]
    public async Task Refresh_EmptyRecord_ShowsStatsEmptyState()
    {
        var harness = new AppTestHarness();
        // 文件缺失与空文件按"尚无事件记录"折算（IOptimizationEventLog 契约），统计卡如实呈现空态。
        var vm = harness.CreateEventsViewModel(new FakeOptimizationEventLog(), new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.True(vm.HasStats);
        Assert.Equal(["尚无事件记录：近 7 天 / 30 天暂无统计数据"], vm.StatsLines);
    }

    [Fact]
    public async Task Refresh_ReadFailure_StatsCardStaysHidden()
    {
        var harness = new AppTestHarness();
        // "读不到"不能折算成"没有事件"（ERR-01 同口径）：读取失败时统计卡不出现。
        var events = new FakeOptimizationEventLog { FailWith = new UnauthorizedAccessException("拒绝访问") };
        var vm = harness.CreateEventsViewModel(events, new FakeGameDataLocations());

        await vm.RefreshCommand.ExecuteAsync(null);

        Assert.False(vm.HasStats);
        Assert.Empty(vm.StatsLines);
        Assert.Equal("读取优化事件失败：拒绝访问", vm.LastMessage);
    }

    [Fact]
    public async Task MaskToggle_BeforeFirstRefresh_StatsCardStaysHidden()
    {
        var harness = new AppTestHarness();
        var vm = harness.CreateEventsViewModel(new FakeOptimizationEventLog(), new FakeGameDataLocations());

        // 切脱敏触发重画，但尚未成功读取过 —— 统计卡不因重画而凭空出现。
        vm.MaskSensitiveInfo = true;

        Assert.False(vm.HasStats);
        Assert.Empty(vm.StatsLines);
    }
}
