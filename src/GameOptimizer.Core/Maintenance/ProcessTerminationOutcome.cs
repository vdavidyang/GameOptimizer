namespace GameOptimizer.Core.Maintenance;

/// <summary>超时后对外部进程树的可确认终止结局。</summary>
public enum ProcessTerminationOutcome
{
    /// <summary>执行终止前已确认进程自行退出。</summary>
    ExitedBeforeKill,

    /// <summary>终止调用成功且有界等待确认进程树退出。</summary>
    TreeKilled,

    /// <summary>终止调用失败，并确认进程仍未退出。</summary>
    KillFailed,

    /// <summary>无法确认进程树是否退出。</summary>
    ExitUnknown,
}
