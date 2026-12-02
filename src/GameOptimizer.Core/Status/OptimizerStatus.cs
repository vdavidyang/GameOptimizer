using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Status;

/// <summary>状态查询请求：默认只查询系统状态；可附加逐游戏 IFEO 状态与回调心跳。</summary>
public sealed record StatusRequest
{
    public static StatusRequest Default { get; } = new();

    /// <summary>是否逐游戏查询 IFEO 优先级写入状态（每游戏一次注册表读取）。</summary>
    public bool IncludeGamePriorities { get; init; }

    /// <summary>
    /// 是否附加回调心跳（FEAT-37，一次事件记录尾部读取）：偏好关闭 / 配置不可用时零读取；
    /// 默认不查询，由状态页显式请求。
    /// </summary>
    public bool IncludeHeartbeat { get; init; }
}

/// <summary>只读状态汇总结果（结构化，供 UI / DTO 使用，不依赖文本标记解析）。</summary>
public sealed class OptimizerStatus
{
    public required WmiSubscriptionState AntiCheatWmi { get; init; }
    public required WmiSubscriptionState GameAffinityWmi { get; init; }

    /// <summary>
    /// 游戏退出还原电源计划订阅的现网状态（FEAT-08，默认关、独立生命周期；FEAT-27 纳入只读面）：
    /// 仅健康提醒判定（FEAT-24）消费 —— 状态页刻意不呈现本订阅（FEAT-08 呈现边界不变）。
    /// </summary>
    public required WmiSubscriptionState GameExitWmi { get; init; }

    public required PowerPlanStatus PowerPlan { get; init; }

    /// <summary>
    /// 游戏启动自动激活电源计划订阅的现网状态（FEAT-13，默认关、独立生命周期）：
    /// 状态页呈现用；开关回填取 <see cref="WmiSubscriptionState.IsComplete"/>。
    /// </summary>
    public required WmiSubscriptionState GameLaunchWmi { get; init; }

    /// <summary>当前供电状态（PWR-04，只读）：交流 / 电池 / 未知。</summary>
    public required PowerSupplyStatus PowerSupply { get; init; }

    /// <summary>处理器拓扑能力（PWR-04，只读呈现；不参与核心选择）。</summary>
    public required ProcessorTopology Topology { get; init; }

    /// <summary>当前生效的游戏列表条数（含回退默认列表）。</summary>
    public int GameListCount { get; init; }

    /// <summary>当前生效的游戏列表（含回退默认列表）。</summary>
    public IReadOnlyList<GameDefinition> Games { get; init; } = [];

    /// <summary>游戏列表来源（文件 / 内置默认 / 本进程内上次成功读取的配置）。</summary>
    public SettingsSource SettingsSource { get; init; } = SettingsSource.File;

    /// <summary>
    /// 设置加载结局（CFG-01）：为 <see cref="SettingsLoadOutcome.Corrupt"/> /
    /// <see cref="SettingsLoadOutcome.Transient"/> 时列表只是兜底展示值，自动优化已暂停。
    /// </summary>
    public SettingsLoadOutcome SettingsOutcome { get; init; } = SettingsLoadOutcome.Ok;

    /// <summary>设置加载回退原因（未回退时为 null）。</summary>
    public string? SettingsFallbackReason { get; init; }

    /// <summary>设置解析警告（条目级跳过等）。</summary>
    public IReadOnlyList<string> SettingsWarnings { get; init; } = [];

    /// <summary>逐游戏 IFEO 优先级状态（未请求时为空列表）。</summary>
    public IReadOnlyList<GamePriorityStatus> GamePriorities { get; init; } = [];

    /// <summary>
    /// 健康提醒判定（FEAT-24，只读）：由同一次查询的状态推导"健康中心会提供修复项"的主题清单。
    /// 未生成判定时为 <see cref="HealthAttentionStatus.Unavailable"/>（不出提醒卡）。
    /// FEAT-37：请求了心跳且存在"长期未触发 / 回调过但从未成功"时追加心跳主题。
    /// </summary>
    public HealthAttentionStatus HealthAttention { get; init; } = HealthAttentionStatus.Unavailable;

    /// <summary>
    /// 回调心跳（FEAT-37，只读派生事实）：仅在 <see cref="StatusRequest.IncludeHeartbeat"/> 时查询；
    /// 默认 <see cref="HeartbeatStatus.NotRequested"/>（零事件记录读取）。
    /// </summary>
    public HeartbeatStatus Heartbeat { get; init; } = HeartbeatStatus.NotRequested;
}

/// <summary>心跳查询的可用性（FEAT-37）：未请求 / 用户关闭 / 可用 / 不可用（配置或事件记录读不到）。</summary>
public enum HeartbeatAvailability
{
    NotRequested,
    Disabled,
    Available,
    Unavailable,
}

/// <summary>
/// 回调心跳（FEAT-37）：派生事实，零系统写入、零新增订阅或轮询。
/// <see cref="Enabled"/> 是机器级偏好的回填值（关闭时 <see cref="HeartbeatAvailability.Disabled"/>，
/// 且整个查询不读事件记录）；<see cref="UnavailableReason"/> 只在
/// <see cref="HeartbeatAvailability.Unavailable"/> 时非空，读取失败绝不折算成"从未触发"（ERR-01）。
/// </summary>
/// <param name="Availability">查询可用性。</param>
/// <param name="Enabled">心跳偏好是否开启（关闭时无事件记录读取）。</param>
/// <param name="UnavailableReason">不可用原因（仅 Unavailable）。</param>
/// <param name="Summary">可用时的聚合结果。</param>
public sealed record HeartbeatStatus(
    HeartbeatAvailability Availability,
    bool Enabled,
    string? UnavailableReason,
    OptimizationHeartbeatSummary? Summary)
{
    /// <summary>未请求心跳（默认）。</summary>
    public static HeartbeatStatus NotRequested { get; } = new(HeartbeatAvailability.NotRequested, true, null, null);

    /// <summary>偏好关闭：零事件记录读取。</summary>
    public static HeartbeatStatus Disabled { get; } = new(HeartbeatAvailability.Disabled, false, null, null);

    /// <summary>心跳不可用（配置不可用 / 事件记录或偏好读取失败）：如实携带原因，不猜。</summary>
    public static HeartbeatStatus Unavailable(string reason, bool enabled = true) =>
        new(HeartbeatAvailability.Unavailable, enabled, reason, null);

    /// <summary>心跳可用。</summary>
    public static HeartbeatStatus From(OptimizationHeartbeatSummary summary) =>
        new(HeartbeatAvailability.Available, true, null, summary);
}

/// <summary>
/// 状态页健康提醒卡的判定（FEAT-24）：条件与健康修复计划（FEAT-05）的"可修复项"同向 ——
/// 反作弊 / 游戏相关性 / 退出还原 / 启动激活订阅（FEAT-27 扩为四条）Partial 补齐、
/// 内容漂移（齐全但 WQL / 回调与当前配置不一致）重建、数据目录 ACL 漂移修复。
/// <see cref="Subjects"/> 只携带稳定主题名（不含路径 / 用户名 / PID），
/// 呈现层可直接截图。判定不可用（配置不可作为依据、任一相关查询失败）不猜、不误报 —— 不出卡。
/// </summary>
/// <param name="JudgmentAvailable">判定是否可信（false = 查询或配置不可用，提醒卡必须隐藏）。</param>
/// <param name="HasRepairableItems">是否存在可修复项。</param>
/// <param name="Subjects">可修复项的主题名（固定顺序：反作弊订阅 → 游戏相关性订阅 → 退出还原订阅 → 启动激活订阅 → 数据目录 ACL → 自动优化回调心跳）。</param>
public sealed record HealthAttentionStatus(
    bool JudgmentAvailable,
    bool HasRepairableItems,
    IReadOnlyList<string> Subjects)
{
    /// <summary>未生成判定的缺省形态（不出卡）。</summary>
    public static HealthAttentionStatus Unavailable { get; } = new(false, false, []);
}
