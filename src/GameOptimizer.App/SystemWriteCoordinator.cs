namespace GameOptimizer.App;

/// <summary>
/// App 级系统写入协调器（跨 ViewModel 写串行化）：只串行标记为系统写入的顶层操作，
/// 只读刷新与文件导出不受阻；同一异步调用链内的嵌套写入经 AsyncLocal 识别为已持有门闩，
/// 不会自我死锁。不替代底层 Core / Windows 写单元与跨进程 <c>ISystemStateLock</c>。
/// </summary>
public sealed class SystemWriteCoordinator
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AsyncLocal<object?> _activeFlow = new();

    public async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (_activeFlow.Value is not null)
        {
            return await operation();
        }

        await _gate.WaitAsync();
        try
        {
            _activeFlow.Value = new object();
            return await operation();
        }
        finally
        {
            _activeFlow.Value = null;
            _gate.Release();
        }
    }
}
