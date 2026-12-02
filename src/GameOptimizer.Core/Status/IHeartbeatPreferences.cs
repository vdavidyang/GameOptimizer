namespace GameOptimizer.Core.Status;

/// <summary>
/// 自动优化心跳的机器级偏好（FEAT-37，<c>HealthReminder</c> / <c>UpdateCheck</c> 先例：
/// HKLM 应用设置、不写用户漫游数据）。实现位于 GameOptimizer.Windows（注册表适配器）。
/// <see cref="GetEnabled"/> 默认开 —— 关闭时状态页与健康提醒都不读取事件记录（零查询零写盘）；
/// 读取失败按保守方向折算（当作开启，只读派生事实）。
/// <see cref="GetStaleAfterDays"/> 默认 7 天，合法范围 1–30 天；读取失败 / 越界按默认值折算。
/// 写入失败如实抛出（由呈现层折算，开关回退并说明）。
/// </summary>
public interface IHeartbeatPreferences
{
    /// <summary>"长期未触发"阈值的默认值（天）。</summary>
    public const int DefaultStaleAfterDays = 7;

    /// <summary>阈值下限（天）。</summary>
    public const int MinStaleAfterDays = 1;

    /// <summary>阈值上限（天）。</summary>
    public const int MaxStaleAfterDays = 30;

    /// <summary>心跳检查是否开启（默认 true；读取失败按开启折算）。</summary>
    bool GetEnabled();

    /// <summary>长期未触发的阈值天数（默认 <see cref="DefaultStaleAfterDays"/>，折算到 1–30）。</summary>
    int GetStaleAfterDays();

    /// <summary>记录开关（只在用户显式切换时写入）；失败如实抛出。</summary>
    void SaveEnabled(bool enabled);
}
