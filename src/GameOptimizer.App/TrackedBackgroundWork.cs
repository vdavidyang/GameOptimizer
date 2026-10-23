using Microsoft.Extensions.Logging;

namespace GameOptimizer.App;

/// <summary>
/// 后台维护的关闭保护（LIFECYCLE-01）：把一段会在后台线程写机器级状态的工作登记进
/// <see cref="UiBusyTracker"/>，于是窗口关闭时 <see cref="MainWindow"/> 会取消关闭并在工作结束后
/// 自动补关 —— 用户"启动后立刻关窗"不再能把 WMI 替换截断在中间。
/// 关键细节：<see cref="UiBusyTracker.Begin"/> 必须在**调用线程**（UI 线程）上、在任务真正开跑之前
/// 完成登记；若放到 <c>Task.Run</c> 里登记，任务排队的那一小段窗口仍然可以窗口关闭 + 进程退出。
/// 失败只记日志：启动维护是幂等收敛，失败的系统状态保持原样，下次启动会重试。
/// </summary>
internal static class TrackedBackgroundWork
{
    public static Task Run(UiBusyTracker tracker, string description, Action work, ILogger logger)
    {
        var scope = tracker.Begin();

        return Task.Run(() =>
        {
            try
            {
                logger.LogInformation("后台维护开始：{Description}", description);
                work();
                logger.LogInformation("后台维护完成：{Description}", description);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "后台维护未完成：{Description}（系统状态保持原样，下次启动会重试）", description);
            }
            finally
            {
                // 计数归零会触发 Changed，MainWindow 据此执行被延迟的关闭。
                scope.Dispose();
            }
        });
    }
}
