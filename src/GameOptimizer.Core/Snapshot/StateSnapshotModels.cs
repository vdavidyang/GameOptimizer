using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 版本化系统状态快照（FEAT-06）：升级 / 换机 / 故障前保存本工具拥有的系统状态
/// （IFEO 优先级、两条 WMI 订阅、游戏电源计划、机器级配置），供 <c>restore-state</c> 一键恢复与
/// <c>verify-state</c> 只读核对。快照是纯结构化数据 —— 每类对象都带现网事实（存在性 / 实际值）与
/// 所有权标记（本工具备份 / 归属分类），不含游戏文件与用户隐私数据；呈现文案由消费方自行渲染。
/// </summary>
public sealed class StateSnapshot
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>捕获时刻的工具版本（入口程序集版本；恢复侧用于人工判断快照新旧）。</summary>
    public string ToolVersion { get; init; } = string.Empty;

    public SnapshotSettingsSection Settings { get; init; } = new();

    public IReadOnlyList<SnapshotIfeoEntry> Ifeo { get; init; } = [];

    public IReadOnlyList<SnapshotWmiSubscription> WmiSubscriptions { get; init; } = [];

    public SnapshotPowerPlan PowerPlan { get; init; } = new();
}

/// <summary>
/// 机器级配置分节：内容以 games.json 同形 JSON 文本嵌入（<see cref="SettingsLoadOutcome.Ok"/> 时非空），
/// 其余结局只记录原因 —— 配置不可读 / 损坏时快照不猜测用户列表，恢复也不按内置默认改写现网配置（CFG-01 同源）。
/// </summary>
public sealed class SnapshotSettingsSection
{
    public SettingsLoadOutcome Outcome { get; init; } = SettingsLoadOutcome.Transient;

    /// <summary>games.json 同形 JSON 文本（由存储的写入器序列化；非 Ok 结局为 null）。</summary>
    public string? Content { get; init; }

    public string? FallbackReason { get; init; }
}

/// <summary>
/// 单个进程的 IFEO 优先级快照：现网事实（两值存在性 / 实际值）与本工具备份存在性，
/// 外加按快照时刻配置比对的归属分类（进程不在配置内时为 null）。恢复按事实执行：
/// 有值 → 按快照值写入（外部值需显式确认），无值 → 本工具写入的值按备份恢复原状。
/// </summary>
public sealed class SnapshotIfeoEntry
{
    public required string Process { get; init; }

    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public bool CpuPresent { get; init; }

    public bool IoPresent { get; init; }

    /// <summary>CpuPriorityClass 的实际值（存在且为整数值时非空；非整数类型只记存在性）。</summary>
    public int? CpuValue { get; init; }

    public int? IoValue { get; init; }

    /// <summary>快照时刻本工具是否记录过该进程的 IFEO 快照备份（所有权标记）。</summary>
    public bool OwnedBackup { get; init; }

    /// <summary>按快照时刻配置归类的所有权（进程不在配置内时为 null）。</summary>
    public IfeoPriorityOwnership? Ownership { get; init; }

    /// <summary>
    /// 读取层的条目级校验问题（SNAP-01：如 IFEO 值超出合法范围）：非空时恢复与核对一律按
    /// "快照值不可用"处理 —— 不把非法值写入系统，也不谎报一致 / 差异。
    /// </summary>
    public string? ValidationError { get; init; }

    /// <summary>两值都存在且都可比较（恢复可以原样重写的充分条件）。</summary>
    public bool HasCompleteValues => CpuPresent && CpuValue is not null && IoPresent && IoValue is not null;

    public bool HasAnyValue => CpuPresent || IoPresent;
}

/// <summary>
/// 一套 WMI 永久订阅的三要素快照（filter / consumer / binding 的存在性与内容）。
/// 恢复语义：快照齐全 → 事务替换为快照内容（回调命令行取自当前 Worker 安装，见服务说明）；
/// 快照不存在 / 不完整 → 清理现网残留（不完整链路不会触发回调，等价于"关"）。
/// </summary>
public sealed class SnapshotWmiSubscription
{
    public required string FilterName { get; init; }

    public required string ConsumerName { get; init; }

    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public bool FilterExists { get; init; }

    public bool ConsumerExists { get; init; }

    public bool BindingExists { get; init; }

    /// <summary>filter 的 WQL 查询文本（存在时非空）。</summary>
    public string? FilterQuery { get; init; }

    /// <summary>consumer 的回调命令行（存在时非空；恢复时只作比对参考，重建一律指向当前 Worker）。</summary>
    public string? ConsumerCommandLine { get; init; }

    /// <summary>由现网检查状态构造（查询失败态原样保留，恢复时按"无法恢复"跳过）。</summary>
    public static SnapshotWmiSubscription FromState(WmiSubscriptionState state) => new()
    {
        FilterName = state.FilterName,
        ConsumerName = state.ConsumerName,
        QuerySucceeded = state.QuerySucceeded,
        Error = state.Error,
        FilterExists = state.FilterExists,
        ConsumerExists = state.ConsumerExists,
        BindingExists = state.BindingExists,
        FilterQuery = state.FilterQuery,
        ConsumerCommandLine = state.ConsumerCommandLine,
    };

    /// <summary>快照记录的完整度（不含与配置的比对 —— 快照就是要恢复的基准）。</summary>
    public WmiSubscriptionCompleteness Completeness =>
        !QuerySucceeded ? WmiSubscriptionCompleteness.Unknown
        : FilterExists && ConsumerExists && BindingExists ? WmiSubscriptionCompleteness.Complete
        : FilterExists || ConsumerExists || BindingExists ? WmiSubscriptionCompleteness.Partial
        : WmiSubscriptionCompleteness.Absent;
}

/// <summary>
/// 游戏电源计划分节：按固定 GUID 判定的存在性、显示名称与激活状态，
/// 另记录快照时刻的活动方案 GUID（恢复"快照时未激活"的方案时切回该方案）。
/// 快照不逐项记录方案设置值 —— 重建走完整的创建路径（复制模板 → 改名 → 应用设置）。
/// </summary>
public sealed class SnapshotPowerPlan
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    /// <summary>本工具方案（固定 GUID）在快照时刻是否存在。</summary>
    public bool Exists { get; init; }

    /// <summary>方案当时的显示名称（存在且读取成功时非空）。</summary>
    public string? Name { get; init; }

    /// <summary>当时是否为活动方案（活动方案读取失败时为 null，恢复只保证存在性）。</summary>
    public bool? IsActive { get; init; }

    /// <summary>快照时刻的活动方案 GUID（读取失败或不存在时为 null）。</summary>
    public string? ActiveSchemeGuid { get; init; }
}
