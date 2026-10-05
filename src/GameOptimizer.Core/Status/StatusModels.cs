namespace GameOptimizer.Core.Status;

/// <summary>
/// 一套 WMI 永久事件订阅的完整组合状态：filter、consumer、binding 三要素缺一不可
/// （对齐 PowerShell 版 Test-WmiSubscriptionExists 的 P1 语义）。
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

/// <summary>游戏电源计划状态（存在性 + 是否为当前活动方案）。</summary>
public sealed class PowerPlanStatus
{
    public bool Exists { get; init; }

    /// <summary>电源方案 GUID（存在时非空）。</summary>
    public string? Guid { get; init; }

    /// <summary>是否为当前活动方案（不存在时为 null）。</summary>
    public bool? IsActive { get; init; }

    public bool QuerySucceeded { get; init; } = true;
    public string? Error { get; init; }

    public static PowerPlanStatus Failed(string error) => new() { QuerySucceeded = false, Error = error };
}

/// <summary>单个游戏进程的 IFEO 优先级状态（语义对齐 PS 版 Get-GamePriorityState：任一值存在即视为已写入）。</summary>
public sealed class GamePriorityStatus
{
    public required string Process { get; init; }

    /// <summary>PerfOptions 下是否已写入 CpuPriorityClass 或 IoPriority 任一值。</summary>
    public bool On { get; init; }

    public bool QuerySucceeded { get; init; } = true;
    public string? Error { get; init; }
}
