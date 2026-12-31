using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 快照恢复（先出计划再执行，MAINT-05 自 <see cref="StateSnapshotService"/> 拆出）。
/// 恢复只触碰本工具拥有的对象，并且只复用既有收敛路径：IFEO 走 <see cref="IProcessPriorityStore"/>
/// 的写入（写前快照备份）与精确移除（NotOwned 幂等），WMI 走事务替换（WMI-01：一致零写入 / 失败按快照恢复）、
/// 移除走精确名称匹配；电源计划走 <see cref="PowerPlanService"/> 的创建（多步补偿）与删除（先恢复原活动方案）；
/// 配置经 <see cref="IGameSettingsStore"/> 原子写回（写前备份）。条目之间相互独立，一项失败不阻断其余条目。
/// <para>两条边界定案：① 快照记录为外部写入（无本工具备份）的 IFEO 值默认跳过，
/// 显式 <see cref="StateRestoreOptions.IncludeForeign"/> 才恢复（"恢复外部对象需逐项确认"在非交互 CLI 的落实形式）；
/// ② 重建订阅时 WQL 取自快照（受监控的进程列表是快照状态），回调命令行一律取自当前 Worker 安装 ——
/// 恢复出的订阅永远指向本机当前的 Worker，绝不复活旧安装路径或旧脚本（卸载重装后可恢复）。</para>
/// </summary>
internal sealed class StateSnapshotRestorer
{
    private const string SettingsTarget = "games.json";
    private const string SettingsRestoreBackupReason = SettingsBackupReasons.Restore;

    private readonly IGameSettingsStore _settingsStore;
    private readonly IProcessPriorityStore _ifeo;
    private readonly IWmiSubscriptionManager _wmi;
    private readonly PowerPlanService _powerPlan;
    private readonly IPowerPlanAdapter _powerAdapter;
    private readonly WorkerInstallation _worker;

    public StateSnapshotRestorer(
        IGameSettingsStore settingsStore,
        IProcessPriorityStore ifeo,
        IWmiSubscriptionManager wmi,
        PowerPlanService powerPlan,
        IPowerPlanAdapter powerAdapter,
        WorkerInstallation worker)
    {
        _settingsStore = settingsStore;
        _ifeo = ifeo;
        _wmi = wmi;
        _powerPlan = powerPlan;
        _powerAdapter = powerAdapter;
        _worker = worker;
    }

    /// <summary>
    /// 把系统状态恢复到快照。每个条目先对照现网判定（一致即零写入、查询失败保守跳过 ——
    /// OC-01 同一取向：宁可少恢复，不在"现网未知"上写系统），再执行；dry-run 只产出计划不写系统。
    /// </summary>
    public StateRestoreResult Restore(StateSnapshot snapshot, StateRestoreOptions options)
    {
        var items = new List<StateRestoreItemResult>();
        RestoreSettings(snapshot.Settings, options, items);
        foreach (var entry in snapshot.Ifeo)
        {
            RestoreIfeoEntry(entry, options, items);
        }

        foreach (var subscription in snapshot.WmiSubscriptions)
        {
            RestoreSubscription(subscription, options, items);
        }

        RestorePowerPlan(snapshot.PowerPlan, options, items);
        return new StateRestoreResult { DryRun = options.DryRun, Items = items };
    }

    private void RestoreSettings(SnapshotSettingsSection section, StateRestoreOptions options, List<StateRestoreItemResult> items)
    {
        try
        {
            if (section.Outcome != SettingsLoadOutcome.Ok || string.IsNullOrWhiteSpace(section.Content))
            {
                items.Add(StateRestoreItemResult.Skipped(SettingsTarget, section.Outcome == SettingsLoadOutcome.Missing
                    ? "快照时不存在 games.json，保持现网配置不变（恢复不删除现有配置）"
                    : $"快照未捕获配置内容（{section.Outcome.Describe()}：{section.FallbackReason}），无可恢复"));
                return;
            }

            var (settings, invalidCount, parseError) = SnapshotSettingsContent.Parse(section.Content);
            if (settings is null)
            {
                items.Add(StateRestoreItemResult.Fail(SettingsTarget, $"快照中的配置内容无法解析：{parseError}"));
                return;
            }

            // SEC-05：快照配置同样经共享准入策略过滤 —— 手工编辑进快照的受保护进程不能经恢复写回机器级配置。
            var (filtered, rejected) = ProcessTargetPolicy.FilterSettings(settings);
            if (rejected.Count > 0 && filtered.Games.Count == 0 && filtered.AntiCheat.Count == 0)
            {
                items.Add(StateRestoreItemResult.Skipped(
                    SettingsTarget,
                    $"快照配置的条目全部不得写入（{string.Join("、", rejected)}），未写回（现网配置保持不变）"));
                return;
            }

            var rejectedNote = rejected.Count > 0 ? $"；{rejected.Count} 个不得写入的条目已过滤：{string.Join("、", rejected)}" : string.Empty;
            if (options.DryRun)
            {
                items.Add(StateRestoreItemResult.Planned(SettingsTarget, $"将按快照内容写回 games.json（现有文件先备份）{rejectedNote}"));
                return;
            }

            // SET-03：写前备份由配置写入工作单元在锁内完成（与恢复的其余系统写入不嵌套持有）。
            // Explicit recovery path: a snapshot is allowed to repair a Corrupt / Transient live
            // configuration after its own content and process admission checks have passed.
            var save = SettingsWriteGate.SaveRecovery(
                _settingsStore,
                filtered,
                new SettingsWriteOptions { BackupReason = SettingsRestoreBackupReason });
            if (!save.Succeeded)
            {
                items.Add(StateRestoreItemResult.Fail(
                    SettingsTarget,
                    save.BackupFailed
                        ? $"写回前备份当前配置失败，已取消（当前配置未修改）：{save.Error}"
                        : $"写回机器级配置失败（当前配置未修改）：{save.Error}"));
                return;
            }

            var backupNote = save.BackupPath is null ? "（快照时不存在 games.json，无备份可回退）" : $"（原文件已备份为 {save.BackupPath}）";
            var invalidNote = invalidCount > 0 ? $"；{invalidCount} 个无效条目被跳过" : string.Empty;
            items.Add(StateRestoreItemResult.Executed(SettingsTarget, $"已按快照写回配置{backupNote}{invalidNote}{rejectedNote}"));
        }
        catch (Exception ex)
        {
            items.Add(StateRestoreItemResult.Fail(SettingsTarget, $"恢复配置时发生异常：{ex.Message}"));
        }
    }

    private void RestoreIfeoEntry(SnapshotIfeoEntry entry, StateRestoreOptions options, List<StateRestoreItemResult> items)
    {
        try
        {
            // SNAP-01：读取层已判定不可用的条目（如 IFEO 值超出合法范围）零写入跳过，
            // 绝不把非法值强转为优先级写进 PerfOptions。
            if (entry.ValidationError is { } validationError)
            {
                items.Add(StateRestoreItemResult.Skipped(entry.Process, $"快照值不可用，未写入：{validationError}"));
                return;
            }

            if (!entry.QuerySucceeded)
            {
                items.Add(StateRestoreItemResult.Skipped(entry.Process, $"快照时查询失败，无法恢复：{entry.Error}"));
                return;
            }

            var live = SnapshotLiveState.ReadIfeo(_ifeo, entry.Process);
            if (live is null)
            {
                items.Add(StateRestoreItemResult.Skipped(entry.Process, "无法确认现网 IFEO 状态，未写入"));
                return;
            }

            if (entry.HasCompleteValues)
            {
                // SEC-05：受保护进程 / 路径形态进程名绝不按快照写入 IFEO（移除分支不受影响：恢复原状不是新增写入面）。
                if (ProcessTargetPolicy.DescribeRejection(entry.Process) is { } rejection)
                {
                    items.Add(StateRestoreItemResult.Skipped(entry.Process, $"不得按快照写入该进程的 IFEO 优先级：{rejection}"));
                    return;
                }

                if (!entry.OwnedBackup && !options.IncludeForeign)
                {
                    items.Add(StateRestoreItemResult.Skipped(
                        entry.Process, "快照记录为外部写入的 IFEO 值，未经确认不恢复（restore-state --include-foreign 可确认）"));
                    return;
                }

                if (SnapshotLiveState.SameFacts(live, entry))
                {
                    items.Add(StateRestoreItemResult.Skipped(entry.Process, "现网已与快照一致，零写入"));
                    return;
                }

                if (options.DryRun)
                {
                    items.Add(StateRestoreItemResult.Planned(entry.Process, "将按快照写入 IFEO 优先级（写前记录现网原值）"));
                    return;
                }

                var written = _ifeo.SetPriority(entry.Process, (CpuPriority)entry.CpuValue!, (IoPriority)entry.IoValue!);
                items.Add(written.Succeeded
                    ? StateRestoreItemResult.Executed(entry.Process, "已按快照写入 IFEO 优先级")
                    : IfeoCompensation.IsIncomplete(written)
                        ? StateRestoreItemResult.Fail(
                            entry.Process,
                            $"按快照写入 IFEO 优先级失败，且自动补偿回滚未验证完成：现网 IFEO 可能处于部分写入或未知状态（非保持原样），请重新执行快照恢复或用 verify-state 核对：{written.Error}")
                        : StateRestoreItemResult.Fail(
                            entry.Process,
                            $"按快照写入 IFEO 优先级失败（已回滚验证或未写入，现网值保持原样）：{written.Error}"));
                return;
            }

            if (!entry.HasAnyValue)
            {
                if (!live.CpuPresent && !live.IoPresent)
                {
                    items.Add(StateRestoreItemResult.Skipped(entry.Process, "现网已与快照一致，零写入"));
                    return;
                }

                if (!live.OwnedBackup)
                {
                    items.Add(StateRestoreItemResult.Skipped(entry.Process, "现网 IFEO 值为外部写入（无本工具备份），不删除"));
                    return;
                }

                if (options.DryRun)
                {
                    items.Add(StateRestoreItemResult.Planned(entry.Process, "将按备份恢复 IFEO 原始状态（移除本工具写入的值）"));
                    return;
                }

                var removed = _ifeo.RemovePriority(entry.Process);
                items.Add(removed.Status switch
                {
                    PriorityRemovalStatus.Removed =>
                        StateRestoreItemResult.Executed(entry.Process, "已按快照恢复 IFEO 原始状态（移除本工具写入的值）"),
                    PriorityRemovalStatus.NotOwned =>
                        StateRestoreItemResult.Skipped(entry.Process, "移除时已无本工具备份，零写入"),
                    _ => StateRestoreItemResult.Fail(entry.Process, $"按快照恢复 IFEO 原始状态失败：{removed.Error}"),
                });
                return;
            }

            items.Add(StateRestoreItemResult.Skipped(entry.Process, "快照记录的 IFEO 值不完整（仅部分值存在或非整数值），无法自动恢复"));
        }
        catch (Exception ex)
        {
            items.Add(StateRestoreItemResult.Fail(entry.Process, $"恢复 IFEO 状态时发生异常：{ex.Message}"));
        }
    }

    private void RestoreSubscription(SnapshotWmiSubscription subscription, StateRestoreOptions options, List<StateRestoreItemResult> items)
    {
        try
        {
            if (!subscription.QuerySucceeded)
            {
                items.Add(StateRestoreItemResult.Skipped(subscription.FilterName, $"快照时查询失败，无法恢复：{subscription.Error}"));
                return;
            }

            WmiSubscriptionState live;
            try
            {
                live = _wmi.Inspect(subscription.FilterName, subscription.ConsumerName);
            }
            catch (Exception ex)
            {
                items.Add(StateRestoreItemResult.Skipped(subscription.FilterName, $"无法确认现网订阅状态，未写入：{ex.Message}"));
                return;
            }

            if (!live.QuerySucceeded)
            {
                items.Add(StateRestoreItemResult.Skipped(subscription.FilterName, $"无法确认现网订阅状态，未写入：{live.Error}"));
                return;
            }

            switch (subscription.Completeness)
            {
                case WmiSubscriptionCompleteness.Complete:
                    RestoreCompleteSubscription(subscription, live, options, items);
                    return;

                case WmiSubscriptionCompleteness.Absent:
                case WmiSubscriptionCompleteness.Partial:
                    RestoreRemovedSubscription(subscription, live, options, items);
                    return;

                default:
                    items.Add(StateRestoreItemResult.Skipped(subscription.FilterName, "快照记录的订阅完整度未知，无法恢复"));
                    return;
            }
        }
        catch (Exception ex)
        {
            items.Add(StateRestoreItemResult.Fail(subscription.FilterName, $"恢复订阅时发生异常：{ex.Message}"));
        }
    }

    private void RestoreCompleteSubscription(
        SnapshotWmiSubscription subscription,
        WmiSubscriptionState live,
        StateRestoreOptions options,
        List<StateRestoreItemResult> items)
    {
        if (string.IsNullOrWhiteSpace(subscription.FilterQuery))
        {
            items.Add(StateRestoreItemResult.Fail(subscription.FilterName, "快照记录订阅齐全但未记录 WQL 内容，无法重建"));
            return;
        }

        var callback = CallbackFor(subscription.FilterName);
        if (callback is null)
        {
            items.Add(StateRestoreItemResult.Fail(
                subscription.FilterName, "无法确定当前 Worker 回调命令（Worker 路径不可用或快照包含未知订阅），未重建"));
            return;
        }

        if (live.Completeness == WmiSubscriptionCompleteness.Complete
            && string.Equals(live.FilterQuery, subscription.FilterQuery, StringComparison.Ordinal)
            && string.Equals(live.ConsumerCommandLine, callback.CommandLine, StringComparison.Ordinal))
        {
            items.Add(StateRestoreItemResult.Skipped(subscription.FilterName, "现网订阅内容已与快照一致，零写入"));
            return;
        }

        if (options.DryRun)
        {
            items.Add(StateRestoreItemResult.Planned(
                subscription.FilterName, "将按快照重建订阅（事务替换：旧订阅保留至新内容验证通过）"));
            return;
        }

        var created = _wmi.Create(new WmiSubscriptionRequest
        {
            FilterName = subscription.FilterName,
            ConsumerName = subscription.ConsumerName,
            Query = subscription.FilterQuery,
            ConsumerCommandLineTemplate = callback.CommandLine,
            WorkingDirectory = callback.WorkingDirectory,
        });
        items.Add(created.Succeeded
            ? StateRestoreItemResult.Executed(
                subscription.FilterName, "已按快照重建订阅（WQL 取自快照，回调指向当前 Worker 安装）")
            : StateRestoreItemResult.Fail(
                subscription.FilterName, $"按快照重建订阅失败（旧订阅由事务保持）：{created.Error}"));
    }

    private void RestoreRemovedSubscription(
        SnapshotWmiSubscription subscription,
        WmiSubscriptionState live,
        StateRestoreOptions options,
        List<StateRestoreItemResult> items)
    {
        if (live.Completeness == WmiSubscriptionCompleteness.Absent)
        {
            items.Add(StateRestoreItemResult.Skipped(subscription.FilterName, subscription.Completeness == WmiSubscriptionCompleteness.Partial
                ? "现网已无订阅对象（快照时的不完整链路已不存在），零写入"
                : "现网已无订阅，零写入"));
            return;
        }

        if (options.DryRun)
        {
            items.Add(StateRestoreItemResult.Planned(subscription.FilterName, subscription.Completeness == WmiSubscriptionCompleteness.Partial
                ? "将清理现网订阅残留（快照时订阅不完整、不会触发回调）"
                : "将按快照移除订阅（精确名称匹配）"));
            return;
        }

        var removed = _wmi.Remove(subscription.FilterName, subscription.ConsumerName);
        items.Add(removed.Succeeded
            ? StateRestoreItemResult.Executed(subscription.FilterName, subscription.Completeness == WmiSubscriptionCompleteness.Partial
                ? "快照时订阅不完整（不会触发），已清理现网残留对象"
                : "已按快照移除订阅")
            : StateRestoreItemResult.Fail(
                subscription.FilterName, $"按快照移除订阅失败（现网对象保持原样）：{removed.Error}"));
    }

    private void RestorePowerPlan(SnapshotPowerPlan plan, StateRestoreOptions options, List<StateRestoreItemResult> items)
    {
        var target = KnownIdentifiers.GamePowerPlanGuid;
        try
        {
            if (!plan.QuerySucceeded)
            {
                items.Add(StateRestoreItemResult.Skipped(target, $"快照时查询失败，无法恢复：{plan.Error}"));
                return;
            }

            if (!SnapshotLiveState.TryListSchemes(_powerAdapter, out var list, out var listError))
            {
                items.Add(StateRestoreItemResult.Skipped(target, $"无法确认现网电源方案，未写入：{listError}"));
                return;
            }

            var live = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
            if (plan.Exists)
            {
                RestoreExistingPowerPlan(plan, live, list, options, items);
                return;
            }

            // 快照时方案不存在：现网有就删（删除前无法确认活动方案时由 PowerPlanService 取消并如实报告）。
            if (live is null)
            {
                items.Add(StateRestoreItemResult.Skipped(target, "现网已无游戏电源计划，零写入"));
                return;
            }

            if (options.DryRun)
            {
                items.Add(StateRestoreItemResult.Planned(target, "将删除快照后创建的游戏电源计划并恢复原活动方案"));
                return;
            }

            var removed = _powerPlan.Remove();
            items.Add(removed.Succeeded
                ? StateRestoreItemResult.Executed(target, "已按快照删除快照后创建的游戏电源计划")
                : StateRestoreItemResult.Fail(target, $"按快照删除游戏电源计划失败（现网计划保持原样）：{removed.Error}"));
        }
        catch (Exception ex)
        {
            items.Add(StateRestoreItemResult.Fail(target, $"恢复电源计划时发生异常：{ex.Message}"));
        }
    }

    private void RestoreExistingPowerPlan(
        SnapshotPowerPlan plan,
        PowerPlanScheme? live,
        PowerPlanListResult list,
        StateRestoreOptions options,
        List<StateRestoreItemResult> items)
    {
        var target = KnownIdentifiers.GamePowerPlanGuid;
        if (live is null)
        {
            if (options.DryRun)
            {
                items.Add(StateRestoreItemResult.Planned(target, "将按快照重建游戏电源计划（复制高性能模板并应用设置）"));
                return;
            }

            var created = _powerPlan.CreateOrUpdate();
            if (!created.Succeeded)
            {
                items.Add(StateRestoreItemResult.Fail(target, $"按快照重建游戏电源计划失败：{created.Error}"));
                return;
            }

            RestoreActivationAfterCreate(plan, list, items);
            return;
        }

        if (plan.IsActive == true)
        {
            if (live.IsActive)
            {
                items.Add(StateRestoreItemResult.Skipped(target, "现网已与快照一致，零写入"));
                return;
            }

            if (options.DryRun)
            {
                items.Add(StateRestoreItemResult.Planned(target, "将重新激活游戏电源计划"));
                return;
            }

            // 方案已存在时 CreateOrUpdate 幂等更新设置并激活（PWR-01 既有语义）。
            var activated = _powerPlan.CreateOrUpdate();
            items.Add(activated.Succeeded
                ? StateRestoreItemResult.Executed(target, "已按快照重新激活游戏电源计划")
                : StateRestoreItemResult.Fail(target, $"按快照激活游戏电源计划失败：{activated.Error}"));
            return;
        }

        if (plan.IsActive == false)
        {
            if (!live.IsActive)
            {
                items.Add(StateRestoreItemResult.Skipped(target, "现网已与快照一致，零写入"));
                return;
            }

            var recorded = plan.ActiveSchemeGuid;
            if (string.IsNullOrEmpty(recorded)
                || string.Equals(recorded, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase)
                || !list.ContainsGuid(recorded))
            {
                items.Add(StateRestoreItemResult.Skipped(target, "快照未记录当时的活动方案（或该方案已不存在），保持现网激活状态"));
                return;
            }

            if (options.DryRun)
            {
                items.Add(StateRestoreItemResult.Planned(target, $"将把活动方案切回快照时的方案（{recorded}）"));
                return;
            }

            var switched = _powerAdapter.SetActiveScheme(recorded);
            items.Add(switched.Succeeded
                ? StateRestoreItemResult.Executed(target, $"已把活动方案切回快照时的方案（{recorded}）")
                : StateRestoreItemResult.Fail(target, $"切回快照时的活动方案失败（游戏方案仍激活）：{switched.Error}"));
            return;
        }

        // 快照时活动方案读取失败：只保证存在性，不猜测激活状态。
        items.Add(StateRestoreItemResult.Skipped(target, "快照未记录激活状态，现网计划已存在，零写入"));
    }

    private void RestoreActivationAfterCreate(SnapshotPowerPlan plan, PowerPlanListResult list, List<StateRestoreItemResult> items)
    {
        var target = KnownIdentifiers.GamePowerPlanGuid;
        if (plan.IsActive != false)
        {
            items.Add(StateRestoreItemResult.Executed(target, plan.IsActive == true
                ? "已按快照重建游戏电源计划并激活"
                : "已按快照重建游戏电源计划（快照未记录激活状态，保持激活）"));
            return;
        }

        var recorded = plan.ActiveSchemeGuid;
        if (string.IsNullOrEmpty(recorded)
            || string.Equals(recorded, KnownIdentifiers.GamePowerPlanGuid, StringComparison.OrdinalIgnoreCase)
            || !list.ContainsGuid(recorded))
        {
            items.Add(StateRestoreItemResult.Executed(target, "已按快照重建游戏电源计划（快照未记录当时的活动方案，保持激活）"));
            return;
        }

        var switched = _powerAdapter.SetActiveScheme(recorded);
        items.Add(switched.Succeeded
            ? StateRestoreItemResult.Executed(target, $"已按快照重建游戏电源计划，并把活动方案切回快照时的方案（{recorded}）")
            : StateRestoreItemResult.Fail(target, $"已重建游戏电源计划，但切回快照时的活动方案失败（游戏方案保持激活）：{switched.Error}"));
    }

    /// <summary>按 filter 名解析当前 Worker 回调命令；Worker 路径不可用或快照包含未知订阅时返回 null（条目按失败上报）。</summary>
    private WorkerCallbackCommand? CallbackFor(string filterName)
    {
        if (string.IsNullOrWhiteSpace(_worker.ExePath))
        {
            return null;
        }

        var command = filterName switch
        {
            KnownIdentifiers.AntiCheatWmiFilterName => KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
            KnownIdentifiers.GameAffinityWmiFilterName => KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
            KnownIdentifiers.GameExitWmiFilterName => KnownIdentifiers.WorkerCommandRestorePowerPlan,
            KnownIdentifiers.GameLaunchWmiFilterName => KnownIdentifiers.WorkerCommandActivatePowerPlan,
            _ => null,
        };

        if (command is null)
        {
            return null;
        }

        try
        {
            return WorkerCallbackCommand.Create(_worker.ExePath, command);
        }
        catch
        {
            return null;
        }
    }
}
