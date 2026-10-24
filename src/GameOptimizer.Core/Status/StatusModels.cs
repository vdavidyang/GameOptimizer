using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Status;

/// <summary>
/// 一套 WMI 永久事件订阅的完整度 / 归属分类（WMI-02 定案）：把"只存在一部分"和
/// "齐全但内容不是当前配置写的"从布尔组合里显式拆出来，避免把两种情况都当成"未开启"。
/// </summary>
public enum WmiSubscriptionCompleteness
{
    /// <summary>状态查询失败：各项 Exists 不可信，任何写入判断都必须先当作"不知道"。</summary>
    Unknown,

    /// <summary>三要素都不存在：订阅未开启（没有可核对的对象）。</summary>
    Absent,

    /// <summary>只存在一部分：链路不完整，回调不会触发，需要按当前配置补齐。</summary>
    Partial,

    /// <summary>三要素齐全，且内容（WQL / 回调命令行）与当前配置生成的期望值一致。</summary>
    Complete,

    /// <summary>三要素齐全，但内容不是当前配置写入的（旧版本、旧脚本或其他工具）：需要按当前配置重建。</summary>
    Foreign,
}

/// <summary>
/// 一套 WMI 永久事件订阅的完整组合状态：filter、consumer、binding 三要素缺一不可
/// （对齐 旧版实现 Test-WmiSubscriptionExists 的 P1 语义）。
/// </summary>
public sealed class WmiSubscriptionState
{
    public required string FilterName { get; init; }
    public required string ConsumerName { get; init; }

    public bool FilterExists { get; init; }
    public bool ConsumerExists { get; init; }
    public bool BindingExists { get; init; }

    /// <summary>filter 的 WQL 查询文本（存在时非空；供迁移快照与诊断使用）。</summary>
    public string? FilterQuery { get; init; }

    /// <summary>consumer 的回调命令行（存在时非空；供迁移识别旧脚本引用与诊断使用）。</summary>
    public string? ConsumerCommandLine { get; init; }

    public bool IsComplete => FilterExists && ConsumerExists && BindingExists;

    /// <summary>
    /// 结构化完整度（不含"内容是否属于当前配置"的比对）：查询失败为 <see cref="WmiSubscriptionCompleteness.Unknown"/>，
    /// 三要素全无 <see cref="WmiSubscriptionCompleteness.Absent"/>，只存在一部分 <see cref="WmiSubscriptionCompleteness.Partial"/>，
    /// 齐全 <see cref="WmiSubscriptionCompleteness.Complete"/>。
    /// </summary>
    public WmiSubscriptionCompleteness Completeness =>
        !QuerySucceeded ? WmiSubscriptionCompleteness.Unknown
        : IsComplete ? WmiSubscriptionCompleteness.Complete
        : FilterExists || ConsumerExists || BindingExists ? WmiSubscriptionCompleteness.Partial
        : WmiSubscriptionCompleteness.Absent;

    /// <summary>
    /// 与当前配置生成的期望内容比对后的分类：结构不完整保持 <see cref="WmiSubscriptionCompleteness.Partial"/>；
    /// 三要素齐全但 WQL 或回调命令行与期望不一致（旧版本 / 旧脚本 / 其他工具写入）为
    /// <see cref="WmiSubscriptionCompleteness.Foreign"/>；一致才是 <see cref="WmiSubscriptionCompleteness.Complete"/>。
    /// </summary>
    public WmiSubscriptionCompleteness Classify(string expectedQuery, string expectedCommandLine)
    {
        if (Completeness != WmiSubscriptionCompleteness.Complete)
        {
            return Completeness;
        }

        return string.Equals(FilterQuery, expectedQuery, StringComparison.Ordinal)
            && string.Equals(ConsumerCommandLine, expectedCommandLine, StringComparison.Ordinal)
            ? WmiSubscriptionCompleteness.Complete
            : WmiSubscriptionCompleteness.Foreign;
    }

    /// <summary>三要素存在性摘要（<c>filter=True，consumer=True，binding=False</c>），供修复 / 失败文案使用。</summary>
    public string DescribeParts() => $"filter={FilterExists}，consumer={ConsumerExists}，binding={BindingExists}";

    /// <summary>
    /// 按当前配置归类后的内容完整度（FEAT-07 诊断报告携带）：与 <see cref="Completeness"/> 的结构口径
    /// 分开 —— 齐全但 WQL / 回调命令行与当前配置期望不一致时为 Foreign（同名订阅、旧版本残留、
    /// 回调指向非当前 Worker）。null 表示生成方没有按配置比对过，消费方不得把 null 当作任何归类使用。
    /// </summary>
    public WmiSubscriptionCompleteness? ContentCompleteness { get; init; }

    /// <summary>按当前配置期望内容归类并把结论附加到副本上（FEAT-07 诊断聚合用）：原始事实不变。</summary>
    public WmiSubscriptionState WithContentClassification(string expectedQuery, string expectedCommandLine) => new()
    {
        FilterName = FilterName,
        ConsumerName = ConsumerName,
        FilterExists = FilterExists,
        ConsumerExists = ConsumerExists,
        BindingExists = BindingExists,
        FilterQuery = FilterQuery,
        ConsumerCommandLine = ConsumerCommandLine,
        QuerySucceeded = QuerySucceeded,
        Error = Error,
        ContentCompleteness = Classify(expectedQuery, expectedCommandLine),
    };

    /// <summary>查询是否成功执行；为 false 时各项 Exists 值不可信。</summary>
    public bool QuerySucceeded { get; init; } = true;

    /// <summary>查询失败原因（QuerySucceeded=false 时非空）。</summary>
    public string? Error { get; init; }

    public static WmiSubscriptionState Failed(string filterName, string consumerName, string error) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
        QuerySucceeded = false,
        Error = error,
    };
}

/// <summary>
/// 游戏电源计划状态（存在性 + 是否为当前活动方案）。存在性**按固定 GUID 判定**（PWR-01）：
/// 显示名称只用于说明"方案被改名"，同名不同 GUID 的外部方案不会被当成本工具方案。
/// </summary>
public sealed class PowerPlanStatus
{
    /// <summary>本工具方案（<see cref="KnownIdentifiers.GamePowerPlanGuid"/>）是否存在。</summary>
    public bool Exists { get; init; }

    /// <summary>电源方案 GUID（存在时非空）。</summary>
    public string? Guid { get; init; }

    /// <summary>方案当前的显示名称（存在且查询成功时非空；被用户改名时为改后的名称）。</summary>
    public string? Name { get; init; }

    /// <summary>显示名称是否仍是标准名称（仅 <see cref="Exists"/> 为 true 时有意义；false 时下次启用会改回）。</summary>
    public bool NameMatches => string.Equals(Name, KnownIdentifiers.PowerPlanName, StringComparison.Ordinal);

    /// <summary>
    /// 与本工具方案同名、但 GUID 不同的外部方案（存在时说明"看起来像、但不是本工具的"）：
    /// 本工具不会重命名、覆盖或删除它，创建时如实报冲突。
    /// </summary>
    public string? ForeignSameNameGuid { get; init; }

    /// <summary>是否为当前活动方案（不存在时为 null）。</summary>
    public bool? IsActive { get; init; }

    public bool QuerySucceeded { get; init; } = true;
    public string? Error { get; init; }

    public static PowerPlanStatus Failed(string error) => new() { QuerySucceeded = false, Error = error };
}

/// <summary>
/// 单个进程 IFEO 优先级的所有权归类（IFEO-01 定案）：把"现网有值"从"本工具写入"里拆开，
/// 避免其他工具或用户手写的值被显示成本工具状态、关闭开关却因无备份（NotOwned）而无效。
/// </summary>
public enum IfeoPriorityOwnership
{
    /// <summary>两个目标值都不存在（本工具与外部都没有写入）。</summary>
    Missing,

    /// <summary>本工具写入（有快照备份）且现网两值与当前配置一致。</summary>
    Owned,

    /// <summary>本工具写入过（有快照备份）但现网值与当前配置不一致（配置变更 / 值被改写 / 只写了部分）。</summary>
    Drift,

    /// <summary>现网有值但没有本工具的快照备份（其他工具或用户手写）：不显示为本工具已写入，恢复时返回 NotOwned 不删除。</summary>
    Foreign,
}

/// <summary>
/// 单个游戏进程的 IFEO 优先级状态（IFEO-01 定案）：携带现网原始事实（两值存在性 / 实际值 /
/// 本工具备份存在性）与按当前配置比对后的所有权归类。旧布尔 <c>On</c> 的"任一值存在即已写入"
/// 被拆成两问：现网有没有值（事实）与值是不是本工具写的（所有权）。
/// </summary>
public sealed class GamePriorityStatus
{
    public required string Process { get; init; }

    /// <summary>PerfOptions 下 CpuPriorityClass 是否存在（现网事实，与归属无关）。</summary>
    public bool CpuPresent { get; init; }

    /// <summary>PerfOptions 下 IoPriority 是否存在（现网事实，与归属无关）。</summary>
    public bool IoPresent { get; init; }

    /// <summary>CpuPriorityClass 的实际值（存在且为整数值时非空；字符串等其他类型只记存在性，值不可比）。</summary>
    public int? CpuValue { get; init; }

    /// <summary>IoPriority 的实际值（存在且为整数值时非空）。</summary>
    public int? IoValue { get; init; }

    /// <summary>本工具是否记录过该进程的 IFEO 快照（HKLM\SOFTWARE\GameOptimizer\PerfOptionsBackup）。</summary>
    public bool OwnedBackup { get; init; }

    /// <summary>
    /// 所有权归类（Core 用例按当前配置比对后填定；未归类的原始事实为 null，
    /// 消费方不得把 null 当作任何一种已归类状态使用）。
    /// </summary>
    public IfeoPriorityOwnership? Ownership { get; init; }

    /// <summary>
    /// 本工具写入的优先级是否在现网生效（有快照备份且任一目标值存在）。外部值（Foreign）不算；
    /// 界面开关以此回填，因此外部写入的进程开关显示为关，与"恢复返回 NotOwned"的行为一致。
    /// </summary>
    public bool On => OwnedBackup && (CpuPresent || IoPresent);

    public bool QuerySucceeded { get; init; } = true;
    public string? Error { get; init; }

    /// <summary>按当前配置期望值归类所有权（Core 用例读取后调用）：返回带 <see cref="Ownership"/> 的新状态，原始事实不变。</summary>
    public GamePriorityStatus Classify(CpuPriority expectedCpu, IoPriority expectedIo) => new()
    {
        Process = Process,
        CpuPresent = CpuPresent,
        IoPresent = IoPresent,
        CpuValue = CpuValue,
        IoValue = IoValue,
        OwnedBackup = OwnedBackup,
        Ownership = ClassifyOwnership(
            CpuPresent, IoPresent, CpuValue, IoValue, OwnedBackup, (int)expectedCpu, (int)expectedIo),
        QuerySucceeded = QuerySucceeded,
        Error = Error,
    };

    /// <summary>
    /// 所有权归类纯函数（IFEO-01）：无值 <see cref="IfeoPriorityOwnership.Missing"/>；
    /// 有值无备份 <see cref="IfeoPriorityOwnership.Foreign"/>；有备份且两值都存在并与配置一致
    /// <see cref="IfeoPriorityOwnership.Owned"/>；其余（值与配置不一致、非整数值、只存在一部分）为
    /// <see cref="IfeoPriorityOwnership.Drift"/>。
    /// </summary>
    public static IfeoPriorityOwnership ClassifyOwnership(
        bool cpuPresent, bool ioPresent, int? cpuValue, int? ioValue, bool ownedBackup,
        int expectedCpu, int expectedIo)
    {
        if (!cpuPresent && !ioPresent)
        {
            return IfeoPriorityOwnership.Missing;
        }

        if (!ownedBackup)
        {
            return IfeoPriorityOwnership.Foreign;
        }

        return cpuPresent && cpuValue == expectedCpu && ioPresent && ioValue == expectedIo
            ? IfeoPriorityOwnership.Owned
            : IfeoPriorityOwnership.Drift;
    }
}
