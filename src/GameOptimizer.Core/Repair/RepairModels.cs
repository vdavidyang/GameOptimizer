using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Repair;

/// <summary>可自动修复的系统对象类别（FEAT-05）。每个类别对应一条既有修复路径。</summary>
public enum SystemChangeKind
{
    /// <summary>反作弊订阅与当前配置收敛（经反作弊 Refresher 的核对：补齐 / 重建 / 空列表禁用）。</summary>
    RepairAntiCheatSubscription,

    /// <summary>游戏相关性订阅与当前配置收敛（经相关性 Refresher 的核对，语义同上）。</summary>
    RepairGameAffinitySubscription,

    /// <summary>
    /// 游戏退出还原订阅与当前配置收敛（FEAT-27，经退出还原 Refresher 的核对，语义同上）：
    /// 订阅存在（用户已开启）才可能出修复项，"未开启 + Absent"是正常态、不出项。
    /// </summary>
    RepairGameExitSubscription,

    /// <summary>游戏启动激活订阅与当前配置收敛（FEAT-27，经启动激活 Refresher 的核对，语义同上）。</summary>
    RepairGameLaunchSubscription,

    /// <summary>数据目录 ACL 加固（经数据目录供应器的"校验 → 修复 → 复核"，ACL-01）。</summary>
    RepairDataDirectoryAcl,
}

/// <summary>
/// 修复计划中的一个可执行修复项。只携带结构化事实（FEAT-04 报告同一取向）：
/// 目标 / 问题 / 动作 / 影响 / 回滚的呈现文案由消费方（App 渲染层）从这些事实与 Kind 自行映射。
/// </summary>
public sealed class SystemChangeItem
{
    /// <summary>计划内唯一标识（执行时按它选择条目）。</summary>
    public required string Id { get; init; }

    public required SystemChangeKind Kind { get; init; }

    /// <summary>订阅项：驱动本次修复判定的结构完整度（Unknown 不会成为修复项）。</summary>
    public WmiSubscriptionCompleteness? SubscriptionCompleteness { get; init; }

    /// <summary>订阅项：结构不完整时的三要素存在性描述（<see cref="Status.WmiSubscriptionState.DescribeParts"/>）。</summary>
    public string? SubscriptionParts { get; init; }

    /// <summary>订阅项：结构齐全但内容与当前配置不一致（WQL / 回调命令行漂移，分类为 Foreign）。</summary>
    public bool IsContentDrift { get; init; }

    /// <summary>订阅项：当前配置的目标条目数（0 = 执行时将按空列表禁用订阅，而不是重建）。</summary>
    public int TargetCount { get; init; }

    /// <summary>ACL 项：触发修复的 ACL 现场（含关键配置文件 games.json 的子状态）。</summary>
    public DataDirectoryAclStatus? DataDirectoryAcl { get; init; }
}

/// <summary>无法自动修复、只能提示用户手工处置的健康问题。</summary>
public enum SystemHealthFindingKind
{
    /// <summary>Worker 可执行文件缺失：WMI 回调会断链，需要重新安装。</summary>
    WorkerMissing,

    /// <summary>配置存在但读不到 / 损坏（CFG-01）：订阅修复与自动优化暂停，不能按默认列表收敛订阅。</summary>
    ConfigUnusable,

    /// <summary>诊断的配置分节自身查询失败。</summary>
    ConfigQueryFailed,

    /// <summary>订阅状态查询失败：在未知状态上写入不安全，不生成修复项。</summary>
    SubscriptionQueryFailed,

    /// <summary>数据目录 ACL 查询失败。</summary>
    AclQueryFailed,

    /// <summary>数据目录不存在：应用 / Worker 下次启动会自动创建并加固，无需干预。</summary>
    DataDirectoryMissing,

    /// <summary>Worker 分节查询失败。</summary>
    WorkerQueryFailed,

    /// <summary>电源计划查询失败。</summary>
    PowerPlanQueryFailed,

    /// <summary>存在与游戏电源计划同名但 GUID 不同的外部方案（PWR-01）：不属于本工具，只报告不处理。</summary>
    PowerPlanNameConflict,
}

/// <summary>一条手工处置建议：Kind 决定建议文案，Detail 携带报告中的原始技术细节（可能含路径，呈现层负责脱敏）。</summary>
public sealed record SystemHealthFinding(SystemHealthFindingKind Kind, string Subject, string? Detail);

/// <summary>
/// 修复计划（FEAT-05）：由诊断报告推导 —— <see cref="Items"/> 是用户可逐项勾选执行的修复项，
/// <see cref="Findings"/> 是无法自动修复、只给出手工处置建议的问题。计划本身不写任何系统状态。
/// </summary>
public sealed class SystemChangePlan
{
    public required DateTimeOffset CreatedAt { get; init; }

    public required IReadOnlyList<SystemChangeItem> Items { get; init; }

    public required IReadOnlyList<SystemHealthFinding> Findings { get; init; }
}

/// <summary>
/// 单个修复项的执行结局：Succeeded 如实反映"目标已收敛"；失败时 Message 携带原因。
/// 订阅项失败时 <see cref="RestoreOutcome"/> 并行携带旧订阅快照恢复的结构化结局（WMI-04），
/// 消费方不必解析 Message 中的中文即可判定链路是否可能已断开；非订阅项为 null。
/// </summary>
public sealed record SystemRepairItemResult(
    string Id,
    SystemChangeKind Kind,
    bool Succeeded,
    string? Message = null,
    WmiSubscriptionRestoreOutcome? RestoreOutcome = null,
    WmiSubscriptionFailureReason? ReasonCode = null)
{
    public static SystemRepairItemResult Success(string id, SystemChangeKind kind, string? message = null) =>
        new(id, kind, true, message);

    public static SystemRepairItemResult Fail(
        string id,
        SystemChangeKind kind,
        string message,
        WmiSubscriptionRestoreOutcome? restoreOutcome = null,
        WmiSubscriptionFailureReason? reasonCode = null) =>
        new(id, kind, false, message, restoreOutcome, reasonCode);
}

/// <summary>一次修复执行的结果：只包含被选中执行的条目，逐项结局（一项失败不阻断其余条目）。</summary>
public sealed record SystemRepairExecutionResult(IReadOnlyList<SystemRepairItemResult> Items)
{
    public bool HasFailures => Items.Any(i => !i.Succeeded);
}
