namespace GameOptimizer.Core.Domain;

/// <summary>
/// CPU 优先级类，与 Windows IFEO <c>PerfOptions\CpuPriorityClass</c> 数值语义严格一致
/// （唯一权威定义；P1 报告 §4 的对照表迁移到此处，后续配置/IFEO 写入/文档共用）。
/// </summary>
public enum CpuPriority
{
    Idle = 1,
    Normal = 2,
    High = 3,
    Realtime = 4,
    BelowNormal = 5,
    AboveNormal = 6,
}

/// <summary>I/O 优先级，与 Windows IFEO <c>PerfOptions\IoPriority</c> 数值语义一致。</summary>
public enum IoPriority
{
    VeryLow = 0,
    Low = 1,
    Normal = 2,
    High = 3,
}

/// <summary>
/// 反作弊进程的运行时优先级（<see cref="System.Diagnostics.ProcessPriorityClass"/> 名称子集）。
/// Realtime 对反作弊过于危险，刻意不开放（与既有默认一致，见 P1 报告 §4）。
/// </summary>
public enum AntiCheatPriority
{
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
}
