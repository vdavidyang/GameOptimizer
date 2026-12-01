namespace GameOptimizer.Core.Optimization;

/// <summary>
/// WQL 进程事件监听查询的统一构造器（纯函数，可单测）。
/// 输出格式沿用旧版实现的查询语义，避免两套实现漂移；
/// 进程名中的单引号按 WQL 规则转义为两个单引号。
/// 换行用显式 '\n'（WQL 语义无关换行风格；避免输出随源文件行尾漂移）。
/// </summary>
public static class WmiQueryBuilder
{
    /// <summary>
    /// 进程创建事件的轮询间隔（秒）：沿用旧版实现的 <c>WITHIN 5</c>，创建 → 回调的时延是用户可感知项。
    /// </summary>
    public const int ProcessCreationPollingSeconds = 5;

    /// <summary>
    /// 进程退出事件的轮询间隔（秒，FEAT-08）：退出还原只需"游戏结束后合理时间内回到原方案"，
    /// 时延不是用户可感知项；间隔取 10 秒把轮询频率降到创建事件的一半，控制 <c>__InstanceDeletionEvent</c>
    /// 的常驻 WMI 开销（计划 §9 分诊：间隔过小 = 高频轮询）。
    /// </summary>
    public const int ProcessDeletionPollingSeconds = 10;

    /// <summary>WQL 按 Win32_Process.Name（含 .exe）匹配：缺失 .exe 后缀时补齐（对齐旧版反作弊键 + '.exe' 的行为）。</summary>
    public static string NormalizeProcessName(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName : processName + ".exe";

    /// <summary>
    /// 构造进程创建事件查询。集合为空时抛出：旧实现会生成 <c>AND ()</c>，那是一条看起来已启用、
    /// 实际永不触发的订阅 —— 目标为空时应当禁用订阅，而不是拼一个空查询（WMI-02 定案）。
    /// </summary>
    /// <exception cref="ArgumentException">进程名为空集合。</exception>
    public static string BuildProcessCreationQuery(IEnumerable<string> processNames) =>
        BuildProcessEventQuery("__InstanceCreationEvent", ProcessCreationPollingSeconds, processNames);

    /// <summary>
    /// 构造进程退出事件查询（FEAT-08）：<c>__InstanceDeletionEvent</c> 的 <c>TargetInstance</c> 保留
    /// 被结束进程的原对象，故与创建事件用同一套 <c>Win32_Process.Name</c> 条件。
    /// 集合为空时抛出（同 <see cref="BuildProcessCreationQuery"/>：空列表应禁用订阅而不是拼空查询）。
    /// </summary>
    /// <exception cref="ArgumentException">进程名为空集合。</exception>
    public static string BuildProcessDeletionQuery(IEnumerable<string> processNames) =>
        BuildProcessEventQuery("__InstanceDeletionEvent", ProcessDeletionPollingSeconds, processNames);

    /// <summary>进程事件的公共查询形态：事件类（创建 / 退出）与轮询间隔是唯一差异，条件构造完全共享。</summary>
    private static string BuildProcessEventQuery(string eventClass, int withinSeconds, IEnumerable<string> processNames)
    {
        // SET-07：目标名按与配置去重同一口径归一化并去重 —— 配置里遗留的 "game" / "game.exe" 并存
        // 不会让 WQL 出现两条指向同一映像的条件（归一化幂等，已归一化的调用方不受影响）。
        var names = processNames
            .Select(NormalizeProcessName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var conditions = names
            .Select(name => $"TargetInstance.Name = '{name.Replace("'", "''", StringComparison.Ordinal)}'")
            .ToList();
        if (conditions.Count == 0)
        {
            throw new ArgumentException(
                "进程列表为空，无法生成监控查询；目标列表为空时应禁用订阅", nameof(processNames));
        }

        return $"SELECT * FROM {eventClass} WITHIN {withinSeconds}\n"
            + "WHERE TargetInstance ISA 'Win32_Process'\n"
            + $"AND ({string.Join(" OR ", conditions)})";
    }
}
