using Microsoft.Extensions.Logging;

namespace GameOptimizer.App;

/// <summary>
/// ViewModel 独占执行样板（MAINT-02）：忙碌门控 → 在途登记（延迟窗口关闭）→ 异常折算 →
/// 复位与命令可用性刷新的单点实现。忙碌标志与用户提示仍由各 ViewModel 持有为观察属性
/// （XAML 绑定不变），本类只经委托读写它们。
/// UI-06：忙碌拒绝不再静默 —— 拒绝语同时写入页面提示条，避免"点了没有任何反应"。
/// </summary>
internal sealed class ExclusiveOperationRunner(
    UiBusyTracker tracker,
    ILogger logger,
    Func<bool> isBusy,
    Action<bool> setBusy,
    Action<string> setFailureMessage,
    SystemWriteCoordinator? writeCoordinator = null)
{
    /// <summary>页面宿主形态（MAINT-18）：忙碌标志与提示条都是页面的观察属性，委托由宿主属性直接组成。</summary>
    public ExclusiveOperationRunner(
        UiBusyTracker tracker,
        ILogger logger,
        IOperationHost host,
        SystemWriteCoordinator? writeCoordinator = null)
        : this(tracker, logger, () => host.IsBusy, value => host.IsBusy = value, message => host.LastMessage = message, writeCoordinator)
    {
    }

    /// <summary>忙碌拒绝时的提示语（写入页面提示条，并由调用方返回给对话框 / 日志展示）。</summary>
    public const string BusyRejectionMessage = "已有操作进行中，请稍后重试";

    /// <summary>
    /// 独占执行一个操作。返回值是"调用方需要知道、但不一定显示在页面上"的错误原因：
    /// 忙碌拒绝为 <see cref="BusyRejectionMessage"/>（同时写入提示条），异常为异常消息
    /// （同时折算成用户文案写入提示条），正常完成为 null。
    /// </summary>
    /// <param name="refreshCommands">命令可用性刷新回调；仅在原先会刷新的调用点传入，避免改变按钮显示时机。</param>
    /// <param name="failureMessage">异常消息的用户文案折算；默认 <c>操作失败：{操作} —— {原因}</c>。</param>
    /// <param name="isSystemWrite">是否跨页面系统写入：为 true 且注入协调器时进入 App 级串行写门，
    /// 避免不同 ViewModel 的系统写入并发交错；只读刷新保持 false 不被长写入拖住。等待跨页写门期间仍登记在途。</param>
    public async Task<string?> RunAsync(
        string operationName,
        Func<Task<string?>> operation,
        Action? refreshCommands = null,
        Func<string, string>? failureMessage = null,
        bool isSystemWrite = false)
    {
        if (isBusy())
        {
            logger.LogWarning("操作 {Operation} 被拒绝：已有操作进行中", operationName);
            setFailureMessage(BusyRejectionMessage);
            return BusyRejectionMessage;
        }

        setBusy(true);
        refreshCommands?.Invoke();
        var trackerScope = tracker.Begin();
        try
        {
            return isSystemWrite && writeCoordinator is not null
                ? await writeCoordinator.RunAsync(() => RunBodyAsync(operationName, operation, failureMessage))
                : await RunBodyAsync(operationName, operation, failureMessage);
        }
        finally
        {
            // 先释放在途计数再清页面忙碌标志，保证 !IsBusy 必然蕴含 !tracker.IsBusy。
            trackerScope.Dispose();
            setBusy(false);
            refreshCommands?.Invoke();
        }
    }

    private async Task<string?> RunBodyAsync(
        string operationName,
        Func<Task<string?>> operation,
        Func<string, string>? failureMessage)
    {
        try
        {
            logger.LogInformation("开始执行：{Operation}", operationName);
            return await operation();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "操作 {Operation} 异常", operationName);
            setFailureMessage(failureMessage is null
                ? $"操作失败：{operationName} —— {ex.Message}"
                : failureMessage(ex.Message));
            return ex.Message;
        }
    }
}
