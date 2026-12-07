namespace GameOptimizer.Core.Status;

/// <summary>当前供电方式（PWR-04）：与"是否含电池"分开 —— 含电池的笔记本也可能查询不到交流状态。</summary>
public enum PowerSupplyState
{
    /// <summary>系统未报告交流 / 电池状态（查询成功但值未知，或查询失败）：不得当作交流电。</summary>
    Unknown,

    /// <summary>交流电供电（插电）。</summary>
    Ac,

    /// <summary>电池供电。</summary>
    Battery,
}

/// <summary>
/// 当前供电状态（PWR-04，只读）。<see cref="QuerySucceeded"/> 为 false 时 <see cref="State"/> 恒为
/// <see cref="PowerSupplyState.Unknown"/> —— 查询失败绝不猜成交流电；电池电量 / 是否含电池同样不臆测。
/// </summary>
public sealed record PowerSupplyStatus
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public PowerSupplyState State { get; init; } = PowerSupplyState.Unknown;

    /// <summary>电池信息是否可信；false 时 <see cref="HasBattery"/> 无意义（系统报告未知）。</summary>
    public bool BatteryInfoKnown { get; init; } = true;

    /// <summary>系统是否报告存在电池（台式机为 false；信息未知时也为 false，不能反推"没有电池"）。</summary>
    public bool HasBattery { get; init; }

    /// <summary>电池剩余电量百分比（0-100；未知时为 null）。</summary>
    public int? BatteryPercent { get; init; }

    public static PowerSupplyStatus Failed(string error) => new()
    {
        QuerySucceeded = false,
        Error = error,
        State = PowerSupplyState.Unknown,
    };
}

/// <summary>
/// 处理器拓扑能力（PWR-04，只读呈现）：P/E 核、EfficiencyClass、处理器组与当前进程相关性。
/// 只描述现网事实，不参与核心选择 —— 反作弊末核绑定与游戏清 bit 0 的冻结行为（SYS-01）不变。
/// CCD 数量没有公开查询接口，因此不在模型中伪造字段。
/// </summary>
public sealed record ProcessorTopology
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public int LogicalProcessorCount { get; init; }

    public int PhysicalCoreCount { get; init; }

    /// <summary>各物理核心的 EfficiencyClass（升序去重）；非混合架构通常只有 0。</summary>
    public IReadOnlyList<int> EfficiencyClasses { get; init; } = [];

    /// <summary>EfficiencyClass 为 0 的物理核心数（非混合架构即全部核心）。</summary>
    public int PerformanceCoreCount { get; init; }

    /// <summary>EfficiencyClass 大于 0 的物理核心数（非混合架构为 0）。</summary>
    public int EfficiencyCoreCount { get; init; }

    /// <summary>多类 EfficiencyClass 并存即混合架构（P/E 核）。</summary>
    public bool IsHybrid => EfficiencyClasses.Count > 1;

    public int ProcessorGroupCount { get; init; }

    /// <summary>单个处理器组最多可包含的逻辑处理器数（>64 逻辑处理器时仍为 64）。</summary>
    public int MaxProcessorsPerGroup { get; init; }

    /// <summary>检查进程自身（主处理器组）的当前相关性掩码。</summary>
    public long CurrentProcessAffinityMask { get; init; }

    /// <summary>当前进程相关性是否读取成功；false 时掩码无意义，呈现为未知。</summary>
    public bool CurrentAffinityKnown { get; init; }

    /// <summary>
    /// 性能核（最低 EfficiencyClass）在第一个处理器组内的逻辑处理器掩码（FEAT-15）。
    /// 多组机器只累计组 0 的位（混合亲和性策略只在单组内选核，多组整体回退现行规则）；
    /// 拓扑不完整 / 无核心记录时为 0。
    /// </summary>
    public long PerformanceCoreGroupMask { get; init; }

    /// <summary>能效核（高于最低 EfficiencyClass）在第一个处理器组内的逻辑处理器掩码（FEAT-15），口径同上。</summary>
    public long EfficiencyCoreGroupMask { get; init; }

    /// <summary>
    /// 每个处理器组内的 P / E 掩码（FEAT-42）。每一项只属于一个组；消费方不得把这些
    /// 掩码合并成跨组的单个 <see cref="long"/>。
    /// </summary>
    public IReadOnlyList<ProcessorGroupMask> ProcessorGroups { get; init; } = [];

    public static ProcessorTopology Failed(string error) => new()
    {
        QuerySucceeded = false,
        Error = error,
    };
}

/// <summary>一个处理器组内的核心掩码事实。掩码的位只在 <see cref="Group"/> 内有意义。</summary>
public sealed record ProcessorGroupMask
{
    public required ushort Group { get; init; }
    public long PerformanceMask { get; init; }
    public long EfficiencyMask { get; init; }
}
