using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>WMI 永久事件订阅创建请求（filter + consumer + binding 三要素）。</summary>
public sealed record WmiSubscriptionRequest
{
    public required string FilterName { get; init; }
    public required string ConsumerName { get; init; }

    /// <summary>WQL 事件查询（由 WmiQueryBuilder 生成）。</summary>
    public required string Query { get; init; }

    /// <summary>CommandLineEventConsumer 的回调命令行（P4 起为 Worker 绝对路径 + 固定命令）。</summary>
    public required string ConsumerCommandLineTemplate { get; init; }

    /// <summary>消费者工作目录（Worker 安装目录；为空时不设置该属性，避免依赖 PATH/用户环境）。</summary>
    public string? WorkingDirectory { get; init; }
}

/// <summary>WMI 订阅创建/移除结果（失败时 Error 含具体步骤与原因，不谎报成功）。</summary>
public sealed record WmiOperationResult(bool Succeeded, string? Error = null)
{
    public static WmiOperationResult Ok { get; } = new(true);

    public static WmiOperationResult Fail(string error) => new(false, error);
}

/// <summary>
/// WMI 永久事件订阅管理器（创建 / 查询 / 精确移除），实现位于 GameOptimizer.Windows。
/// 所有权边界（P1 定稿语义）：
/// 创建前先按精确名称清理本工具旧订阅；绑定创建失败仅在"已存在精确引用本工具 filter/consumer
/// 的绑定"时视为幂等成功，其余冲突回滚已建对象；移除只匹配精确名称与精确引用（__RELPATH 后缀），
/// 不做子串清理；移除/创建后均以三要素完整组合验证。
/// </summary>
public interface IWmiSubscriptionManager
{
    /// <summary>查询订阅三要素（filter / consumer / binding）完整组合状态。</summary>
    WmiSubscriptionState Inspect(string filterName, string consumerName);

    /// <summary>创建整套订阅（先清理旧订阅；失败回滚已创建对象并说明步骤）。</summary>
    WmiOperationResult Create(WmiSubscriptionRequest request);

    /// <summary>精确移除整套订阅（幂等：本就不存在也返回成功）。</summary>
    WmiOperationResult Remove(string filterName, string consumerName);
}
