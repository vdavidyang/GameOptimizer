using GameOptimizer.App;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// LIFECYCLE-01：启动维护的关闭保护。启动维护（旧 WMI 迁移 + 订阅核对）必须在任务真正开跑**之前**
/// 就登记为在途工作 —— 否则"双击启动后立刻关窗"的窗口期里窗口直接关闭、进程退出，WMI 替换被截断在中间。
/// 这里只驱动 <see cref="TrackedBackgroundWork"/> 与真实 <see cref="UiBusyTracker"/>，不实例化 XAML。
/// </summary>
public sealed class TrackedBackgroundWorkTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Run_RegistersInFlightBeforeTheWorkStarts_AndReleasesItAfterwards()
    {
        var tracker = new UiBusyTracker();
        using var gate = new ManualResetEventSlim();
        var workFinished = new ManualResetEventSlim();
        var changes = new List<bool>();
        tracker.Changed += () =>
        {
            lock (changes)
            {
                changes.Add(tracker.IsBusy);
            }
        };

        var task = TrackedBackgroundWork.Run(
            tracker,
            "启动维护",
            () =>
            {
                gate.Wait(CompletionTimeout);
                workFinished.Set();
            },
            NullLogger.Instance);

        // 任务还没被放行就应该已经计数：这正是"窗口关闭会被延迟"的前提。
        Assert.True(tracker.IsBusy, "维护开始前未登记在途：启动瞬间关窗会截断系统写入");

        gate.Set();
        await task.WaitAsync(CompletionTimeout);

        Assert.True(workFinished.IsSet);
        Assert.False(tracker.IsBusy);

        lock (changes)
        {
            Assert.Equal([true, false], changes); // 0→1 与 1→0 各一次，延迟关闭据此补关窗口
        }
    }

    [Fact]
    public async Task Run_WorkThrows_ReleasesInFlightAndLogsTheFailure()
    {
        var tracker = new UiBusyTracker();
        var logger = new CapturingLogger();

        await TrackedBackgroundWork.Run(
            tracker,
            "启动维护",
            () => throw new InvalidOperationException("WMI 服务不可用"),
            logger).WaitAsync(CompletionTimeout);

        Assert.False(tracker.IsBusy);
        Assert.Contains(logger.Entries, entry =>
            entry.Level == LogLevel.Error && entry.Message.Contains("WMI 服务不可用", StringComparison.Ordinal));
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries
        {
            get
            {
                lock (_entries)
                {
                    return _entries.ToList();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_entries)
            {
                _entries.Add((logLevel, formatter(state, exception) + exception?.Message));
            }
        }
    }
}
