using GameOptimizer.Core.Concurrency;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// LIFECYCLE-01：<see cref="WmiSubscriptionManager"/> 的**跨进程**写入锁语义（确定性，不触真实 WMI）。
/// 锁被占用 / 超时时必须**一次也不调用写入实现**（"没拿到锁也写"正是本任务要消除的行为），
/// 且只读的 <see cref="WmiSubscriptionManager.Inspect"/> 不受该锁约束 —— 写者持有全局锁期间
/// 状态页仍要能读取现网。
/// </summary>
public sealed class WmiSubscriptionManagerSystemLockTests
{
    private static WmiSubscriptionRequest SampleRequest() => new()
    {
        FilterName = "filter",
        ConsumerName = "consumer",
        Query = "SELECT * FROM __InstanceCreationEvent",
        ConsumerCommandLineTemplate = "cmd",
    };

    [Fact]
    public void Create_LockUnavailable_FailsWithoutTouchingWmi()
    {
        var operations = new FakeOperations();
        var stateLock = new FakeSystemStateLock { Available = false, UnavailableReason = "锁被另一进程持有" };
        var manager = new WmiSubscriptionManager(operations, stateLock);

        var result = manager.Create(SampleRequest());

        Assert.False(result.Succeeded);
        Assert.Contains("创建订阅未执行", result.Error!, StringComparison.Ordinal);
        Assert.Contains("锁被另一进程持有", result.Error!, StringComparison.Ordinal);
        Assert.Equal(WmiSubscriptionFailureReason.SystemLockUnavailable, result.ReasonCode);
        Assert.Equal(0, operations.TotalEntries);
        Assert.Equal(1, stateLock.Entries);
    }

    [Fact]
    public void Remove_LockUnavailable_FailsWithoutTouchingWmi()
    {
        var operations = new FakeOperations();
        var stateLock = new FakeSystemStateLock { Available = false };
        var manager = new WmiSubscriptionManager(operations, stateLock);

        var result = manager.Remove("filter", "consumer");

        Assert.False(result.Succeeded);
        Assert.Contains("移除订阅未执行", result.Error!, StringComparison.Ordinal);
        Assert.Equal(WmiSubscriptionFailureReason.SystemLockUnavailable, result.ReasonCode);
        Assert.Equal(0, operations.TotalEntries);
    }

    [Fact]
    public void Create_LockAcquired_IsReleasedAfterTheWrite()
    {
        var operations = new FakeOperations();
        var stateLock = new FakeSystemStateLock();
        var manager = new WmiSubscriptionManager(operations, stateLock);

        var result = manager.Create(SampleRequest());

        Assert.True(result.Succeeded);
        Assert.Equal(1, operations.TotalEntries);
        Assert.True(stateLock.Released, "写入完成后必须释放跨进程锁，否则后续操作与安装器会被挡在门外");
    }

    [Fact]
    public void Create_WriteThrows_StillReleasesTheLock()
    {
        var operations = new FakeOperations { CreateException = new InvalidOperationException("WMI 不可用") };
        var stateLock = new FakeSystemStateLock();
        var manager = new WmiSubscriptionManager(operations, stateLock);

        Assert.Throws<InvalidOperationException>(() => manager.Create(SampleRequest()));

        Assert.True(stateLock.Released, "异常路径也必须释放跨进程锁");
    }

    [Fact]
    public void Inspect_DoesNotTakeTheGlobalLock()
    {
        // 只读查询不得被别的进程的写入挡住：状态页刷新在迁移 / 替换期间也必须能出结果。
        var operations = new FakeOperations();
        var stateLock = new FakeSystemStateLock { Available = false };
        var manager = new WmiSubscriptionManager(operations, stateLock);

        var state = manager.Inspect("filter", "consumer");

        Assert.Equal("filter", state.FilterName);
        Assert.Equal(1, operations.TotalEntries);
        Assert.Equal(0, stateLock.Entries);
    }

    [Fact]
    public void Create_WithoutGlobalLock_KeepsInProcessSemantics()
    {
        // 生产构造总是注入全局锁；此用例锁定测试接缝（null 锁）不改变写入路径的既有行为。
        var operations = new FakeOperations();
        var manager = new WmiSubscriptionManager(operations);

        Assert.True(manager.Create(SampleRequest()).Succeeded);
        Assert.Equal(1, operations.TotalEntries);
    }

    private sealed class FakeSystemStateLock : ISystemStateLock
    {
        private int _entries;
        private int _released;

        public bool Available { get; init; } = true;

        public string UnavailableReason { get; init; } = "未获取到机器级写入锁（测试）";

        public int Entries => Volatile.Read(ref _entries);

        public bool Released => Volatile.Read(ref _released) != 0;

        public SystemStateLockLease TryEnter(TimeSpan timeout)
        {
            Interlocked.Increment(ref _entries);
            return Available
                ? SystemStateLockLease.Acquired(new ReleaseScope(this))
                : SystemStateLockLease.Unavailable(UnavailableReason);
        }

        private sealed class ReleaseScope(FakeSystemStateLock owner) : IDisposable
        {
            public void Dispose() => Interlocked.Increment(ref owner._released);
        }
    }

    private sealed class FakeOperations : IWmiSubscriptionOperations
    {
        private int _totalEntries;

        public int TotalEntries => Volatile.Read(ref _totalEntries);

        public Exception? CreateException { get; init; }

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            Interlocked.Increment(ref _totalEntries);
            return WmiSubscriptionState.Failed(filterName, consumerName, "fake-inspect");
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            Interlocked.Increment(ref _totalEntries);
            if (CreateException is not null)
            {
                throw CreateException;
            }

            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            Interlocked.Increment(ref _totalEntries);
            return WmiOperationResult.Ok;
        }
    }
}
