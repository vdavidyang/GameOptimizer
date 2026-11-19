using GameOptimizer.Core.Events;

namespace GameOptimizer.App.EventNotifications;

/// <summary>
/// 新会话通知监视器（FEAT-25）：Start / Stop 由组合根（按偏好）与事件页开关控制；
/// 检测到运行期间新增的优化会话时触发回调。App 内通知条形态（计划 §6.6 开工评审定案）——
/// 系统 toast 不采用：unpackaged WinUI 的应用通知需要应用身份（AUMID）注册，要么安装期
/// 写入（与"零系统写入"验收面冲突）要么运行时写入，身份未注册时 toast 还会静默不达。
/// </summary>
public interface IEventNotificationWatcher
{
    bool IsRunning { get; }

    /// <summary>启动监视（幂等）：先做一次基线尾读抬高水位线 —— 启动时已存在的会话不通知。</summary>
    void Start();

    /// <summary>停止监视（幂等）。</summary>
    void Stop();

    /// <summary>
    /// 检测到新增会话（可能一批多个；在监视器的防抖定时器线程触发，订阅方自行调度 UI 线程）。
    /// </summary>
    event EventHandler<IReadOnlyList<OptimizationEventSession>>? NewSessionsDetected;
}
