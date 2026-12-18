namespace GameOptimizer.Worker;

/// <summary>
/// Worker 退出码（唯一的出口值集合，由 <see cref="CommandRouter"/> 折算；
/// 约定与实现由 <c>GameOptimizer.Worker.Tests</c> 的退出码矩阵锁定）。
/// ERR-05：未处理异常（命令处理函数抛出的契约外异常、顶层兜底）同样折算为本集合内的
/// <see cref="Failure"/> 并尽力写入 <c>worker.log</c> —— 进程不以运行时崩溃码退出。
/// </summary>
internal static class WorkerExitCodes
{
    /// <summary>成功。</summary>
    public const int Success = 0;

    /// <summary>执行失败（用例报告失败 / 结构性拒绝 / 未处理异常经 ERR-05 兜底折算）。</summary>
    public const int Failure = 1;

    /// <summary>
    /// 用法错误：未知命令，或参数不符合该命令的约定 —— 固定命令只接受命令本身；
    /// <c>export-state [路径]</c>、<c>restore-state &lt;路径&gt; [--dry-run] [--include-foreign]</c>、
    /// <c>verify-state &lt;路径&gt;</c> 按各自定义接受参数，JSON CLI 按其命令形态接受参数，
    /// 无法识别 / 重复的参数同样折算为本值。
    /// </summary>
    public const int Usage = 2;

    /// <summary>锁、权限、文件或其他外部依赖不可用（FEAT-43 JSON CLI）。</summary>
    public const int ExternalDependencyUnavailable = 3;
}
