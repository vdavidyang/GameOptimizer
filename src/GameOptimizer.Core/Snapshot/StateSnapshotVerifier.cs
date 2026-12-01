using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>
/// 快照核对（只读，MAINT-05 自 <see cref="StateSnapshotService"/> 拆出）：把现网状态与快照逐节比对，
/// 全程不做任何写入。"无法核对"如实单列，不算一致也不谎报差异。
/// </summary>
internal sealed class StateSnapshotVerifier
{
    private readonly IGameSettingsStore _settingsStore;
    private readonly IProcessPriorityStore _ifeo;
    private readonly IWmiSubscriptionManager _wmi;
    private readonly IPowerPlanAdapter _powerAdapter;

    public StateSnapshotVerifier(
        IGameSettingsStore settingsStore,
        IProcessPriorityStore ifeo,
        IWmiSubscriptionManager wmi,
        IPowerPlanAdapter powerAdapter)
    {
        _settingsStore = settingsStore;
        _ifeo = ifeo;
        _wmi = wmi;
        _powerAdapter = powerAdapter;
    }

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

    private static StateVerificationStatus VerifySettings(SnapshotSettingsSection section, SettingsLoadResult? liveLoad)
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

        var (snapshotSettings, _, _) = SnapshotSettingsContent.Parse(section.Content);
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
        if (entry.ValidationError is not null)
        {
            // SNAP-01：快照值不可用即"无法核对"——既不谎报一致，也不把它算成与现网的差异。
            return new StateIfeoVerification(entry.Process, StateVerificationStatus.SnapshotUnknown);
        }

        if (!entry.QuerySucceeded)
        {
            return new StateIfeoVerification(entry.Process, StateVerificationStatus.SnapshotUnknown);
        }

        var live = SnapshotLiveState.ReadIfeo(_ifeo, entry.Process);
        if (live is null)
        {
            return new StateIfeoVerification(entry.Process, StateVerificationStatus.LiveQueryFailed);
        }

        return SnapshotLiveState.SameFacts(live, entry)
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

        if (!SnapshotLiveState.TryListSchemes(_powerAdapter, out var list, out _))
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
}
