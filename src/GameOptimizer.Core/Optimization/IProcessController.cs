using System.Diagnostics;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// 运行中的进程快照（供用例层逐进程操作与报告）。
/// <see cref="StartTime"/> 是可选的事实（FEAT-37）：只用于事件里的"启动 → 动作写入"时延，
/// 启动时间不可读（受保护进程 / 已退出）时为 null，不影响优先级与亲和性操作。
/// </summary>
public sealed record RunningProcess(int Id, string Name, DateTimeOffset? StartTime = null);

/// <summary>
/// 运行中进程的优先级与亲和性操作（系统适配层接口，实现位于 GameOptimizer.Windows）。
/// 方法失败以异常表达（进程退出 / 权限拒绝等），由用例逐进程捕获并报告，不吞错。
/// </summary>
public interface IProcessController
{
    /// <summary>按进程名（不含 .exe 扩展名）查找运行中的进程。</summary>
    IReadOnlyList<RunningProcess> FindByName(string processName);

    /// <summary>设置进程优先级类（ProcessPriorityClass 语义）。</summary>
    void SetPriority(int processId, ProcessPriorityClass priority);

    /// <summary>读取进程当前亲和性掩码（主处理器组；超过 64 逻辑处理器的机器仅覆盖当前组）。</summary>
    long GetAffinityMask(int processId);

    /// <summary>设置进程亲和性掩码（主处理器组语义，与 .NET Process.ProcessorAffinity 语义一致）。</summary>
    void SetAffinityMask(int processId, long mask);
}

/// <summary>系统信息（逻辑核心数等），实现位于 GameOptimizer.Windows（WMI 查询 + 回退）。</summary>
public interface ISystemInformation
{
    /// <summary>物理机的逻辑处理器总数（含全部处理器组）；查询失败时回退进程可见核心数。</summary>
    int GetLogicalProcessorCount();
}
