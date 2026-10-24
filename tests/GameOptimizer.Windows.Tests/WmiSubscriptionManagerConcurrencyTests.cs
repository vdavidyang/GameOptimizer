using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// CONC-01：WmiSubscriptionManager 公共方法的单入口互斥语义（确定性，不触真实 WMI）。
/// 经内部接缝注入可替换的原始操作实现：用"全部任务已发起"倒计时让首个进入操作体的调用
/// 等待其余并发调用全部到达 —— 若互斥失效，其余调用此刻已并发进入操作体（并发深度 &gt;1
/// 立即失败）；若互斥生效，其余调用阻塞在门闩上，并发深度恒为 1。另锁定跨方法共用同一
/// 门闩、失败结果 / 异常穿透，以及异常路径门闩释放（后续调用不被卡死）。
/// </summary>
public sealed class WmiSubscriptionManagerConcurrencyTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HoldTimeout = TimeSpan.FromSeconds(10);

    private static WmiSubscriptionRequest SampleRequest() => new()
    {
        FilterName = "filter",
        ConsumerName = "consumer",
        Query = "SELECT * FROM __InstanceCreationEvent",
        ConsumerCommandLineTemplate = "cmd",
    };

    [Fact]
    public async Task Create_ConcurrentCalls_AreSerializedToSingleEntry()
    {
        const int concurrency = 8;
        var fake = new FakeOperations();
        var allLaunched = new CountdownEvent(concurrency);
        var launchCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.CreateHold = launchCompleted.Task;

        var manager = new WmiSubscriptionManager(fake);
        var tasks = Enumerable.Range(0, concurrency).Select(_ => Task.Run(() =>
        {
            // 先登记"任务已发起"再调用：互斥生效时其余任务阻塞在门闩上，
            // 首个进入操作体的调用据此等到"全部已发起"信号后放行。
            if (allLaunched.Signal())
            {
                launchCompleted.TrySetResult();
            }

            return manager.Create(SampleRequest());
        })).ToArray();

        var results = await Task.WhenAll(tasks).WaitAsync(CompletionTimeout);
        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Equal(concurrency, fake.TotalEntries);
        Assert.False(fake.SawConcurrentEntry, "观察到并发深度大于 1，互斥失效");
    }

    [Fact]
    public async Task InspectHoldingGate_BlocksCreate_UntilReleased()
    {
        var fake = new FakeOperations();
        var releaseInspect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.InspectHold = releaseInspect.Task;

        var manager = new WmiSubscriptionManager(fake);
        var inspectEntered = fake.InspectEntered.Task;
        var inspectTask = Task.Run(() => manager.Inspect("filter", "consumer"));
        var createTask = Task.Run(async () =>
        {
            // 先等 Inspect 进入操作体（门闩被持有）再发起 Create，消除"谁先进门"的调度竞态。
            await inspectEntered.WaitAsync(HoldTimeout);
            return manager.Create(SampleRequest());
        });

        await inspectEntered.WaitAsync(HoldTimeout);
        Assert.False(fake.CreateEntered.Task.IsCompleted, "Create 在 Inspect 持有门闩期间进入了操作体（互斥失效）");

        releaseInspect.TrySetResult();
        await Task.WhenAll(inspectTask, createTask).WaitAsync(CompletionTimeout);
        Assert.False(fake.SawConcurrentEntry, "观察到并发深度大于 1，互斥失效");
    }

    [Fact]
    public void Methods_ForwardArgumentsAndResultsToOperations()
    {
        var fake = new FakeOperations();
        var manager = new WmiSubscriptionManager(fake);

        var state = manager.Inspect("filter", "consumer");
        Assert.Equal("filter", state.FilterName);
        Assert.Equal("consumer", state.ConsumerName);

        Assert.True(manager.Create(SampleRequest()).Succeeded);
        Assert.True(manager.Remove("filter", "consumer").Succeeded);
        Assert.Equal(3, fake.TotalEntries);
    }

    [Fact]
    public async Task Create_FailingOperation_PropagatesResultAndReleasesGate()
    {
        var fake = new FakeOperations { CreateResult = WmiOperationResult.Fail("创建筛选器失败") };
        var manager = new WmiSubscriptionManager(fake);

        var failed = manager.Create(SampleRequest());
        Assert.False(failed.Succeeded);
        Assert.Equal("创建筛选器失败", failed.Error);

        fake.CreateResult = WmiOperationResult.Ok;
        var second = await Task.Run(() => manager.Create(SampleRequest())).WaitAsync(CompletionTimeout);
        Assert.True(second.Succeeded, "失败结果后门闩应仍可用");
        Assert.Equal(2, fake.TotalEntries);
    }

    [Fact]
    public async Task Create_ThrowingOperation_PropagatesExceptionAndReleasesGate()
    {
        var fake = new FakeOperations { CreateException = new InvalidOperationException("WMI 不可用") };
        var manager = new WmiSubscriptionManager(fake);

        Assert.Throws<InvalidOperationException>(() => manager.Create(SampleRequest()));

        // 异常路径必须释放门闩：下一次调用带超时等待，若门闩未释放此处超时失败而非挂死。
        fake.CreateException = null;
        var second = await Task.Run(() => manager.Create(SampleRequest())).WaitAsync(CompletionTimeout);
        Assert.True(second.Succeeded);
        Assert.Equal(2, fake.TotalEntries);
    }

    /// <summary>
    /// RES-01：门闩被长期持有时，写入方按上限返回结构化失败而不是无限挂起，
    /// 且超时的写入不进入操作体（零 WMI 调用）；门闩释放后后续调用照常进入。
    /// </summary>
    [Fact]
    public async Task Create_GateHeldPastTimeout_FailsWithoutEnteringOperation()
    {
        var fake = new FakeOperations();
        var releaseInspect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.InspectHold = releaseInspect.Task;

        var manager = new WmiSubscriptionManager(fake, stateLock: null, gateWaitTimeout: TimeSpan.FromMilliseconds(200));
        var holder = Task.Run(() => manager.Inspect("filter", "consumer"));
        await fake.InspectEntered.Task.WaitAsync(HoldTimeout); // 门闩已被持有

        var timedOut = await Task.Run(() => manager.Create(SampleRequest())).WaitAsync(CompletionTimeout);
        Assert.False(timedOut.Succeeded);
        Assert.Contains("超时", timedOut.Error);
        Assert.False(fake.CreateEntered.Task.IsCompleted, "超时的写入不得进入操作体");

        releaseInspect.TrySetResult();
        await holder.WaitAsync(CompletionTimeout);

        var after = await Task.Run(() => manager.Create(SampleRequest())).WaitAsync(CompletionTimeout);
        Assert.True(after.Succeeded);
    }

    /// <summary>RES-01：Inspect 在门闩等待超时时返回查询失败（Unknown 语义，不驱动任何写入决策）。</summary>
    [Fact]
    public async Task Inspect_GateHeldPastTimeout_ReturnsFailedState()
    {
        var fake = new FakeOperations();
        var releaseCreate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fake.CreateHold = releaseCreate.Task;

        var manager = new WmiSubscriptionManager(fake, stateLock: null, gateWaitTimeout: TimeSpan.FromMilliseconds(200));
        var holder = Task.Run(() => manager.Create(SampleRequest()));
        await fake.CreateEntered.Task.WaitAsync(HoldTimeout);

        var state = await Task.Run(() => manager.Inspect("filter", "consumer")).WaitAsync(CompletionTimeout);
        Assert.False(state.QuerySucceeded);
        Assert.Contains("超时", state.Error);

        releaseCreate.TrySetResult();
        await holder.WaitAsync(CompletionTimeout);
    }

    /// <summary>记录进入 / 并发深度并允许逐方法挂起操作体的假操作实现（CONC-01 测试接缝的替身）。</summary>
    private sealed class FakeOperations : IWmiSubscriptionOperations
    {
        private int _inFlight;
        private int _totalEntries;
        private int _sawConcurrentEntry;

        public TaskCompletionSource InspectEntered { get; } = NewSignal();
        public TaskCompletionSource CreateEntered { get; } = NewSignal();

        /// <summary>非空时操作体在登记并发深度后挂起，直到该任务完成（模拟慢 WMI 调用）。</summary>
        public Task? InspectHold { get; set; }
        public Task? CreateHold { get; set; }

        public WmiOperationResult CreateResult { get; set; } = WmiOperationResult.Ok;
        public Exception? CreateException { get; set; }

        public int TotalEntries => Volatile.Read(ref _totalEntries);
        public bool SawConcurrentEntry => Volatile.Read(ref _sawConcurrentEntry) != 0;

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            Enter(InspectEntered, InspectHold);
            return WmiSubscriptionState.Failed(filterName, consumerName, "fake-inspect");
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            Enter(CreateEntered, CreateHold);
            if (CreateException is not null)
            {
                throw CreateException;
            }

            return CreateResult;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            Enter(CreateEntered, CreateHold);
            return WmiOperationResult.Ok;
        }

        private void Enter(TaskCompletionSource entered, Task? hold)
        {
            var current = Interlocked.Increment(ref _inFlight);
            Interlocked.Increment(ref _totalEntries);
            if (current > 1)
            {
                Volatile.Write(ref _sawConcurrentEntry, 1);
            }

            entered.TrySetResult();
            hold?.Wait(HoldTimeout);
            Interlocked.Decrement(ref _inFlight);
        }

        private static TaskCompletionSource NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
