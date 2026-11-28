using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 基线快照闸（FEAT-14）：首次系统写入前自动创建基线快照、已存在不重复、失败不阻断原操作；
/// 闸接线到订阅启用 / IFEO 写入 / 电源计划创建 / 一键全开后结局随既有结构化结果携带，
/// 恢复类路径（RemoveAll / 订阅禁用）与零写入路径（空列表 / 同名冲突）不触发。
/// 全部经内存替身与一次性临时目录驱动，不触碰真实系统。
/// </summary>
public sealed class BaselineSnapshotGuardTests : IDisposable
{
    private static readonly WorkerCallbackCommand AntiCheatCallback =
        WorkerCallbackCommand.Create(@"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe", KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

    private static readonly WorkerCallbackCommand GameAffinityCallback =
        WorkerCallbackCommand.Create(@"C:\Program Files\GameOptimizer\Worker\GameOptimizer.Worker.exe", KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    private readonly string _directory;
    private readonly StateSnapshotFileStore _files;

    public BaselineSnapshotGuardTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "GameOptimizerBaselineGuardTests", Guid.NewGuid().ToString("N"));
        _files = new StateSnapshotFileStore(Path.Combine(_directory, StateSnapshotFileStore.DefaultDirectoryName));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // 临时目录清理失败不影响用例结论。
        }
    }

    private BaselineSnapshotGuard CreateGuard(
        FakeWmi? wmi = null,
        FakeIfeo? ifeo = null,
        FakePowerAdapter? power = null) =>
        new(new StateSnapshotCapture(SettingsStore(), ifeo ?? new FakeIfeo(), wmi ?? new FakeWmi(), power ?? new FakePowerAdapter()), _files);

    private static FakeSettingsStore SettingsStore() => new();

    private string[] BaselineFiles() =>
        Directory.Exists(_files.DirectoryPath)
            ? Directory.GetFiles(_files.DirectoryPath, "state-baseline-*.json")
            : [];

    // ---- 闸自身语义 ----

    [Theory]
    [InlineData(false, "repair")]
    [InlineData(true, "repair")]
    [InlineData(false, "single")]
    [InlineData(true, "single")]
    [InlineData(false, "all")]
    [InlineData(true, "all")]
    [InlineData(false, "custom")]
    [InlineData(true, "custom")]
    public void IfeoEntries_EnsureBaselineBeforeWriting_AndReportFailure(bool failCapture, string entry)
    {
        if (failCapture)
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(_files.DirectoryPath, "blocked");
        }

        var writes = 0;
        var ifeo = new FakeIfeo
        {
            OnWrite = () =>
            {
                writes++;
                Assert.Equal(!failCapture, BaselineFiles().Length == 1);
            },
        };
        var guard = CreateGuard(ifeo: ifeo);
        var normal = new GamePriorityService(ifeo, guard);
        var game = SettingsStore().Load().Settings.Games[0];
        var baseline = entry switch
        {
            "single" => normal.SetSingle(game).Baseline,
            "all" => normal.SetAll([game]).Baseline,
            "custom" => normal.SetCustom(game.Process, game.Cpu, game.Io).Baseline,
            _ => new IfeoDriftRepairService(new RepairPreferences(), SettingsStore(), ifeo, baselineGuard: guard).Repair().Baseline,
        };
        Assert.NotNull(baseline);
        Assert.Equal(failCapture, baseline.Failed);
        Assert.Equal(1, writes);
    }

    [Fact]
    public void IfeoRepair_AllCandidatesSkipped_DoesNotCreateBaseline()
    {
        var ifeo = new FakeIfeo { Foreign = true };
        var result = new IfeoDriftRepairService(new RepairPreferences(), SettingsStore(), ifeo,
            baselineGuard: CreateGuard(ifeo: ifeo)).Repair();

        Assert.Null(result.Baseline);
        Assert.Empty(BaselineFiles());
        Assert.All(result.Items, item => Assert.Equal(IfeoDriftRepairItemAction.SkippedForeign, item.Action));
    }

    private sealed class RepairPreferences : IIfeoDriftRepairPreferences
    {
        public bool GetEnabled() => true;
        public void Save(bool enabled) => throw new NotSupportedException();
    }

    [Fact]
    public void Ensure_FirstCall_CreatesBaselineWithPreChangeState()
    {
        var guard = CreateGuard();

        var result = guard.Ensure();

        Assert.True(result.Created, result.Error);
        Assert.NotNull(result.Path);
        Assert.Single(BaselineFiles());
        var read = _files.Read(result.Path!);
        Assert.Equal(StateSnapshotReadOutcome.Ok, read.Outcome);
        // 快照内容是"写入前"的机器状态：配置可读，四条订阅均不存在（未写入）。
        Assert.Equal(SettingsLoadOutcome.Ok, read.Snapshot!.Settings.Outcome);
        Assert.Contains("gameA.exe", read.Snapshot!.Settings.Content);
        var antiCheat = Assert.Single(read.Snapshot!.WmiSubscriptions, s => s.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.False(antiCheat.FilterExists);
    }

    [Fact]
    public void Ensure_SecondCall_AlreadyPresentWithoutNewFile()
    {
        var guard = CreateGuard();
        var first = guard.Ensure();
        Assert.True(first.Created);

        var second = guard.Ensure();

        Assert.Equal(BaselineSnapshotEnsureOutcome.AlreadyPresent, second.Outcome);
        Assert.Equal(first.Path, second.Path);
        Assert.Single(BaselineFiles());
    }

    [Fact]
    public void Ensure_UserSnapshotDoesNotCountAsBaseline()
    {
        var guard = CreateGuard();
        Assert.True(_files.Write(new StateSnapshot { CreatedAt = DateTimeOffset.Now, ToolVersion = "1.0.0" },
            Path.Combine(_files.DirectoryPath, "state-20260101-000000.json")).Succeeded);

        var result = guard.Ensure();

        // 普通快照不是基线：首次系统写入仍需要补一份 state-baseline- 前缀的基线。
        Assert.True(result.Created, result.Error);
        Assert.Single(BaselineFiles());
    }

    [Fact]
    public void Ensure_WriteFails_ReturnsFailedWithoutThrowing()
    {
        // "snapshots" 位置被一个同名文件占用：写入必然失败，但 Ensure 绝不抛出。
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, StateSnapshotFileStore.DefaultDirectoryName), "not a directory");
        var guard = CreateGuard();

        var result = guard.Ensure();

        Assert.True(result.Failed);
        Assert.False(string.IsNullOrEmpty(result.Error));
    }

    // ---- 订阅启用接线 ----

    [Fact]
    public void SubscriptionEnable_WithGuard_CreatesBaselineAndCarriesOutcome()
    {
        var wmi = new FakeWmi();
        var service = new AntiCheatSubscriptionService(wmi, CreateGuard(wmi));

        var result = service.Enable(
            [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }],
            AntiCheatCallback);

        Assert.True(result.Succeeded);
        Assert.True(result.Baseline!.Created, result.Baseline.Error);
        Assert.Single(BaselineFiles());
    }

    [Fact]
    public void SubscriptionEnable_EmptyTargets_ZeroWritePathDoesNotCreateBaseline()
    {
        var wmi = new FakeWmi();
        var service = new AntiCheatSubscriptionService(wmi, CreateGuard(wmi));

        var result = service.Enable([], AntiCheatCallback);

        Assert.True(result.RequiresDisable);
        Assert.Empty(wmi.CreatedFilters);
        Assert.Null(result.Baseline);
        Assert.Empty(BaselineFiles());
    }

    // ---- IFEO 写入接线 ----

    [Fact]
    public void GamePriorityWrites_CarryBaselineOutcome_RemovalDoesNotTrigger()
    {
        var guard = CreateGuard();
        var service = new GamePriorityService(new FakeIfeo(), guard);
        var game = new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High };

        var single = service.SetSingle(game);

        Assert.Equal(OperationStatus.Succeeded, single.Status);
        Assert.True(single.Baseline!.Created, single.Baseline.Error);

        // 基线已存在：后续写入幂等返回 AlreadyPresent，恢复路径（RemoveAll）完全不触发。
        var batch = service.SetAll([game]);
        Assert.Equal(BaselineSnapshotEnsureOutcome.AlreadyPresent, batch.Baseline!.Outcome);
        var removed = service.RemoveAll([game]);
        Assert.Null(removed.Baseline);
        Assert.Single(BaselineFiles());
    }

    // ---- 电源计划创建接线 ----

    [Fact]
    public void PowerPlanCreate_CreatesBaseline_ConflictPathDoesNot()
    {
        var power = new FakePowerAdapter();
        var guard = CreateGuard(power: power);
        var service = new PowerPlanService(power, new FakePowerStateStore(), guard);

        var created = service.CreateOrUpdate();

        Assert.True(created.Succeeded, created.Error);
        Assert.True(created.Baseline!.Created, created.Baseline.Error);
        Assert.Single(BaselineFiles());
    }

    [Fact]
    public void PowerPlanCreate_SameNameConflict_ZeroWritePathSkipsBaseline()
    {
        var power = new FakePowerAdapter();
        power.Schemes.Add(new PowerPlanScheme("99999999-9999-9999-9999-999999999999", KnownIdentifiers.PowerPlanName, IsActive: false));
        var guard = CreateGuard(power: power);
        var service = new PowerPlanService(power, new FakePowerStateStore(), guard);

        var conflicted = service.CreateOrUpdate();

        Assert.False(conflicted.Succeeded);
        Assert.Null(conflicted.Baseline);
        Assert.Empty(BaselineFiles());
    }

    // ---- 一键全开接线 ----

    [Fact]
    public void OneClick_CapturesBaselineBeforeFirstSystemWrite()
    {
        var wmi = new FakeWmi();
        var ifeo = new FakeIfeo();
        var power = new FakePowerAdapter();
        var guard = CreateGuard(wmi, ifeo, power);
        var service = new OneClickOptimizationService(
            new AntiCheatSubscriptionService(wmi, guard),
            new GameAffinitySubscriptionService(wmi, guard),
            new GamePriorityService(ifeo, guard),
            new PowerPlanService(power, new FakePowerStateStore(), guard),
            new RuntimeOptimizationService(new FakeController(), new FakeSystemInformation()),
            guard);

        var result = service.Enable(new OneClickRequest
        {
            Games = [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }],
            AntiCheatCallback = AntiCheatCallback,
            GameAffinityCallback = GameAffinityCallback,
        });

        Assert.False(result.HasFailures);
        Assert.True(result.Baseline!.Created, result.Baseline.Error);
        // 整个一键只产生一份基线（内部订阅 / IFEO / 电源计划路径看到的都是"已存在"）。
        Assert.Single(BaselineFiles());
        // 基线内容是写入前的状态：订阅尚不存在，而一键随后确实创建了订阅（顺序断言）。
        var baseline = _files.Read(result.Baseline.Path!);
        Assert.Equal(StateSnapshotReadOutcome.Ok, baseline.Outcome);
        var antiCheat = Assert.Single(baseline.Snapshot!.WmiSubscriptions, s => s.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.False(antiCheat.FilterExists);
        Assert.Contains(KnownIdentifiers.AntiCheatWmiFilterName, wmi.CreatedFilters);
    }

    [Fact]
    public void OneClick_CanceledBeforeStart_DoesNotCreateBaseline()
    {
        var service = new OneClickOptimizationService(
            new AntiCheatSubscriptionService(new FakeWmi()),
            new GameAffinitySubscriptionService(new FakeWmi()),
            new GamePriorityService(new FakeIfeo()),
            new PowerPlanService(new FakePowerAdapter(), new FakePowerStateStore()),
            new RuntimeOptimizationService(new FakeController(), new FakeSystemInformation()),
            CreateGuard());

        var result = service.Enable(new OneClickRequest
        {
            Games = [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }],
            AntiCheatCallback = AntiCheatCallback,
            GameAffinityCallback = GameAffinityCallback,
        }, new CancellationToken(canceled: true));

        Assert.All(result.Steps, s => Assert.Equal(OperationStatus.Skipped, s.Status));
        Assert.Null(result.Baseline);
        Assert.Empty(BaselineFiles());
    }

    // ---- 内存假件 ----

    private sealed class FakeSettingsStore : IGameSettingsStore
    {
        private static readonly SettingsLoadResult LoadResult = new()
        {
            Settings = new OptimizerSettings
            {
                Games = [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
                AntiCheat = [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }],
            },
        };

        public SettingsLoadResult Load() => LoadResult;

        public SettingsSaveResult Save(OptimizerSettings settings) => SettingsSaveResult.Ok;

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => SettingsSaveResult.Ok;
    }

    private sealed class FakeIfeo : IProcessPriorityStore
    {
        public Action? OnWrite { get; init; }
        public bool Foreign { get; init; }

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
        {
            OnWrite?.Invoke();
            return OperationResult.Ok;
        }

        public PriorityRemovalResult RemovePriority(string processName) => PriorityRemovalResult.Removed;

        public IReadOnlyList<string> GetBackedUpProcessNames() => [];

        public GamePriorityStatus GetPriorityState(string processName) => new() { Process = processName, CpuPresent = Foreign };
    }

    private sealed class FakeWmi : IWmiSubscriptionManager
    {
        public List<string> CreatedFilters { get; } = [];

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            new() { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreatedFilters.Add(request.FilterName);
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName) => WmiOperationResult.Ok;
    }

    private sealed class FakePowerAdapter : IPowerPlanAdapter
    {
        public List<PowerPlanScheme> Schemes { get; } = [];

        public PowerPlanListResult ListSchemes() => new(true, null, [.. Schemes]);

        public PowerPlanGuidResult GetActiveScheme() => new(true, 0, KnownIdentifiers.BalancedPowerPlanGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null) =>
            new(true, 0, newSchemeGuid ?? Guid.NewGuid().ToString());

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult SetActiveScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanStepResult DeleteScheme(string schemeGuid) => PowerPlanStepResult.Ok;

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) => PowerPlanSettingsApplyResult.Ok;
    }

    private sealed class FakePowerStateStore : IPowerPlanStateStore
    {
        public string? GetPreviousActiveSchemeGuid() => null;

        public void SavePreviousActiveSchemeGuid(string guid) { }

        public void ClearPreviousActiveSchemeGuid() { }
    }

    private sealed class FakeController : IProcessController
    {
        public IReadOnlyList<RunningProcess> FindByName(string processName) => [];

        public void SetPriority(int processId, ProcessPriorityClass priority) { }

        public long GetAffinityMask(int processId) => 0;

        public void SetAffinityMask(int processId, long mask) { }
    }

    private sealed class FakeSystemInformation : ISystemInformation
    {
        public int GetLogicalProcessorCount() => 8;
    }
}
