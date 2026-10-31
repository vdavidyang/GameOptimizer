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
/// SEC-05 定案：关键进程集合与进程名形状校验已提升为 <see cref="ProcessTargetPolicy"/>，本类只保留
/// 旧配置导入特有的来源分级，条目准入统一委托共享策略。
/// </summary>
public static class LegacySettingsImportPolicy
{
    /// <summary>
    /// 该来源能否自动导入（无需用户确认）。除当前用户与安装目录外的**一切**取值都需要确认 ——
    /// 包括未来新增的来源与 <see cref="LegacySettingsSource.Unknown"/>（旧调用形态没有声明来源）。
    /// </summary>
    public static bool RequiresExplicitConfirmation(LegacySettingsSource source) =>
        source is not (LegacySettingsSource.CurrentUser or LegacySettingsSource.InstallDirectory);

    /// <summary>是否属于不得写入配置的关键系统进程（含 <c>.exe</c> 与不含扩展名两种写法）。</summary>
    public static bool IsProtectedProcess(string? process) => ProcessTargetPolicy.IsProtectedProcess(process);

    /// <summary>进程名能否作为 IFEO 键名 / 进程匹配目标（拒绝路径形态、非法字符与空名）。</summary>
    public static bool IsValidProcessName(string? process) => ProcessTargetPolicy.IsValidProcessName(process);

    /// <summary>来源的中文描述（备注与日志共用一份措辞，避免各处各自翻译）。</summary>
    public static string Describe(LegacySettingsSource source) => source switch
    {
        LegacySettingsSource.CurrentUser => "当前用户",
        LegacySettingsSource.InstallDirectory => "安装目录",
        LegacySettingsSource.OtherUserProfile => "其他用户",
        _ => "来源未声明",
    };
}
