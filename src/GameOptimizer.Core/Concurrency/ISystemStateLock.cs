namespace GameOptimizer.Core.Concurrency;

/// <summary>
/// 机器级系统状态写入的跨进程互斥端口（LIFECYCLE-01）。
/// 交互式 App、Worker（Session 0 回调与安装器调用的 <c>migrate-wmi</c> / <c>uninstall</c>）以及安装器
/// 共用同一个命名互斥量：WMI 订阅这类"多步写入、中途失败会留下 partial 状态"的操作必须串行，
/// 否则两个进程各自的事务会把对方的中间状态当成现网快照。
/// 实现位于 GameOptimizer.Windows（命名互斥量是 Windows 原语，Core 只定义端口）。约定：
/// - 获取失败 / 超时**不抛异常**，返回未获取的租约并带原因 —— 调用方必须据此放弃写入，
///   绝不"没拿到锁也写"；只读操作可以不受锁约束（写入方的现网快照自会校验）。
/// - 租约是线程绑定的同步语义：必须在**同一线程**上获取与释放（Windows 互斥量按线程归属），
///   因此不要跨 <c>await</c> 持有。
/// - 上一持有者崩溃留下的"已放弃"锁视为获取成功：状态是否完整由各事务"读现网快照"兜底，
///   拒绝继续只会让机器永久卡在无法写入的状态。
/// </summary>
public interface ISystemStateLock
{
    /// <summary>在 <paramref name="timeout"/> 内尝试独占机器级写入；返回的租约 Dispose 即释放。</summary>
    SystemStateLockLease TryEnter(TimeSpan timeout);
}

/// <summary>
/// 一次跨进程锁的持有凭据。<see cref="IsAcquired"/> 为 false 时携带失败原因，
/// 且 <see cref="Dispose"/> 是空操作（不释放不属于自己的锁）。
/// </summary>
public sealed class SystemStateLockLease : IDisposable
{
    private readonly IDisposable? _owner;
    private int _disposed;

    private SystemStateLockLease(IDisposable? owner, bool isAcquired, string? error)
    {
        _owner = owner;
        IsAcquired = isAcquired;
        Error = error;
    }

    /// <summary>是否真的持有锁。</summary>
    public bool IsAcquired { get; }

    /// <summary>未获取时的原因（可直接拼进失败结果 / 日志）；已获取时为 null。</summary>
    public string? Error { get; }

    /// <summary>已获取：<paramref name="owner"/> 在 Dispose 时释放锁。</summary>
    public static SystemStateLockLease Acquired(IDisposable owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return new SystemStateLockLease(owner, isAcquired: true, error: null);
    }

    /// <summary>未获取：只带原因，不持有任何资源。</summary>
    public static SystemStateLockLease Unavailable(string reason) =>
        new(owner: null, isAcquired: false, error: string.IsNullOrWhiteSpace(reason) ? "未获取到机器级写入锁" : reason);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _owner?.Dispose();
        }
    }
}

/// <summary>跨进程锁的共享口径（App / Worker 用同一组超时，避免一处等 30 秒、另一处等 5 秒）。</summary>
public static class SystemStateLockDefaults
{
    /// <summary>
    /// 默认等待上限。WMI 事务的正常耗时在秒级以内，30 秒足够；超时即如实失败，
    /// 绝不让安装器的 <c>migrate-wmi</c> / <c>uninstall</c> 无限阻塞。
    /// </summary>
    public static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);
}
