using GameOptimizer.Core.Concurrency;
using GameOptimizer.Core.Domain;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 命名互斥量实现的跨进程机器级写入锁（LIFECYCLE-01）：App、Worker（Session 0 回调与安装器调用的
/// <c>migrate-wmi</c> / <c>uninstall</c>）共用 <see cref="KnownIdentifiers.SystemStateMutexName"/>。
/// 语义要点：
/// - 每次 <see cref="TryEnter"/> 打开（或创建）同名内核对象并 <c>WaitOne</c>；租约 Dispose 时
///   <c>ReleaseMutex</c> 再关闭句柄。互斥量按线程归属，租约因此在同一线程上获取与释放。
/// - 等不到锁（超时）/ 打不开锁（ACL、内核对象异常）都折算为带原因的失败租约，不抛异常：
///   调用方据此放弃写入，绝不"没拿到锁也写"。
/// - 上一持有者崩溃留下的"已放弃"互斥量按获取成功处理并如实标注：拒绝继续会让机器永久卡在
///   无法写入的状态，而现网状态是否完整由各事务"读现网快照"兜底（WMI-01 已保证读失败即失败）。
/// - 权限口径：互斥量按创建者的默认 DACL 建立，App（管理员）与 Worker（SYSTEM）都在其中；
///   跨管理员账号的并发属于窄场景，打不开时如实失败并在日志里留原因。
/// </summary>
public sealed class GlobalSystemStateLock : ISystemStateLock
{
    private readonly string _name;

    public GlobalSystemStateLock()
        : this(KnownIdentifiers.SystemStateMutexName)
    {
    }

    /// <summary>测试接缝：用独立名字验证互斥语义（不干扰真实部署名的锁）。</summary>
    internal GlobalSystemStateLock(string name) => _name = name;

    public SystemStateLockLease TryEnter(TimeSpan timeout)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, _name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException
                                       or ArgumentException or NotSupportedException)
        {
            return SystemStateLockLease.Unavailable($"无法打开机器级写入锁 {_name}：{ex.Message}");
        }

        try
        {
            if (!mutex.WaitOne(timeout))
            {
                mutex.Dispose();
                return SystemStateLockLease.Unavailable(
                    $"等待机器级写入锁 {_name} 超时（{timeout.TotalSeconds:0.#} 秒）：另一进程正在写入系统状态，本次未做任何修改");
            }
        }
        catch (AbandonedMutexException)
        {
            // 上一个持有者在写入中途退出（进程被杀 / 崩溃）：锁归我们所有。已写入的部分由
            // WMI 事务的"读现网快照 → 只修正差异"收敛，不在这里猜测状态是否完整。
        }
        catch (Exception ex)
        {
            mutex.Dispose();
            return SystemStateLockLease.Unavailable($"等待机器级写入锁 {_name} 失败：{ex.Message}");
        }

        return SystemStateLockLease.Acquired(new MutexLease(mutex));
    }

    /// <summary>持有期内保持句柄打开；Dispose 先释放所有权再关闭句柄。</summary>
    private sealed class MutexLease(Mutex mutex) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // 理论上不会发生（租约在同一线程释放）。即便发生也不得让 Dispose 抛异常：
                // 句柄关闭本身会带走所有权，调用方已经在 finally 里了。
            }
            finally
            {
                mutex.Dispose();
            }
        }
    }
}

/// <summary>单实例入口的结局（LIFECYCLE-01）。</summary>
public enum SingleInstanceStatus
{
    /// <summary>本进程是唯一实例，互斥量由本进程持有到退出。</summary>
    Primary,

    /// <summary>已有实例持有互斥量：新进程必须退出，不得并发写机器级状态。</summary>
    AlreadyRunning,

    /// <summary>互斥量不可用（权限 / 内核对象异常）：**没有**单实例保证，调用方应记录后继续或退出。</summary>
    Unavailable,
}

/// <summary>
/// App 单实例守卫（LIFECYCLE-01）：<c>Global\</c> 命名互斥量，进程启动时尝试持有，持有到进程退出。
/// 两个实例同时运行会各自持有 <c>games.json.tmp</c> 的原子写入路径、各跑一次启动维护并并发替换同一批
/// WMI 订阅 —— 单实例是第一道闸门，跨进程系统状态锁是第二道（覆盖 Worker 与安装器）。
/// 上一实例被强杀留下的"已放弃"互斥量按可用处理（<see cref="SingleInstanceStatus.Primary"/>）：
/// 僵尸锁不该让用户再也打不开程序。
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex? _mutex;
    private int _disposed;

    private SingleInstanceGuard(SingleInstanceStatus status, Mutex? mutex, string? reason)
    {
        Status = status;
        _mutex = mutex;
        Reason = reason;
    }

    public SingleInstanceStatus Status { get; }

    /// <summary>非 <see cref="SingleInstanceStatus.Primary"/> 时的原因（供日志留痕）；主实例为 null。</summary>
    public string? Reason { get; }

    /// <summary>
    /// 尝试成为唯一实例。<paramref name="timeout"/> 只影响"已有实例正在退出"的极窄窗口：
    /// 等不到就判定为已在运行，绝不无限阻塞启动。
    /// 返回的实例必须保持引用到进程退出（互斥量句柄被回收等于放弃单实例）。
    /// </summary>
    public static SingleInstanceGuard TryAcquire(string name, TimeSpan timeout)
    {
        Mutex mutex;
        try
        {
            mutex = new Mutex(initiallyOwned: false, name);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException
                                       or ArgumentException or NotSupportedException)
        {
            return new SingleInstanceGuard(SingleInstanceStatus.Unavailable, mutex: null,
                $"无法创建单实例互斥量 {name}：{ex.Message}");
        }

        try
        {
            if (mutex.WaitOne(timeout))
            {
                return new SingleInstanceGuard(SingleInstanceStatus.Primary, mutex, reason: null);
            }

            mutex.Dispose();
            return new SingleInstanceGuard(SingleInstanceStatus.AlreadyRunning, mutex: null,
                $"另一个 GameOptimizer 实例正在运行（互斥量 {name} 已被持有）");
        }
        catch (AbandonedMutexException)
        {
            return new SingleInstanceGuard(SingleInstanceStatus.Primary, mutex, reason: null);
        }
        catch (Exception ex)
        {
            mutex.Dispose();
            return new SingleInstanceGuard(SingleInstanceStatus.Unavailable, mutex: null,
                $"获取单实例互斥量 {name} 失败：{ex.Message}");
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_mutex is null)
        {
            return;
        }

        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // 非持有线程释放：句柄关闭同样带走所有权，不向退出路径抛异常。
        }
        finally
        {
            _mutex.Dispose();
        }
    }
}
