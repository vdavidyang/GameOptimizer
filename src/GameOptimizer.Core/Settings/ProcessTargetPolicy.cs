using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 进程目标准入策略（SEC-05）：配置里允许出现哪些进程名，以及哪些进程绝不允许被本工具写入
/// IFEO 优先级、运行时优先级 / 亲和性，或成为 WMI 订阅的监控目标。
/// <para>SEC-05 定案：旧版配置导入（<see cref="LegacySettingsImportPolicy"/>）与所有配置变更入口
/// （新增 / 编辑 / 反作弊新增 / 批量添加 / 配置导入 / 快照恢复 / 配置档切换）共用这一份判定；
/// 运行时生成 WMI 查询与写 IFEO 前再做一次纵深防御，手工编辑 <c>games.json</c> 也不能绕过。</para>
/// <para>只做进程名准入：不基于文件路径识别进程、不做签名校验（本轮边界）。比较是纯字符串运算，
/// Core 保持零 Windows 依赖。</para>
/// </summary>
public static class ProcessTargetPolicy
{
    /// <summary>IFEO 子键名的实用上限（注册表键名上限 255 字符，这里不允许贴边）。</summary>
    public const int MaxProcessNameLength = 255;

    /// <summary>
    /// 禁止写入配置 / 作为优化目标的关键进程（不含扩展名比较，大小写不敏感）。
    /// 覆盖会话 / 登录 / 鉴权 / 服务控制与内核态"进程"：给它们设置优先级或亲和性会直接影响登录、
    /// 安全策略与整机稳定性。
    /// </summary>
    private static readonly HashSet<string> ProtectedProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "smss",
        "csrss",
        "wininit",
        "winlogon",
        "services",
        "lsass",
        "lsaiso",
        "svchost",
        "system",
        "idle",
        "registry",
        "memory compression",
    };

    /// <summary>是否属于不得写入配置 / 不得作为优化目标的关键系统进程（含 <c>.exe</c> 与不含扩展名两种写法）。</summary>
    public static bool IsProtectedProcess(string? process) =>
        TryNormalize(process, out var name) && ProtectedProcessNames.Contains(name);

    /// <summary>进程名能否作为 IFEO 键名 / 进程匹配目标（拒绝路径形态、非法字符、空名与超长名）。</summary>
    public static bool IsValidProcessName(string? process) => TryNormalize(process, out _);

    /// <summary>该进程能否作为配置条目或系统写入目标：进程名形状合法且不属于关键系统进程。</summary>
    public static bool IsEligibleTarget(string? process) =>
        IsValidProcessName(process) && !IsProtectedProcess(process);

    /// <summary>
    /// 不允许作为目标时的明确原因（供配置保存、导入预览、IFEO 写入与运行时回调直接展示）；
    /// 允许时返回 null。不用泛化的"条目无效"掩盖安全类拒绝（SEC-05）。
    /// </summary>
    public static string? DescribeRejection(string? process)
    {
        if (!IsValidProcessName(process))
        {
            var trimmed = process?.Trim() ?? string.Empty;
            return trimmed.Length == 0
                ? "进程名不得为空"
                : $"进程名不合法：{trimmed}（不得包含路径分隔符、冒号或文件名非法字符）";
        }

        if (!IsProtectedProcess(process))
        {
            return null;
        }

        return $"关键系统进程不得写入配置或作为优化目标：{process!.Trim()}（"
            + "系统会话 / 鉴权 / 服务控制等进程不允许设置优先级或 CPU 亲和性）";
    }

    /// <summary>收集一组进程名中不允许作为目标的取值（按出现顺序去重，保留原始文本供日志 / 提示回显）。</summary>
    public static IReadOnlyList<string> CollectRejectedTargets(IEnumerable<string?> processes)
    {
        var rejected = new List<string>();
        foreach (var process in processes)
        {
            if (IsEligibleTarget(process))
            {
                continue;
            }

            var display = string.IsNullOrWhiteSpace(process) ? "(空)" : process.Trim();
            if (!rejected.Contains(display, StringComparer.OrdinalIgnoreCase))
            {
                rejected.Add(display);
            }
        }

        return rejected;
    }

    /// <summary>
    /// 运行时"没有可监控目标"的说明：列表非空但条目全部被准入策略过滤（受保护进程 / 不合法进程名），
    /// 列出被拒取值便于日志与界面回显（SEC-05 留痕）。
    /// </summary>
    public static string DescribeNoEligibleTargets(string listName, IEnumerable<string?> processes) =>
        $"{listName}中没有可监控的目标（以下条目不得写入："
        + $"{string.Join("、", CollectRejectedTargets(processes))}），订阅应保持禁用";

    /// <summary>
    /// 过滤一份配置，返回只含可写入条目的副本与被拒绝的进程名（按出现顺序去重）。
    /// 供快照恢复与配置档切换这类"整份配置写回"入口使用；原对象不被修改。
    /// </summary>
    public static (OptimizerSettings Settings, IReadOnlyList<string> Rejected) FilterSettings(OptimizerSettings source)
    {
        var rejected = new List<string>();
        var games = new List<GameDefinition>(source.Games.Count);
        foreach (var game in source.Games)
        {
            if (Reject(game.Process, rejected))
            {
                continue;
            }

            games.Add(game);
        }

        var antiCheat = new List<AntiCheatDefinition>(source.AntiCheat.Count);
        foreach (var entry in source.AntiCheat)
        {
            if (Reject(entry.Process, rejected))
            {
                continue;
            }

            antiCheat.Add(entry);
        }

        return (new OptimizerSettings
        {
            SchemaVersion = source.SchemaVersion,
            Games = games,
            AntiCheat = antiCheat,
        }, rejected);
    }

    private static bool Reject(string process, List<string> rejected)
    {
        if (IsEligibleTarget(process))
        {
            return false;
        }

        if (!rejected.Contains(process, StringComparer.OrdinalIgnoreCase))
        {
            rejected.Add(process);
        }

        return true;
    }

    /// <summary>
    /// 归一化为"用于比较的进程基名"：去空白、去 <c>.exe</c> 后缀；路径形态与非法字符直接判为不合法
    /// （IFEO 键名不接受它们，且这类值更可能是注入而不是手写失误）。
    /// </summary>
    private static bool TryNormalize(string? process, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(process))
        {
            return false;
        }

        var trimmed = process.Trim();
        if (trimmed.Length > MaxProcessNameLength)
        {
            return false;
        }

        // 分隔符 / 冒号显式拒绝：不依赖 Path.GetInvalidFileNameChars()（其取值随平台变化，Core 需确定性）。
        if (trimmed.Contains('\\', StringComparison.Ordinal)
            || trimmed.Contains('/', StringComparison.Ordinal)
            || trimmed.Contains(':', StringComparison.Ordinal)
            || trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        if (trimmed is "." or "..")
        {
            return false;
        }

        var name = trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? trimmed[..^4] : trimmed;
        if (name.Length == 0)
        {
            return false;
        }

        normalized = name;
        return true;
    }
}
