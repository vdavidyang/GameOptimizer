using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Profiles;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// <see cref="WorkerUseCases.RestorePowerPlanOnGameExit"/> 的场景退出与基础电源方案还原顺序：
/// 场景退出失败不得跳过基础电源还原，结局与警告如实聚合；场景仍在运行游戏或已自行恢复时仍按各自结局短路。
/// 全部用例只用临时数据目录与受控文件锁 / 当前测试进程枚举，不触碰真实 WMI 写入、注册表或 powercfg。
/// </summary>
public sealed class WorkerScenarioExitRestoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "GameOptimizerWorkerScenarioExitTests",
        Guid.NewGuid().ToString("N"));

    public WorkerScenarioExitRestoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private ProgramDataLocations Locations => new(_directory);

    private WorkerUseCases CreateUseCases() => new(Locations);

    [Fact]
    public void ScenarioFailure_DoesNotSkipBasePowerRestore_AndAggregatesBothOutcomes()
    {
        var statePath = Locations.ScenarioStatePath;
        new JsonGameScenarioStateStore(statePath).Save(new GameScenarioState { ActiveProfileId = "p-game" });

        // 独占持有 scenario-state.json：HandleExit 在读取状态阶段即失败（零系统写入，不触 WMI / powercfg）。
        using (new FileStream(statePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = CreateUseCases().RestorePowerPlanOnGameExit([]);

            Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
            Assert.False(result.Succeeded);
            Assert.Equal(OptimizationReason.WriteFailed, result.FailureReason);
            Assert.NotNull(result.Scenario);
            Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Scenario.Outcome);
            // 基础服务已被实际调用（空游戏列表按 SkippedNoConfiguredGames 如实返回），其结果并入消息与警告。
            Assert.Contains("基础电源方案还原已执行", result.Message);
            Assert.Contains("配置里没有游戏", result.Message);
            Assert.NotEmpty(result.WarningList);
            Assert.Contains(result.WarningList, w => w.Contains("自动场景恢复失败", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ScenarioFailure_BasePowerRestoreStillEvaluatesParticipatingProcessesWithoutWriting()
    {
        var statePath = Locations.ScenarioStatePath;
        new JsonGameScenarioStateStore(statePath).Save(new GameScenarioState { ActiveProfileId = "p-game" });
        var runningGame = new GameDefinition
        {
            Name = "当前测试进程",
            Process = System.Diagnostics.Process.GetCurrentProcess().ProcessName,
        };

        using (new FileStream(statePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var result = CreateUseCases().RestorePowerPlanOnGameExit([runningGame]);

            Assert.Equal(GameExitPowerPlanOutcome.Failed, result.Outcome);
            Assert.False(result.Succeeded);
            Assert.Contains("游戏进程仍在运行", result.Message);
            Assert.Equal(GameScenarioAutomationOutcome.Failed, result.Scenario!.Outcome);
        }
    }

    [Fact]
    public void NoActiveScenario_RunsBaseRestoreAndAttachesScenarioOutcome()
    {
        var result = CreateUseCases().RestorePowerPlanOnGameExit([]);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedNoConfiguredGames, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Scenario);
        Assert.Equal(GameScenarioAutomationOutcome.SkippedNoBoundGame, result.Scenario.Outcome);
    }

    [Fact]
    public void ScenarioGameStillRunning_SkipsBothScenarioAndBaseRestore()
    {
        var currentProcessName = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
        var games = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "运行中", Process = currentProcessName + ".exe" }],
            AntiCheat = [],
        };
        Assert.True(new JsonGameSettingsStore(Locations.GamesJsonPath).Save(games).Succeeded);
        new JsonGameScenarioStateStore(Locations.ScenarioStatePath).Save(new GameScenarioState
        {
            ActiveProfileId = "p-game",
            ActiveGameCount = 1,
            ParticipatingProcesses = [currentProcessName],
        });

        var result = CreateUseCases().RestorePowerPlanOnGameExit(games.Games);

        Assert.Equal(GameExitPowerPlanOutcome.SkippedGameStillRunning, result.Outcome);
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Scenario);
        Assert.Equal(GameScenarioAutomationOutcome.SkippedGameStillRunning, result.Scenario.Outcome);
        Assert.False(result.ChangedSystem);
    }
}
