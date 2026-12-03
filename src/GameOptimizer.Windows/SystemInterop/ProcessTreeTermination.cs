using GameOptimizer.Core.Maintenance;

namespace GameOptimizer.Windows.SystemInterop;

/// <summary>
/// 进程树终止的可注入判定核心。Windows 适配器把 Process 的实际操作接入这里，
/// 测试可以注入每一步的异常 / 返回值而不依赖真实残留进程。
/// </summary>
internal static class ProcessTreeTermination
{
    internal const int ConfirmationTimeoutMilliseconds = 5_000;

    internal static ProcessTerminationOutcome Terminate(
        Func<bool> hasExited,
        Action killTree,
        Func<int, bool> waitForExit,
        Action drainOutput)
    {
        try
        {
            if (hasExited())
            {
                return ProcessTerminationOutcome.ExitedBeforeKill;
            }
        }
        catch (Exception)
        {
            return ProcessTerminationOutcome.ExitUnknown;
        }

        try
        {
            killTree();
        }
        catch (Exception)
        {
            try
            {
                return hasExited()
                    ? ProcessTerminationOutcome.ExitedBeforeKill
                    : ProcessTerminationOutcome.KillFailed;
            }
            catch (Exception)
            {
                return ProcessTerminationOutcome.ExitUnknown;
            }
        }

        try
        {
            if (!waitForExit(ConfirmationTimeoutMilliseconds))
            {
                return ProcessTerminationOutcome.ExitUnknown;
            }

            drainOutput();
            return ProcessTerminationOutcome.TreeKilled;
        }
        catch (Exception)
        {
            return ProcessTerminationOutcome.ExitUnknown;
        }
    }
}
