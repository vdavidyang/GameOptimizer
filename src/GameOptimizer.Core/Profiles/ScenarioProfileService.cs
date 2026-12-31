using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Profiles;

/// <summary>
/// 场景配置档用例（FEAT-11）：把"游戏 / 日常模式"这类命名配置档保存下来并一键切换。
/// <para>档案是 <c>games.json</c> 之上的薄层，**不新增任何第三种写语义**：切换依次经
/// 既有的机器级配置原子保存、各条订阅的既有开关路径（<c>Enable</c> 幂等重建 / <c>Disable</c> 精确移除）、
/// 电源计划的既有创建 / 删除路径（PWR-01）与自动优化页开关完全同源。切换后已开启订阅的内容
/// 也因此在同一步里按新列表收敛（WMI-01 事务 + WMI-02 分派），不另设核对逻辑。</para>
/// <para>可回退性先于写入：切换前先把当前机器状态（配置 + 各开关）保存为"上一档"，并对
/// <c>games.json</c> 备份为 <c>games.json.Profile-&lt;yyyyMMdd-HHmmss-fff&gt;-&lt;GUID&gt;.bak</c>；任何一步准备失败都**不开始切换**。
/// 开始之后各步骤互不阻断，失败如实计入逐步骤结局——界面据此呈现"半切换"并提供重试
/// （显式重试传 <see cref="ScenarioProfileSwitchOptions.IsRetry"/> = true，各步骤幂等且保留首次"上一档"），不做静默回滚。</para>
/// </summary>
public sealed class ScenarioProfileService : IScenarioProfileSwitcher
{
    /// <summary>切换前备份 <c>games.json</c> 的命名原因（<c>games.json.Profile-&lt;yyyyMMdd-HHmmss-fff&gt;-&lt;GUID&gt;.bak</c>）。</summary>
    public const string SwitchBackupReason = SettingsBackupReasons.Profile;

    private const string StepPrevious = "上一档";
    private const string StepSettings = "机器级配置（games.json）";
    private const string StepAntiCheat = "反作弊自动优化订阅";
    private const string StepGameAffinity = "游戏相关性自动优化订阅";
    private const string StepGameExit = "游戏退出还原订阅";
    private const string StepGameLaunch = "游戏启动激活订阅";
    private const string StepPowerPlan = "游戏专用电源计划";
    private const string StepActiveProfile = "当前档标记";

    private readonly IScenarioProfileStore _store;
    private readonly IGameSettingsStore _settingsStore;
    private readonly AntiCheatSubscriptionService _antiCheatSubscriptions;
    private readonly GameAffinitySubscriptionService _gameAffinitySubscriptions;
    private readonly GameExitSubscriptionService _gameExitSubscriptions;
    private readonly GameLaunchSubscriptionService _gameLaunchSubscriptions;
    private readonly PowerPlanService _powerPlans;
    /// <summary>整次 SwitchTo 的跨进程互斥等待上限（与机器级写入锁默认 30 秒一致，超时即放弃且不写系统）。</summary>
    private static readonly TimeSpan SwitchLockTimeout = TimeSpan.FromSeconds(30);

    private readonly WorkerInstallation _worker;

    public ScenarioProfileService(
        IScenarioProfileStore store,
        IGameSettingsStore settingsStore,
        AntiCheatSubscriptionService antiCheatSubscriptions,
        GameAffinitySubscriptionService gameAffinitySubscriptions,
        GameExitSubscriptionService gameExitSubscriptions,
        GameLaunchSubscriptionService gameLaunchSubscriptions,
        PowerPlanService powerPlans,
        WorkerInstallation worker)
    {
        _store = store;
        _settingsStore = settingsStore;
        _antiCheatSubscriptions = antiCheatSubscriptions;
        _gameAffinitySubscriptions = gameAffinitySubscriptions;
        _gameExitSubscriptions = gameExitSubscriptions;
        _gameLaunchSubscriptions = gameLaunchSubscriptions;
        _powerPlans = powerPlans;
        _worker = worker;
    }

    /// <summary>读取档案目录（只读；结局与警告由调用方呈现）。</summary>
    public ScenarioProfileLoadResult List() => _store.Load();

    /// <summary>
    /// 把**当前机器状态**保存为一个新的命名档案：机器级配置（可应用时）＋ 各订阅的现网结构
    /// ＋ 游戏电源计划的存在性。读取当前状态失败时不写盘（不保存一份猜出来的快照）。
    /// 保存成功后该档案即记为当前档。
    /// </summary>
    public ScenarioProfileOperationResult SaveCurrent(string name)
    {
        var validationError = ValidateName(name);
        if (validationError is not null)
        {
            return ScenarioProfileOperationResult.Fail(validationError);
        }

        var trimmed = name.Trim();
        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            return ScenarioProfileOperationResult.Fail($"配置档文件不可用，未保存：{DescribeLoad(loaded)}");
        }

        var catalog = loaded.Catalog;
        if (catalog.Profiles.Any(p => string.Equals(p.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return ScenarioProfileOperationResult.Fail($"已存在同名配置档：{trimmed}（请换一个名称或先删除旧档案）");
        }

        if (catalog.Profiles.Count >= ScenarioProfileCatalog.MaxProfiles)
        {
            return ScenarioProfileOperationResult.Fail(
                $"配置档数量已达上限（{ScenarioProfileCatalog.MaxProfiles} 个），未保存；请先删除不用的档案");
        }

        var capture = CaptureCurrentState();
        if (capture.Error is not null)
        {
            return ScenarioProfileOperationResult.Fail($"读取当前状态失败，未保存：{capture.Error}");
        }

        var profile = new ScenarioProfile
        {
            Id = NewId(),
            Name = trimmed,
            Switches = capture.Switches!,
            Settings = capture.Settings!,
        };

        var save = _store.Save(catalog.With([.. catalog.Profiles, profile], profile.Id, catalog.PendingProfileId), loaded.Revision);
        if (!save.Succeeded)
        {
            return ScenarioProfileOperationResult.Fail(save.Error ?? "保存配置档失败");
        }

        return ScenarioProfileOperationResult.Ok(
            $"已保存配置档“{trimmed}”（{profile.Settings.Games.Count} 个游戏 / {profile.Settings.AntiCheat.Count} 个反作弊）",
            profile);
    }

    /// <summary>
    /// 删除一个档案（只动 <c>profiles.json</c>，零系统写入）。删除当前档时一并清除当前档标记；
    /// "上一档"可在下次切换时重新生成。
    /// </summary>
    public ScenarioProfileOperationResult Delete(string profileId)
    {
        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            return ScenarioProfileOperationResult.Fail($"配置档文件不可用，未删除：{DescribeLoad(loaded)}");
        }

        var catalog = loaded.Catalog;
        var profile = catalog.Find(profileId);
        if (profile is null)
        {
            return ScenarioProfileOperationResult.Fail($"未找到配置档：{profileId}");
        }

        var remaining = catalog.Profiles
            .Where(p => !string.Equals(p.Id, profileId, StringComparison.Ordinal))
            .ToList();
        var active = string.Equals(catalog.ActiveProfileId, profileId, StringComparison.Ordinal)
            ? null
            : catalog.ActiveProfileId;

        var pending = string.Equals(catalog.PendingProfileId, profileId, StringComparison.Ordinal)
            ? null
            : catalog.PendingProfileId;
        var save = _store.Save(catalog.With(remaining, active, pending), loaded.Revision);
        return save.Succeeded
            ? ScenarioProfileOperationResult.Ok($"已删除配置档“{profile.Name}”", profile)
            : ScenarioProfileOperationResult.Fail(save.Error ?? "删除配置档失败");
    }

    /// <summary>
    /// 切换到指定档案：保存当前为"上一档" → 备份 <c>games.json</c> → 写入档案配置 →
    /// 按档案开关应用三条订阅与电源计划 → 记录当前档。准备阶段失败时系统**没有被按档案改动**
    /// （<see cref="ScenarioProfileSwitchResult.Error"/>）；开始之后某步失败则如实给出半切换结局，
    /// 由调用方呈现并提供重试。
    /// </summary>
    public ScenarioProfileSwitchResult SwitchTo(string profileId) =>
        SwitchTo(profileId, ScenarioProfileSwitchOptions.Default);

    public ScenarioProfileSwitchResult SwitchTo(string profileId, ScenarioProfileSwitchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // 只持有 SwitchTo 专用跨进程互斥（.switch.lock）；profiles.json.lock 仅在短读改写临界区内短暂持有，
        // 且两者都不在与 WMI 的 SystemState 锁相反的顺序上嵌套（SystemState 由订阅管理器内部自取、先放）。
        using var switchLease = _store.TryAcquireSwitchLock(SwitchLockTimeout, out var switchLockError);
        if (switchLease is null)
        {
            return ScenarioProfileSwitchResult.Fail($"获取场景切换互斥锁失败，未切换：{switchLockError ?? "另一进程正在切换场景"}");
        }

        return SwitchToCore(profileId, options);
    }

    private ScenarioProfileSwitchResult SwitchToCore(string profileId, ScenarioProfileSwitchOptions options)
    {
        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            return ScenarioProfileSwitchResult.Fail($"配置档文件不可用，未切换：{DescribeLoad(loaded)}");
        }

        var catalog = loaded.Catalog;
        var target = catalog.Find(profileId);
        if (target is null)
        {
            return ScenarioProfileSwitchResult.Fail($"未找到配置档：{profileId}") with { TargetMissing = true };
        }

        // SEC-05：档案配置同样经共享准入策略过滤；全部不得写入时拒绝切换（不保存上一档、不写系统）。
        var (settingsToWrite, rejected) = ProcessTargetPolicy.FilterSettings(target.Settings);
        if (rejected.Count > 0 && settingsToWrite.Games.Count == 0 && settingsToWrite.AntiCheat.Count == 0)
        {
            return ScenarioProfileSwitchResult.Fail(
                $"配置档“{target.Name}”的条目全部不得写入（{string.Join("、", rejected)}），未切换");
        }

        var capture = CaptureCurrentState();
        if (capture.Error is not null)
        {
            return ScenarioProfileSwitchResult.Fail($"读取当前状态失败，未切换：{capture.Error}");
        }

        var settingsLoad = _settingsStore.Load();
        if (!settingsLoad.CanApplyToSystem)
        {
            return ScenarioProfileSwitchResult.Fail($"当前配置不可作为配置档写入依据，未切换：{settingsLoad.DescribeUnavailable()}");
        }

        var steps = new List<OperationItemResult>();
        var exitGames = options.EnsureGameExitSubscription
            ? MergeExitTargets(target.Settings.Games, options.RequiredGameExitTargets)
            : target.Settings.Games;
        var exitSubscriptionEnabled = target.Switches.GameExitSubscription || options.EnsureGameExitSubscription;

        // 第一步：保存"上一档"槽（目标就是"上一档"时不能把它自己覆盖成当前状态，否则切回的那一份就丢了）。
        var (previous, previousFailure) = SavePreviousSlot(target, capture, options, steps);
        if (previousFailure is not null)
        {
            ClearPendingOnPreWriteAbort(target.Id);
            return previousFailure;
        }

        // SET-03：写前备份由配置写入工作单元在锁内完成；备份失败即取消切换（系统未被按档案改动）。
        var saveSettings = SettingsWriteGate.SaveAfterLoad(
            _settingsStore,
            settingsLoad,
            CopySettings(settingsToWrite),
            new SettingsWriteOptions { BackupReason = SwitchBackupReason });
        if (saveSettings.BackupFailed)
        {
            ClearPendingOnPreWriteAbort(target.Id);
            return SwitchOutcome(steps, previous, target, settingsBackupPath: null,
                $"切换前备份 games.json 失败，未切换：{saveSettings.Error}");
        }

        if (!saveSettings.Succeeded)
        {
            steps.Add(OperationItemResult.Failure(StepSettings, saveSettings.Error ?? "保存失败"));
            ClearPendingOnPreWriteAbort(target.Id);
            return SwitchOutcome(steps, previous, target, saveSettings.BackupPath,
                $"写入机器级配置失败，未应用其余步骤：{saveSettings.Error}");
        }

        var rejectedNote = rejected.Count > 0 ? $"；{rejected.Count} 个不得写入的条目已过滤：{string.Join("、", rejected)}" : string.Empty;
        steps.Add(OperationItemResult.Success(StepSettings,
            $"已按配置档写入 {settingsToWrite.Games.Count} 个游戏 / {settingsToWrite.AntiCheat.Count} 个反作弊条目{rejectedNote}"));

        // 以下步骤互不阻断：任一步失败都如实计入结局，其余步骤继续按档案收敛（"半切换"由调用方呈现）。
        steps.Add(RunStep(StepAntiCheat, () => ApplyAntiCheatSubscription(target)));
        steps.Add(RunStep(StepGameAffinity, () => ApplyGameAffinitySubscription(target)));
        steps.Add(RunStep(StepGameExit, () => ApplyGameExitSubscription(target, exitGames, exitSubscriptionEnabled)));
        steps.Add(RunStep(StepGameLaunch, () => ApplyGameLaunchSubscription(target)));
        steps.Add(RunStep(StepPowerPlan, () => ApplyPowerPlan(target)));

        if (!steps.Any(step => step.Status.IsFailure()))
        {
            // 短锁内重读最新目录：只改 ActiveProfileId / PendingProfileId，保留慢速系统步骤期间并发增删的档案。
            var targetStillExists = true;
            var savedActive = _store.UpdateCatalog(latest =>
            {
                if (latest.Find(target.Id) is null)
                {
                    targetStillExists = false;
                    var keepActive = string.Equals(latest.ActiveProfileId, target.Id, StringComparison.Ordinal)
                        ? null
                        : latest.ActiveProfileId;
                    return latest.With(latest.Profiles, keepActive, pendingProfileId: null);
                }

                return latest.With(latest.Profiles, target.Id, pendingProfileId: null);
            });
            if (!targetStillExists)
            {
                steps.Add(OperationItemResult.Failure(StepActiveProfile,
                    savedActive.Succeeded
                        ? "系统已按配置档切换，但目标档案在切换期间被删除，未记录当前档标记"
                        : $"系统已按配置档切换，但目标档案已被删除且清理切换标记失败：{savedActive.Error}"));
            }
            else
            {
                steps.Add(savedActive.Succeeded
                    ? OperationItemResult.Success(StepActiveProfile, $"当前档已记为“{target.Name}”")
                    : OperationItemResult.Failure(StepActiveProfile, $"系统已按配置档切换，但记录当前档失败：{savedActive.Error}"));
            }
        }

        return SwitchOutcome(steps, previous, target, saveSettings.BackupPath);
    }

    /// <summary>
    /// 上一档槽步骤：目标不是"上一档"时捕获当前状态写入内置槽（写入失败即取消切换，
    /// 系统未被按档案改动）；仅显式重试（<see cref="ScenarioProfileSwitchOptions.IsRetry"/>）且
    /// 目标与 <see cref="ScenarioProfileCatalog.PendingProfileId"/> 一致时才保留首次的上一档；
    /// 目标是"上一档"时跳过不覆盖并顺带清掉陈旧未完成标记。在目录短写临界区内基于最新目录合并。
    /// </summary>
    private (ScenarioProfile? Previous, ScenarioProfileSwitchResult? Failure) SavePreviousSlot(
        ScenarioProfile target,
        CaptureResult capture,
        ScenarioProfileSwitchOptions options,
        List<OperationItemResult> steps)
    {
        if (target.IsPrevious)
        {
            var cleared = _store.UpdateCatalog(latest => latest.PendingProfileId is null
                ? latest
                : latest.With(latest.Profiles, latest.ActiveProfileId, pendingProfileId: null));
            if (!cleared.Succeeded)
            {
                return (null, ScenarioProfileSwitchResult.Fail($"清理未完成切换标记失败，未切换：{cleared.Error}"));
            }

            steps.Add(OperationItemResult.Skipped(StepPrevious, "目标就是上一档，未覆盖它"));
            return (null, null);
        }

        ScenarioProfile? retainedPrevious = null;
        ScenarioProfile? writtenPrevious = null;
        string? missingTargetId = null;
        var savedPrevious = _store.UpdateCatalog(latest =>
        {
            if (latest.Find(target.Id) is null)
            {
                missingTargetId = target.Id;
                return latest;
            }

            if (options.IsRetry
                && string.Equals(latest.PendingProfileId, target.Id, StringComparison.Ordinal)
                && latest.Find(ScenarioProfile.PreviousProfileId) is { } retained)
            {
                retainedPrevious = retained;
                return latest;
            }

            var previous = new ScenarioProfile
            {
                Id = ScenarioProfile.PreviousProfileId,
                Name = ScenarioProfile.PreviousProfileName,
                Switches = capture.Switches!,
                Settings = capture.Settings!,
            };
            writtenPrevious = previous;
            return latest.With(Upsert(latest.Profiles, previous), latest.ActiveProfileId, target.Id);
        });

        if (!savedPrevious.Succeeded)
        {
            return (null, ScenarioProfileSwitchResult.Fail($"保存上一档失败，未切换：{savedPrevious.Error}"));
        }

        if (missingTargetId is not null)
        {
            return (null, ScenarioProfileSwitchResult.Fail($"配置档在切换准备期间已被删除，未切换：{missingTargetId}") with { TargetMissing = true });
        }

        if (retainedPrevious is not null)
        {
            steps.Add(OperationItemResult.Skipped(StepPrevious, "按同一档案重试，保留首次切换前的上一档"));
            return (retainedPrevious, null);
        }

        steps.Add(OperationItemResult.Success(StepPrevious, "已保存切换前的配置与开关，可随时切回"));
        return (writtenPrevious, null);
    }

    /// <summary>前置阶段中止时尽力清理本次目标遗留的 PendingProfileId（系统未按档案改动，不应留下"半切换待重试"假象）。</summary>
    private void ClearPendingOnPreWriteAbort(string targetId)
    {
        try
        {
            _store.UpdateCatalog(latest => string.Equals(latest.PendingProfileId, targetId, StringComparison.Ordinal)
                ? latest.With(latest.Profiles, latest.ActiveProfileId, pendingProfileId: null)
                : latest);
        }
        catch (Exception)
        {
            // 清理未完成标记是尽力而为；原中止原因由调用方如实返回。
        }
    }

    /// <summary>
    /// 切换结局的统一构造（MAINT-09 收敛原三处逐行重复的对象初始化器）：
    /// Error 非空表示未开始系统改动的前置失败；Error 为 null 且含失败步骤表示半切换（IsPartialSwitch）。
    /// </summary>
    private static ScenarioProfileSwitchResult SwitchOutcome(
        List<OperationItemResult> steps,
        ScenarioProfile? previous,
        ScenarioProfile target,
        string? settingsBackupPath,
        string? error = null) => new()
    {
        Error = error,
        Steps = steps,
        PreviousProfile = previous,
        TargetProfileId = target.Id,
        TargetProfileName = target.Name,
        SettingsBackupPath = settingsBackupPath,
    };

    private static IReadOnlyList<GameDefinition> MergeExitTargets(
        IReadOnlyList<GameDefinition> profileGames,
        IReadOnlyList<GameDefinition> requiredGames)
    {
        var merged = profileGames.ToList();
        var seen = merged
            .Select(game => GameSettingsSemantics.ProcessKey(game.Process))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var game in requiredGames)
        {
            if (seen.Add(GameSettingsSemantics.ProcessKey(game.Process)))
            {
                merged.Add(game);
            }
        }

        return merged;
    }

    /// <summary>档案名校验（唯一实现）：非空、长度上限、不得占用内置"上一档"的保留名称。</summary>
    public static string? ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "配置档名称不得为空";
        }

        var trimmed = name.Trim();
        if (trimmed.Length > ScenarioProfile.MaxNameLength)
        {
            return $"配置档名称不得超过 {ScenarioProfile.MaxNameLength} 个字符";
        }

        if (string.Equals(trimmed, ScenarioProfile.PreviousProfileName, StringComparison.OrdinalIgnoreCase))
        {
            return $"“{ScenarioProfile.PreviousProfileName}”是内置“上一档”的保留名称，请换一个名称";
        }

        return null;
    }

    /// <summary>反作弊订阅：档案开启 → 既有 <c>Enable</c>（内容已一致时幂等零写入）；关闭 → 精确移除。</summary>
    private OperationItemResult ApplyAntiCheatSubscription(ScenarioProfile target) =>
        ApplySubscriptionToggle(
            StepAntiCheat,
            target.Switches.AntiCheatSubscription,
            "反作弊列表",
            KnownIdentifiers.WorkerCommandOptimizeAntiCheat,
            callback => _antiCheatSubscriptions.Enable(target.Settings.AntiCheat, callback),
            _antiCheatSubscriptions.Disable);

    /// <summary>游戏相关性订阅：与反作弊订阅同一份开关语义。</summary>
    private OperationItemResult ApplyGameAffinitySubscription(ScenarioProfile target) =>
        ApplySubscriptionToggle(
            StepGameAffinity,
            target.Switches.GameAffinitySubscription,
            "游戏列表",
            KnownIdentifiers.WorkerCommandOptimizeGameAffinity,
            callback => _gameAffinitySubscriptions.Enable(target.Settings.Games, callback),
            _gameAffinitySubscriptions.Disable);

    /// <summary>游戏退出还原订阅（FEAT-08，默认关）：与其余两条同一份开关语义，但开关互相独立。</summary>
    private OperationItemResult ApplyGameExitSubscription(
        ScenarioProfile target,
        IReadOnlyList<GameDefinition> games,
        bool enabled) =>
        ApplySubscriptionToggle(
            StepGameExit,
            enabled,
            "游戏列表",
            KnownIdentifiers.WorkerCommandRestorePowerPlan,
            callback => _gameExitSubscriptions.Enable(games, callback),
            _gameExitSubscriptions.Disable);

    /// <summary>游戏启动激活订阅（FEAT-13，默认关）：与其余订阅同一份开关语义，开关互相独立。</summary>
    private OperationItemResult ApplyGameLaunchSubscription(ScenarioProfile target) =>
        ApplySubscriptionToggle(
            StepGameLaunch,
            target.Switches.GameLaunchSubscription,
            "游戏列表",
            KnownIdentifiers.WorkerCommandActivatePowerPlan,
            callback => _gameLaunchSubscriptions.Enable(target.Settings.Games, callback),
            _gameLaunchSubscriptions.Disable);

    /// <summary>
    /// 四条订阅共用的开关语义（MAINT-06 收敛逐行同构的四份 Apply 实现；回调命令由调用方声明）：
    /// 关闭 → 精确移除；开启 → 既有 <c>Enable</c>（内容已一致时幂等零写入），
    /// "应禁用"结局按空目标折算为禁用条目（WMI-02），其余按成败折算。文案逐字节沿用原四份实现。
    /// </summary>
    private OperationItemResult ApplySubscriptionToggle(
        string stepId,
        bool enabled,
        string listName,
        string workerCommand,
        Func<WorkerCallbackCommand, WmiSubscriptionEnableResult> enable,
        Func<WmiOperationResult> disable)
    {
        if (!enabled)
        {
            return ToItem(stepId, "已按配置档关闭", disable());
        }

        var result = enable(Callback(workerCommand));
        return result.RequiresDisable
            ? ToEmptyTargetItem(stepId, listName, result, disable())
            : result.Succeeded
                ? OperationItemResult.Success(stepId, "已按配置档开启")
                : OperationItemResult.Failure(stepId, result.Error ?? "开启订阅失败");
    }

    /// <summary>电源计划：档案开启 → 既有创建 / 激活（已存在则幂等更新）；关闭 → 既有删除并恢复原方案。</summary>
    private OperationItemResult ApplyPowerPlan(ScenarioProfile target)
    {
        if (!target.Switches.PowerPlan)
        {
            var removed = _powerPlans.Remove();
            return removed.Succeeded
                ? OperationItemResult.Success(StepPowerPlan, removed.Message ?? "已按配置档删除游戏电源计划")
                : OperationItemResult.Failure(StepPowerPlan, removed.Error ?? "删除游戏电源计划失败");
        }

        var created = _powerPlans.CreateOrUpdate();
        return created.Succeeded
            ? OperationItemResult.Success(StepPowerPlan, created.Message ?? "已按配置档创建并激活游戏电源计划")
            : OperationItemResult.Failure(StepPowerPlan, created.Error ?? "创建游戏电源计划失败");
    }

    /// <summary>
    /// 捕获当前机器状态（只读）：机器级配置必须可作为写入依据（CFG-01），三条订阅的现网状态必须
    /// 查得清、电源方案必须枚举得出来——任何一处"查不到"都拒绝捕获（不保存猜出来的快照）。
    /// 开关的"开启"取订阅三要素结构齐全 / 方案存在，与自动优化页开关的回填口径一致。
    /// </summary>
    private CaptureResult CaptureCurrentState()
    {
        try
        {
            var loaded = _settingsStore.Load();
            if (!loaded.CanApplyToSystem)
            {
                return new CaptureResult(null, null,
                    $"games.json 不可作为系统写入依据（{loaded.Outcome.Describe()}：{loaded.FallbackReason}）");
            }

            var antiCheat = _antiCheatSubscriptions.Inspect();
            if (!antiCheat.QuerySucceeded)
            {
                return new CaptureResult(null, null, $"无法确认反作弊订阅状态：{antiCheat.Error}");
            }

            var affinity = _gameAffinitySubscriptions.Inspect();
            if (!affinity.QuerySucceeded)
            {
                return new CaptureResult(null, null, $"无法确认游戏相关性订阅状态：{affinity.Error}");
            }

            var gameExit = _gameExitSubscriptions.Inspect();
            if (!gameExit.QuerySucceeded)
            {
                return new CaptureResult(null, null, $"无法确认游戏退出还原订阅状态：{gameExit.Error}");
            }

            var gameLaunch = _gameLaunchSubscriptions.Inspect();
            if (!gameLaunch.QuerySucceeded)
            {
                return new CaptureResult(null, null, $"无法确认游戏启动激活订阅状态：{gameLaunch.Error}");
            }

            var powerPlan = _powerPlans.InspectExistence();
            if (!powerPlan.Succeeded)
            {
                return new CaptureResult(null, null, powerPlan.Error ?? "无法确认游戏电源计划是否存在");
            }

            return new CaptureResult(
                CopySettings(loaded.Settings),
                new ScenarioProfileSwitches
                {
                    AntiCheatSubscription = antiCheat.IsComplete,
                    GameAffinitySubscription = affinity.IsComplete,
                    GameExitSubscription = gameExit.IsComplete,
                    GameLaunchSubscription = gameLaunch.IsComplete,
                    PowerPlan = powerPlan.Exists,
                },
                null);
        }
        catch (Exception ex)
        {
            return new CaptureResult(null, null, ex.Message);
        }
    }

    /// <summary>
    /// 档案之间共享的是不可变条目对象，但 <see cref="OptimizerSettings"/> 的列表是可变的：
    /// 交给存储的必须是独立副本，否则后续编辑会改写档案里的快照。
    /// </summary>
    private static OptimizerSettings CopySettings(OptimizerSettings source) => new()
    {
        SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
        Games = [.. source.Games],
        AntiCheat = [.. source.AntiCheat],
    };

    private static IReadOnlyList<ScenarioProfile> Upsert(IReadOnlyList<ScenarioProfile> profiles, ScenarioProfile profile)
    {
        var list = profiles.ToList();
        var index = list.FindIndex(p => string.Equals(p.Id, profile.Id, StringComparison.Ordinal));
        if (index < 0)
        {
            list.Add(profile);
        }
        else
        {
            list[index] = profile;
        }

        return list;
    }

    private WorkerCallbackCommand Callback(string command) => WorkerCallbackCommand.Create(_worker.ExePath, command);

    private static OperationItemResult ToItem(string step, string successMessage, WmiOperationResult result) =>
        result.Succeeded
            ? OperationItemResult.Success(step, successMessage)
            : OperationItemResult.Failure(step, result.Error ?? "操作失败");

    /// <summary>
    /// 档案要求开启但目标列表为空（WMI-02 定案）：订阅不应存在，按既有口径禁用并记为**跳过**，
    /// 不创建空查询订阅、也不谎报"已开启"。
    /// </summary>
    private static OperationItemResult ToEmptyTargetItem(
        string step,
        string listName,
        WmiSubscriptionEnableResult enable,
        WmiOperationResult disable) =>
        disable.Succeeded
            ? OperationItemResult.Skipped(step, $"{listName}为空，订阅已禁用（不创建空查询订阅）")
            : OperationItemResult.Failure(step, $"{listName}为空，但禁用订阅失败：{disable.Error}");

    /// <summary>单步兜底：适配器抛异常不打断其余步骤，异常文本如实计入该步失败。</summary>
    private static OperationItemResult RunStep(string step, Func<OperationItemResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            return OperationItemResult.Failure(step, $"步骤执行异常：{ex.Message}");
        }
    }

    private static string DescribeLoad(ScenarioProfileLoadResult loaded) =>
        $"{loaded.Outcome.Describe()}{(string.IsNullOrEmpty(loaded.FallbackReason) ? string.Empty : $"：{loaded.FallbackReason}")}";

    private static string NewId() => $"p-{Guid.NewGuid():N}";

    private sealed record CaptureResult(
        OptimizerSettings? Settings,
        ScenarioProfileSwitches? Switches,
        string? Error);
}

