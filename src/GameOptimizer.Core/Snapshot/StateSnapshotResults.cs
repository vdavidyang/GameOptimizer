using GameOptimizer.Core.IO;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Snapshot;

/// <summary>快照文件的读取结局（每档语义互斥；Error 携带人类可读原因，供日志如实留痕）。</summary>
public enum StateSnapshotReadOutcome
{
    /// <summary>读取并解析成功。</summary>
    Ok,

    /// <summary>文件不存在（或路径为空）。</summary>
    NotFound,

    /// <summary>文件存在但读取失败（IO / 权限）。</summary>
    ReadFailed,

    /// <summary>文件超过大小上限，拒绝读入内存（SET-02 同一防压面）。</summary>
    TooLarge,

    /// <summary>schemaVersion 不是当前版本：内容可能仍合法，但应由新版工具处理。</summary>
    UnsupportedVersion,

    /// <summary>内容损坏：解析失败、根节点不是对象或结构不符合快照格式。</summary>
    Corrupt,
}

/// <summary>快照文件读取结果。</summary>
public sealed record StateSnapshotReadResult(StateSnapshotReadOutcome Outcome, StateSnapshot? Snapshot, string? Error = null)
{
    internal FileRevision? Revision { get; init; }

    public static StateSnapshotReadResult Ok(StateSnapshot snapshot) => new(StateSnapshotReadOutcome.Ok, snapshot);

    public static StateSnapshotReadResult Fail(StateSnapshotReadOutcome outcome, string error) => new(outcome, null, error);
}

/// <summary>
/// 快照文件写入结果（失败时 Error 非空；原子替换保证目标文件要么旧内容要么完整新内容）。
/// 写入托管目录后按保留策略删除最旧快照：<see cref="PrunedPaths"/> 是已删除的文件，
/// <see cref="RetentionFailures"/> 是删除失败原因（写入本身仍成功，失败留痕供调用方记录）。
/// </summary>
public sealed record StateSnapshotWriteResult(
    bool Succeeded,
    string Path,
    string? Error = null,
    IReadOnlyList<string>? PrunedPaths = null,
    IReadOnlyList<string>? RetentionFailures = null);

/// <summary>导出结果：捕获 + 写文件的总出口（失败时 Error 非空、Snapshot 为 null）。</summary>
public sealed record StateSnapshotExportResult(
    bool Succeeded,
    string Path,
    string? Error = null,
    StateSnapshot? Snapshot = null,
    IReadOnlyList<string>? PrunedPaths = null,
    IReadOnlyList<string>? RetentionFailures = null);

/// <summary>快照目录中的一个文件（列表只读文件元数据，不解析内容）。</summary>
public sealed record StateSnapshotFileInfo(string Path, string FileName, DateTimeOffset LastWriteTime, long SizeBytes);

/// <summary>快照列表结果：目录不存在视为空列表（首次运行不是错误），枚举失败如实返回原因。</summary>
public sealed record StateSnapshotListResult(bool Succeeded, IReadOnlyList<StateSnapshotFileInfo> Files, string? Error = null)
{
    public static StateSnapshotListResult Ok(IReadOnlyList<StateSnapshotFileInfo> files) => new(true, files);

    public static StateSnapshotListResult Fail(string error) => new(false, [], error);
}

/// <summary>删除结果：不存在的文件按幂等成功处理；托管目录之外的路径拒绝删除。</summary>
public sealed record StateSnapshotDeleteResult(bool Succeeded, string Path, string? Error = null)
{
    public static StateSnapshotDeleteResult Fail(string path, string error) => new(false, path, error);
}

/// <summary>单个核对项的状态。</summary>
public enum StateVerificationStatus
{
    /// <summary>现网与快照一致。</summary>
    Match,

    /// <summary>现网与快照不一致（有差异）。</summary>
    Differs,

    /// <summary>快照未捕获该项（查询失败 / 内容缺失）或快照值不可用（SNAP-01），无法核对。</summary>
    SnapshotUnknown,

    /// <summary>现网查询失败，无法核对（"读不到"不等于"不一致"，ERR-01 同一口径）。</summary>
    LiveQueryFailed,
}

/// <summary>核对结果：逐节与快照比对（全程只读）。</summary>
public sealed class StateSnapshotVerification
{
    public DateTimeOffset VerifiedAt { get; init; }

    public StateVerificationStatus Settings { get; init; } = StateVerificationStatus.SnapshotUnknown;

    public IReadOnlyList<StateIfeoVerification> Ifeo { get; init; } = [];

    public IReadOnlyList<StateWmiVerification> Wmi { get; init; } = [];

    public StateVerificationStatus PowerPlan { get; init; } = StateVerificationStatus.SnapshotUnknown;

    /// <summary>所有已核对项全部一致（任何"无法核对"都不算一致）。</summary>
    public bool IsConsistent =>
        Settings == StateVerificationStatus.Match
        && PowerPlan == StateVerificationStatus.Match
        && Ifeo.All(i => i.Status == StateVerificationStatus.Match)
        && Wmi.All(i => i.Status == StateVerificationStatus.Match);

    /// <summary>明确的差异数（"无法核对"不计入差异，由 <see cref="UnverifiableCount"/> 单列）。</summary>
    public int DifferCount => Count(StateVerificationStatus.Differs);

    /// <summary>无法核对的项数（快照未捕获 / 现网查询失败）。</summary>
    public int UnverifiableCount => Count(StateVerificationStatus.SnapshotUnknown) + Count(StateVerificationStatus.LiveQueryFailed);

    private int Count(StateVerificationStatus status) =>
        (Settings == status ? 1 : 0) + (PowerPlan == status ? 1 : 0)
        + Ifeo.Count(i => i.Status == status) + Wmi.Count(i => i.Status == status);
}

public sealed record StateIfeoVerification(string Process, StateVerificationStatus Status);

public sealed record StateWmiVerification(string FilterName, StateVerificationStatus Status);

/// <summary>
/// 恢复选项。<see cref="DryRun"/> 只生成恢复计划、不写任何系统状态；
/// <see cref="IncludeForeign"/> 是"恢复外部对象需逐项确认"边界在非交互 CLI 上的落实形式 ——
/// 快照记录为外部写入（无本工具备份）的 IFEO 值默认跳过，显式传入该开关才恢复。
/// </summary>
public sealed record StateRestoreOptions(bool DryRun = false, bool IncludeForeign = false)
{
    internal FileRevision? ExpectedRevision { get; init; }
}

/// <summary>单个恢复条目的结局。</summary>
public enum StateRestoreItemStatus
{
    /// <summary>dry-run：已列入恢复计划，未执行。</summary>
    Planned,

    /// <summary>已执行。</summary>
    Executed,

    /// <summary>确认无事可做 / 不可恢复而跳过（跳过不是失败，不算谎报成功）。</summary>
    Skipped,

    /// <summary>执行失败（现网状态保持原样，原因如实写入 Detail）。</summary>
    Failed,
}

public sealed record StateRestoreItemResult(string Target, StateRestoreItemStatus Status, string? Detail = null)
{
    public static StateRestoreItemResult Planned(string target, string? detail = null) =>
        new(target, StateRestoreItemStatus.Planned, detail);

    public static StateRestoreItemResult Executed(string target, string? detail = null) =>
        new(target, StateRestoreItemStatus.Executed, detail);

    public static StateRestoreItemResult Skipped(string target, string? detail = null) =>
        new(target, StateRestoreItemStatus.Skipped, detail);

    public static StateRestoreItemResult Fail(string target, string? detail = null) =>
        new(target, StateRestoreItemStatus.Failed, detail);
}

/// <summary>恢复结果：逐条目结局 + 汇总。条目之间相互独立，一项失败不阻断其余条目。</summary>
public sealed class StateRestoreResult
{
    public bool DryRun { get; init; }

    public IReadOnlyList<StateRestoreItemResult> Items { get; init; } = [];

    /// <summary>没有任何失败条目（跳过不算失败）。</summary>
    public bool Succeeded => !Items.Any(i => i.Status == StateRestoreItemStatus.Failed);

    public int PlannedCount => Count(StateRestoreItemStatus.Planned);
    public int ExecutedCount => Count(StateRestoreItemStatus.Executed);
    public int SkippedCount => Count(StateRestoreItemStatus.Skipped);
    public int FailedCount => Count(StateRestoreItemStatus.Failed);

    private int Count(StateRestoreItemStatus status) => Items.Count(i => i.Status == status);
}

/// <summary>按路径恢复的总出口（快照文件读不出时 Restore 为 null、LoadError 说明原因）。</summary>
public sealed record StateSnapshotRestoreOutcome(bool SnapshotLoaded, string? LoadError, StateRestoreResult? Restore)
{
    /// <summary>仅成功加载的预览携带确认参数，绑定本次读取的路径、内容版本和外部写入选项。</summary>
    public SnapshotRestoreConfirmation? Confirmation { get; internal init; }

    public static StateSnapshotRestoreOutcome LoadFailed(string error) => new(false, error, null);
}

public sealed class SnapshotRestoreConfirmation
{
    internal SnapshotRestoreConfirmation(string path, StateRestoreOptions options)
    {
        Path = path;
        Options = options;
    }

    public string Path { get; }
    internal StateRestoreOptions Options { get; }
}

/// <summary>按路径核对的进总出口（快照文件读不出时 Verification 为 null、LoadError 说明原因）。</summary>
public sealed record StateSnapshotVerifyOutcome(bool SnapshotLoaded, string? LoadError, StateSnapshotVerification? Verification)
{
    public static StateSnapshotVerifyOutcome LoadFailed(string error) => new(false, error, null);
}
