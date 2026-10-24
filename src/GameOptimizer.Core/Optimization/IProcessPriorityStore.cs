using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>移除 IFEO 优先级的三态结果：Removed=已恢复/移除，NotOwned=无本工具记录（未做任何修改），Error=失败。</summary>
public enum PriorityRemovalStatus
{
    Removed,
    NotOwned,
    Error,
}

public sealed record PriorityRemovalResult(PriorityRemovalStatus Status, string? Error = null)
{
    public static PriorityRemovalResult Removed { get; } = new(PriorityRemovalStatus.Removed);

    public static PriorityRemovalResult NotOwned { get; } = new(PriorityRemovalStatus.NotOwned);

    public static PriorityRemovalResult Fail(string error) => new(PriorityRemovalStatus.Error, error);
}

/// <summary>
/// IFEO 优先级存储（设置 / 查询 / 精确恢复）。所有权边界（P1 定稿语义）：
/// 设置前记录 PerfOptions 原始值/类型/存在性（已有备份保留最初记录）；
/// 移除仅恢复/移除本工具写入的 CpuPriorityClass、IoPriority 两个值，并按备份精确还原类型；
/// 仅当键由本工具创建且现已为空时才删除键，绝不递归删除整个进程 IFEO 子树；
/// 无本工具备份的外部值（Foreign，IFEO-01）不会被删除或显示为本工具已写入。
/// 实现位于 GameOptimizer.Windows（注册表属于系统适配层）。
/// </summary>
public interface IProcessPriorityStore : IProcessPriorityInspector
{
    /// <summary>写入 CpuPriorityClass 与 IoPriority（DWord）；失败时返回 Error 并说明。</summary>
    OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io);

    /// <summary>移除并按备份精确恢复；无本工具记录时返回 NotOwned（幂等无操作，不算失败）。</summary>
    PriorityRemovalResult RemovePriority(string processName);

    /// <summary>枚举本工具记录过 IFEO 快照的进程名（用于卸载时全量恢复系统状态，P4）。</summary>
    IReadOnlyList<string> GetBackedUpProcessNames();
}
