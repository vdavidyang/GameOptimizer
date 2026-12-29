using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;

namespace GameOptimizer.Core.Settings;

/// <summary>设置加载来源：返回的 <see cref="SettingsLoadResult.Settings"/> 实际取自哪里。</summary>
public enum SettingsSource
{
    /// <summary>本次从数据目录中的 games.json 读取成功。</summary>
    File,

    /// <summary>内置默认列表（文件不存在，或文件不可用且没有可用的上次读取结果）。</summary>
    Defaults,

    /// <summary>
    /// 本进程内上一次成功读取的配置（CFG-01）：文件当前读不到或已损坏时的只读替代，
    /// 只用于让界面继续显示用户真实的列表，不作为任何系统写入的依据。
    /// </summary>
    LastKnownGood,
}

/// <summary>
/// 设置加载结局（CFG-01）：把"文件不存在"与"文件存在但读不到 / 不可解析"分开。
/// 前者内置默认列表就是本机唯一的配置基线；后者内置默认只是兜底展示值，
/// 不能代表用户配置——按它执行优化或重建订阅会把已删除的条目重新写进系统。
/// 只有 <see cref="Ok"/> 与 <see cref="Missing"/> 允许作为系统写入的依据。
/// </summary>
public enum SettingsLoadOutcome
{
    /// <summary>games.json 读取并解析成功。</summary>
    Ok,

    /// <summary>games.json 不存在（全新安装 / 尚未保存）：内置默认列表是合法基线。</summary>
    Missing,

    /// <summary>
    /// games.json 存在但内容不可用：语法损坏、根节点不受支持、段缺失或"条目存在但全部无效"。
    /// 用户主动清空的显式空数组（<c>games: []</c> / <c>antiCheat: []</c>）是合法配置，属于 <see cref="Ok"/>（CFG-05）。
    /// </summary>
    Corrupt,

    /// <summary>games.json 存在但本次读取失败（IO / 共享冲突 / 权限），已做有限重试。</summary>
    Transient,
}

/// <summary>加载结局的判定口径（唯一实现，避免各处各自解释枚举）。</summary>
public static class SettingsLoadOutcomeExtensions
{
    /// <summary>
    /// 该结局下的配置能否驱动系统写入（IFEO、WMI 订阅、电源计划）。
    /// 只有"读取成功"与"文件确实不存在"为真。
    /// </summary>
    public static bool CanApplyToSystem(this SettingsLoadOutcome outcome) =>
        outcome is SettingsLoadOutcome.Ok or SettingsLoadOutcome.Missing;

    /// <summary>结局的中文技术描述（只进日志与诊断详情，不作为界面文案）。</summary>
    public static string Describe(this SettingsLoadOutcome outcome) => outcome switch
    {
        SettingsLoadOutcome.Ok => "读取成功",
        SettingsLoadOutcome.Missing => "配置不存在",
        SettingsLoadOutcome.Corrupt => "配置损坏",
        SettingsLoadOutcome.Transient => "配置读取失败",
        _ => outcome.ToString(),
    };
}

/// <summary>
/// 设置加载结果：<see cref="Settings"/> 非空时可用；回退时 <see cref="FallbackReason"/>
/// 说明原因（供状态页展示，不做静默覆盖）。旧数组格式的自动迁移（备份原文件后原子写入新格式）已随 P3 落地。
/// </summary>
public sealed record SettingsLoadResult
{
    public required OptimizerSettings Settings { get; init; }

    internal FileRevision? Revision { get; init; }

    public SettingsSource Source { get; init; } = SettingsSource.File;

    /// <summary>加载结局（CFG-01）；决定结果能否作为系统写入依据。</summary>
    public SettingsLoadOutcome Outcome { get; init; } = SettingsLoadOutcome.Ok;

    /// <summary>Stable code for logs and automation; UI text remains in <see cref="FallbackReason"/>.</summary>
    public SettingsLoadReasonCode ReasonCode { get; init; }

    public SettingsLoadReasonCode EffectiveReasonCode =>
        ReasonCode == SettingsLoadReasonCode.None
            ? SettingsResultCodeDefaults.For(Outcome)
            : ReasonCode;

    /// <summary>逐项校验被跳过的条目警告（条目级失败不阻断其余项，沿用旧版实现语义）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string? FallbackReason { get; init; }

    /// <summary>
    /// 本结果能否驱动系统写入。为 false 时（文件存在但读不到 / 损坏）调用方必须跳过
    /// IFEO / WMI / 电源计划写入并留下明确日志，不得按内置默认列表执行。
    /// </summary>
    public bool CanApplyToSystem => Outcome.CanApplyToSystem();

    /// <summary>
    /// 不能作为编辑 / 写入基准时的用户可读原因（CFG-04）：结局描述 + 恢复指引。
    /// 页面保存、批量添加与整包保存共用这一份措辞，避免各入口各自发明"配置不可用"的文案。
    /// </summary>
    public string DescribeUnavailable() => Outcome switch
    {
        SettingsLoadOutcome.Corrupt =>
            $"配置损坏（{FallbackReason}）；本次未改写 games.json。请修复该文件，或从数据目录中的 .Invalid-*.bak 备份恢复后重试",
        SettingsLoadOutcome.Transient =>
            $"配置读取失败（{FallbackReason}）；本次未改写 games.json。请确认该文件未被占用、当前账户可读后重试",
        _ => $"{Outcome.Describe()}（{FallbackReason}）；本次未改写 games.json",
    };
}
