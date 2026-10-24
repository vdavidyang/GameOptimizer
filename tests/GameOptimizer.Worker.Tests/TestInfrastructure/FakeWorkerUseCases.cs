using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Worker.Tests.TestInfrastructure;

/// <summary>
/// <see cref="IWorkerUseCases"/> 的测试替身：结果可设定、调用可回溯，
/// 让退出码矩阵的每个分支都能被确定性注入（真实实现装配的 WMI / 注册表 / 进程操作一概不触）。
/// </summary>
internal sealed class FakeWorkerUseCases : IWorkerUseCases
{
    /// <summary>迁移命令期望的 Worker 绝对路径（替身值，不落盘）。</summary>
    public const string DefaultWorkerPath = @"C:\GameOptimizer\Worker\GameOptimizer.Worker.exe";

    private readonly List<string> _calls = [];

    /// <summary>含一条游戏与一条反作弊项的配置，用于断言回调命令各自取用正确的列表。</summary>
    public static OptimizerSettings SampleSettings { get; } = new()
    {
        Games = [new GameDefinition { Name = "测试游戏", Process = "testgame.exe" }],
        AntiCheat = [new AntiCheatDefinition { Name = "测试反作弊", Process = "testac.exe" }],
    };

    public string? WorkerPath { get; init; } = DefaultWorkerPath;
    public SettingsLoadResult SettingsResult { get; init; } = new() { Settings = SampleSettings };
    public RuntimeOptimizationResult AntiCheatResult { get; init; } = OptimizationCompleted();
    public RuntimeOptimizationResult GameAffinityResult { get; init; } = OptimizationCompleted();
    public WmiMigrationResult MigrateResult { get; init; } = MigrationSucceeded();
    public UninstallResult UninstallResult { get; init; } = UninstallSucceeded();
    public DiagnosticsReport SelfCheckResult { get; init; } = HealthySelfCheck();

    /// <summary>按调用顺序记录进入过的接缝方法。</summary>
    public IReadOnlyList<string> Calls => _calls;

    public IReadOnlyList<AntiCheatDefinition>? ReceivedAntiCheatTargets { get; private set; }
    public IReadOnlyList<GameDefinition>? ReceivedGames { get; private set; }
    public string? ReceivedMigrateWorkerPath { get; private set; }

    /// <summary>selfcheck 的健康报告现场（分节可注入失败以锁定日志留痕）。</summary>
    public static DiagnosticsReport HealthySelfCheck(
        DiagnosticsSection<SystemCapabilities>? system = null,
        WmiSubscriptionState? antiCheatWmi = null,
        DiagnosticsSection<IReadOnlyList<string>>? ifeoBackups = null,
        DataDirectoryAclStatus? acl = null) => new()
    {
        Version = "1.0.0",
        GeneratedAt = DateTimeOffset.Now,
        UserName = "tester",
        IsElevated = true,
        DataDirectory = @"C:\ProgramData\GameOptimizer",
        System = system ?? DiagnosticsSection<SystemCapabilities>.Ok(new SystemCapabilities(8)),
        AntiCheatWmi = antiCheatWmi ?? new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
            ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        },
        GameAffinityWmi = new WmiSubscriptionState
        {
            FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
            ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
            FilterExists = true,
            ConsumerExists = true,
            BindingExists = true,
        },
        PowerPlan = new PowerPlanStatus { Exists = true, Guid = KnownIdentifiers.GamePowerPlanGuid, IsActive = true },
        IfeoBackups = ifeoBackups ?? DiagnosticsSection<IReadOnlyList<string>>.Ok(["testgame.exe"]),
        Worker = DiagnosticsSection<WorkerDiagnostics>.Ok(new WorkerDiagnostics(DefaultWorkerPath, Exists: true)),
        DataDirectoryAcl = acl ?? new DataDirectoryAclStatus
        {
            DirectoryExists = true,
            InheritanceDisabled = true,
            SystemFullControl = true,
            AdministratorsFullControl = true,
            UsersReadOnly = true,
        },
        Settings = DiagnosticsSection<SettingsDiagnostics>.Ok(
            new SettingsDiagnostics(SettingsSource.File, null, [], 1, 1)),
    };

    public static RuntimeOptimizationResult OptimizationCompleted(params ProcessOptimizationResult[] items) =>
        new(EnvironmentSupported: true, UnsupportedReason: null, items);

    /// <summary>结构性拒绝：环境不支持且不触碰任何进程（反作弊分支由超过 64 逻辑核心触发）。</summary>
    public static RuntimeOptimizationResult StructurallyRefused(string reason = "当前逻辑核心数为 128（超过 64 核心需要处理器组支持，暂未支持）。") =>
        new(EnvironmentSupported: false, UnsupportedReason: reason, []);

    public static ProcessOptimizationResult Item(string target, OperationStatus status, string message = "test item") =>
        new(target, 1234, status, message);

    public static WmiMigrationResult MigrationSucceeded() =>
        new(true, null, [new WmiMigrationItemResult("反作弊自动优化", WmiMigrationOutcome.Migrated)], [], 0);

    public static WmiMigrationResult MigrationFailed() =>
        new(
            false,
            "终验失败：仍有消费者引用旧脚本",
            [new WmiMigrationItemResult("反作弊自动优化", WmiMigrationOutcome.Failed, "创建筛选器失败")],
            ["设置加载回退内置默认"],
            1);

    public static UninstallResult UninstallSucceeded() =>
        new(true, [new UninstallStepResult("移除反作弊自动优化 WMI 订阅", true)]);

    public static UninstallResult UninstallFailed() =>
        new(false, [new UninstallStepResult("删除游戏电源计划并恢复原活动方案", false, "powercfg 失败（退出码 1）")]);

    public SettingsLoadResult LoadSettings()
    {
        _calls.Add(nameof(LoadSettings));
        return SettingsResult;
    }

    public RuntimeOptimizationResult OptimizeAntiCheat(IReadOnlyList<AntiCheatDefinition> targets)
    {
        _calls.Add(nameof(OptimizeAntiCheat));
        ReceivedAntiCheatTargets = targets;
        return AntiCheatResult;
    }

    public RuntimeOptimizationResult OptimizeGameAffinity(IReadOnlyList<GameDefinition> games)
    {
        _calls.Add(nameof(OptimizeGameAffinity));
        ReceivedGames = games;
        return GameAffinityResult;
    }

    public WmiMigrationResult MigrateWmi(string workerPath)
    {
        _calls.Add(nameof(MigrateWmi));
        ReceivedMigrateWorkerPath = workerPath;
        return MigrateResult;
    }

    public UninstallResult Uninstall()
    {
        _calls.Add(nameof(Uninstall));
        return UninstallResult;
    }

    public DiagnosticsReport SelfCheck()
    {
        _calls.Add(nameof(SelfCheck));
        return SelfCheckResult;
    }
}
