namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// GUI 的快照库入口（FEAT-12）：创建 / 列表 / 详情 / 核对 / 预览恢复 / 确认恢复 / 删除。
/// 只编排已冻结的 <see cref="StateSnapshotService"/> 与 <see cref="StateSnapshotFileStore"/>，
/// 不新增恢复语义 —— 恢复仍只经 <see cref="StateSnapshotRestorer"/> 的 IFEO / WMI / 电源计划 / 配置写回路径。
/// <para>界面以 DryRun 预览，用户确认后将返回的确认参数交给 <see cref="ConfirmRestore"/>。</para>
/// </summary>
public sealed class StateSnapshotLibraryService
{
    private readonly StateSnapshotService _snapshots;
    private readonly StateSnapshotFileStore _files;

    public StateSnapshotLibraryService(StateSnapshotService snapshots, StateSnapshotFileStore files)
    {
        _snapshots = snapshots;
        _files = files;
    }

    /// <summary>托管快照目录（数据目录下的 snapshots）。</summary>
    public string DirectoryPath => _files.DirectoryPath;

    /// <summary>捕获当前状态并写入托管目录；写入成功后按保留策略删除最旧快照。</summary>
    public StateSnapshotExportResult Create() => _snapshots.Export(null);

    /// <summary>列出托管目录内的快照（只读；目录不存在视为空列表）。</summary>
    public StateSnapshotListResult List() => _files.List();

    /// <summary>读取快照内容（详情 / 后续核对与恢复的共用入口；损坏 / 超限 / 版本不符按结构化结局返回）。</summary>
    public StateSnapshotReadResult Read(string path) => _files.Read(path);

    /// <summary>与现网逐节核对（全程只读）。</summary>
    public StateSnapshotVerifyOutcome Verify(string path) => _snapshots.Verify(path);

    /// <summary>按路径恢复；<see cref="StateRestoreOptions.DryRun"/> 只产出计划，零系统写入。</summary>
    public StateSnapshotRestoreOutcome Restore(string path, StateRestoreOptions options) =>
        _snapshots.Restore(path, options);

    public StateSnapshotRestoreOutcome ConfirmRestore(SnapshotRestoreConfirmation confirmation) =>
        _snapshots.Restore(confirmation.Path, confirmation.Options);

    /// <summary>
    /// 最新基线快照的路径（FEAT-14 的 <c>state-baseline-*.json</c>，取最新一份），没有时为 null；只读查询，
    /// 供"恢复到一键前状态"入口（FEAT-20）判断可用性。
    /// </summary>
    public string? FindBaselinePath() => _files.FindBaselinePath();

    /// <summary>
    /// 把系统恢复到最新基线快照记录的状态（FEAT-20"恢复到一键前"的唯一入口）。只编排既有
    /// <see cref="StateSnapshotService.Restore(string, StateRestoreOptions)"/> 路径（IFEO 精确恢复 /
    /// WMI-01 事务 / PWR-01 电源计划 / SET-03 配置写回），不新增恢复语义；没有可用基线
    /// （尚未捕获或已被删除）是结构化失败，零系统写入。
    /// <para>注意基线是"首次系统写入前"的状态（FEAT-14 闸在最早的系统写入前捕获），一键全开只是
    /// 触发者之一 —— 恢复目标以基线快照的实际内容为准，UI 文案据此如实说明。</para>
    /// </summary>
    public StateSnapshotRestoreOutcome RestoreBaseline(StateRestoreOptions options)
    {
        var path = _files.FindBaselinePath();
        return path is null
            ? StateSnapshotRestoreOutcome.LoadFailed("没有可用的“一键前”基线快照（尚未捕获或已被删除）")
            : _snapshots.Restore(path, options);
    }

    /// <summary>删除托管目录内的快照（目录外的路径拒绝）。</summary>
    public StateSnapshotDeleteResult Delete(string path) => _files.DeleteManaged(path);
}
