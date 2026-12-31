using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class GameScenarioAutomationTests
{
    [Fact]
    public void Launch_SavesParticipatingProcesses_AndSwitchesOnce()
    {
        var settings = new FakeSettingsStore(SettingsWith(
            Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        profiles.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-daily",
            Profiles = [Profile("p-game")],
        };
        var processes = new FakeProcessController().Running("game", 101);
        var state = new FakeStateStore();
        var switcher = new FakeSwitcher();
        var service = Create(settings, profiles, processes, state, switcher);

        var result = service.HandleLaunch();

        Assert.Equal(GameScenarioAutomationOutcome.Switched, result.Outcome);
        Assert.Equal(1, switcher.Calls);
        Assert.Equal(["game"], state.Value.ParticipatingProcesses);
        Assert.Equal(1, state.Value.ActiveGameCount);
    }

    [Fact]
    public void RepeatedLaunch_UpdatesProcessSnapshot_AndExitUsesItAfterProfileReplacedSettings()
    {
        var settings = new FakeSettingsStore(SettingsWith(
            Game("游戏一", "game-one.exe", "p-game"),
            Game("游戏二", "game-two.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        profiles.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-daily",
            Profiles = [Profile("p-game")],
        };
        var processes = new FakeProcessController()
            .Running("game-one", 101)
            .Running("game-two", 202);
        var state = new FakeStateStore();
        var switcher = new FakeSwitcher();
        var service = Create(settings, profiles, processes, state, switcher);

        Assert.Equal(GameScenarioAutomationOutcome.Switched, service.HandleLaunch().Outcome);
        processes.Stop("game-two");

        var repeated = service.HandleLaunch();
        Assert.Equal(GameScenarioAutomationOutcome.AlreadyActive, repeated.Outcome);
        Assert.Equal(1, repeated.ActiveGameCount);
        Assert.Equal(["game-one"], state.Value.ParticipatingProcesses);
        Assert.Equal(1, switcher.Calls);

        settings.Settings = new OptimizerSettings();

        var firstExit = service.HandleExit();
        Assert.Equal(GameScenarioAutomationOutcome.SkippedGameStillRunning, firstExit.Outcome);
        Assert.Equal(1, firstExit.ActiveGameCount);
        Assert.Equal(1, switcher.Calls);

        processes.Stop("game-one");
        var finalExit = service.HandleExit();
        Assert.Equal(GameScenarioAutomationOutcome.Restored, finalExit.Outcome);
        Assert.Equal(2, switcher.Calls);
        Assert.Null(state.Value.ActiveProfileId);
    }

    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt)]
    [InlineData(SettingsLoadOutcome.Transient)]
    public void Exit_UnreadableConfiguration_DoesNotSwitch(SettingsLoadOutcome outcome)
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")))
        {
            Outcome = outcome,
        };
        var profiles = new FakeProfileStore(Profile("p-game"));
        var processes = new FakeProcessController();
        var state = new FakeStateStore
        {
            Value = new GameScenarioState
            {
                ActiveProfileId = "p-game",
                PreviousProfileId = "p-daily",
                ParticipatingProcesses = ["game"],
            },
        };
        var switcher = new FakeSwitcher();
        var result = Create(settings, profiles, processes, state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.Equal(0, switcher.Calls);
        Assert.Equal(0, processes.FindCalls);
    }

    [Fact]
    public void Launch_MissingProfile_DoesNotWriteStateOrSwitch()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "missing")));
        var profiles = new FakeProfileStore();
        var processes = new FakeProcessController().Running("game", 101);
        var state = new FakeStateStore();
        var switcher = new FakeSwitcher();

        var result = Create(settings, profiles, processes, state, switcher).HandleLaunch();

        Assert.Equal(GameScenarioAutomationOutcome.SkippedMissingProfile, result.Outcome);
        Assert.Equal(0, state.SaveCalls);
        Assert.Equal(0, switcher.Calls);
    }

    [Fact]
    public void Launch_StateSaveFailure_DoesNotSwitch()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var processes = new FakeProcessController().Running("game", 101);
        var state = new FakeStateStore { SaveError = new IOException("状态目录不可写") };
        var switcher = new FakeSwitcher();

        var result = Create(settings, profiles, processes, state, switcher).HandleLaunch();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.Equal(0, switcher.Calls);
    }

    [Fact]
    public void Launch_SwitchFailure_ClearsPendingState()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var processes = new FakeProcessController().Running("game", 101);
        var state = new FakeStateStore();
        var switcher = new FakeSwitcher { Result = ScenarioProfileSwitchResult.Fail("WMI 订阅失败") };

        var result = Create(settings, profiles, processes, state, switcher).HandleLaunch();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.Equal(1, state.ClearCalls);
        Assert.Null(state.Value.ActiveProfileId);
    }

    [Fact]
    public void Launch_PartialSwitch_RetainsStateForRecovery()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        profiles.Catalog = new ScenarioProfileCatalog
        {
            ActiveProfileId = "p-daily",
            Profiles = [Profile("p-game")],
        };
        var processes = new FakeProcessController().Running("game", 101);
        var state = new FakeStateStore();
        var switcher = new FakeSwitcher
        {
            Result = new ScenarioProfileSwitchResult
            {
                Steps = [OperationItemResult.Failure("订阅", "注入失败")],
            },
        };

        var result = Create(settings, profiles, processes, state, switcher).HandleLaunch();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.Equal(0, state.ClearCalls);
        Assert.Equal("p-game", state.Value.ActiveProfileId);
        Assert.Equal("p-daily", state.Value.PreviousProfileId);
        Assert.True(switcher.LastOptions!.EnsureGameExitSubscription);
        Assert.Equal(["game.exe"], switcher.LastOptions.RequiredGameExitTargets.Select(game => game.Process));
    }

    [Fact]
    public void Exit_RestoresBuiltinPreviousSlot_EvenWhenStatePreviousProfileIdIsNull()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var processes = new FakeProcessController();
        var state = new FakeStateStore
        {
            Value = new GameScenarioState
            {
                ActiveProfileId = "p-game",
                PreviousProfileId = null,
                ActiveGameCount = 1,
                ParticipatingProcesses = ["game"],
            },
        };
        var switcher = new FakeSwitcher();

        var result = Create(settings, profiles, processes, state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.Restored, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Equal(ScenarioProfile.PreviousProfileId, switcher.LastProfileId);
        Assert.Equal(1, switcher.Calls);
        Assert.Equal(1, state.ClearCalls);
        Assert.Null(state.Value.ActiveProfileId);
    }

    [Fact]
    public void Exit_RestoresBuiltinPreviousSlot_NotStaleNamedPreviousProfile()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore
        {
            Value = new GameScenarioState
            {
                ActiveProfileId = "p-game",
                PreviousProfileId = "p-daily",
                ParticipatingProcesses = ["game"],
            },
        };
        var switcher = new FakeSwitcher();

        var result = Create(settings, profiles, new FakeProcessController(), state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.Restored, result.Outcome);
        Assert.Equal(ScenarioProfile.PreviousProfileId, switcher.LastProfileId);
        Assert.NotEqual("p-daily", switcher.LastProfileId);
        Assert.Null(state.Value.ActiveProfileId);
    }

    [Fact]
    public void Exit_PreviousSlotMissing_ClearsStaleStateAndReturnsSkippedNoPreviousState()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore
        {
            Value = new GameScenarioState { ActiveProfileId = "p-game", ParticipatingProcesses = ["game"] },
        };
        var switcher = new FakeSwitcher
        {
            Result = ScenarioProfileSwitchResult.Fail("未找到配置档：previous") with { TargetMissing = true },
        };

        var result = Create(settings, profiles, new FakeProcessController(), state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.SkippedNoPreviousState, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.Null(result.Error);
        Assert.Equal(1, state.ClearCalls);
        Assert.Null(state.Value.ActiveProfileId);
    }

    [Fact]
    public void Exit_RestoredButStateClearFails_ReturnsDegradedWarningWithoutThrowing()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore
        {
            Value = new GameScenarioState { ActiveProfileId = "p-game", ParticipatingProcesses = ["game"] },
            ClearError = new IOException("状态文件被外部句柄占用"),
        };
        var switcher = new FakeSwitcher();

        var result = Create(settings, profiles, new FakeProcessController(), state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.Restored, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.True(result.ChangedSystem);
        Assert.False(result.BlocksBasePowerPlanAction);
        Assert.Null(result.Error);
        Assert.Single(result.Warnings);
        Assert.Contains("清理自动场景状态文件失败", result.Message);
        Assert.Contains("状态文件被外部句柄占用", result.Message);
    }

    [Fact]
    public void Exit_PreviousSlotMissingAndClearFails_ReturnsFailureWithoutThrowing()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore
        {
            Value = new GameScenarioState { ActiveProfileId = "p-game", ParticipatingProcesses = ["game"] },
            ClearError = new IOException("删除被拒绝"),
        };
        var switcher = new FakeSwitcher
        {
            Result = ScenarioProfileSwitchResult.Fail("未找到配置档：previous") with { TargetMissing = true },
        };

        var result = Create(settings, profiles, new FakeProcessController(), state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.False(result.Succeeded);
        Assert.Contains("删除被拒绝", result.Message);
    }

    [Fact]
    public void Exit_PartialRestoreFailure_RetainsStateForNextExitRetry()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore
        {
            Value = new GameScenarioState { ActiveProfileId = "p-game", ParticipatingProcesses = ["game"] },
        };
        var switcher = new FakeSwitcher
        {
            Result = new ScenarioProfileSwitchResult { Steps = [OperationItemResult.Failure("订阅", "失败")] },
        };

        var result = Create(settings, profiles, new FakeProcessController(), state, switcher).HandleExit();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.Equal(0, state.ClearCalls);
        Assert.Equal("p-game", state.Value.ActiveProfileId);
    }

    [Fact]
    public void Launch_PreWriteFailureAndStateClearThrows_StillReturnsStructuredFailure()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore { ClearError = new IOException("状态文件锁定") };
        var switcher = new FakeSwitcher { Result = ScenarioProfileSwitchResult.Fail("备份失败") };

        var result = Create(settings, profiles, new FakeProcessController().Running("game", 1), state, switcher).HandleLaunch();

        Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Outcome);
        Assert.Contains("备份失败", result.Message);
        Assert.Contains("状态文件锁定", result.Message);
        Assert.Single(result.Warnings);
    }

    [Fact]
    public void SwitcherThrows_LaunchAndExitReturnStructuredFailureWithoutThrowing()
    {
        var settings = new FakeSettingsStore(SettingsWith(Game("游戏", "game.exe", "p-game")));
        var profiles = new FakeProfileStore(Profile("p-game"));
        var state = new FakeStateStore();
        var switcher = new FakeSwitcher { ThrowError = new InvalidOperationException("WMI 管道崩溃") };
        var processes = new FakeProcessController().Running("game", 1);
        var service = Create(settings, profiles, processes, state, switcher);

        var launch = service.HandleLaunch();
        Assert.Equal(GameScenarioAutomationOutcome.Failed, launch.Outcome);
        Assert.Contains("WMI 管道崩溃", launch.Message);
        Assert.Equal("p-game", state.Value.ActiveProfileId);

        processes.Stop("game");
        var exit = service.HandleExit();
        Assert.Equal(GameScenarioAutomationOutcome.Failed, exit.Outcome);
        Assert.Contains("WMI 管道崩溃", exit.Message);
        Assert.Equal(0, state.ClearCalls);
    }

    private static GameScenarioAutomationService Create(
        FakeSettingsStore settings,
        FakeProfileStore profiles,
        FakeProcessController processes,
        FakeStateStore state,
        FakeSwitcher switcher) =>
        new(settings, profiles, processes, switcher, state);

    private static OptimizerSettings SettingsWith(params GameDefinition[] games) => new() { Games = [.. games] };

    private static GameDefinition Game(string name, string process, string profileId) => new()
    {
        Name = name,
        Process = process,
        Cpu = CpuPriority.High,
        Io = IoPriority.High,
        ScenarioProfileId = profileId,
    };

    private static ScenarioProfile Profile(string id) => new()
    {
        Id = id,
        Name = id,
        Settings = new OptimizerSettings(),
    };

    private sealed class FakeSettingsStore(OptimizerSettings settings) : IGameSettingsStore
    {
        public OptimizerSettings Settings { get; set; } = settings;
        public SettingsLoadOutcome Outcome { get; set; } = SettingsLoadOutcome.Ok;

        public SettingsLoadResult Load() => new()
        {
            Settings = Settings,
            Outcome = Outcome,
            FallbackReason = Outcome == SettingsLoadOutcome.Ok ? null : "注入的读取失败",
        };

        public SettingsSaveResult Save(OptimizerSettings value) => SettingsSaveResult.Ok;

        public SettingsSaveResult Save(OptimizerSettings value, SettingsWriteOptions options) => SettingsSaveResult.Ok;
    }

    private sealed class FakeProfileStore(params ScenarioProfile[] profiles) : IScenarioProfileStore
    {
        public ScenarioProfileCatalog Catalog { get; set; } = new() { Profiles = [.. profiles] };

        public ScenarioProfileLoadResult Load() => new() { Catalog = Catalog };

        public ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog) => ScenarioProfileSaveResult.Ok;
    }

    private sealed class FakeProcessController : IProcessController
    {
        private readonly Dictionary<string, List<RunningProcess>> _running = new(StringComparer.OrdinalIgnoreCase);
        public int FindCalls { get; private set; }

        public FakeProcessController Running(string name, int processId)
        {
            _running[name] = [new RunningProcess(processId, name)];
            return this;
        }

        public void Stop(string name) => _running.Remove(name);

        public IReadOnlyList<RunningProcess> FindByName(string processName)
        {
            FindCalls++;
            return _running.TryGetValue(processName, out var processes) ? processes : [];
        }

        public void SetPriority(int processId, ProcessPriorityClass priority) => throw new NotSupportedException();
        public long GetAffinityMask(int processId) => throw new NotSupportedException();
        public void SetAffinityMask(int processId, long mask) => throw new NotSupportedException();
    }

    private sealed class FakeStateStore : IGameScenarioStateStore
    {
        public GameScenarioState Value { get; set; } = new();
        public int SaveCalls { get; private set; }
        public int ClearCalls { get; private set; }
        public Exception? SaveError { get; set; }
        public Exception? ClearError { get; set; }

        public GameScenarioState Load() => Value;

        public void Save(GameScenarioState state)
        {
            SaveCalls++;
            if (SaveError is not null)
            {
                throw SaveError;
            }

            Value = state;
        }

        public void Clear()
        {
            ClearCalls++;
            if (ClearError is not null)
            {
                throw ClearError;
            }

            Value = new();
        }
    }

    private sealed class FakeSwitcher : IScenarioProfileSwitcher
    {
        public int Calls { get; private set; }
        public string? LastProfileId { get; private set; }
        public ScenarioProfileSwitchOptions? LastOptions { get; private set; }
        public ScenarioProfileSwitchResult Result { get; set; } = new() { };
        public Exception? ThrowError { get; set; }

        public ScenarioProfileSwitchResult SwitchTo(string profileId)
        {
            Calls++;
            LastProfileId = profileId;
            if (ThrowError is not null)
            {
                throw ThrowError;
            }

            return Result;
        }

        public ScenarioProfileSwitchResult SwitchTo(string profileId, ScenarioProfileSwitchOptions options)
        {
            LastOptions = options;
            return SwitchTo(profileId);
        }
    }
}
