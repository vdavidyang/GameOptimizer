using GameOptimizer.Core.Concurrency;
using GameOptimizer.Windows.SystemInterop;
using Xunit;

namespace GameOptimizer.Windows.Tests;

/// <summary>
/// LIFECYCLE-01 的进程间原语回归：跨进程机器级写入锁（<see cref="GlobalSystemStateLock"/>）与
/// App 单实例守卫（<see cref="SingleInstanceGuard"/>）。用的是真实的命名互斥量（内核对象，不触
/// WMI / 注册表 / powercfg），每个用例用独立名字，互不干扰也不占用真实部署名。
/// 注意：Windows 互斥量按线程递归 —— 同一线程二次获取必然成功，因此"已被占用"的场景必须在
/// 另一条线程上构造（<see cref="ThreadAffineHolder"/>），否则用例会假通过。
/// </summary>
[Trait("Category", "Process")]
public sealed class SystemLifecycleTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void SystemStateLock_SecondHolderIsDenied_AndSucceedsAfterRelease()
    {
        var name = UniqueName("state");
        var stateLock = new GlobalSystemStateLock(name);

        using (var first = new ThreadAffineHolder(() => Acquire(stateLock, TimeSpan.Zero)))
        {
            Assert.True(first.WaitAcquired(), "首个持有者未能取得锁");

            using var denied = stateLock.TryEnter(TimeSpan.FromMilliseconds(300));
            Assert.False(denied.IsAcquired, "锁被另一线程持有时不应取得");
            Assert.False(string.IsNullOrWhiteSpace(denied.Error));
            Assert.Contains(name, denied.Error!, StringComparison.Ordinal);
        }

        // 持有者释放（含线程退出）后必须可以重新取得 —— 失败路径不能留下永久占用。
        using var reacquired = stateLock.TryEnter(CompletionTimeout);
        Assert.True(reacquired.IsAcquired, reacquired.Error);
    }

    [Fact]
    public void SystemStateLock_WaitsForTheGivenTimeout_ThenFails()
    {
        var name = UniqueName("state");
        var stateLock = new GlobalSystemStateLock(name);
        var timeout = TimeSpan.FromMilliseconds(400);

        using (var holder = new ThreadAffineHolder(() => Acquire(stateLock, TimeSpan.Zero)))
        {
            Assert.True(holder.WaitAcquired(), "持有者未能先取得锁，超时路径无法被观测");

            var started = Environment.TickCount64;
            using var denied = stateLock.TryEnter(timeout);
            var elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - started);

            Assert.False(denied.IsAcquired);
            Assert.Contains("超时", denied.Error!, StringComparison.Ordinal);
            Assert.True(elapsed >= timeout - TimeSpan.FromMilliseconds(50),
                $"未按给定超时等待：实际 {elapsed.TotalMilliseconds:0} ms，期望 ≥ {timeout.TotalMilliseconds:0} ms");
        }
    }

    [Fact]
    public void SystemStateLock_AbandonedMutexFromCrashedHolder_IsAcquired()
    {
        // 持有线程在写入中途退出（进程被杀 / 崩溃）会留下"已放弃"的互斥量：下一次尝试必须取得它，
        // 否则机器会永久卡在无法写入的状态（状态是否完整由 WMI 事务读现网快照兜底）。
        var name = UniqueName("abandoned");
        // 主线程先持有一个句柄：否则持有线程退出并关闭最后一个句柄时内核对象被销毁，
        // 下一次新建就是全新对象，用例会绕开"已放弃"语义而假通过。
        using var keepAlive = new Mutex(initiallyOwned: false, name);
        var owningThread = new Thread(() =>
        {
            using var mutex = new Mutex(initiallyOwned: false, name);
            mutex.WaitOne();
            // 不释放直接退出线程：互斥量进入 abandoned 状态。
        });
        owningThread.Start();
        Assert.True(owningThread.Join(CompletionTimeout));

        var stateLock = new GlobalSystemStateLock(name);
        using var lease = stateLock.TryEnter(TimeSpan.FromSeconds(1));

        Assert.True(lease.IsAcquired, lease.Error);
    }

    [Fact]
    public void SingleInstance_SecondInstanceIsRejected_AndAcceptedAfterRelease()
    {
        var name = UniqueName("single");

        using (var owner = new ThreadAffineHolder(() => AcquireGuard(name)))
        {
            Assert.True(owner.WaitAcquired(), "首个实例未能取得互斥量");

            using var second = SingleInstanceGuard.TryAcquire(name, TimeSpan.Zero);
            Assert.Equal(SingleInstanceStatus.AlreadyRunning, second.Status);
            Assert.False(string.IsNullOrWhiteSpace(second.Reason));
        }

        using var third = SingleInstanceGuard.TryAcquire(name, CompletionTimeout);
        Assert.Equal(SingleInstanceStatus.Primary, third.Status);
        Assert.Null(third.Reason);
    }

    [Fact]
    public void SingleInstance_AbandonedMutexFromKilledInstance_IsAcceptedAsPrimary()
    {
        // 上一实例被强杀留下的僵尸锁不得让用户再也打不开程序。
        var name = UniqueName("single-abandoned");
        using var keepAlive = new Mutex(initiallyOwned: false, name);
        var owningThread = new Thread(() =>
        {
            using var mutex = new Mutex(initiallyOwned: false, name);
            mutex.WaitOne();
        });
        owningThread.Start();
        Assert.True(owningThread.Join(CompletionTimeout));

        using var guard = SingleInstanceGuard.TryAcquire(name, TimeSpan.FromSeconds(1));

        Assert.Equal(SingleInstanceStatus.Primary, guard.Status);
    }

    private static IDisposable? Acquire(ISystemStateLock stateLock, TimeSpan timeout)
    {
        var lease = stateLock.TryEnter(timeout);
        if (!lease.IsAcquired)
        {
            lease.Dispose();
            return null;
        }

        return lease;
    }

    private static IDisposable? AcquireGuard(string name)
    {
        var guard = SingleInstanceGuard.TryAcquire(name, TimeSpan.Zero);
        if (guard.Status == SingleInstanceStatus.Primary)
        {
            return guard;
        }

        guard.Dispose();
        return null;
    }

    private static string UniqueName(string purpose) =>
        $"GameOptimizer.Tests.{purpose}.{Guid.NewGuid():N}";

    /// <summary>
    /// 在独立线程上获取并持有租约，直到 Dispose 让该线程释放并结束。
    /// 互斥量按线程归属，因此"被占用 / 释放"必须在同一条线程上构造，主线程只观察结果。
    /// </summary>
    private sealed class ThreadAffineHolder : IDisposable
    {
        private readonly ManualResetEventSlim _acquired = new();
        private readonly ManualResetEventSlim _release = new();
        private readonly Thread _thread;
        private volatile bool _holds;

        public ThreadAffineHolder(Func<IDisposable?> acquire)
        {
            _thread = new Thread(() =>
            {
                var lease = acquire();
                _holds = lease is not null;
                _acquired.Set();
                _release.Wait(CompletionTimeout);
                lease?.Dispose();
            })
            {
                IsBackground = true,
                Name = "GameOptimizer.Windows.Tests.holder",
            };

            _thread.Start();
        }

        public bool WaitAcquired() => _acquired.Wait(CompletionTimeout) && _holds;

        public void Dispose()
        {
            _release.Set();
            _thread.Join(CompletionTimeout);
            _acquired.Dispose();
            _release.Dispose();
        }
    }
}
