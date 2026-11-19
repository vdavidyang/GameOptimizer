namespace GameOptimizer.Core.Status;

/// <summary>
/// 健康提醒卡关闭标记的机器级偏好（FEAT-24，<c>UpdateCheck</c> 先例：HKLM 应用设置、不写用户漫游数据）。
/// 实现位于 GameOptimizer.Windows（注册表适配器）；读取失败按保守方向折算（当作未关闭 —— 提醒宁多勿漏），
/// 写入失败如实抛出（由呈现层折算，关闭失败时提醒卡保持可见）。
/// </summary>
public interface IHealthReminderPreferences
{
    /// <summary>提醒卡是否已被用户关闭（默认 false；读取失败按未关闭折算）。</summary>
    bool GetDismissed();

    /// <summary>关闭时的主题清单（分号连接，固定顺序）；与当前主题集一致时关闭才生效 ——
    /// 出现新的可修复主题时提醒回归。读取失败按空折算（视为未关闭过）。</summary>
    string GetDismissedSubjects();

    /// <summary>
    /// 记录用户关闭动作（写入只在用户显式点击关闭时发生 —— 提醒卡的推导与呈现零系统写入）。
    /// 写失败如实抛出，由呈现层折算并在卡片上提示可重试。
    /// </summary>
    void SaveDismissal(bool dismissed, string dismissedSubjects);
}
