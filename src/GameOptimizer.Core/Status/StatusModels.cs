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

/// <summary>单个游戏进程的 IFEO 优先级状态（语义沿用旧版实现的优先级状态判定：任一值存在即视为已写入）。</summary>
public sealed class GamePriorityStatus
{
    public required string Process { get; init; }

    /// <summary>PerfOptions 下是否已写入 CpuPriorityClass 或 IoPriority 任一值。</summary>
    public bool On { get; init; }

    public bool QuerySucceeded { get; init; } = true;
    public string? Error { get; init; }
}
