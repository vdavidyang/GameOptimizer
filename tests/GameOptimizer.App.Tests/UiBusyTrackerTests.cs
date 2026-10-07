using GameOptimizer.App;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>UiBusyTracker 在途计数回归：窗口延迟关闭据此判断是否存在未完成的系统写入。</summary>
public sealed class UiBusyTrackerTests
{
    [Fact]
    public void BeginEnd_TogglesBusyAndRaisesChanged()
    {
        var tracker = new UiBusyTracker();
        var changes = new List<bool>();
        tracker.Changed += () => changes.Add(tracker.IsBusy);

        Assert.False(tracker.IsBusy);

        using (tracker.Begin())
        {
            Assert.True(tracker.IsBusy);
        }

        Assert.False(tracker.IsBusy);
        Assert.Equal([true, false], changes);
    }

    [Fact]
    public void NestedScopes_BusyUntilLastDisposed()
    {
        // Changed 在每次 Begin/Dispose 都触发（订阅方以 IsBusy 为准判断窗口可否关闭）。
        var tracker = new UiBusyTracker();
        var changes = new List<bool>();
        tracker.Changed += () => changes.Add(tracker.IsBusy);

        var outer = tracker.Begin();
        Assert.True(tracker.IsBusy);

        var inner = tracker.Begin();
        inner.Dispose();
        Assert.True(tracker.IsBusy);

        outer.Dispose();
        Assert.False(tracker.IsBusy);
        Assert.Equal([true, true, true, false], changes);
    }

    [Fact]
    public void Dispose_IsIdempotentPerScope()
    {
        var tracker = new UiBusyTracker();
        var changes = new List<bool>();
        tracker.Changed += () => changes.Add(tracker.IsBusy);

        var scope = tracker.Begin();
        scope.Dispose();
        scope.Dispose();

        Assert.False(tracker.IsBusy);
        Assert.Equal([true, false], changes);
    }
}
