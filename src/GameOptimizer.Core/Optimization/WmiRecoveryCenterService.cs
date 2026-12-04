using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Optimization;

/// <summary>
/// WMI / Worker 恢复中心（FEAT-38）。只读检查复用诊断聚合和事件记录；暂停与重建复用
/// 四条既有订阅 Refresher，因而继续服从 WMI-01 / WMI-02 / WMI-04、全局系统锁和 CFG-01。
/// 本服务不直接访问 WMI，也不创建第二套订阅管理器。
/// </summary>
public sealed class WmiRecoveryCenterService
{
    public const int WorkerEventTailSize = 500;

    private readonly IDiagnosticsService _diagnostics;
    private readonly IGameSettingsStore _settingsStore;
    private readonly IWmiRecoveryInspector? _evidenceInspector;
    private readonly IOptimizationEventLog? _eventLog;
    private readonly TimeProvider _timeProvider;
    private readonly AntiCheatSubscriptionService _antiCheat;
    private readonly GameAffinitySubscriptionService _gameAffinity;
    private readonly GameExitSubscriptionService _gameExit;
    private readonly GameLaunchSubscriptionService _gameLaunch;
    private readonly AntiCheatSubscriptionRefresher _antiCheatRefresher;
    private readonly GameAffinitySubscriptionRefresher _gameAffinityRefresher;
    private readonly GameExitSubscriptionRefresher _gameExitRefresher;
    private readonly GameLaunchSubscriptionRefresher _gameLaunchRefresher;
    private readonly WorkerInstallation _worker;
    private WmiRecoveryOperationRecord? _lastOperation;

    public WmiRecoveryCenterService(
        IDiagnosticsService diagnostics,
        IGameSettingsStore settingsStore,
        IWmiRecoveryInspector? evidenceInspector,
        IOptimizationEventLog? eventLog,
        TimeProvider timeProvider,
        AntiCheatSubscriptionService antiCheat,
        GameAffinitySubscriptionService gameAffinity,
        GameExitSubscriptionService gameExit,
        GameLaunchSubscriptionService gameLaunch,
        AntiCheatSubscriptionRefresher antiCheatRefresher,
        GameAffinitySubscriptionRefresher gameAffinityRefresher,
        GameExitSubscriptionRefresher gameExitRefresher,
        GameLaunchSubscriptionRefresher gameLaunchRefresher,
        WorkerInstallation worker)
    {
        _diagnostics = diagnostics;
        _settingsStore = settingsStore;
        _evidenceInspector = evidenceInspector;
        _eventLog = eventLog;
        _timeProvider = timeProvider;
        _antiCheat = antiCheat;
        _gameAffinity = gameAffinity;
        _gameExit = gameExit;
        _gameLaunch = gameLaunch;
        _antiCheatRefresher = antiCheatRefresher;
        _gameAffinityRefresher = gameAffinityRefresher;
        _gameExitRefresher = gameExitRefresher;
        _gameLaunchRefresher = gameLaunchRefresher;
        _worker = worker;
    }

    /// <summary>生成恢复中心报告，全程只读；任何单面失败保留为结构化未知。</summary>
    public WmiRecoveryCenterReport Inspect()
    {
        var now = _timeProvider.GetLocalNow();
        DiagnosticsReport? diagnostics = null;
        string? diagnosticsError = null;
        try
        {
            diagnostics = _diagnostics.GetReport();
        }
        catch (Exception ex)
        {
            diagnosticsError = ex.Message;
        }

        SettingsLoadResult settings;
        try
        {
            settings = _settingsStore.Load();
        }
        catch (Exception ex)
        {
            settings = new SettingsLoadResult
            {
                Settings = new OptimizerSettings(),
                Outcome = SettingsLoadOutcome.Transient,
                FallbackReason = ex.Message,
            };
        }

        var subscriptions = diagnostics is null
            ? []
            : BuildSubscriptions(diagnostics, settings);
        var evidence = InspectEvidence();
        var callbackInspection = InspectCallbacks(subscriptions, settings, now);
        return new WmiRecoveryCenterReport(
            now,
            settings.Outcome,
            diagnosticsError ?? settings.FallbackReason,
            subscriptions,
            evidence,
            callbackInspection.Callbacks,
            _lastOperation)
        {
            WorkerCallbacksQuerySucceeded = callbackInspection.QuerySucceeded,
            WorkerCallbacksError = callbackInspection.Error,
        };
    }

    /// <summary>执行前由 UI 调用的只读预览；报告本身就是动作的现场预览。</summary>
    public WmiRecoveryCenterReport Preview() => Inspect();

    /// <summary>
    /// 暂停全部自动化。四个订阅逐项精确移除，任何一项失败仍继续处理其余项，结束后再次 Inspect。
    /// </summary>
    public WmiRecoveryActionResult PauseAll()
    {
        var started = _timeProvider.GetLocalNow();
        var items = new List<WmiRecoveryItemResult>(4)
        {
            Remove(WmiSubscriptionKind.AntiCheat, SubscriptionReconciliationCoordinator.AntiCheatSubject, _antiCheat.Disable),
            Remove(WmiSubscriptionKind.GameAffinity, SubscriptionReconciliationCoordinator.GameAffinitySubject, _gameAffinity.Disable),
            Remove(WmiSubscriptionKind.GameExit, SubscriptionReconciliationCoordinator.GameExitSubject, _gameExit.Disable),
            Remove(WmiSubscriptionKind.GameLaunch, SubscriptionReconciliationCoordinator.GameLaunchSubject, _gameLaunch.Disable),
        };
        return Complete(WmiRecoveryAction.PauseAll, started, items);
    }

    /// <summary>
    /// 按当前可用配置收敛已经存在的订阅。手工恢复显式旁路 Foreign 只报告策略；Absent 订阅不会被
    /// 意外启用，空目标按既有规则禁用，Corrupt / Transient 配置直接零写入。
    /// </summary>
    public WmiRecoveryActionResult Rebuild()
    {
        var started = _timeProvider.GetLocalNow();
        SettingsLoadResult settings;
        try
        {
            settings = _settingsStore.Load();
        }
        catch (Exception ex)
        {
            settings = new SettingsLoadResult
            {
                Settings = new OptimizerSettings(),
                Outcome = SettingsLoadOutcome.Transient,
                FallbackReason = ex.Message,
            };
        }

        if (!settings.CanApplyToSystem)
        {
            var error = $"配置不可作为系统写入依据（{settings.Outcome.Describe()}：{settings.FallbackReason}），未重建任何订阅";
            var blocked = AllItems(item => new WmiRecoveryItemResult(
                item.Kind,
                item.Subject,
                false,
                false,
                Error: error,
                ReasonCode: WmiSubscriptionFailureReason.ConfigurationUnavailable));
            return Complete(WmiRecoveryAction.Rebuild, started, blocked);
        }

        var items = new List<WmiRecoveryItemResult>(4)
        {
            RebuildOne(WmiSubscriptionKind.AntiCheat, SubscriptionReconciliationCoordinator.AntiCheatSubject,
                () => _antiCheatRefresher.RefreshIfEnabled(settings, Callback(KnownIdentifiers.WorkerCommandOptimizeAntiCheat), respectForeignPolicy: false)),
            RebuildOne(WmiSubscriptionKind.GameAffinity, SubscriptionReconciliationCoordinator.GameAffinitySubject,
                () => _gameAffinityRefresher.RefreshIfEnabled(settings, Callback(KnownIdentifiers.WorkerCommandOptimizeGameAffinity), respectForeignPolicy: false)),
            RebuildOne(WmiSubscriptionKind.GameExit, SubscriptionReconciliationCoordinator.GameExitSubject,
                () => _gameExitRefresher.RefreshIfEnabled(settings, Callback(KnownIdentifiers.WorkerCommandRestorePowerPlan), respectForeignPolicy: false)),
            RebuildOne(WmiSubscriptionKind.GameLaunch, SubscriptionReconciliationCoordinator.GameLaunchSubject,
                () => _gameLaunchRefresher.RefreshIfEnabled(settings, Callback(KnownIdentifiers.WorkerCommandActivatePowerPlan), respectForeignPolicy: false)),
        };
        return Complete(WmiRecoveryAction.Rebuild, started, items);
    }

    private WmiRecoveryActionResult Complete(WmiRecoveryAction action, DateTimeOffset started, IReadOnlyList<WmiRecoveryItemResult> items)
    {
        var succeeded = items.All(item => item.Succeeded);
        _lastOperation = new WmiRecoveryOperationRecord(started, action, succeeded, items);
        return new WmiRecoveryActionResult(action, items, Inspect(), started);
    }

    private static WmiRecoveryItemResult Remove(
        WmiSubscriptionKind kind,
        string subject,
        Func<WmiOperationResult> remove)
    {
        try
        {
            var result = remove();
            return new WmiRecoveryItemResult(
                kind,
                subject,
                result.Succeeded,
                result.Succeeded,
                Message: result.Succeeded ? "已移除订阅三要素" : null,
                Error: result.Error,
                RestoreOutcome: result.RestoreOutcome,
                ReasonCode: result.ReasonCode,
                Warnings: result.Warnings);
        }
        catch (Exception ex)
        {
            return new WmiRecoveryItemResult(
                kind, subject, false, false, Error: ex.Message, ReasonCode: WmiSubscriptionFailureReason.Unknown);
        }
    }

    private static WmiRecoveryItemResult RebuildOne(
        WmiSubscriptionKind kind,
        string subject,
        Func<WmiSubscriptionRefreshResult> refresh)
    {
        try
        {
            var result = refresh();
            return new WmiRecoveryItemResult(
                kind,
                subject,
                result.Succeeded,
                result.ChangedSystem,
                Message: result.Message,
                Error: result.Error,
                RestoreOutcome: result.RestoreOutcome,
                RefreshOutcome: result.Outcome,
                ReasonCode: result.ReasonCode,
                Warnings: result.Warnings);
        }
        catch (Exception ex)
        {
            return new WmiRecoveryItemResult(
                kind, subject, false, false, Error: ex.Message, ReasonCode: WmiSubscriptionFailureReason.Unknown);
        }
    }

    private static IReadOnlyList<WmiRecoveryItemResult> AllItems(
        Func<(WmiSubscriptionKind Kind, string Subject), WmiRecoveryItemResult> build) =>
    [
        build((WmiSubscriptionKind.AntiCheat, SubscriptionReconciliationCoordinator.AntiCheatSubject)),
        build((WmiSubscriptionKind.GameAffinity, SubscriptionReconciliationCoordinator.GameAffinitySubject)),
        build((WmiSubscriptionKind.GameExit, SubscriptionReconciliationCoordinator.GameExitSubject)),
        build((WmiSubscriptionKind.GameLaunch, SubscriptionReconciliationCoordinator.GameLaunchSubject)),
    ];

    private WorkerCallbackCommand Callback(string command) =>
        WorkerCallbackCommand.Create(_worker.ExePath, command);

    private WmiRecoveryEvidence InspectEvidence()
    {
        if (_evidenceInspector is null)
        {
            return new WmiRecoveryEvidence(true, [], []);
        }

        try
        {
            return _evidenceInspector.Inspect();
        }
        catch (Exception ex)
        {
            return WmiRecoveryEvidence.Failed(ex.Message);
        }
    }

    private CallbackInspection InspectCallbacks(
        IReadOnlyList<WmiRecoverySubscriptionStatus> subscriptions,
        SettingsLoadResult settings,
        DateTimeOffset now)
    {
        if (_eventLog is null)
        {
            return new CallbackInspection(true, []);
        }

        try
        {
            var events = _eventLog.ReadRecent(WorkerEventTailSize);
            var expected = new List<HeartbeatCommandExpectation>
            {
                new(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, IsExpected(WmiSubscriptionKind.AntiCheat, subscriptions, settings)),
                new(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, IsExpected(WmiSubscriptionKind.GameAffinity, subscriptions, settings)),
                new(KnownIdentifiers.WorkerCommandRestorePowerPlan, IsExpected(WmiSubscriptionKind.GameExit, subscriptions, settings)),
                new(KnownIdentifiers.WorkerCommandActivatePowerPlan, IsExpected(WmiSubscriptionKind.GameLaunch, subscriptions, settings)),
            };
            var summary = OptimizationHeartbeat.Summarize(events, now, expected, TimeSpan.FromDays(7));
            return new CallbackInspection(true, summary.Commands.Select(command => new WmiWorkerCallbackStatus(
                command.Operation,
                command.State,
                command.LastEventAt,
                command.LastSuccessAt,
                command.Events,
                command.Succeeded)).ToList());
        }
        catch (Exception ex)
        {
            // 事件记录读失败不应让 WMI 现场消失；结构化结局由 UI 显示为“无法读取”，
            // 而不是把空列表误报成“没有回调”。
            return new CallbackInspection(false, [], ex.Message);
        }
    }

    private sealed record CallbackInspection(
        bool QuerySucceeded,
        IReadOnlyList<WmiWorkerCallbackStatus> Callbacks,
        string? Error = null);

    private static bool IsExpected(
        WmiSubscriptionKind kind,
        IReadOnlyList<WmiRecoverySubscriptionStatus> subscriptions,
        SettingsLoadResult settings) =>
        settings.CanApplyToSystem
        && subscriptions.FirstOrDefault(subscription => subscription.Kind == kind) is { } status
        && status.IsExpectedToBeEnabled;

    private static IReadOnlyList<WmiRecoverySubscriptionStatus> BuildSubscriptions(
        DiagnosticsReport report,
        SettingsLoadResult settings)
    {
        var result = new List<WmiRecoverySubscriptionStatus>(4);
        Add(result, WmiSubscriptionKind.AntiCheat, SubscriptionReconciliationCoordinator.AntiCheatSubject,
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName,
            report.AntiCheatWmi, settings.CanApplyToSystem && AntiCheatSubscriptionService.SelectTargets(settings.Settings.AntiCheat).Count > 0);
        Add(result, WmiSubscriptionKind.GameAffinity, SubscriptionReconciliationCoordinator.GameAffinitySubject,
            KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName,
            report.GameAffinityWmi, settings.CanApplyToSystem && GameAffinitySubscriptionService.SelectTargets(settings.Settings.Games).Count > 0);
        Add(result, WmiSubscriptionKind.GameExit, SubscriptionReconciliationCoordinator.GameExitSubject,
            KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName,
            report.GameExitWmi, settings.CanApplyToSystem && GameExitSubscriptionService.SelectTargets(settings.Settings.Games).Count > 0);
        Add(result, WmiSubscriptionKind.GameLaunch, SubscriptionReconciliationCoordinator.GameLaunchSubject,
            KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName,
            report.GameLaunchWmi, settings.CanApplyToSystem && GameLaunchSubscriptionService.SelectTargets(settings.Settings.Games).Count > 0);
        return result;
    }

    private static void Add(
        List<WmiRecoverySubscriptionStatus> result,
        WmiSubscriptionKind kind,
        string subject,
        string filterName,
        string consumerName,
        WmiSubscriptionState state,
        bool expected)
    {
        var classified = state.ContentCompleteness ?? state.Completeness;
        result.Add(new WmiRecoverySubscriptionStatus(
            kind,
            subject,
            filterName,
            consumerName,
            state,
            classified,
            classified == WmiSubscriptionCompleteness.Complete,
            expected));
    }
}
