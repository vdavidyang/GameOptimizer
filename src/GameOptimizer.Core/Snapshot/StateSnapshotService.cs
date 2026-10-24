using System.Reflection;
using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 全量系统状态快照用例（FEAT-06）：捕获（只读）/ 核对（只读）/ 恢复（先出计划再执行）。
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
    private const string SettingsTarget = "games.json";
    private const string SettingsRestoreBackupReason = "Restore";

    private readonly IGameSettingsStore _settingsStore;
    private readonly IProcessPriorityStore _ifeo;
    private readonly IWmiSubscriptionManager _wmi;
    private readonly PowerPlanService _powerPlan;
    private readonly IPowerPlanAdapter _powerAdapter;
    private readonly string _gamesJsonPath;
    private readonly StateSnapshotFileStore _files;
    private readonly WorkerInstallation _worker;

    public StateSnapshotService(
        IGameSettingsStore settingsStore,
        IProcessPriorityStore ifeo,
        IWmiSubscriptionManager wmi,
        PowerPlanService powerPlan,
        IPowerPlanAdapter powerAdapter,
        IGameDataLocations locations,
        WorkerInstallation worker)
    {
        _settingsStore = settingsStore;
        _ifeo = ifeo;
        _wmi = wmi;
        _powerPlan = powerPlan;
        _powerAdapter = powerAdapter;
        _gamesJsonPath = locations.GamesJsonPath;
        _files = new StateSnapshotFileStore(Path.Combine(locations.DataDirectory, StateSnapshotFileStore.DefaultDirectoryName));
        _worker = worker;
    }

    // ---- 导出 / 按路径入口 ----

    /// <summary>捕获快照并写入文件；path 为空时写入数据目录 snapshots 下的默认路径。</summary>
    public StateSnapshotExportResult Export(string? path)
    {
        var snapshot = Capture();
        var target = string.IsNullOrWhiteSpace(path) ? _files.DefaultPath() : path;
        var written = _files.Write(snapshot, target);
        return new StateSnapshotExportResult(written.Succeeded, written.Path, written.Error, written.Succeeded ? snapshot : null);
    }

    /// <summary>按路径恢复：快照文件读不出时返回加载失败（不写任何系统状态）。</summary>
    public StateSnapshotRestoreOutcome Restore(string path, StateRestoreOptions options)
    {
        var read = _files.Read(path);
        if (read.Outcome != StateSnapshotReadOutcome.Ok || read.Snapshot is null)
        {
            return StateSnapshotRestoreOutcome.LoadFailed(read.Error ?? $"状态快照读取失败（{read.Outcome}）");
        }

        return new StateSnapshotRestoreOutcome(true, null, Restore(read.Snapshot, options));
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

    // ---- 捕获（只读） ----

    /// <summary>
    /// 捕获当前系统状态。各分节独立容错（与诊断聚合同一取向）：任一分节失败只影响该节，
    /// 快照仍完整产出并如实记录失败原因。配置分节按 <see cref="SettingsLoadOutcome"/> 分档 ——
    /// 只有 Ok 内嵌内容；IFEO 分节的进程集合在配置可用时取"配置游戏 ∪ 本工具备份的进程"，
    /// 配置不可用时只取备份进程（内置默认是展示兜底，不代表用户列表，CFG-01）。
    /// </summary>
    public StateSnapshot Capture()
    {
        var (section, load) = CaptureSettings();
        return new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            ToolVersion = ResolveVersion(),
            Settings = section,
            Ifeo = CaptureIfeo(load),
            WmiSubscriptions = CaptureWmi(),
            PowerPlan = CapturePowerPlan(),
        };
    }

    private (SnapshotSettingsSection Section, SettingsLoadResult? Load) CaptureSettings()
    {
        try
        {
            var load = _settingsStore.Load();
            var section = new SnapshotSettingsSection
            {
                Outcome = load.Outcome,
                Content = load.Outcome == SettingsLoadOutcome.Ok ? JsonGameSettingsStore.Serialize(load.Settings) : null,
                FallbackReason = load.FallbackReason,
            };
            return (section, load);
        }
        catch (Exception ex)
        {
            return (new SnapshotSettingsSection
            {
                Outcome = SettingsLoadOutcome.Transient,
                FallbackReason = $"捕获配置分节时发生异常：{ex.Message}",
            }, null);
        }
    }

    private List<SnapshotIfeoEntry> CaptureIfeo(SettingsLoadResult? load)
    {
        var configured = new Dictionary<string, GameDefinition>(StringComparer.OrdinalIgnoreCase);
        if (load is not null && load.CanApplyToSystem)
        {
            foreach (var game in load.Settings.Games)
            {
                if (!string.IsNullOrWhiteSpace(game.Process))
                {
                    configured.TryAdd(game.Process, game);
                }
            }
        }

        var processes = new List<string>(configured.Keys);
        try
        {
            foreach (var name in _ifeo.GetBackedUpProcessNames())
            {
                if (!string.IsNullOrWhiteSpace(name)
                    && !configured.ContainsKey(name)
                    && !processes.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    processes.Add(name);
                }
            }
        }
        catch
        {
            // 备份枚举失败不阻断捕获：已收集的配置进程仍然快照。
        }

        var entries = new List<SnapshotIfeoEntry>();
        foreach (var process in processes)
        {
            try
            {
                var status = _ifeo.GetPriorityState(process);
                configured.TryGetValue(process, out var game);
                entries.Add(MapIfeoEntry(status, game));
            }
            catch (Exception ex)
            {
                entries.Add(new SnapshotIfeoEntry
                {
                    Process = process,
                    QuerySucceeded = false,
                    Error = ex.Message,
                });
            }
        }

        return entries;
    }

    private List<SnapshotWmiSubscription> CaptureWmi() =>
    [
        CaptureSubscription(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName),
        CaptureSubscription(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName),
    ];

    private SnapshotWmiSubscription CaptureSubscription(string filterName, string consumerName)
    {
        try
        {
            return SnapshotWmiSubscription.FromState(_wmi.Inspect(filterName, consumerName));
        }
        catch (Exception ex)
        {
            return SnapshotWmiSubscription.FromState(WmiSubscriptionState.Failed(filterName, consumerName, ex.Message));
        }
    }

    private SnapshotPowerPlan CapturePowerPlan()
    {
        try
        {
            var list = _powerAdapter.ListSchemes();
            if (!list.Succeeded)
            {
                return new SnapshotPowerPlan { QuerySucceeded = false, Error = list.Error };
            }

            var plan = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
            bool? isActive = null;
            string? activeSchemeGuid = null;
            try
            {
                var active = _powerAdapter.GetActiveScheme();
                if (active.Succeeded && !string.IsNullOrEmpty(active.Guid))
                {
                    activeSchemeGuid = active.Guid;
                    isActive = plan is not null
                        && string.Equals(active.Guid, plan.Guid, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                // 活动方案读取失败：保持 null，恢复只保证方案存在性。
            }

            return new SnapshotPowerPlan
            {
                Exists = plan is not null,
                Name = plan?.Name,
                IsActive = isActive,
                ActiveSchemeGuid = activeSchemeGuid,
            };
        }
        catch (Exception ex)
        {
            return new SnapshotPowerPlan { QuerySucceeded = false, Error = ex.Message };
        }
    }

    private static SnapshotIfeoEntry MapIfeoEntry(GamePriorityStatus status, GameDefinition? configured) => new()
    {
        Process = status.Process,
        QuerySucceeded = status.QuerySucceeded,
        Error = status.Error,
        CpuPresent = status.CpuPresent,
        IoPresent = status.IoPresent,
        CpuValue = status.CpuValue,
        IoValue = status.IoValue,
        OwnedBackup = status.OwnedBackup,
        Ownership = configured is not null && status.QuerySucceeded
            ? status.Classify(configured.Cpu, configured.Io).Ownership
            : null,
    };

    private static string ResolveVersion() =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3)
        ?? typeof(StateSnapshotService).Assembly.GetName().Version?.ToString(3)
        ?? "0.0.0";

    // ---- 核对（只读） ----

    /// <summary>把现网状态与快照逐节比对（全程只读，不做任何写入）。"无法核对"如实单列，不算一致也不谎报差异。</summary>
    public StateSnapshotVerification Verify(StateSnapshot snapshot)
    {
        SettingsLoadResult? liveLoad = null;
        try
        {
            liveLoad = _settingsStore.Load();
        }
        catch
        {
            // Load 按设计不抛出；防御兜底，liveLoad 保持 null → 配置节 LiveQueryFailed。
        }

        return new StateSnapshotVerification
        {
            VerifiedAt = DateTimeOffset.Now,
            Settings = VerifySettings(snapshot.Settings, liveLoad),
            Ifeo = snapshot.Ifeo.Select(VerifyIfeoEntry).ToList(),
            Wmi = snapshot.WmiSubscriptions.Select(VerifyWmiSubscription).ToList(),
            PowerPlan = VerifyPowerPlan(snapshot.PowerPlan),
        };
    }

    private StateVerificationStatus VerifySettings(SnapshotSettingsSection section, SettingsLoadResult? liveLoad)
    {
        if (section.Outcome == SettingsLoadOutcome.Missing)
        {
            // 快照如实记录了"当时没有 games.json"：现网同样没有即一致；出现了文件就是差异
            // （恢复不删除现有配置，核对也不把它说成无法核对）。
            if (liveLoad is null || !liveLoad.CanApplyToSystem)
            {
                return liveLoad is null ? StateVerificationStatus.LiveQueryFailed : StateVerificationStatus.Differs;
            }

            return liveLoad.Outcome == SettingsLoadOutcome.Missing
                ? StateVerificationStatus.Match
                : StateVerificationStatus.Differs;
        }

        if (section.Outcome != SettingsLoadOutcome.Ok || string.IsNullOrWhiteSpace(section.Content))
        {
            return StateVerificationStatus.SnapshotUnknown;
        }

        if (liveLoad is null || !liveLoad.CanApplyToSystem)
        {
            return StateVerificationStatus.LiveQueryFailed;
        }

        var (snapshotSettings, _, _) = ParseSettingsContent(section.Content);
        if (snapshotSettings is null)
        {
            return StateVerificationStatus.SnapshotUnknown;
        }

        return SettingsEntriesEqual(snapshotSettings, liveLoad.Settings)
            ? StateVerificationStatus.Match
            : StateVerificationStatus.Differs;
    }

    private StateIfeoVerification VerifyIfeoEntry(SnapshotIfeoEntry entry)
    {
        if (!entry.QuerySucceeded)
        {
            return new StateIfeoVerification(entry.Process, StateVerificationStatus.SnapshotUnknown);
        }

        var live = ReadLiveIfeo(entry.Process);
        if (live is null)
        {
            return new StateIfeoVerification(entry.Process, StateVerificationStatus.LiveQueryFailed);
        }

        return SameFacts(live, entry)
            ? new StateIfeoVerification(entry.Process, StateVerificationStatus.Match)
            : new StateIfeoVerification(entry.Process, StateVerificationStatus.Differs);
    }

    private StateWmiVerification VerifyWmiSubscription(SnapshotWmiSubscription subscription)
    {
        if (!subscription.QuerySucceeded)
        {
            return new StateWmiVerification(subscription.FilterName, StateVerificationStatus.SnapshotUnknown);
        }

        WmiSubscriptionState live;
        try
        {
            live = _wmi.Inspect(subscription.FilterName, subscription.ConsumerName);
        }
        catch
        {
            return new StateWmiVerification(subscription.FilterName, StateVerificationStatus.LiveQueryFailed);
        }

        if (!live.QuerySucceeded)
        {
            return new StateWmiVerification(subscription.FilterName, StateVerificationStatus.LiveQueryFailed);
        }

        var same = live.FilterExists == subscription.FilterExists
            && live.ConsumerExists == subscription.ConsumerExists
            && live.BindingExists == subscription.BindingExists
            && string.Equals(live.FilterQuery, subscription.FilterQuery, StringComparison.Ordinal)
            && string.Equals(live.ConsumerCommandLine, subscription.ConsumerCommandLine, StringComparison.Ordinal);
        return new StateWmiVerification(
            subscription.FilterName,
            same ? StateVerificationStatus.Match : StateVerificationStatus.Differs);
    }

    private StateVerificationStatus VerifyPowerPlan(SnapshotPowerPlan plan)
    {
        if (!plan.QuerySucceeded)
        {
            return StateVerificationStatus.SnapshotUnknown;
        }

        PowerPlanListResult list;
        try
        {
            list = _powerAdapter.ListSchemes();
        }
        catch
        {
            return StateVerificationStatus.LiveQueryFailed;
        }

        if (!list.Succeeded)
        {
            return StateVerificationStatus.LiveQueryFailed;
        }

        var live = list.FindByGuid(KnownIdentifiers.GamePowerPlanGuid);
        if (plan.Exists != (live is not null))
        {
            return StateVerificationStatus.Differs;
        }

        if (live is null)
        {
            return StateVerificationStatus.Match;
        }

        if (!string.IsNullOrEmpty(plan.Name)
            && !string.IsNullOrEmpty(live.Name)
            && !string.Equals(plan.Name, live.Name, StringComparison.Ordinal))
        {
            return StateVerificationStatus.Differs;
        }

        if (plan.IsActive is null)
        {
            return StateVerificationStatus.SnapshotUnknown;
        }

        return plan.IsActive.Value == live.IsActive
            ? StateVerificationStatus.Match
            : StateVerificationStatus.Differs;
    }

    private static bool SettingsEntriesEqual(OptimizerSettings snapshot, OptimizerSettings live)
    {
        if (snapshot.Games.Count != live.Games.Count || snapshot.AntiCheat.Count != live.AntiCheat.Count)
        {
            return false;
        }

        for (var i = 0; i < snapshot.Games.Count; i++)
        {
            var s = snapshot.Games[i];
            var l = live.Games[i];
            if (!string.Equals(s.Name, l.Name, StringComparison.Ordinal)
                || !string.Equals(s.Process, l.Process, StringComparison.Ordinal)
                || s.Cpu != l.Cpu
                || s.Io != l.Io)
            {
                return false;
            }
        }

        for (var i = 0; i < snapshot.AntiCheat.Count; i++)
        {
            var s = snapshot.AntiCheat[i];
            var l = live.AntiCheat[i];
            if (!string.Equals(s.Name, l.Name, StringComparison.Ordinal)
                || !string.Equals(s.Process, l.Process, StringComparison.Ordinal)
                || s.Priority != l.Priority)
            {
                return false;
            }
        }

        return true;
    }

    // ---- 恢复（先计划后执行） ----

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

            if (options.DryRun)
            {
                items.Add(StateRestoreItemResult.Planned(SettingsTarget, "将按快照内容写回 games.json（现有文件先备份）"));
                return;
            }

            var (settings, invalidCount, parseError) = ParseSettingsContent(section.Content);
            if (settings is null)
            {
                items.Add(StateRestoreItemResult.Fail(SettingsTarget, $"快照中的配置内容无法解析：{parseError}"));
                return;
            }

            var backup = BackupSettingsFile();
            if (backup.Error is not null)
            {
                items.Add(StateRestoreItemResult.Fail(
                    SettingsTarget, $"写回前备份当前配置失败，已取消（当前配置未修改）：{backup.Error}"));
                return;
            }

            var save = _settingsStore.Save(settings);
            if (!save.Succeeded)
            {
                items.Add(StateRestoreItemResult.Fail(SettingsTarget, $"写回机器级配置失败（当前配置未修改）：{save.Error}"));
                return;
            }

            var backupNote = backup.Path is null ? "（快照时不存在 games.json，无备份可回退）" : $"（原文件已备份为 {backup.Path}）";
            var invalidNote = invalidCount > 0 ? $"；{invalidCount} 个无效条目被跳过" : string.Empty;
            items.Add(StateRestoreItemResult.Executed(SettingsTarget, $"已按快照写回配置{backupNote}{invalidNote}"));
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
            if (!entry.QuerySucceeded)
            {
                items.Add(StateRestoreItemResult.Skipped(entry.Process, $"快照时查询失败，无法恢复：{entry.Error}"));
                return;
            }

            var live = ReadLiveIfeo(entry.Process);
            if (live is null)
            {
                items.Add(StateRestoreItemResult.Skipped(entry.Process, "无法确认现网 IFEO 状态，未写入"));
                return;
            }

            if (entry.HasCompleteValues)
            {
                if (!entry.OwnedBackup && !options.IncludeForeign)
                {
                    items.Add(StateRestoreItemResult.Skipped(
                        entry.Process, "快照记录为外部写入的 IFEO 值，未经确认不恢复（restore-state --include-foreign 可确认）"));
                    return;
                }

                if (SameFacts(live, entry))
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
                    : StateRestoreItemResult.Fail(entry.Process, $"按快照写入 IFEO 优先级失败（现网值保持原样）：{written.Error}"));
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

            PowerPlanListResult list;
            try
            {
                list = _powerAdapter.ListSchemes();
            }
            catch (Exception ex)
            {
                items.Add(StateRestoreItemResult.Skipped(target, $"无法确认现网电源方案，未写入：{ex.Message}"));
                return;
            }

            if (!list.Succeeded)
            {
                items.Add(StateRestoreItemResult.Skipped(target, $"无法确认现网电源方案，未写入：{list.Error}"));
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

    // ---- 恢复 / 核对共用的内部读取 ----

    private GamePriorityStatus? ReadLiveIfeo(string process)
    {
        try
        {
            var status = _ifeo.GetPriorityState(process);
            return status.QuerySucceeded ? status : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool SameFacts(GamePriorityStatus live, SnapshotIfeoEntry entry) =>
        live.CpuPresent == entry.CpuPresent
        && live.IoPresent == entry.IoPresent
        && Nullable.Equals(live.CpuValue, entry.CpuValue)
        && Nullable.Equals(live.IoValue, entry.IoValue);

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

    /// <summary>
    /// 解析快照内嵌的配置内容（games.json 同形 JSON），条目映射与校验复用存储自己的
    /// <c>MapGame</c> / <c>MapAntiCheat</c> —— 不新增第二份 schema 或第二份校验器。
    /// </summary>
    private static (OptimizerSettings? Settings, int InvalidCount, string? Error) ParseSettingsContent(string content)
    {
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, 0, "根节点不是对象");
            }

            var invalidCount = 0;
            var games = new List<GameDefinition>();
            if (root.TryGetProperty("games", out var gamesElement) && gamesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in gamesElement.EnumerateArray())
                {
                    if (JsonGameSettingsStore.MapGame(item) is { } game)
                    {
                        games.Add(game);
                    }
                    else
                    {
                        invalidCount++;
                    }
                }
            }

            var antiCheat = new List<AntiCheatDefinition>();
            if (root.TryGetProperty("antiCheat", out var antiCheatElement) && antiCheatElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in antiCheatElement.EnumerateArray())
                {
                    if (JsonGameSettingsStore.MapAntiCheat(item) is { } entry)
                    {
                        antiCheat.Add(entry);
                    }
                    else
                    {
                        invalidCount++;
                    }
                }
            }

            if (games.Count == 0 && antiCheat.Count == 0)
            {
                return (null, invalidCount, "快照中的配置没有可用条目");
            }

            return (new OptimizerSettings
            {
                SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                Games = games,
                AntiCheat = antiCheat,
            }, invalidCount, null);
        }
        catch (JsonException ex)
        {
            return (null, 0, ex.Message);
        }
    }

    /// <summary>写回前备份现有 games.json（Restore 备份与 Legacy / Invalid / Import 备份同一命名形态）；备份失败即取消。</summary>
    private (string? Path, string? Error) BackupSettingsFile()
    {
        if (!File.Exists(_gamesJsonPath))
        {
            return (null, null);
        }

        try
        {
            var backupPath = $"{_gamesJsonPath}.{SettingsRestoreBackupReason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
            File.Copy(_gamesJsonPath, backupPath, overwrite: true);
            return (backupPath, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message);
        }
    }
}
