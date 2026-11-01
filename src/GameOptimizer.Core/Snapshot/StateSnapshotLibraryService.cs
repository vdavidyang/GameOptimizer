namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// GUI 的快照库入口（FEAT-12）：创建 / 列表 / 详情 / 核对 / 预览恢复 / 确认恢复 / 删除。
/// 只编排已冻结的 <see cref="StateSnapshotService"/> 与 <see cref="StateSnapshotFileStore"/>，
/// 不新增恢复语义 —— 恢复仍只经 <see cref="StateSnapshotRestorer"/> 的 IFEO / WMI / 电源计划 / 配置写回路径。
/// <para>预览与确认由调用方分两次调用 <see cref="Restore"/>（先 <see cref="StateRestoreOptions.DryRun"/>，
/// 再显式确认后的真实选项）；本类不保存“已预览”状态，也不在构造 / 启动时自动恢复任何快照。</para>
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

    /// <summary>删除托管目录内的快照（目录外的路径拒绝）。</summary>
    public StateSnapshotDeleteResult Delete(string path) => _files.DeleteManaged(path);
}
