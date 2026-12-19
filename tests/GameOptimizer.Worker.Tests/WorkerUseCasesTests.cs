using GameOptimizer.Core.Broker;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Worker.Tests;

/// <summary>
/// <see cref="WorkerUseCases"/> 即时优化装配冒烟（FEAT-15）：锁定"策略端口 + 拓扑探针"接进
/// <see cref="RuntimeOptimizationService"/> / <see cref="GameAffinityService"/> 的真实装配不因缺省
/// 参数而断裂。空目标列表的端到端只触发两次只读系统查询（策略偏好注册表读取、逻辑处理器数），
/// 不触碰任何进程与系统写入；断言不依赖机器事实（核心数 / 是否混合架构），在任意 Windows 机器确定性通过。
/// </summary>
public sealed class WorkerUseCasesTests
{
    // MAINT-19：本类共享的数据目录按进程唯一（固定名会被并行测试类 / 多次运行复用，
    // 理论上的残留 games.json 会改变 Missing / Transient 断言；目录本身不被写入）。
    private static readonly string DataDirectory =
        Path.Combine(Path.GetTempPath(), "GameOptimizerWorkerUseCaseTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void WorkerComposition_UsesOneFactoryForUseCaseAssembly()
    {
        var policy = new FixedAffinityPolicy();
        var hardware = new FixedHardwareInspector();
        var scheduling = new FixedSchedulingPolicy(ProcessSchedulingPolicy.Default);
        var composition = new WorkerComposition(
            new ProgramDataLocations(DataDirectory),
            policy,
            hardware,
            scheduling);

        var useCases = composition.CreateUseCases();

        Assert.IsType<WorkerUseCases>(useCases);
        Assert.Same(policy, composition.CreateAffinityPolicy());
        Assert.Same(hardware, composition.CreateHardwareInspector());
        Assert.Same(scheduling, composition.CreateSchedulingPolicy());
    }

    [Fact]
    public void WorkerComposition_ProvidesAllCommandFactories()
    {
        var composition = new WorkerComposition(new ProgramDataLocations(DataDirectory));

        Assert.NotNull(composition.CreateSettingsStore());
        Assert.NotNull(composition.CreateRuntimeOptimizationService());
        Assert.NotNull(composition.CreateGameAffinityService());
        Assert.NotNull(composition.CreateProcessSchedulingHintService());
        Assert.NotNull(composition.CreateGameExitPowerPlanService());
        Assert.NotNull(composition.CreateGameLaunchPowerPlanService());
        Assert.NotNull(composition.CreateWmiMigrator());
        Assert.NotNull(composition.CreateUninstallCleanupService());
        Assert.NotNull(composition.CreateDiagnosticsService());
        Assert.NotNull(composition.CreateStateSnapshotService());
        Assert.NotNull(composition.CreateGamePriorityService());
    }

    [Fact]
    public void OptimizeAntiCheat_EmptyTargets_WiredAssemblyCompletesWithoutTouches()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(DataDirectory));

        var result = useCases.OptimizeAntiCheat([]);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.AppliedCount);
    }

    [Fact]
    public void OptimizeGameAffinity_EmptyTargets_WiredAssemblyCompletesWithoutTouches()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(DataDirectory));

        var result = useCases.OptimizeGameAffinity([]);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.AppliedCount);
    }

    /// <summary>FEAT-31：策略默认关 / 子开关未覆盖时调度提示零附加（装配 smoke 不触真实控制器）。</summary>
    [Fact]
    public void OptimizeCallbacks_PolicyOff_AppendsNoSchedulingHints()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(DataDirectory),
            schedulingPolicy: new FixedSchedulingPolicy(new ProcessSchedulingPolicy(false, true)));

        var antiCheat = useCases.OptimizeAntiCheat([]);
        var game = useCases.OptimizeGameAffinity([]);
        Assert.Empty(antiCheat.SchedulingHints);
        Assert.Empty(game.SchedulingHints);
        Assert.Equal(OptimizationReason.PolicyOff, antiCheat.SchedulingPolicyReason);
        Assert.Equal(OptimizationReason.PolicyOff, game.SchedulingPolicyReason);
    }

    /// <summary>FEAT-31：策略开启 + 空目标（无成功优化条目）同样零附加 —— 真实控制器从不被构造。</summary>
    [Fact]
    public void OptimizeCallbacks_PolicyOnWithoutOptimizedProcesses_AppendsNoSchedulingHints()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(DataDirectory),
            schedulingPolicy: new FixedSchedulingPolicy(new ProcessSchedulingPolicy(true, true)));

        Assert.Empty(useCases.OptimizeAntiCheat([]).SchedulingHints);
        Assert.Empty(useCases.OptimizeGameAffinity([]).SchedulingHints);
    }

    /// <summary>FEAT-32 装配冒烟补线：WorkerPath（selfcheck 的 Worker 安装事实源）返回当前进程路径。</summary>
    [Fact]
    public void WorkerPath_ReturnsTheRunningProcessPath()
    {
        var useCases = new WorkerUseCases(
            new ProgramDataLocations(DataDirectory));

        Assert.Equal(Environment.ProcessPath, useCases.WorkerPath);
    }

    /// <summary>
    /// FEAT-32 装配冒烟补线：CFG-01 门入口——games.json 缺失折算为 Missing（内置清单即机器基线，
    /// CanApplyToSystem 为真），在测试机零真实系统面（不触注册表 / WMI）。
    /// </summary>
    [Fact]
    public void LoadSettings_MissingGamesFile_FoldsToMissingBaseline()
    {
        var directory = Path.Combine(DataDirectory, Guid.NewGuid().ToString("N"));
        // Program.Main supplies the data directory before loading configuration.
        Directory.CreateDirectory(directory);
        try
        {
            var result = new WorkerUseCases(new ProgramDataLocations(directory)).LoadSettings();
            Assert.Equal(SettingsLoadOutcome.Missing, result.Outcome);
            Assert.True(result.CanApplyToSystem);
        }
        finally
        {
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void LoadSettings_UnavailableDataDirectory_DoesNotAuthorizeDefaultWrites()
    {
        var directory = Path.Combine(DataDirectory, Guid.NewGuid().ToString("N"));
        var result = new WorkerUseCases(new ProgramDataLocations(directory)).LoadSettings();
        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.False(result.CanApplyToSystem);
    }

    [Fact]
    public void ApplyBrokerIfeoPriority_InvalidRequest_IsRejectedBeforeWriting()
    {
        var useCases = new WorkerUseCases(new ProgramDataLocations(DataDirectory));
        var request = new BrokerRequest(
            BrokerProtocol.CurrentVersion,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            BrokerProtocol.ApplyIfeoPriorityCommand,
            "../protected.exe",
            GameOptimizer.Core.Domain.CpuPriority.High,
            GameOptimizer.Core.Domain.IoPriority.High);

        var result = useCases.ApplyBrokerIfeoPriority(request);

        Assert.Equal(BrokerOutcomeCode.InvalidRequest, result.OutcomeCode);
        Assert.Contains("forbidden", result.Detail);
    }

    [Fact]
    public void ApplyBrokerIfeoPriority_ReplayedRequestIsRejectedWithoutRepeatingTheUseCase()
    {
        var directory = Path.Combine(DataDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var useCases = new WorkerUseCases(new ProgramDataLocations(directory));
            var request = new BrokerRequest(
                BrokerProtocol.CurrentVersion,
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                BrokerProtocol.ApplyIfeoPriorityCommand,
                "csrss.exe",
                GameOptimizer.Core.Domain.CpuPriority.High,
                GameOptimizer.Core.Domain.IoPriority.High);

            var first = useCases.ApplyBrokerIfeoPriority(request);
            var replay = useCases.ApplyBrokerIfeoPriority(request);

            Assert.Equal(BrokerOutcomeCode.Failed, first.OutcomeCode);
            Assert.Equal(BrokerOutcomeCode.ReplayRejected, replay.OutcomeCode);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>固定偏好假件（Worker 装配 smoke 用：GetPolicy 返回注入值，Save 不被调用）。</summary>
    private sealed class FixedSchedulingPolicy(ProcessSchedulingPolicy policy) : IProcessSchedulingPolicyPreferences
    {
        public ProcessSchedulingPolicy GetPolicy() => policy;

        public void SavePolicy(ProcessSchedulingPolicy value) => throw new NotSupportedException();
    }

    private sealed class FixedAffinityPolicy : IAffinityPolicyPreferences
    {
        public AffinityPolicy GetPolicy() => AffinityPolicy.Standard;

        public void SavePolicy(AffinityPolicy value) => throw new NotSupportedException();
    }

    private sealed class FixedHardwareInspector : ISystemHardwareInspector
    {
        public PowerSupplyStatus GetPowerSupply() => new() { Error = "test" };

        public ProcessorTopology GetProcessorTopology() => new() { Error = "test" };
    }
}
