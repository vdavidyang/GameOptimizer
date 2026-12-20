using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Backup;

/// <summary>
/// 配置备份的已知命名原因（FEAT-35）：与 <c>JsonGameSettingsStore</c> 及各写入方使用的
/// <c>games.json.&lt;原因&gt;-&lt;时间戳&gt;.bak</c> 命名一一对应。未知原因的文件仍会被列出（备份可能是
/// 用户手工复制的），只是不参与"按原因保留 N 份"的分组统计。
/// </summary>
public static class SettingsBackupReasons
{
    /// <summary>普通保存的写前备份（CFG-04 默认原因）。</summary>
    public const string Save = "Save";

    /// <summary>配置导入前的写前备份（FEAT-03）。</summary>
    public const string Import = "Import";

    /// <summary>场景配置档切换前的写前备份（FEAT-11）。</summary>
    public const string Profile = "Profile";

    /// <summary>状态快照恢复前的写前备份（FEAT-06 / FEAT-12）。</summary>
    public const string Restore = "Restore";

    /// <summary>旧数组格式迁移前的备份（P3）。</summary>
    public const string Legacy = "Legacy";

    /// <summary>损坏文件的"只备份一次"副本（SET-02）。</summary>
    public const string Invalid = "Invalid";

    /// <summary>配置急救恢复（FEAT-35）自身写入前的备份：恢复动作也可回退。</summary>
    public const string FirstAid = "FirstAid";

    /// <summary>签名规则包导入前的写前备份（FEAT-49）。</summary>
    public const string RulePackage = "RulePackage";
}

/// <summary>
/// 一份 <c>games.json</c> 备份的事实（FEAT-35）：文件名 / 命名原因 / 时间戳 / 大小。
/// <see cref="Path"/> 只在 Core 与呈现层内部使用 —— 界面对用户只展示 <see cref="FileName"/>，
/// 不把数据目录的绝对路径写进提示文案（与诊断报告的脱敏口径一致）。
/// </summary>
/// <param name="Path">备份文件的绝对路径。</param>
/// <param name="FileName">文件名词干（如 <c>games.json.Save-20261201-183000.bak</c>）。</param>
/// <param name="Reason">从文件名解析出的命名原因；无法识别时为空串。</param>
/// <param name="Timestamp">文件名中的时间戳（无法解析时取文件最后写入时间，仅用于排序 / 展示）。</param>
/// <param name="SizeBytes">文件大小（字节）。</param>
/// <param name="Recognized">文件名是否符合 <c>games.json.&lt;原因&gt;-&lt;时间戳&gt;.bak</c> 的既有命名。</param>
public sealed record SettingsBackupEntry(
    string Path,
    string FileName,
    string Reason,
    DateTimeOffset Timestamp,
    long SizeBytes,
    bool Recognized);

/// <summary>备份清单读取结果（FEAT-35）：目录不存在视为空清单；枚举失败如实返回原因（不折算成"没有备份"）。</summary>
public sealed record SettingsBackupListResult(IReadOnlyList<SettingsBackupEntry> Backups, string? Error = null)
{
    public bool Succeeded => Error is null;
}

/// <summary>备份内容预览的结局（FEAT-35）：只有 <see cref="Ok"/> 的预览可以进入恢复。</summary>
public enum SettingsBackupPreviewOutcome
{
    /// <summary>备份内容可解析且可安全恢复。</summary>
    Ok,

    /// <summary>目标不是本机 games.json 的备份（路径 / 文件名不符合既有命名边界）。</summary>
    Rejected,

    /// <summary>备份文件超过读取上限（与配置导入同一口径）。</summary>
    TooLarge,

    /// <summary>备份内容不是有效的配置（损坏 JSON、根节点不受支持、段缺失或条目全部无效）。</summary>
    Corrupt,

    /// <summary>备份内容是可解析的配置，但 schemaVersion 不是当前版本（不猜旧格式）。</summary>
    UnsupportedFormat,
}

/// <summary>
/// 一份备份与当前配置的差异摘要（FEAT-35）：按归一化进程名配对（SET-07），四类计数固定为
/// "备份比当前多 / 少 / 不同 / 相同"。当前配置不可读时不做差异（<see cref="SettingsBackupPreview.CurrentReadable"/>=false）。
/// </summary>
/// <param name="Added">备份有、当前配置没有的条目数（恢复后新增）。</param>
/// <param name="Removed">当前配置有、备份没有的条目数（恢复后移除）。</param>
/// <param name="Changed">同名但配置不同的条目数（恢复后按备份覆盖）。</param>
/// <param name="Unchanged">同名同值的条目数（恢复后无变化）。</param>
public sealed record SettingsBackupDiff(int Added, int Removed, int Changed, int Unchanged)
{
    public static SettingsBackupDiff Empty { get; } = new(0, 0, 0, 0);
}

/// <summary>
/// 备份预览（FEAT-35）：两阶段恢复的第一阶段产物 —— 只读，零系统写入；恢复只接受通过本预览的备份对象，
/// 保证"用户确认时看到的内容"就是待写入的内容。除逐条差异外，预览只携带条目计数，
/// 不展示 <c>InstallRoot</c> 等机器本地字段（与配置导出的脱敏口径同向）。
/// </summary>
public sealed record SettingsBackupPreview
{
    public required string Path { get; init; }

    public required string FileName { get; init; }

    public required SettingsBackupPreviewOutcome Outcome { get; init; }

    /// <summary>不可恢复的原因（<see cref="Outcome"/> 非 Ok 时非空）。</summary>
    public string? Error { get; init; }

    /// <summary>解析出的配置内容；仅 <see cref="Outcome"/> 为 Ok 时非空。</summary>
    public OptimizerSettings? Settings { get; init; }

    /// <summary>备份内的条目数（解析成功时有效）。</summary>
    public int GamesInBackup { get; init; }

    public int AntiCheatInBackup { get; init; }

    /// <summary>当前配置是否可读（Ok / Missing）：不可读时差异无意义，界面只展示备份侧的条目数。</summary>
    public bool CurrentReadable { get; init; }

    public SettingsBackupDiff Games { get; init; } = SettingsBackupDiff.Empty;

    public SettingsBackupDiff AntiCheat { get; init; } = SettingsBackupDiff.Empty;

    /// <summary>解析期间的条目级警告（被跳过的无效条目等，与 Load 同一口径）。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public bool CanRestore => Outcome == SettingsBackupPreviewOutcome.Ok && Settings is not null;
}

/// <summary>
/// 备份恢复结果（FEAT-35）：恢复走既有配置写入工作单元（锁内先备份当前文件 → 原子替换），
/// 因此 <see cref="BackupPath"/> 是"恢复前"的当前配置备份（恢复动作本身也可回退）。
/// <see cref="Notes"/> 承载恢复后订阅核对的降级事实与被准入策略过滤的条目说明（列表式，不翻转成功）。
/// </summary>
public sealed record SettingsBackupRestoreResult(
    bool Restored,
    string? Error,
    string? BackupPath = null,
    int GamesWritten = 0,
    int AntiCheatWritten = 0)
{
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>备份清理结果（FEAT-35）：逐文件删除，单个失败不阻断其余文件；只允许删除备份文件，绝不触碰现网配置。</summary>
public sealed record SettingsBackupCleanupResult(
    int Deleted,
    IReadOnlyList<string> DeletedFileNames,
    IReadOnlyList<string> Failures)
{
    public bool Succeeded => Failures.Count == 0;
}
