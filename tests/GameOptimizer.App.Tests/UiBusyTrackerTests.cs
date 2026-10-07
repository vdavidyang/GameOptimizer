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
        // Changed 仅在 0↔1 翻转时触发：嵌套的中间 Begin/Dispose 不产生事件。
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
        Assert.Equal([true, false], changes);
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
