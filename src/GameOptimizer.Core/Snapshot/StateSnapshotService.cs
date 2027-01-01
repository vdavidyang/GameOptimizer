using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 全量系统状态快照用例门面（FEAT-06）：捕获（只读）/ 核对（只读）/ 恢复（先出计划再执行）。
/// 公共签名自 FEAT-06 起冻结 —— Worker 三条快照命令与所有调用方零改动；三组职责分别由
/// <see cref="StateSnapshotCapture"/> / <see cref="StateSnapshotVerifier"/> / <see cref="StateSnapshotRestorer"/>
/// 承担（MAINT-05），本类只做入口编排与按路径的文件读写。
/// <para>恢复只触碰本工具拥有的对象，并且只复用既有收敛路径：IFEO 走 <see cref="IProcessPriorityStore"/>
/// 的写入（写前快照备份）与精确移除（NotOwned 幂等），WMI 走事务替换（WMI-01：一致零写入 / 失败按快照恢复）、
/// 移除走精确名称匹配；电源计划走 <see cref="PowerPlanService"/> 的创建（多步补偿）与删除（先恢复原活动方案）；
/// 配置经 <see cref="IGameSettingsStore"/> 原子写回（写前备份）。条目之间相互独立，一项失败不阻断其余条目。</para>
/// <para>两条边界定案：① 快照记录为外部写入（无本工具备份）的 IFEO 值默认跳过，
/// 显式 <see cref="StateRestoreOptions.IncludeForeign"/> 才恢复（"恢复外部对象需逐项确认"在非交互 CLI 的落实形式）；
/// ② 重建订阅时 WQL 取自快照（受监控的进程列表是快照状态），回调命令行一律取自当前 Worker 安装 ——
/// 恢复出的订阅永远指向本机当前的 Worker，绝不复活旧安装路径或旧脚本（卸载重装后可恢复）。</para>
/// </summary>
public sealed class StateSnapshotService
{
    private readonly StateSnapshotFileStore _files;
    private readonly StateSnapshotCapture _capture;
    private readonly StateSnapshotVerifier _verifier;
    private readonly StateSnapshotRestorer _restorer;

    public StateSnapshotService(
        IGameSettingsStore settingsStore,
        IProcessPriorityStore ifeo,
        IWmiSubscriptionManager wmi,
        PowerPlanService powerPlan,
        IPowerPlanAdapter powerAdapter,
        IGameDataLocations locations,
        WorkerInstallation worker)
    {
        _files = new StateSnapshotFileStore(Path.Combine(locations.DataDirectory, StateSnapshotFileStore.DefaultDirectoryName));
        _capture = new StateSnapshotCapture(settingsStore, ifeo, wmi, powerAdapter);
        _verifier = new StateSnapshotVerifier(settingsStore, ifeo, wmi, powerAdapter);
        _restorer = new StateSnapshotRestorer(settingsStore, ifeo, wmi, powerPlan, powerAdapter, worker);
    }

    // ---- 导出 / 按路径入口 ----

    /// <summary>捕获快照并写入文件；path 为空时写入数据目录 snapshots 下的默认路径。</summary>
    public StateSnapshotExportResult Export(string? path)
    {
        var snapshot = Capture();
        var target = string.IsNullOrWhiteSpace(path) ? _files.DefaultPath() : path;
        var written = _files.Write(snapshot, target);
        return new StateSnapshotExportResult(
            written.Succeeded,
            written.Path,
            written.Error,
            written.Succeeded ? snapshot : null,
            written.PrunedPaths,
            written.RetentionFailures);
    }

    /// <summary>按路径恢复：快照文件读不出时返回加载失败（不写任何系统状态）。</summary>
    public StateSnapshotRestoreOutcome Restore(string path, StateRestoreOptions options)
    {
        var read = _files.Read(path);
        if (read.Outcome != StateSnapshotReadOutcome.Ok || read.Snapshot is null)
        {
            return StateSnapshotRestoreOutcome.LoadFailed(read.Error ?? $"状态快照读取失败（{read.Outcome}）");
        }

        // 校验和恢复使用同一次读取，避免核对后再按路径打开另一份文件。
        if (options.ExpectedRevision is { } expected && expected != read.Revision)
        {
            return StateSnapshotRestoreOutcome.LoadFailed("快照内容已变化，请重新预览后再确认恢复");
        }

        return new StateSnapshotRestoreOutcome(true, null, Restore(read.Snapshot, options))
        {
            Confirmation = options.DryRun && read.Revision is { } revision
                ? new SnapshotRestoreConfirmation(path, options with { DryRun = false, ExpectedRevision = revision })
                : null,
        };
    }

    /// <summary>按路径核对：快照文件读不出时返回加载失败（全程只读）。</summary>
    public StateSnapshotVerifyOutcome Verify(string path)
    {
        var read = _files.Read(path);
        if (read.Outcome != StateSnapshotReadOutcome.Ok || read.Snapshot is null)
        {
            return StateSnapshotVerifyOutcome.LoadFailed(read.Error ?? $"状态快照读取失败（{read.Outcome}）");
        }

        return new StateSnapshotVerifyOutcome(true, null, Verify(read.Snapshot));
    }

    // ---- 三组职责 ----

    /// <summary>捕获当前系统状态（只读，逐分节容错）。</summary>
    public StateSnapshot Capture() => _capture.Capture();

    /// <summary>把现网状态与快照逐节比对（全程只读，不做任何写入）。</summary>
    public StateSnapshotVerification Verify(StateSnapshot snapshot) => _verifier.Verify(snapshot);

    /// <summary>把系统状态恢复到快照（先对照现网判定，dry-run 只产出计划不写系统）。</summary>
    public StateRestoreResult Restore(StateSnapshot snapshot, StateRestoreOptions options) =>
        _restorer.Restore(snapshot, options);
}
