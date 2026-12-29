using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Profiles;

/// <summary>FEAT-45 自动场景切换的持久状态。状态只记录可重建的参与计数和恢复目标。</summary>
public sealed record GameScenarioState
{
    public string? ActiveProfileId { get; init; }
    public string? PreviousProfileId { get; init; }
    public int ActiveGameCount { get; init; }

    /// <summary>启动时确认参与本次自动场景的进程名。退出恢复使用它，避免目标场景覆盖 games.json 后丢失绑定关系。</summary>
    public IReadOnlyList<string> ParticipatingProcesses { get; init; } = [];
}

public interface IGameScenarioStateStore
{
    GameScenarioState Load();
    void Save(GameScenarioState state);
    void Clear();
}

public enum GameScenarioAutomationOutcome
{
    Switched,
    AlreadyActive,
    Restored,
    SkippedNoBoundGame,
    SkippedGameStillRunning,
    SkippedMissingProfile,
    SkippedNoPreviousState,
    Failed,
}

public sealed record GameScenarioAutomationResult(
    GameScenarioAutomationOutcome Outcome,
    string Message,
    string? ProfileId = null,
    int ActiveGameCount = 0,
    string? Error = null)
{
    public bool Succeeded => Outcome is not GameScenarioAutomationOutcome.Failed;
    public bool ChangedSystem => Outcome is GameScenarioAutomationOutcome.Switched or GameScenarioAutomationOutcome.Restored;
    public bool BlocksBasePowerPlanAction => Outcome == GameScenarioAutomationOutcome.Failed;
}

/// <summary>
/// 将游戏条目上的场景档引用接到已有 <see cref="ScenarioProfileService"/> 切换路径。
/// 进程事件只提供"有创建 / 删除发生"的事实，因此服务每次都重新枚举参与游戏并以计数收敛，
/// 不记录精确会话。状态不可读、配置不可读、档案不存在或进程枚举失败时零系统写入。
/// </summary>
public sealed class GameScenarioAutomationService
{
    private readonly IGameSettingsStore _settings;
    private readonly IScenarioProfileStore _profiles;
    private readonly IProcessController _processes;
    private readonly IScenarioProfileSwitcher _switcher;
    private readonly IGameScenarioStateStore _state;

    public GameScenarioAutomationService(
        IGameSettingsStore settings,
        IScenarioProfileStore profiles,
        IProcessController processes,
        IScenarioProfileSwitcher switcher,
        IGameScenarioStateStore state)
    {
        _settings = settings;
        _profiles = profiles;
        _processes = processes;
        _switcher = switcher;
        _state = state;
    }

    public GameScenarioAutomationResult HandleLaunch()
    {
        SettingsLoadResult loaded;
        try
        {
            loaded = _settings.Load();
        }
        catch (Exception ex)
        {
            return Fail($"读取配置失败，未执行自动场景切换：{ex.Message}");
        }

        if (!loaded.CanApplyToSystem)
        {
            return Fail($"配置不可作为场景切换依据：{loaded.DescribeUnavailable()}");
        }

        var candidates = FindRunningBoundGames(loaded.Settings.Games, out var error);
        if (error is not null)
        {
            return Fail(error);
        }

        if (candidates.Count == 0)
        {
            return new(GameScenarioAutomationOutcome.SkippedNoBoundGame, "没有正在运行且绑定场景配置档的游戏");
        }

        var profileIds = candidates
            .Select(game => game.ScenarioProfileId!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (profileIds.Count != 1)
        {
            return Fail("同时运行的游戏绑定了多个场景配置档，无法在没有精确会话跟踪的情况下安全切换");
        }

        var profileId = profileIds[0];
        var profileLoad = _profiles.Load();
        if (!profileLoad.CanApplyToSystem)
        {
            return Fail($"场景配置档不可用：{profileLoad.FallbackReason ?? "读取失败"}");
        }

        var target = profileLoad.Catalog.Find(profileId);
        if (target is null)
        {
            return new(GameScenarioAutomationOutcome.SkippedMissingProfile,
                $"未找到游戏绑定的场景配置档：{profileId}", profileId);
        }

        GameScenarioState existing;
        try
        {
            existing = _state.Load();
        }
        catch (Exception ex)
        {
            return Fail($"读取自动场景状态失败，未执行系统写入：{ex.Message}");
        }

        var participatingProcesses = GetParticipatingProcesses(candidates);
        if (!string.IsNullOrEmpty(existing.ActiveProfileId))
        {
            if (!string.Equals(existing.ActiveProfileId, profileId, StringComparison.Ordinal))
            {
                return Fail($"场景配置档 {existing.ActiveProfileId} 仍处于活动状态，拒绝切换到 {profileId}");
            }

            try
            {
                _state.Save(existing with
                {
                    ActiveGameCount = candidates.Count,
                    ParticipatingProcesses = participatingProcesses,
                });
            }
            catch (Exception ex)
            {
                return Fail($"无法更新场景参与状态，未执行系统写入：{ex.Message}");
            }

            return new(GameScenarioAutomationOutcome.AlreadyActive,
                $"场景配置档“{target.Name}”已活动，参与游戏数已更新为 {candidates.Count}", profileId, candidates.Count);
        }

        var previousProfileId = profileLoad.Catalog.ActiveProfileId;
        try
        {
            // 先落状态，确保切换成功后进程被杀不会丢失恢复目标。状态写失败时不触碰系统。
            _state.Save(new GameScenarioState
            {
                ActiveProfileId = profileId,
                PreviousProfileId = previousProfileId,
                ActiveGameCount = candidates.Count,
                ParticipatingProcesses = participatingProcesses,
            });
        }
        catch (Exception ex)
        {
            return Fail($"无法记录场景切换状态，未写入系统：{ex.Message}");
        }

        var switched = _switcher.SwitchTo(profileId, new ScenarioProfileSwitchOptions
        {
            EnsureGameExitSubscription = true,
            RequiredGameExitTargets = candidates,
        });
        if (!switched.Succeeded)
        {
            if (switched.Error is not null)
            {
                _state.Clear();
            }

            return Fail($"切换到场景配置档“{target.Name}”失败：{switched.Error ?? "存在未完成步骤"}");
        }

        return new(GameScenarioAutomationOutcome.Switched,
            $"已切换到场景配置档“{target.Name}”，参与游戏数 {candidates.Count}", profileId, candidates.Count);
    }

    public GameScenarioAutomationResult HandleExit()
    {
        GameScenarioState existing;
        try
        {
            existing = _state.Load();
        }
        catch (Exception ex)
        {
            return Fail($"读取自动场景状态失败，未恢复系统：{ex.Message}");
        }

        if (string.IsNullOrWhiteSpace(existing.ActiveProfileId))
        {
            return new(GameScenarioAutomationOutcome.SkippedNoBoundGame, "没有活动中的自动场景");
        }

        SettingsLoadResult loaded;
        try
        {
            loaded = _settings.Load();
        }
        catch (Exception ex)
        {
            return Fail($"读取配置失败，未恢复自动场景：{ex.Message}");
        }

        if (!loaded.CanApplyToSystem)
        {
            return Fail($"配置不可作为场景恢复依据：{loaded.DescribeUnavailable()}");
        }

        IReadOnlyList<string> participatingProcesses = existing.ParticipatingProcesses
            .Where(process => !string.IsNullOrWhiteSpace(process))
            .Select(RuntimeOptimizationService.StripExeSuffix)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        // 兼容没有 ParticipatingProcesses 的旧状态文件。新状态始终优先使用启动时快照，
        // 这样目标场景覆盖 games.json 后仍能正确识别并发游戏。
        if (participatingProcesses.Count == 0)
        {
            var candidates = FindRunningBoundGames(loaded.Settings.Games, out var error);
            if (error is not null)
            {
                return Fail(error);
            }

            participatingProcesses = GetParticipatingProcesses(candidates);
        }

        var runningCount = 0;
        foreach (var process in participatingProcesses)
        {
            try
            {
                if (_processes.FindByName(process).Count > 0)
                {
                    runningCount++;
                }
            }
            catch (Exception ex)
            {
                return Fail($"枚举场景参与游戏进程失败：{process}：{ex.Message}");
            }
        }

        if (runningCount > 0)
        {
            try
            {
                _state.Save(existing with
                {
                    ActiveGameCount = runningCount,
                    ParticipatingProcesses = participatingProcesses,
                });
            }
            catch (Exception ex)
            {
                return Fail($"无法更新场景参与状态，未恢复系统：{ex.Message}");
            }

            return new(GameScenarioAutomationOutcome.SkippedGameStillRunning,
                $"仍有 {runningCount} 个参与游戏进程运行，暂不恢复场景", existing.ActiveProfileId, runningCount);
        }

        if (string.IsNullOrWhiteSpace(existing.PreviousProfileId))
        {
            return new(GameScenarioAutomationOutcome.SkippedNoPreviousState,
                "缺少进入前的场景配置档记录，保持现状且未写入系统", existing.ActiveProfileId);
        }

        var restored = _switcher.SwitchTo(existing.PreviousProfileId);
        if (!restored.Succeeded)
        {
            return Fail($"恢复进入前场景失败：{restored.Error ?? "存在未完成步骤"}");
        }

        _state.Clear();
        return new(GameScenarioAutomationOutcome.Restored,
            $"已恢复进入自动场景前的配置档：{existing.PreviousProfileId}", existing.PreviousProfileId);
    }

    private static IReadOnlyList<string> GetParticipatingProcesses(IReadOnlyList<GameDefinition> candidates) =>
        candidates
            .Select(game => RuntimeOptimizationService.StripExeSuffix(game.Process))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private List<GameDefinition> FindRunningBoundGames(IReadOnlyList<GameDefinition> games, out string? error)
    {
        error = null;
        var running = new List<GameDefinition>();
        foreach (var game in games.Where(game => !string.IsNullOrWhiteSpace(game.ScenarioProfileId)))
        {
            try
            {
                if (_processes.FindByName(RuntimeOptimizationService.StripExeSuffix(game.Process)).Count > 0)
                {
                    running.Add(game);
                }
            }
            catch (Exception ex)
            {
                error = $"枚举场景参与游戏进程失败：{game.Process}：{ex.Message}";
                return [];
            }
        }

        return running;
    }

    private static GameScenarioAutomationResult Fail(string message) =>
        new(GameScenarioAutomationOutcome.Failed, message, Error: message);
}
