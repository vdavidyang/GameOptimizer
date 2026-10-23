using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// WMI 永久事件订阅管理器（root\subscription）：单入口串行化外壳（CONC-01）。
/// App 以单例注册（App.xaml.cs），启动后台线程（迁移 + 订阅核对）与 UI 线程的订阅开关
/// 可并发进入同一实例，而 System.Management 对象非线程安全、三要素替换事务也无
/// 并发保护 —— 本类以 SemaphoreSlim(1,1) 串行化全部公共方法（同步原语位于 Windows
/// 适配器内部，不违反"Core 零 Windows 依赖"约束）。**只在进程内**串行化：跨进程
/// （安装器 migrate-wmi / uninstall 与 App 并发）仍无互斥，见 LIFECYCLE-01。
/// 锁粒度决策（互调路径已梳理）：Inspect / Create / Remove 三个公共方法互不调用，
/// 原始操作实现（<see cref="WmiSubscriptionOperations"/>）与事务实现
/// （<see cref="WmiSubscriptionTransaction"/>）也不回环进入本类 —— 无重入路径，
/// (1,1) 非重入门闩无死锁面；操作体内均为同步 WMI 调用，阻塞等待无 async 交织。
/// 所有权语义（快照恢复 / 精确清理 / __RELPATH 精确匹配）见 <see cref="IWmiSubscriptionOperations"/>
/// 与 <see cref="IWmiSubscriptionManager"/> 文档。
/// </summary>
public sealed class WmiSubscriptionManager : IWmiSubscriptionManager
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IWmiSubscriptionOperations _operations;

    public WmiSubscriptionManager()
        : this(new WmiSubscriptionOperations())
    {
    }

    /// <summary>测试接缝：注入可替换的原始操作实现，确定性验证互斥语义（不触真实 WMI）。</summary>
    internal WmiSubscriptionManager(IWmiSubscriptionOperations operations) => _operations = operations;

    public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
        RunSerialized(() => _operations.Inspect(filterName, consumerName));

    public WmiOperationResult Create(WmiSubscriptionRequest request) =>
        RunSerialized(() => _operations.Create(request));

    public WmiOperationResult Remove(string filterName, string consumerName) =>
        RunSerialized(() => _operations.Remove(filterName, consumerName));

    /// <summary>门闩内执行一次操作；finally 释放保证异常路径不卡死后续调用。</summary>
    private T RunSerialized<T>(Func<T> operation)
    {
        _gate.Wait();
        try
        {
            return operation();
        }
        finally
        {
            _gate.Release();
        }
    }
}
