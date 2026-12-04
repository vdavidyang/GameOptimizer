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

    /// <summary>稳定、非本地化的底层操作结局；与 <see cref="Succeeded"/> 保持同义以便日志 / 诊断消费。</summary>
    public WmiOperationOutcomeCode OutcomeCode => Succeeded
        ? WmiOperationOutcomeCode.Completed
        : WmiOperationOutcomeCode.Failed;

    /// <summary>失败的稳定原因代码；成功结果为 null。旧调用点未分类时使用 Unknown。</summary>
    public WmiSubscriptionFailureReason? ReasonCode { get; init; }

    /// <summary>
    /// 失败时旧订阅快照恢复的结构化结局（WMI-04）：与 <see cref="Error"/> 中的中文结论并存，
    /// 让诊断 / 修复计划 / 日志分析不必解析本地化文本即可判定链路是否可能已断开。
    /// 成功或失败发生在删除 / 重建之前时为 <see cref="WmiSubscriptionRestoreOutcome.NotAttempted"/>。
    /// </summary>
    public WmiSubscriptionRestoreOutcome RestoreOutcome { get; init; } = WmiSubscriptionRestoreOutcome.NotAttempted;

    /// <summary>临时对象清理 warning；主操作结论仍由 <see cref="Succeeded"/> 决定。</summary>
    public IReadOnlyList<WmiStagingCleanupWarning> Warnings { get; init; } = [];

    public static WmiOperationResult Fail(
        string error,
        WmiSubscriptionFailureReason reasonCode = WmiSubscriptionFailureReason.Unknown) =>
        new(false, error) { ReasonCode = reasonCode };

    /// <summary>带结构化恢复结局的失败结果（中文文本仍由调用方给出，两者并存）。</summary>
    public static WmiOperationResult Fail(
        string error,
        WmiSubscriptionRestoreOutcome restoreOutcome,
        WmiSubscriptionFailureReason reasonCode = WmiSubscriptionFailureReason.Unknown) =>
        new(false, error)
        {
            RestoreOutcome = restoreOutcome,
            ReasonCode = reasonCode,
        };
}

/// <summary>底层订阅管理操作的稳定结局代码（MAINT-22）；创建与移除的细分结局由上层结果枚举携带。</summary>
public enum WmiOperationOutcomeCode
{
    Completed,
    Failed,
}

/// <summary>
/// WMI 永久事件订阅管理器（创建 / 查询 / 精确移除），实现位于 GameOptimizer.Windows。
/// 所有权边界（P1 定稿语义 + WMI-01 事务化）：
/// 创建是一次事务替换 —— 快照现网三要素 → 内容与绑定都已一致时零写入返回 → 在临时命名下预创建
/// 校验新内容能被 WMI 接受（此时旧订阅仍在线）→ 精确删除旧三要素 → 按已验证内容重建 →
/// 三要素组合验证；任一步失败按快照恢复旧订阅，并把"恢复成功 / 恢复失败（需人工处理）"
/// 写进失败结果（同时以 <see cref="WmiOperationResult.RestoreOutcome"/> 结构化携带，WMI-04），
/// 绝不以"创建调用没抛异常"代替验证。
/// 移除只匹配精确名称与精确引用（__RELPATH 后缀），不做子串清理，并独立验证 binding 已消失；
/// 移除 / 创建后均以三要素完整组合验证。
/// </summary>
public interface IWmiSubscriptionManager
{
    /// <summary>查询订阅三要素（filter / consumer / binding）完整组合状态。</summary>
    WmiSubscriptionState Inspect(string filterName, string consumerName);

    /// <summary>事务式替换整套订阅（内容已一致时零写入；失败按快照恢复旧订阅并说明结果）。</summary>
    WmiOperationResult Create(WmiSubscriptionRequest request);

    /// <summary>精确移除整套订阅（幂等：本就不存在也返回成功）。</summary>
    WmiOperationResult Remove(string filterName, string consumerName);
}
