namespace GameOptimizer.Core.Optimization;

/// <summary>
/// WQL 进程创建事件监听查询的统一构造器（纯函数，可单测）。
/// 输出格式与 PS 版 New-WmiProcessCreationQuery 语义一致，避免两套实现漂移；
/// 进程名中的单引号按 WQL 规则转义为两个单引号。
/// 换行用显式 '\n'（WQL 语义无关换行风格；避免输出随源文件行尾漂移）。
/// </summary>
public static class WmiQueryBuilder
{
    /// <summary>WQL 按 Win32_Process.Name（含 .exe）匹配：缺失 .exe 后缀时补齐（对齐旧版反作弊键 + '.exe' 的行为）。</summary>
    public static string NormalizeProcessName(string processName) =>
        processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? processName : processName + ".exe";

    public static string BuildProcessCreationQuery(IEnumerable<string> processNames)
    {
        var conditions = string.Join(" OR ", processNames.Select(name =>
            $"TargetInstance.Name = '{name.Replace("'", "''", StringComparison.Ordinal)}'"));
        return "SELECT * FROM __InstanceCreationEvent WITHIN 5\n"
            + "WHERE TargetInstance ISA 'Win32_Process'\n"
            + $"AND ({conditions})";
    }
}
