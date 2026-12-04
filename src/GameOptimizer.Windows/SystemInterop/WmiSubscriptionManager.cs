using GameOptimizer.Core.Concurrency;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// WMI 永久事件订阅管理器（root\subscription）：单入口串行化外壳（CONC-01 + LIFECYCLE-01）。
/// App 以单例注册（App.xaml.cs），启动后台线程（迁移 + 订阅核对）与 UI 线程的订阅开关
/// 可并发进入同一实例，而 System.Management 对象非线程安全、三要素替换事务也无
/// 并发保护 —— 本类以 SemaphoreSlim(1,1) 串行化全部公共方法（同步原语位于 Windows
/// 适配器内部，不违反"Core 零 Windows 依赖"约束）。
/// **两层锁，顺序固定**：
/// 1. 进程内门闩（<see cref="SemaphoreSlim"/>）—— 保护 System.Management 对象与替换事务；
/// 2. 跨进程命名互斥量（<see cref="ISystemStateLock"/>）—— 只包住会写系统的
///    <see cref="Create"/> / <see cref="Remove"/>。安装器调用的 <c>migrate-wmi</c> / <c>uninstall</c>
///    与 App 各自是独立进程，共用一个 Worker/App 都认识的锁名，才能避免两个事务把对方的中间状态
///    当成现网快照（WMI-01 的"快照 → 预创建 → 替换 → 恢复"只在没有别的写者时成立）。
///    获取不到锁时**不写系统**：返回带原因的失败结果，由调用方如实报告。
/// <see cref="Inspect"/> 是只读操作，只走进程内门闩：写者持有全局锁期间状态页仍能读取现网
/// （读到的可能是替换中途的状态，但读取本身不改变任何东西，且各事务的决策不依赖它）。
/// 锁顺序只有一个方向（门闩 → 全局锁），且没有任何路径反向持有，因此无死锁面。
/// 代价是**有界的**：等待跨进程锁期间进程内门闩仍被持有，同进程的 <see cref="Inspect"/> 最多等待
/// 门闩上限（<see cref="GateWaitTimeout"/>）。这是明知的选择 —— 反向顺序（先全局再门闩）会把全局锁的持有时长拉长到
/// 影响其他进程，而"让状态页偶尔多转几秒"只是体验问题。
/// 门闩等待本身也有上限（RES-01）：正常操作毫秒级完成，上限取"跨进程锁等待 + 一次 WMI 操作超时"
/// （<see cref="GateWaitTimeout"/>），等待超时返回结构化失败且不进入操作体 —— 个别不受 scope
/// 超时约束的 WMI 挂起点不再把后续调用无限挂起。
/// 所有权语义（快照恢复 / 精确清理 / __RELPATH 精确匹配）见 <see cref="IWmiSubscriptionOperations"/>
/// 与 <see cref="IWmiSubscriptionManager"/> 文档。
/// </summary>
public sealed class WmiSubscriptionManager : IWmiSubscriptionManager
{
    /// <summary>
    /// 进程内门闩的等待上限（RES-01），取"跨进程锁等待（30 秒）+ 一次 WMI 操作超时（30 秒）"。
    /// 注意这不是"覆盖持有者最坏占用"的定值（DOC-05 定案：只改注释不改值）：一次
    /// <see cref="Inspect"/> / <see cref="Create"/> 会串行发出多个 scope 查询（filter / consumer /
    /// binding 各自独立查询，见 WmiSubscriptionInspector / WmiSubscriptionBindings；连接、枚举、
    /// 写入与删除四类操作各自显式设置 30 秒上限，见 WmiNamespaces，WMI-06），持有者最坏可占用门闩
    /// 90 秒以上 —— 等待方按本上限超时得到结构化失败是设计内
    /// 行为（有界等待：等待方退出而不无限阻塞，持有方的操作不受影响），超时不代表持有方挂起。
    /// </summary>
    internal static readonly TimeSpan GateWaitTimeout = TimeSpan.FromTicks(
        SystemStateLockDefaults.WaitTimeout.Ticks + WmiNamespaces.OperationTimeout.Ticks);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _gateWaitTimeout;
    private readonly IWmiSubscriptionOperations _operations;
    private readonly ISystemStateLock? _stateLock;

    public WmiSubscriptionManager()
        : this(new WmiSubscriptionOperations(), new GlobalSystemStateLock())
    {
    }

    /// <summary>测试接缝：注入可替换的原始操作实现，确定性验证进程内互斥语义（不触真实 WMI）。</summary>
    internal WmiSubscriptionManager(IWmiSubscriptionOperations operations)
        : this(operations, stateLock: null)
    {
    }

    /// <summary>
    /// 测试接缝：同时注入跨进程锁。<paramref name="stateLock"/> 为 null 表示只做进程内串行化 ——
    /// 生产构造（无参）总是注入 <see cref="GlobalSystemStateLock"/>，因此这条路径只服务于测试。
    /// <paramref name="gateWaitTimeout"/> 覆盖门闩等待上限（测试用；缺省取 <see cref="GateWaitTimeout"/>）。
    /// </summary>
    internal WmiSubscriptionManager(IWmiSubscriptionOperations operations, ISystemStateLock? stateLock, TimeSpan? gateWaitTimeout = null)
    {
        _operations = operations;
        _stateLock = stateLock;
        _gateWaitTimeout = gateWaitTimeout ?? GateWaitTimeout;
    }

    public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
        RunSerialized(
            () => _operations.Inspect(filterName, consumerName),
            () => WmiSubscriptionState.Failed(filterName, consumerName,
                $"等待订阅串行化门闩超时（{_gateWaitTimeout.TotalSeconds:0} 秒），本次查询未执行"));

    public WmiOperationResult Create(WmiSubscriptionRequest request) =>
        RunSerializedWrite("创建订阅", () => _operations.Create(request));

    public WmiOperationResult Remove(string filterName, string consumerName) =>
        RunSerializedWrite("移除订阅", () => _operations.Remove(filterName, consumerName));

    /// <summary>门闩内执行一次操作；finally 释放保证异常路径不卡死后续调用。等待超时返回 <paramref name="timeoutResult"/>，不调用操作实现。</summary>
    private T RunSerialized<T>(Func<T> operation, Func<T> timeoutResult)
    {
        if (!_gate.Wait(_gateWaitTimeout))
        {
            return timeoutResult();
        }

        try
        {
            return operation();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 门闩内 + 跨进程锁内执行一次写入。锁不可用 / 超时即返回失败结果且**不调用**写入实现：
    /// "没拿到锁也写"正是本任务要消除的行为。租约在同一线程释放（Windows 互斥量按线程归属）。
    /// </summary>
    private WmiOperationResult RunSerializedWrite(string action, Func<WmiOperationResult> operation) =>
        RunSerialized(() =>
        {
            if (_stateLock is null)
            {
                return operation();
            }

            using var lease = _stateLock.TryEnter(SystemStateLockDefaults.WaitTimeout);
            return lease.IsAcquired
                ? operation()
                : WmiOperationResult.Fail(
                    $"{action}未执行：{lease.Error}",
                    WmiSubscriptionFailureReason.SystemLockUnavailable);
        }, () => WmiOperationResult.Fail(
            $"{action}未执行：等待订阅串行化门闩超时（{_gateWaitTimeout.TotalSeconds:0} 秒）",
            WmiSubscriptionFailureReason.OperationGateTimeout));
}
