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

    public required WmiSubscriptionState AntiCheatWmi { get; init; }

    public required WmiSubscriptionState GameAffinityWmi { get; init; }

    public required PowerPlanStatus PowerPlan { get; init; }

    /// <summary>本工具记录过 IFEO 快照的进程名（IFEO 备份完整性面）。</summary>
    public required DiagnosticsSection<IReadOnlyList<string>> IfeoBackups { get; init; }

    /// <summary>Worker 可执行文件可达性（安装布局内的路径与存在性）。</summary>
    public required DiagnosticsSection<WorkerDiagnostics> Worker { get; init; }

    public required DataDirectoryAclStatus DataDirectoryAcl { get; init; }

    /// <summary>配置来源与警告（只报来源、条目计数与警告，不收集 games.json 全文）。</summary>
    public required DiagnosticsSection<SettingsDiagnostics> Settings { get; init; }
}

/// <summary>单个诊断分节的通用外壳：失败折算为本节自己的 QuerySucceeded=false + Error，不影响其余分节。</summary>
public sealed class DiagnosticsSection<T> where T : class
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public T? Value { get; init; }

    public static DiagnosticsSection<T> Ok(T value) => new() { Value = value };

    public static DiagnosticsSection<T> Fail(string error) => new() { QuerySucceeded = false, Error = error };
}

/// <summary>系统能力（逻辑处理器数与 >64 判定）。</summary>
public sealed record SystemCapabilities(int LogicalProcessorCount)
{
    /// <summary>反作弊"绑定末核"在超过 64 逻辑处理器时按约束 6 保守拒绝（SYS-01 定案）。</summary>
    public bool Exceeds64LogicalProcessors => LogicalProcessorCount > 64;
}

/// <summary>Worker 可执行文件可达性。</summary>
public sealed record WorkerDiagnostics(string? ExePath, bool Exists);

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
}

/// <summary>
/// 数据目录 ACL 加固状态的只读判定：目录存在、继承关闭、SYSTEM / Administrators 完全控制、
/// Users 只读四项合取为 <see cref="Hardened"/>（与安装器 icacls / DataDirectoryProvisioner 同一基线）。
/// </summary>
public sealed class DataDirectoryAclStatus
{
    public bool QuerySucceeded { get; init; } = true;

    public string? Error { get; init; }

    public bool DirectoryExists { get; init; }

    public bool InheritanceDisabled { get; init; }

    public bool SystemFullControl { get; init; }

    public bool AdministratorsFullControl { get; init; }

    /// <summary>Users 具备读权限且不具任何写权限（写含删除 / 改权限 / 取所有权等提升权）。</summary>
    public bool UsersReadOnly { get; init; }

    public bool Hardened => QuerySucceeded && DirectoryExists && InheritanceDisabled
        && SystemFullControl && AdministratorsFullControl && UsersReadOnly;

    public static DataDirectoryAclStatus Failed(string error) => new() { QuerySucceeded = false, Error = error };
}

/// <summary>只读检查数据目录的 ACL 加固状态。实现位于 GameOptimizer.Windows（读 DACL 属系统适配层）。</summary>
public interface IDataDirectoryAclInspector
{
    /// <summary>检查指定目录；目录不存在不是失败（DirectoryExists=false），查询异常折算为 Failed。</summary>
    DataDirectoryAclStatus Inspect(string dataDirectory);
}

/// <summary>只读诊断聚合用例（FEAT-04）：Worker selfcheck 与 App「生成报告」共用同一编排。</summary>
public interface IDiagnosticsService
{
    /// <summary>聚合各只读检查面产出结构化报告；全程只读，不做任何写操作。</summary>
    DiagnosticsReport GetReport();
}
