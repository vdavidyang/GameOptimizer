namespace GameOptimizer.Core.Updates;

/// <summary>
/// 启动时自动检查更新的偏好端口（FEAT-10）：默认关，读取失败也按关闭处理。
/// 该偏好只是本工具的机器级设置，不参与 IFEO / WMI / 电源计划等系统调度写入。
/// </summary>
public interface IUpdateCheckPreferences
{
    bool GetCheckOnStartup();

    void SaveCheckOnStartup(bool enabled);
}
