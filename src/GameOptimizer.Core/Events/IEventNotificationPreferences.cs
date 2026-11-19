namespace GameOptimizer.Core.Events;

/// <summary>
/// 新会话通知偏好端口（FEAT-25）：opt-in、默认关（FEAT-08 / FEAT-13 惯例）。
/// 该偏好只是本工具的机器级设置，不参与 IFEO / WMI / 电源计划等系统调度写入；
/// 通知本身零系统写入（文件监视是读）。
/// </summary>
public interface IEventNotificationPreferences
{
    /// <summary>读取开关（默认关：值缺失或读取失败都按关闭处理，关闭 = 零监视）。</summary>
    bool GetEnabled();

    /// <summary>保存开关；写入失败如实抛给调用方（界面回退开关并说明）。</summary>
    void Save(bool enabled);
}
