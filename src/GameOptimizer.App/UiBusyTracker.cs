namespace GameOptimizer.App;

/// <summary>
/// UI 层在途操作计数器（P5）：窗口关闭前据此判断是否存在未完成的系统写入，
/// 存在时延迟关闭，保证"取消和窗口关闭行为不打断系统状态写入到一半"（计划 §3 P5）。
/// 所有调用发生在 UI 线程（ViewModel 的操作命令在 await 前后都回到 UI 上下文）。
/// </summary>
public sealed class UiBusyTracker
{
    private int _operations;

    /// <summary>在途数量从 0 变 1 或从 1 变 0 时触发（供窗口延迟关闭联动）。</summary>
    public event Action? Changed;

    public bool IsBusy => Volatile.Read(ref _operations) > 0;

    /// <summary>登记一个在途操作；用 using 包裹操作体，结束时自动释放。</summary>
    public IDisposable Begin()
    {
        var count = Interlocked.Increment(ref _operations);
        if (count == 1)
        {
            Changed?.Invoke();
        }

        return new OperationScope(this);
    }

    private void End()
    {
        var count = Interlocked.Decrement(ref _operations);
        if (count == 0)
        {
            Changed?.Invoke();
        }
    }

    private sealed class OperationScope(UiBusyTracker owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.End();
            }
        }
    }
}
