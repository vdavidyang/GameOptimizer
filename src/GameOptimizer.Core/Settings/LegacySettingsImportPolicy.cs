namespace GameOptimizer.Core.Settings;

/// <summary>
/// 旧版配置导入的信任边界与条目准入（SEC-02）。旧版 `games.json` 是按用户可写的文件，
/// 而导入结果是**机器级**配置，会被 SYSTEM 上下文的 Worker 与 IFEO 写入消费：任何本地用户都能在
/// 管理员首次运行前放置一份副本，因此导入不能把"文件存在"当成"用户同意"。
/// 规则：
/// <list type="bullet">
/// <item><b>来源分级</b>：只有当前用户与旧安装目录（由安装布局拥有）可以自动导入；
/// 其他用户配置文件下的副本一律视为不可信来源，必须显式确认（<see cref="RequiresExplicitConfirmation"/>），
/// 未声明来源的候选同样按不可信处理（fail-closed）。</item>
/// <item><b>关键进程拒绝</b>：系统关键进程不得进入配置 —— 一条注入的 <c>lsass.exe</c> 条目足以让
/// "全部写入"给登录鉴权进程写 IFEO 优先级或在回调里调整其亲和性。</item>
/// <item><b>进程名形状</b>：IFEO 键名不允许路径分隔符 / 冒号 / 非法文件名字符，也必须有长度上限；
/// 这类条目不是"某个游戏的进程名"，不应进入配置。</item>
/// </list>
/// 本类只做判定，不读写文件（Core 保持零 Windows 依赖，进程名比较是纯字符串运算）。
/// </summary>
public static class LegacySettingsImportPolicy
{
    /// <summary>IFEO 子键名的实用上限（注册表键名上限 255 字符，这里不允许贴边）。</summary>
    private const int MaxProcessNameLength = 255;

    /// <summary>
    /// 禁止写入配置的关键进程（不含扩展名比较，大小写不敏感）。
    /// 覆盖会话 / 登录 / 鉴权 / 服务控制与内核态"进程"：lowering 它们会直接影响登录、安全策略与整机稳定性。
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

    /// <summary>
    /// 该来源能否自动导入（无需用户确认）。除当前用户与安装目录外的**一切**取值都需要确认 ——
    /// 包括未来新增的来源与 <see cref="LegacySettingsSource.Unknown"/>（旧调用形态没有声明来源）。
    /// </summary>
    public static bool RequiresExplicitConfirmation(LegacySettingsSource source) =>
        source is not (LegacySettingsSource.CurrentUser or LegacySettingsSource.InstallDirectory);

    /// <summary>是否属于不得写入配置的关键系统进程（含 <c>.exe</c> 与不含扩展名两种写法）。</summary>
    public static bool IsProtectedProcess(string? process) =>
        TryNormalize(process, out var name) && ProtectedProcessNames.Contains(name);

    /// <summary>进程名能否作为 IFEO 键名 / 进程匹配目标（拒绝路径形态、非法字符与空名）。</summary>
    public static bool IsValidProcessName(string? process) => TryNormalize(process, out _);

    /// <summary>来源的中文描述（备注与日志共用一份措辞，避免各处各自翻译）。</summary>
    public static string Describe(LegacySettingsSource source) => source switch
    {
        LegacySettingsSource.CurrentUser => "当前用户",
        LegacySettingsSource.InstallDirectory => "安装目录",
        LegacySettingsSource.OtherUserProfile => "其他用户",
        _ => "来源未声明",
    };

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
