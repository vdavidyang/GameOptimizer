namespace GameOptimizer.Core.Maintenance;

/// <summary>
/// 部署体检首次运行提示的机器级偏好端口（FEAT-33）：记录"不再提示"的选择（默认未关闭 = 每次启动
/// 都提示）。实现位于 GameOptimizer.Windows（HKLM 键属系统适配层）；关闭提示是纯信息性偏好，
/// 不影响任何系统写入面。
/// </summary>
public interface IDeploymentWizardPreferences
{
    /// <summary>"不再提示"是否已记录；读取失败按未关闭折算（提示重复出现无副作用，宁多勿少）。</summary>
    bool GetPromptDismissed();

    /// <summary>记录"不再提示"；写入失败如实上抛（界面回退并说明需要管理员权限）。</summary>
    void SavePromptDismissed();
}
