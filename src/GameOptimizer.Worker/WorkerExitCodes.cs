namespace GameOptimizer.Worker;

/// <summary>
/// Worker 退出码（唯一的出口值集合，由 <see cref="CommandRouter"/> 折算；
/// 约定与实现由 <c>GameOptimizer.Worker.Tests</c> 的退出码矩阵锁定）。
/// </summary>
internal static class WorkerExitCodes
{
    /// <summary>成功。</summary>
    public const int Success = 0;

    /// <summary>执行失败（用例如实报告失败或结构性拒绝）。</summary>
    public const int Failure = 1;

    /// <summary>
    /// 用法错误：未知命令，或参数不符合该命令的约定 —— 八个固定命令只接受命令本身；
    /// <c>export-state [路径]</c>、<c>restore-state &lt;路径&gt; [--dry-run] [--include-foreign]</c>、
    /// <c>verify-state &lt;路径&gt;</c> 按各自定义接受参数，无法识别 / 重复的参数同样折算为本值。
    /// </summary>
    public const int Usage = 2;
}
