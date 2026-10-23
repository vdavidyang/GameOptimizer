namespace GameOptimizer.Core.Optimization;

/// <summary>
/// WQL 进程创建事件监听查询的统一构造器（纯函数，可单测）。
/// 输出格式沿用旧版实现的查询语义，避免两套实现漂移；
/// 进程名中的单引号按 WQL 规则转义为两个单引号。
/// 换行用显式 '\n'（WQL 语义无关换行风格；避免输出随源文件行尾漂移）。
/// </summary>
public static class WmiQueryBuilder
{
    /// <summary>WQL 按 Win32_Process.Name（含 .exe）匹配：缺失 .exe 后缀时补齐（对齐旧版反作弊键 + '.exe' 的行为）。</summary>
    public static string NormalizeProcessName(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName : processName + ".exe";

    /// <summary>
    /// 构造进程创建事件查询。集合为空时抛出：旧实现会生成 <c>AND ()</c>，那是一条看起来已启用、
    /// 实际永不触发的订阅 —— 目标为空时应当禁用订阅，而不是拼一个空查询（WMI-02 定案）。
    /// </summary>
    /// <exception cref="ArgumentException">进程名为空集合。</exception>
    public static string BuildProcessCreationQuery(IEnumerable<string> processNames)
    {
        var conditions = processNames
            .Select(name => $"TargetInstance.Name = '{name.Replace("'", "''", StringComparison.Ordinal)}'")
            .ToList();
        if (conditions.Count == 0)
        {
            throw new ArgumentException(
                "进程列表为空，无法生成监控查询；目标列表为空时应禁用订阅", nameof(processNames));
        }

        return "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
            + "WHERE TargetInstance ISA 'Win32_Process'\n"
            + $"AND ({string.Join(" OR ", conditions)})";
    }
}
