using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Diagnostics;

/// <summary>
/// 只读诊断报告（FEAT-04）：全部字段都是结构化数据，不含任何呈现文案 —— 报告文本由
/// 消费方（App 报告页 / Worker 日志行）从本模型自行渲染，与 COPY-01 取向一致。
/// 任一分节失败只影响该节，报告仍完整产出并如实标注失败原因。
/// </summary>
public sealed class DiagnosticsReport
{
    public required string Version { get; init; }

    public required DateTimeOffset GeneratedAt { get; init; }

    /// <summary>报告生成进程的运行用户（Environment.UserName；呈现层可脱敏）。</summary>
    public required string UserName { get; init; }

    /// <summary>报告生成进程是否以提升权限运行（Environment.IsPrivilegedProcess）。</summary>
    public required bool IsElevated { get; init; }

    /// <summary>机器级数据目录（呈现层可脱敏；ACL 分节的检查对象）。</summary>
    public required string DataDirectory { get; init; }

    /// <summary>系统能力：逻辑处理器总数与 >64 判定（约束 6 / SYS-01）。</summary>
    public required DiagnosticsSection<SystemCapabilities> System { get; init; }

    /// <summary>当前供电状态（PWR-04，只读）：交流 / 电池 / 未知，查询失败绝不猜成交流。</summary>
    public required DiagnosticsSection<PowerSupplyStatus> PowerSupply { get; init; }

    /// <summary>处理器拓扑能力（PWR-04，只读呈现；不参与核心选择，SYS-01 行为不变）。</summary>
    public required DiagnosticsSection<ProcessorTopology> ProcessorTopology { get; init; }

    public required WmiSubscriptionState AntiCheatWmi { get; init; }

    public required WmiSubscriptionState GameAffinityWmi { get; init; }

    /// <summary>
    /// 游戏退出还原电源计划订阅（FEAT-08，默认关；FEAT-27 纳入报告）：三要素状态与按当前配置的内容归属
    /// —— 未开启时三要素全无（正常态），归属按期望空查询落空。
    /// </summary>
    public required WmiSubscriptionState GameExitWmi { get; init; }

    /// <summary>游戏启动自动激活电源计划订阅（FEAT-13，默认关）：三要素状态与按当前配置的内容归属。</summary>
    public required WmiSubscriptionState GameLaunchWmi { get; init; }

    public required PowerPlanStatus PowerPlan { get; init; }

    /// <summary>本工具记录过 IFEO 快照的进程名（IFEO 备份完整性面）。</summary>
    public required DiagnosticsSection<IReadOnlyList<string>> IfeoBackups { get; init; }

    /// <summary>
    /// 配置内游戏进程的 IFEO 归属冲突检测（FEAT-07）：逐进程按当前配置归类
    /// Owned / Drift / Foreign / Missing（IFEO-01 语义），只报告不接管。
    /// </summary>
    public required DiagnosticsSection<IfeoOwnershipDiagnostics> IfeoOwnership { get; init; }

    /// <summary>Worker 可执行文件可达性（安装布局内的路径与存在性）。</summary>
    public required DiagnosticsSection<WorkerDiagnostics> Worker { get; init; }

    public required DataDirectoryAclStatus DataDirectoryAcl { get; init; }

    /// <summary>配置来源与警告（只报来源、条目计数与警告，不收集 games.json 全文）。</summary>
    public required DiagnosticsSection<SettingsDiagnostics> Settings { get; init; }

    /// <summary>
    /// 只读系统体检（FEAT-29）：Game Mode / Game Bar 后台录制 / HAGS / VBS / 待重启更新 /
    /// Defender 状态 / 同名电源方案冲突 / 混合拓扑的逐项结构化结论。零写入的呈现面，
    /// 任一项读取失败在该项内折算为"无法确认"，不影响其余项。
    /// </summary>
    public required DiagnosticsSection<SystemHealthReport> SystemHealth { get; init; }
}

/// <summary>单个诊断分节的通用外壳：失败折算为本节自己的 QuerySucceeded=false + Error，不影响其余分节。</summary>
public sealed class DiagnosticsSection<T> where T : class
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    /// <summary>Stable section outcome; error text is presentation data.</summary>
    public DiagnosticsReasonCode ReasonCode { get; init; } = DiagnosticsReasonCode.None;

    public T? Value { get; init; }

    public static DiagnosticsSection<T> Ok(T value) => new() { Value = value };

    public static DiagnosticsSection<T> Fail(string error) => new()
    {
        QuerySucceeded = false,
        Error = error,
        ReasonCode = DiagnosticsReasonCode.QueryFailed,
    };
}

/// <summary>Stable outcome for an individual read-only diagnostics section.</summary>
public enum DiagnosticsReasonCode
{
    None,
    QueryFailed,
}

/// <summary>系统能力（逻辑处理器数与 >64 判定）。</summary>
public sealed record SystemCapabilities(int LogicalProcessorCount)
{
    /// <summary>反作弊"绑定末核"在超过 64 逻辑处理器时按约束 6 保守拒绝（SYS-01 定案）。</summary>
    public bool Exceeds64LogicalProcessors => LogicalProcessorCount > 64;
}

/// <summary>Worker 可执行文件可达性。</summary>
public sealed record WorkerDiagnostics(string? ExePath, bool Exists)
{
    /// <summary>
    /// 可执行文件的版本资源（FEAT-33 部署体检用；BCL <c>FileVersionInfo</c>，非 Windows 专属 API）。
    /// 文件不存在或无版本信息时为 null —— 存在性判定不依赖它。
    /// </summary>
    public string? FileVersion { get; init; }
}

/// <summary>
/// IFEO 归属冲突检测分节（FEAT-07）：对配置内游戏进程逐项按 IFEO-01 归类所有权，
/// 让"其他工具 / 用户手写的 IFEO 值"（Foreign）与"本工具写入但与当前配置不一致"（Drift）
/// 在诊断报告里可见。冲突只报告，不接管、不修复。
/// </summary>
public sealed record IfeoOwnershipDiagnostics
{
    /// <summary>
    /// 配置是否作为归类依据（CFG-01）：文件存在但读不到 / 损坏时为 false，
    /// 兜底列表只是展示值，不能当作"用户配置了这些进程"去逐项归类（条目为空）。
    /// </summary>
    public bool ConfigUsable { get; init; }

    /// <summary>配置内游戏进程的已归类状态（按配置顺序；无游戏条目时为空）。</summary>
    public IReadOnlyList<GamePriorityStatus> Priorities { get; init; } = [];

    /// <summary>
    /// 最近一次 IFEO 漂移自愈的呈现行（FEAT-32，来自事件记录尾部的聚合；无自愈行 / 未接事件记录
    /// 时为 null —— 分节里不出现该行）。修复前后值不进报告（事件记录无明细字段），见 gui.log。
    /// </summary>
    public string? LastRepairNote { get; init; }
}

/// <summary>配置来源、条目计数与解析警告（不携带配置全文）。</summary>
public sealed record SettingsDiagnostics(
    SettingsSource Source,
    string? FallbackReason,
    IReadOnlyList<string> Warnings,
    int GameCount,
    int AntiCheatCount)
{
    /// <summary>
    /// 加载结局（CFG-01）：<see cref="SettingsLoadOutcome.Corrupt"/> / <see cref="SettingsLoadOutcome.Transient"/>
    /// 表示配置存在但不可用，自动优化与订阅核对已暂停 —— 报告必须能区分它与"文件不存在"。
    /// </summary>
    public SettingsLoadOutcome Outcome { get; init; } = SettingsLoadOutcome.Ok;

    public SettingsLoadReasonCode ReasonCode { get; init; }
}

/// <summary>
/// 数据目录 ACL 加固状态的只读判定（ACL-01）：目录存在、继承关闭、SYSTEM / Administrators 完全控制、
/// Users 只读，并且**没有任何基线之外的授权项**（白名单校验所有 Allow ACE），关键配置文件
/// <c>games.json</c> 同样由该目录的继承覆盖 —— 全部合取为 <see cref="Hardened"/>
/// （与安装器 icacls / DataDirectoryProvisioner 同一基线）。
/// </summary>
public sealed record DataDirectoryAclStatus
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public bool DirectoryExists { get; init; }

    public bool InheritanceDisabled { get; init; }

    public bool SystemFullControl { get; init; }

    public bool AdministratorsFullControl { get; init; }

    /// <summary>Users 具备读权限且不具任何写权限（写含删除 / 改权限 / 取所有权等提升权）。</summary>
    public bool UsersReadOnly { get; init; }

    /// <summary>
    /// 基线之外的 Allow 授权项，形如 <c>S-1-1-0:FullControl</c>；基线主体缺少
    /// <c>(OI)(CI)</c> 继承声明时追加 <c>:no-inherit</c>（子对象收不到加固 ACE 同样算漂移）。
    /// 空表示没有额外授权。Deny 规则不授予任何权限，既不算漂移也不在修复中删除
    /// （删除 Deny 等于放开权限；继承 Deny 在禁用继承后回填为显式，ACL-02）——判定只覆盖授权项。
    /// </summary>
    public IReadOnlyList<string> UnexpectedGrants { get; init; } = [];

    /// <summary>关键配置文件的 ACL（文件不存在时视为无需检查）。</summary>
    public DataFileAclStatus GamesJson { get; init; } = new();

    /// <summary>目录本身的四项基线 + 无额外授权（不含关键文件）。</summary>
    public bool DirectoryHardened => QuerySucceeded && DirectoryExists && InheritanceDisabled
        && SystemFullControl && AdministratorsFullControl && UsersReadOnly && UnexpectedGrants.Count == 0;

    /// <summary>目录与关键文件都达标。</summary>
    public bool Hardened => DirectoryHardened && GamesJson.Hardened;

    public static DataDirectoryAclStatus Failed(string error) => new() { QuerySucceeded = false, Error = error };
}

/// <summary>
/// 关键配置文件（`games.json`）的 ACL 判定（ACL-01）：文件必须仍然**继承**数据目录
/// （没有受保护 / 显式设置的 DACL），目录加固的 <c>(OI)(CI)</c> 才真正覆盖到它。
/// 文件不存在不是漂移（首次运行尚未生成）。
/// </summary>
public sealed record DataFileAclStatus
{
    public bool Exists { get; init; }

    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    /// <summary>文件未被设置独立 / 受保护的 DACL（规则全部来自父目录继承）。</summary>
    public bool InheritsFromDirectory { get; init; }

    /// <summary>文件上的显式 Allow 授权项（形如 <c>S-1-1-0:FullControl</c>），空表示全部来自继承。</summary>
    public IReadOnlyList<string> UnexpectedGrants { get; init; } = [];

    public bool Hardened => QuerySucceeded && (!Exists || (InheritsFromDirectory && UnexpectedGrants.Count == 0));

    public static DataFileAclStatus Failed(string error) => new() { QuerySucceeded = false, Error = error };
}

/// <summary>只读检查数据目录与关键文件的 ACL 加固状态。实现位于 GameOptimizer.Windows（读 DACL 属系统适配层）。</summary>
public interface IDataDirectoryAclInspector
{
    /// <summary>
    /// 检查数据目录与其中的关键配置文件；目录不存在不是失败（DirectoryExists=false），
    /// 查询异常折算为 Failed。
    /// </summary>
    DataDirectoryAclStatus Inspect(IGameDataLocations locations);
}

/// <summary>只读诊断聚合用例（FEAT-04）：Worker selfcheck 与 App「生成报告」共用同一编排。</summary>
public interface IDiagnosticsService
{
    /// <summary>聚合各只读检查面产出结构化报告；全程只读，不做任何写操作。</summary>
    DiagnosticsReport GetReport();
}
