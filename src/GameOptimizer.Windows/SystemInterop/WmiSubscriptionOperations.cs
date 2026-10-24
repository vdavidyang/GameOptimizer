using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// WMI 永久事件订阅原始操作面（创建 / 查询 / 精确移除，自身无同步保护）。
/// 线程安全由 <see cref="WmiSubscriptionManager"/> 的单入口串行化保证（CONC-01）：
/// 本类型只应在该门闩内被调用，且实现不回环进入门闩（无重入路径）。
/// 编排语义在 <see cref="WmiSubscriptionTransaction"/>（WMI-01 事务化）：
/// - 创建：快照现网三要素 → 临时命名预创建校验新内容 → 精确删除旧三要素 →
///   按已验证内容重建 → 三要素组合验证；任一步失败按快照恢复旧订阅并如实报告；
/// - 移除：只删除精确 Name 命中的对象及精确引用其 __RELPATH 的绑定（先绑定后对象），
///   不清理其他订阅或归属不可判定的悬空绑定；幂等（本就不存在也返回成功），
///   并独立验证 binding 已消失 —— 绑定残留必须报失败。
/// 回调命令行与工作目录由调用方提供（P4 起为 Worker 绝对路径与其安装目录）。
/// 依赖方向单向（WMI-03）：本类构造并调用 <see cref="IWmiSubscriptionStore"/>，原始对象操作面
/// 与旧订阅清理经 <see cref="WmiSubscriptionBindings"/> 共用绑定查询，不再反向调用本类。
/// </summary>
internal interface IWmiSubscriptionOperations
{
    WmiSubscriptionState Inspect(string filterName, string consumerName);

    WmiOperationResult Create(WmiSubscriptionRequest request);

    WmiOperationResult Remove(string filterName, string consumerName);
}

/// <summary><see cref="IWmiSubscriptionOperations"/> 的真实实现（internal，测试经管理器接缝替换）。</summary>
internal sealed class WmiSubscriptionOperations : IWmiSubscriptionOperations
{
    private readonly WmiSubscriptionInspector _inspector = new();
    private readonly WmiSubscriptionTransaction _transaction;

    public WmiSubscriptionOperations()
        : this(new WmiSubscriptionStore())
    {
    }

    /// <summary>测试接缝：注入可替换的对象操作面（确定性验证事务语义，不触真实 WMI）。</summary>
    internal WmiSubscriptionOperations(IWmiSubscriptionStore store) => _transaction = new WmiSubscriptionTransaction(store);

    public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
        _inspector.Inspect(filterName, consumerName);

    public WmiOperationResult Create(WmiSubscriptionRequest request) => _transaction.Create(request);

    public WmiOperationResult Remove(string filterName, string consumerName) =>
        _transaction.Remove(filterName, consumerName);
}
