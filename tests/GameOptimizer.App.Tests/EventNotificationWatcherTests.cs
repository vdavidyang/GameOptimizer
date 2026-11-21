using System.IO;
using GameOptimizer.App.EventNotifications;
using GameOptimizer.App.Tests.TestInfrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// LIFECYCLE-03：EventNotificationWatcher 的"停止-与-在途事件"竞态判别用例。
/// 注入式设计：经 internal <see cref="EventNotificationWatcher.OnEventsFileChanged"/> 手动触发
/// （不引入真实文件系统竞态抖动源）—— 修复前处理器可在 <see cref="EventNotificationWatcher.Stop"/>
/// 释放定时器后对失效引用调用 Change，抛 <see cref="ObjectDisposedException"/> 于线程池线程且无
/// catch → 整进程崩溃；修复后 Change 与 Dispose 同锁互斥、停止后信号快速返回。
/// </summary>
public sealed class EventNotificationWatcherTests
{
    private static EventNotificationWatcher CreateWatcher(FakeGameDataLocations locations, FakeOptimizationEventLog log)
    {
        Directory.CreateDirectory(locations.LogsDirectory);
        return new EventNotificationWatcher(log, locations, NullLogger<EventNotificationWatcher>.Instance);
    }

    private static FileSystemEventArgs ChangedSignal(FakeGameDataLocations locations) =>
        new(WatcherChangeTypes.Changed, locations.LogsDirectory, "optimize-events.jsonl");

    /// <summary>停止后到达的文件变更被忽略（快速返回路径）；重复停止为幂等空操作。</summary>
    [Fact]
    public void Signal_AfterStop_IsIgnoredAndStopIsIdempotent()
    {
        var locations = new FakeGameDataLocations();
        var watcher = CreateWatcher(locations, new FakeOptimizationEventLog());
        watcher.Start();
        Assert.True(watcher.IsRunning);

        watcher.Stop();
        watcher.Stop(); // 幂等：第二次为快速返回
        Assert.False(watcher.IsRunning);

        var signal = ChangedSignal(locations);
        for (var i = 0; i < 100; i++)
        {
            watcher.OnEventsFileChanged(watcher, signal);
        }

        Assert.False(watcher.IsRunning);
    }

    /// <summary>
    /// 判别用例：Stop 与在途文件变更并发 —— 先让信号确实在途（至少一条已处理）再停止，
    /// 剩余信号与释放交错；重复执行无崩溃、终态为已停止，停止后再并发触发同样安全。
    /// </summary>
    [Fact]
    public async Task Stop_ConcurrentChangeSignals_NeverCrashesAndConvergesToStopped()
    {
        var locations = new FakeGameDataLocations();
        var watcher = CreateWatcher(locations, new FakeOptimizationEventLog());
        watcher.Start();

        var signal = ChangedSignal(locations);
        var processed = 0;
        const int loops = 500;
        var signalTasks = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (var i = 0; i < loops; i++)
            {
                watcher.OnEventsFileChanged(watcher, signal);
                Interlocked.Increment(ref processed);
            }
        })).ToArray();

        // 等到信号确已在途再 Stop（有界等待；不使用固定 Sleep，避免抖动源）。
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref processed) > 0, TimeSpan.FromSeconds(5)),
            "并发信号未开始处理（测试布景异常）");

        watcher.Stop();
        await Task.WhenAll(signalTasks);
        Assert.False(watcher.IsRunning);

        // 停止后再并发触发同样安全（Dispose 后信号零处理）。
        Parallel.For(0, 200, _ => watcher.OnEventsFileChanged(watcher, signal));
        Assert.False(watcher.IsRunning);
    }
}
