using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.PowerPlan;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 状态快照用例（FEAT-06）：捕获的只读性与分节容错、核对的逐节比对（一致 / 差异 / 无法核对三态）、
/// 恢复的往返一致性与逐类对象语义（IFEO 所有权、WMI 事务重建、电源计划、配置写回），
/// 以及 dry-run 零写入与外部对象确认边界。全部经内存替身驱动，不触碰真实系统。
/// </summary>
public sealed class StateSnapshotServiceTests : IDisposable
{
    private const string WorkerPath = @"C:\GameOptimizer\Worker\GameOptimizer.Worker.exe";
    private const string SettingsTarget = "games.json";

    private static readonly WorkerCallbackCommand AntiCheatCallback =
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);

    private static readonly WorkerCallbackCommand GameAffinityCallback =
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity);

    private static readonly WorkerCallbackCommand GameExitCallback =
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandRestorePowerPlan);

    private static readonly WorkerCallbackCommand GameLaunchCallback =
        WorkerCallbackCommand.Create(WorkerPath, KnownIdentifiers.WorkerCommandActivatePowerPlan);

    private static readonly string AntiCheatQuery = AntiCheatSubscriptionService.BuildQuery(
        [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }]);

    private readonly string _directory;

    public StateSnapshotServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "GameOptimizerSnapshotServiceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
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

    private TestRig CreateRig()
    {
        var rig = new TestRig(_directory);
        SeedHealthyMachine(rig);
        return rig;
    }

    /// <summary>基线机器：1 个游戏 + 1 条反作弊，两者都有本工具写入的现网值，订阅齐全，电源计划已创建并激活。</summary>
    private static void SeedHealthyMachine(TestRig rig)
    {
        rig.SettingsStore.LoadResult = HealthyLoad();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 3, ioValue: 3, ownedBackup: true));
        rig.Ifeo.BackedUpNames.Add("gameA.exe");
        rig.Wmi.States[KnownIdentifiers.AntiCheatWmiFilterName] = CompleteState(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName,
            AntiCheatQuery, AntiCheatCallback.CommandLine);
        rig.Wmi.States[KnownIdentifiers.GameAffinityWmiFilterName] = CompleteState(
            KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName,
            GameAffinitySubscriptionService.BuildQuery(
                [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }]),
            GameAffinityCallback.CommandLine);
        // FEAT-08：基线机器上退出还原订阅已开启时也如实捕获。
        rig.Wmi.States[KnownIdentifiers.GameExitWmiFilterName] = CompleteState(
            KnownIdentifiers.GameExitWmiFilterName, KnownIdentifiers.GameExitWmiConsumerName,
            GameExitSubscriptionService.BuildQuery(
                [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }]),
            GameExitCallback.CommandLine);
        // FEAT-13：启动激活订阅同一口径。
        rig.Wmi.States[KnownIdentifiers.GameLaunchWmiFilterName] = CompleteState(
            KnownIdentifiers.GameLaunchWmiFilterName, KnownIdentifiers.GameLaunchWmiConsumerName,
            GameLaunchSubscriptionService.BuildQuery(
                [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }]),
            GameLaunchCallback.CommandLine);
        rig.PowerAdapter.Schemes =
        [
            new PowerPlanScheme("11111111-2222-3333-4444-555555555555", "平衡", IsActive: false),
            new PowerPlanScheme(KnownIdentifiers.GamePowerPlanGuid, KnownIdentifiers.PowerPlanName, IsActive: true),
        ];
        rig.PowerAdapter.ActiveSchemeGuid = KnownIdentifiers.GamePowerPlanGuid;
    }

    private static SettingsLoadResult HealthyLoad() => new()
    {
        Settings = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }],
        },
    };

    private static GamePriorityStatus IfeoFacts(string process, int? cpuValue, int? ioValue, bool ownedBackup) => new()
    {
        Process = process,
        CpuPresent = cpuValue is not null,
        IoPresent = ioValue is not null,
        CpuValue = cpuValue,
        IoValue = ioValue,
        OwnedBackup = ownedBackup,
    };

    private static WmiSubscriptionState CompleteState(string filterName, string consumerName, string query, string commandLine) => new()
    {
        FilterName = filterName,
        ConsumerName = consumerName,
        FilterExists = true,
        ConsumerExists = true,
        BindingExists = true,
        FilterQuery = query,
        ConsumerCommandLine = commandLine,
    };

    private static string Describe(StateRestoreResult result) =>
        string.Join(" | ", result.Items.Select(i => $"{i.Target}:{i.Status}:{i.Detail}"));

    // ---- 捕获 ----

    [Fact]
    public void Capture_HealthyMachine_CapturesAllSectionsAndClassifiesOwnership()
    {
        var rig = CreateRig();

        var snapshot = rig.Service.Capture();

        Assert.Equal(StateSnapshot.CurrentSchemaVersion, snapshot.SchemaVersion);
        Assert.False(string.IsNullOrEmpty(snapshot.ToolVersion));
        Assert.Equal(SettingsLoadOutcome.Ok, snapshot.Settings.Outcome);
        Assert.NotNull(snapshot.Settings.Content);

        var entry = Assert.Single(snapshot.Ifeo);
        Assert.Equal("gameA.exe", entry.Process);
        Assert.True(entry.HasCompleteValues);
        Assert.True(entry.OwnedBackup);
        Assert.Equal(IfeoPriorityOwnership.Owned, entry.Ownership);

        // FEAT-08 / FEAT-13：默认关的订阅无论开关状态都纳入快照（未开启时完整度 Absent）。
        Assert.Equal(4, snapshot.WmiSubscriptions.Count);
        Assert.All(snapshot.WmiSubscriptions, s => Assert.Equal(WmiSubscriptionCompleteness.Complete, s.Completeness));
        Assert.Equal(AntiCheatQuery, snapshot.WmiSubscriptions[0].FilterQuery);
        Assert.Equal(KnownIdentifiers.GameExitWmiFilterName, snapshot.WmiSubscriptions[2].FilterName);
        Assert.Equal(KnownIdentifiers.GameLaunchWmiFilterName, snapshot.WmiSubscriptions[3].FilterName);
        Assert.True(snapshot.PowerPlan.Exists);
        Assert.True(snapshot.PowerPlan.IsActive);
        Assert.Equal(KnownIdentifiers.GamePowerPlanGuid, snapshot.PowerPlan.ActiveSchemeGuid);

        // 捕获全程只读：零写入调用。
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Empty(rig.Ifeo.RemoveCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Empty(rig.Wmi.RemoveCalls);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
    }

    [Fact]
    public void Capture_BackupProcessOutsideConfig_IsIncludedWithoutOwnership()
    {
        var rig = CreateRig();
        rig.Ifeo.BackedUpNames.Add("legacy.exe");
        rig.Ifeo.Seed("legacy.exe", IfeoFacts("legacy.exe", cpuValue: 1, ioValue: 0, ownedBackup: true));

        var snapshot = rig.Service.Capture();

        Assert.Equal(2, snapshot.Ifeo.Count);
        var legacy = snapshot.Ifeo.Single(e => e.Process == "legacy.exe");
        // 不在当前配置内：不做归属归类（所有权分类只对配置内进程有意义）。
        Assert.Null(legacy.Ownership);
        Assert.True(legacy.HasCompleteValues);
    }

    [Fact]
    public void Capture_ConfigUnusable_IfeoListComesFromBackupsOnly()
    {
        // CFG-01：配置损坏时内置默认不是用户列表，IFEO 分节不得按默认列表枚举进程。
        var rig = CreateRig();
        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = DefaultSettings.Create(),
            Outcome = SettingsLoadOutcome.Corrupt,
            FallbackReason = "注入的解析失败",
        };

        var snapshot = rig.Service.Capture();

        Assert.Equal(SettingsLoadOutcome.Corrupt, snapshot.Settings.Outcome);
        Assert.Null(snapshot.Settings.Content);
        Assert.Equal("注入的解析失败", snapshot.Settings.FallbackReason);
        var entry = Assert.Single(snapshot.Ifeo);
        Assert.Equal("gameA.exe", entry.Process);
        Assert.Null(entry.Ownership);
    }

    [Fact]
    public void Capture_ForeignValuesAreRecordedAsForeign()
    {
        var rig = CreateRig();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 2, ioValue: 2, ownedBackup: false));

        var snapshot = rig.Service.Capture();

        var entry = Assert.Single(snapshot.Ifeo);
        Assert.False(entry.OwnedBackup);
        Assert.Equal(IfeoPriorityOwnership.Foreign, entry.Ownership);
    }

    [Fact]
    public void Capture_SectionFailuresAreIsolated()
    {
        var rig = CreateRig();
        rig.Wmi.ThrowOnInspect = true;
        rig.PowerAdapter.ThrowOnList = true;

        var snapshot = rig.Service.Capture();

        Assert.All(snapshot.WmiSubscriptions, s => Assert.False(s.QuerySucceeded));
        Assert.NotNull(snapshot.PowerPlan.Error);
        Assert.False(snapshot.PowerPlan.QuerySucceeded);
        // 其余分节照常捕获。
        Assert.Equal(SettingsLoadOutcome.Ok, snapshot.Settings.Outcome);
        Assert.Single(snapshot.Ifeo);
    }

    // ---- 核对 ----

    [Fact]
    public void CaptureAndVerify_LegacyConfiguration_AreReadOnly()
    {
        var rig = CreateRig();
        var path = rig.Locations.GamesJsonPath;
        const string legacy = """[{"Name":"游戏","Process":"game.exe","Cpu":3,"Io":3}]""";
        File.WriteAllText(path, legacy);
        var service = new StateSnapshotService(new JsonGameSettingsStore(path), rig.Ifeo, rig.Wmi,
            new PowerPlanService(rig.PowerAdapter, rig.PowerState), rig.PowerAdapter, rig.Locations,
            new WorkerInstallation(WorkerPath));

        var snapshot = service.Capture();
        Assert.Equal(SettingsLoadOutcome.Ok, snapshot.Settings.Outcome);
        Assert.Equal(legacy, File.ReadAllText(path));
        Assert.Equal(StateVerificationStatus.Match, service.Verify(snapshot).Settings);
        Assert.Equal(legacy, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(_directory, "games.json.*.bak"));
    }

    [Fact]
    public void Verify_ImmediatelyAfterCapture_IsConsistent()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();

        var verification = rig.Service.Verify(snapshot);

        Assert.True(verification.IsConsistent, $"差异 {verification.DifferCount}，无法核对 {verification.UnverifiableCount}");
        Assert.Equal(StateVerificationStatus.Match, verification.Settings);
        Assert.All(verification.Ifeo, i => Assert.Equal(StateVerificationStatus.Match, i.Status));
        Assert.All(verification.Wmi, i => Assert.Equal(StateVerificationStatus.Match, i.Status));
        Assert.Equal(StateVerificationStatus.Match, verification.PowerPlan);
    }

    [Fact]
    public void Verify_MutatedSectionsAreReportedAsDifferences()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();

        // 四类对象各自漂移。
        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = new OptimizerSettings
            {
                Games = [new GameDefinition { Name = "游戏B", Process = "gameB.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }],
                AntiCheat = HealthyLoad().Settings.AntiCheat,
            },
        };
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        rig.Wmi.States.Remove(KnownIdentifiers.AntiCheatWmiFilterName);
        rig.PowerAdapter.Schemes = [new PowerPlanScheme("11111111-2222-3333-4444-555555555555", "平衡", IsActive: true)];

        var verification = rig.Service.Verify(snapshot);

        Assert.False(verification.IsConsistent);
        Assert.Equal(StateVerificationStatus.Differs, verification.Settings);
        Assert.Equal(StateVerificationStatus.Differs, verification.Ifeo.Single().Status);
        Assert.Contains(verification.Wmi, w => w.Status == StateVerificationStatus.Differs);
        Assert.Equal(StateVerificationStatus.Differs, verification.PowerPlan);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    [Fact]
    public void Verify_SettingsDifferingOnlyInPolicyOrIdentityFields_AreReportedAsDifferences()
    {
        // SET-07：快照核对与导入预览共用同一份语义相等 —— FEAT-18 / 19 字段的漂移不能漏报。
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();

        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = new OptimizerSettings
            {
                Games =
                [
                    new GameDefinition
                    {
                        Name = "游戏A",
                        Process = "gameA.exe",
                        Cpu = CpuPriority.High,
                        Io = IoPriority.High,
                        InstallRoot = @"C:\Games\GameA",
                        AffinityPolicyOverride = GameAffinityPolicyOverride.Standard,
                    },
                ],
                AntiCheat = HealthyLoad().Settings.AntiCheat,
            },
        };

        var verification = rig.Service.Verify(snapshot);

        Assert.Equal(StateVerificationStatus.Differs, verification.Settings);
    }

    [Fact]
    public void Verify_LiveQueryFailureIsNotReportedAsDifference()
    {
        // ERR-01 同一口径："读不到"不是"不一致"，单独成态。
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        rig.Ifeo.Seed("gameA.exe", new GamePriorityStatus { Process = "gameA.exe", QuerySucceeded = false, Error = "注入失败" });

        var verification = rig.Service.Verify(snapshot);

        Assert.Equal(StateVerificationStatus.LiveQueryFailed, verification.Ifeo.Single().Status);
        Assert.False(verification.IsConsistent);
        Assert.Equal(0, verification.DifferCount);
        Assert.Equal(1, verification.UnverifiableCount);
    }

    [Fact]
    public void Verify_SnapshotUnknownSectionIsUnverifiable()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        snapshot = new StateSnapshot
        {
            CreatedAt = snapshot.CreatedAt,
            ToolVersion = snapshot.ToolVersion,
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Transient, FallbackReason = "快照时读取失败" },
            Ifeo = snapshot.Ifeo,
            WmiSubscriptions = snapshot.WmiSubscriptions,
            PowerPlan = snapshot.PowerPlan,
        };

        var verification = rig.Service.Verify(snapshot);

        Assert.Equal(StateVerificationStatus.SnapshotUnknown, verification.Settings);
        Assert.False(verification.IsConsistent);
    }

    [Fact]
    public void Verify_SettingsSnapshotMissing_LiveStillMissing_IsMatch()
    {
        // 快照如实记录了"当时没有 games.json"：现网同样没有就是一致，而不是"无法核对"。
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        snapshot = new StateSnapshot
        {
            CreatedAt = snapshot.CreatedAt,
            ToolVersion = snapshot.ToolVersion,
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Missing },
            Ifeo = snapshot.Ifeo,
            WmiSubscriptions = snapshot.WmiSubscriptions,
            PowerPlan = snapshot.PowerPlan,
        };
        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = DefaultSettings.Create(),
            Outcome = SettingsLoadOutcome.Missing,
        };

        var verification = rig.Service.Verify(snapshot);

        Assert.Equal(StateVerificationStatus.Match, verification.Settings);
        Assert.True(verification.IsConsistent);
    }

    [Fact]
    public void Verify_SettingsSnapshotMissing_LiveFileAppeared_IsDiffers()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Missing },
        };

        var verification = rig.Service.Verify(snapshot);

        // 现网出现了配置文件（即使内容不可用）：与"快照时没有"就是差异，如实报告。
        Assert.Equal(StateVerificationStatus.Differs, verification.Settings);
    }

    // ---- 恢复：往返一致 ----

    [Fact]
    public void Restore_RoundTrip_AfterAllSectionsMutated_MakesLiveMatchSnapshot()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();

        // 现场漂移：配置换成别的列表、IFEO 值被清空、订阅被删、电源计划被删。
        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = new OptimizerSettings
            {
                Games = [new GameDefinition { Name = "游戏B", Process = "gameB.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }],
                AntiCheat = [],
            },
        };
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        rig.Wmi.States.Clear();
        rig.PowerAdapter.Schemes = [new PowerPlanScheme("11111111-2222-3333-4444-555555555555", "平衡", IsActive: true)];
        rig.PowerAdapter.ActiveSchemeGuid = "11111111-2222-3333-4444-555555555555";

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));

        // 配置写回（快照列表）、IFEO 重新写入、两类订阅重建、电源计划重建并激活。
        Assert.Equal(1, rig.SettingsStore.SaveCalls);
        Assert.NotNull(rig.SettingsStore.Saved);
        Assert.Equal("gameA.exe", rig.SettingsStore.Saved.Games.Single().Process);
        var setCall = Assert.Single(rig.Ifeo.SetCalls);
        Assert.Equal(("gameA.exe", CpuPriority.High, IoPriority.High), (setCall.Process, setCall.Cpu, setCall.Io));
        Assert.Contains(rig.Wmi.CreateCalls, c => c.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains(rig.Wmi.CreateCalls, c => c.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.Contains(KnownIdentifiers.GamePowerPlanGuid, rig.PowerAdapter.SetActiveCalls);

        // 复核：现网重新与快照一致。
        var verification = rig.Service.Verify(snapshot);
        Assert.True(verification.IsConsistent, $"差异 {verification.DifferCount}，无法核对 {verification.UnverifiableCount}");
    }

    [Fact]
    public void Restore_DryRun_ProducesPlanWithoutWritingAnything()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        rig.Wmi.States.Clear();
        rig.PowerAdapter.Schemes = [];

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions(DryRun: true));

        Assert.True(result.DryRun);
        Assert.True(result.Succeeded, Describe(result));
        Assert.All(result.Items, i => Assert.Equal(StateRestoreItemStatus.Planned, i.Status));
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Empty(rig.Ifeo.RemoveCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Empty(rig.Wmi.RemoveCalls);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
    }

    // ---- 恢复：IFEO ----

    [Fact]
    public void Restore_ForeignIfeoValue_IsSkippedWithoutExplicitConfirmation()
    {
        var rig = CreateRig();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo = [new SnapshotIfeoEntry
            {
                Process = "gameA.exe",
                CpuPresent = true,
                IoPresent = true,
                CpuValue = 2,
                IoValue = 2,
                OwnedBackup = false,
                Ownership = IfeoPriorityOwnership.Foreign,
            }],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == "gameA.exe");
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("--include-foreign", item.Detail);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    [Fact]
    public void Restore_ForeignIfeoValue_WithConfirmation_IsWritten()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo = [new SnapshotIfeoEntry
            {
                Process = "gameA.exe",
                CpuPresent = true,
                IoPresent = true,
                CpuValue = 2,
                IoValue = 1,
                OwnedBackup = false,
            }],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions(IncludeForeign: true));

        Assert.True(result.Succeeded, Describe(result));
        var setCall = Assert.Single(rig.Ifeo.SetCalls);
        Assert.Equal(("gameA.exe", CpuPriority.Normal, IoPriority.Low), (setCall.Process, setCall.Cpu, setCall.Io));
    }

    [Fact]
    public void Restore_AbsentIfeoWithLiveOwnedValues_RestoresOriginalState()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo = [new SnapshotIfeoEntry { Process = "gameA.exe" }],
        };
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 3, ioValue: 3, ownedBackup: true));

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));
        Assert.Equal(["gameA.exe"], rig.Ifeo.RemoveCalls);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    [Fact]
    public void Restore_AbsentIfeoWithLiveForeignValues_IsNotDeleted()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo = [new SnapshotIfeoEntry { Process = "gameA.exe" }],
        };
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 2, ioValue: 2, ownedBackup: false));

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == "gameA.exe");
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Empty(rig.Ifeo.RemoveCalls);
    }

    [Fact]
    public void Restore_PartialRecordedValues_CannotBeRestoredAndIsReported()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo = [new SnapshotIfeoEntry { Process = "gameA.exe", CpuPresent = true, CpuValue = 3 }],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == "gameA.exe");
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("不完整", item.Detail);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    /// <summary>
    /// SNAP-01：快照读取层对 IFEO 值施加与配置同源的范围校验 —— 越界值标记为条目级不可用，
    /// 恢复零写入跳过并给出原因，核对按"无法核对"如实呈现（不谎报一致 / 差异）。
    /// </summary>
    [Fact]
    public void SnapshotFile_OutOfRangeIfeoValues_AreFlaggedSkippedAndUnverifiable()
    {
        var rig = CreateRig();
        var capture = rig.Service.Capture();
        var invalid = new StateSnapshot
        {
            CreatedAt = capture.CreatedAt,
            ToolVersion = capture.ToolVersion,
            Settings = capture.Settings,
            Ifeo =
            [
                new SnapshotIfeoEntry
                {
                    Process = "gameA.exe",
                    CpuPresent = true,
                    IoPresent = true,
                    CpuValue = 99,
                    IoValue = 99,
                    OwnedBackup = true,
                },
            ],
            WmiSubscriptions = capture.WmiSubscriptions,
            PowerPlan = capture.PowerPlan,
        };
        var store = new StateSnapshotFileStore(Path.Combine(_directory, "store"));
        var path = Path.Combine(_directory, "invalid-snapshot.json");
        var write = store.Write(invalid, path);
        Assert.True(write.Succeeded, write.Error);

        var read = store.Read(path);
        Assert.Equal(StateSnapshotReadOutcome.Ok, read.Outcome);
        var entry = Assert.Single(read.Snapshot!.Ifeo);
        Assert.NotNull(entry.ValidationError);
        Assert.Contains("超出合法范围", entry.ValidationError);

        var restored = rig.Service.Restore(path, new StateRestoreOptions());
        Assert.True(restored.SnapshotLoaded, restored.LoadError);
        var item = Assert.Single(restored.Restore!.Items, i => i.Target == "gameA.exe");
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("快照值不可用", item.Detail);
        Assert.Empty(rig.Ifeo.SetCalls);

        var verified = rig.Service.Verify(path);
        Assert.True(verified.SnapshotLoaded, verified.LoadError);
        var ifeo = Assert.Single(verified.Verification!.Ifeo);
        Assert.Equal(StateVerificationStatus.SnapshotUnknown, ifeo.Status);
    }

    /// <summary>SNAP-01：快照内枚举字段的数字字符串（Enum.TryParse 会接受）必须被 IsDefined 闭合拒绝。</summary>
    [Theory]
    [InlineData("\"outcome\": \"Ok\"", "\"outcome\": \"99\"")]
    [InlineData("\"ownership\": \"Owned\"", "\"ownership\": \"99\"")]
    public void SnapshotFile_UndefinedEnumValues_AreRejectedAsCorrupt(string original, string replacement)
    {
        var rig = CreateRig();
        var capture = rig.Service.Capture();
        var store = new StateSnapshotFileStore(Path.Combine(_directory, "store"));
        var path = Path.Combine(_directory, "enum-snapshot.json");
        Assert.True(store.Write(capture, path).Succeeded);

        var json = File.ReadAllText(path);
        Assert.Contains(original, json);
        File.WriteAllText(path, json.Replace(original, replacement, StringComparison.Ordinal));

        var read = store.Read(path);

        Assert.Equal(StateSnapshotReadOutcome.Corrupt, read.Outcome);
        Assert.Contains("不是合法", read.Error);
    }

    [Fact]
    public void Restore_IfeoAlreadyConsistent_IsZeroWrite()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo = [new SnapshotIfeoEntry
            {
                Process = "gameA.exe",
                CpuPresent = true,
                IoPresent = true,
                CpuValue = 3,
                IoValue = 3,
                OwnedBackup = true,
            }],
        };
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 3, ioValue: 3, ownedBackup: true));

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == "gameA.exe");
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("零写入", item.Detail);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    // ---- 恢复：WMI 订阅 ----

    [Fact]
    public void Restore_CompleteSubscription_LiveAbsent_CreatesWithRecordedQueryAndCurrentCallback()
    {
        var rig = CreateRig();
        rig.Wmi.States.Clear();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            WmiSubscriptions = [SnapshotWmiSubscription.FromState(CompleteState(
                KnownIdentifiers.AntiCheatWmiFilterName,
                KnownIdentifiers.AntiCheatWmiConsumerName,
                AntiCheatQuery,
                @"""D:\OldInstall\Worker\GameOptimizer.Worker.exe"" optimize-anticheat"))],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));
        var created = Assert.Single(rig.Wmi.CreateCalls);
        Assert.Equal(KnownIdentifiers.AntiCheatWmiFilterName, created.FilterName);
        // WQL 取自快照，回调指向当前 Worker 安装（旧路径不复活）。
        Assert.Equal(AntiCheatQuery, created.Query);
        Assert.Equal(AntiCheatCallback.CommandLine, created.ConsumerCommandLineTemplate);
        Assert.Equal(AntiCheatCallback.WorkingDirectory, created.WorkingDirectory);
    }

    [Fact]
    public void Restore_CompleteSubscription_AlreadyConsistent_IsZeroWrite()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var items = result.Items.Where(i => i.Target == KnownIdentifiers.AntiCheatWmiFilterName).ToList();
        Assert.All(items, i => Assert.Equal(StateRestoreItemStatus.Skipped, i.Status));
        Assert.DoesNotContain(result.Items, i => i.Target == KnownIdentifiers.AntiCheatWmiFilterName && i.Status == StateRestoreItemStatus.Executed);
        Assert.Empty(rig.Wmi.CreateCalls);
    }

    [Fact]
    public void Restore_AbsentSubscription_LivePresent_RemovesIt()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            WmiSubscriptions = [new SnapshotWmiSubscription
            {
                FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
            }],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));
        var removed = Assert.Single(rig.Wmi.RemoveCalls);
        Assert.Equal((KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName), removed);
    }

    [Fact]
    public void Restore_PartialSubscriptionAtSnapshot_LivePresent_CleansUpResidue()
    {
        // 快照时的不完整链路不会触发回调（等价"关"）：恢复收敛为干净的无订阅状态。
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            WmiSubscriptions = [new SnapshotWmiSubscription
            {
                FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
                FilterExists = true,
                FilterQuery = AntiCheatQuery,
            }],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));
        Assert.Single(rig.Wmi.RemoveCalls);
    }

    [Fact]
    public void Restore_SubscriptionQueryFailedAtSnapshot_IsSkipped()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            WmiSubscriptions = [SnapshotWmiSubscription.FromState(WmiSubscriptionState.Failed(
                KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, "快照时注入失败"))],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Empty(rig.Wmi.RemoveCalls);
    }

    [Fact]
    public void Restore_LiveWmiQueryFailed_IsSkippedConservatively()
    {
        // OC-01 同一取向：现网状态查不清时不写系统。
        var rig = CreateRig();
        rig.Wmi.States[KnownIdentifiers.AntiCheatWmiFilterName] = WmiSubscriptionState.Failed(
            KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName, "现网注入失败");
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            WmiSubscriptions = [SnapshotWmiSubscription.FromState(CompleteState(
                KnownIdentifiers.AntiCheatWmiFilterName,
                KnownIdentifiers.AntiCheatWmiConsumerName,
                AntiCheatQuery,
                AntiCheatCallback.CommandLine))],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Empty(rig.Wmi.CreateCalls);
    }

    // ---- 恢复：电源计划 ----

    [Fact]
    public void Restore_PowerPlan_SnapshotExistsLiveMissing_CreatesAndActivates()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        rig.PowerAdapter.Schemes = [new PowerPlanScheme("11111111-2222-3333-4444-555555555555", "平衡", IsActive: true)];
        rig.PowerAdapter.ActiveSchemeGuid = "11111111-2222-3333-4444-555555555555";
        rig.PowerAdapter.SetActiveCalls.Clear();

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == KnownIdentifiers.GamePowerPlanGuid);
        Assert.Equal(StateRestoreItemStatus.Executed, item.Status);
        // CreateOrUpdate 的完整创建路径：复制 → 改名 → 设置 → 记录原方案 → 激活。
        Assert.Contains(KnownIdentifiers.GamePowerPlanGuid, rig.PowerAdapter.SetActiveCalls);
        Assert.Equal("11111111-2222-3333-4444-555555555555", rig.PowerState.SavedPreviousActiveSchemeGuid);
    }

    [Fact]
    public void Restore_PowerPlan_SnapshotAbsentLivePresent_RemovesIt()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            PowerPlan = new SnapshotPowerPlan { Exists = false },
        };
        // 删除路径需要能读到当前活动方案，且记录的原方案可用。
        rig.PowerState.PreviousActiveSchemeGuid = "11111111-2222-3333-4444-555555555555";

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));
        Assert.Equal([KnownIdentifiers.GamePowerPlanGuid], rig.PowerAdapter.DeletedSchemes);
    }

    [Fact]
    public void Restore_PowerPlan_SnapshotNotActive_SwitchesBackToRecordedScheme()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            PowerPlan = new SnapshotPowerPlan
            {
                Exists = true,
                Name = KnownIdentifiers.PowerPlanName,
                IsActive = false,
                ActiveSchemeGuid = "11111111-2222-3333-4444-555555555555",
            },
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.True(result.Succeeded, Describe(result));
        Assert.Equal(["11111111-2222-3333-4444-555555555555"], rig.PowerAdapter.SetActiveCalls);
    }

    [Fact]
    public void Restore_PowerPlan_RecordedSchemeNoLongerExists_KeepsLiveStateAndReports()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            PowerPlan = new SnapshotPowerPlan
            {
                Exists = true,
                IsActive = false,
                ActiveSchemeGuid = "99999999-9999-9999-9999-999999999999",
            },
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == KnownIdentifiers.GamePowerPlanGuid);
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("快照未记录", item.Detail);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
    }

    [Fact]
    public void Restore_PowerPlan_LiveListQueryFailed_IsSkippedConservatively()
    {
        var rig = CreateRig();
        rig.PowerAdapter.ThrowOnList = true;
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            PowerPlan = new SnapshotPowerPlan { Exists = true, IsActive = true },
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == KnownIdentifiers.GamePowerPlanGuid);
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
    }

    // ---- 恢复：配置 ----

    [Fact]
    public void Restore_Settings_SnapshotMissing_LeavesCurrentConfigUntouched()
    {
        // 恢复不删除现有配置：快照时没有 games.json 不等于"应当删除现在这份"。
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Missing },
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == SettingsTarget);
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
    }

    [Fact]
    public void Restore_Settings_WritesBackWithBackupOfCurrentFile()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        // 现场漂移：存储返回不同配置。
        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = new OptimizerSettings
            {
                Games = [new GameDefinition { Name = "游戏B", Process = "gameB.exe" }],
                AntiCheat = [],
            },
        };
        var gamesJsonPath = rig.Locations.GamesJsonPath;
        File.WriteAllText(gamesJsonPath, "{\"schemaVersion\":1,\"games\":[],\"antiCheat\":[]}");

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == SettingsTarget);
        Assert.Equal(StateRestoreItemStatus.Executed, item.Status);
        Assert.Equal(1, rig.SettingsStore.SaveCalls);
        // 备份保存的是恢复前的现场；快照列表经 Save 写回。
        var backups = Directory.GetFiles(_directory, "games.json.Restore-*.bak");
        Assert.Single(backups);
        Assert.Contains("\"games\":[]", File.ReadAllText(backups[0]), StringComparison.Ordinal);
        Assert.NotNull(rig.SettingsStore.Saved);
        Assert.Equal("gameA.exe", rig.SettingsStore.Saved.Games.Single().Process);
    }

    [Fact]
    public void Restore_Settings_BackupFailureCancelsTheRestore()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        var gamesJsonPath = rig.Locations.GamesJsonPath;
        File.WriteAllText(gamesJsonPath, "{}");
        // 独占打开让备份复制失败：宁可本次不恢复，也不留下无法回退的覆盖。
        using (new FileStream(gamesJsonPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

            var item = Assert.Single(result.Items, i => i.Target == SettingsTarget);
            Assert.Equal(StateRestoreItemStatus.Failed, item.Status);
            Assert.Contains("备份", item.Detail);
            // SET-03：写入工作单元在备份阶段取消 —— 只有一次写入尝试，且没有写回任何配置。
            Assert.Equal(1, rig.SettingsStore.SaveCalls);
            Assert.Null(rig.SettingsStore.Saved);
        }
    }

    /// <summary>SEC-05：手工编辑进快照的受保护 / 路径形态条目不得经恢复写回机器级配置。</summary>
    [Fact]
    public void Restore_Settings_ProtectedEntriesAreFilteredBeforeWriteBack()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Settings = new SnapshotSettingsSection
            {
                Outcome = SettingsLoadOutcome.Ok,
                Content = """
                    {"schemaVersion":1,
                     "games":[
                       {"Name":"登录进程","Process":"lsass.exe","Cpu":3,"Io":3},
                       {"Name":"安全游戏","Process":"safe.exe","Cpu":3,"Io":3}],
                     "antiCheat":[{"Name":"服务宿主","Process":"svchost","Priority":"Idle"}]}
                    """,
            },
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == SettingsTarget);
        Assert.Equal(StateRestoreItemStatus.Executed, item.Status);
        Assert.Contains("已过滤", item.Detail);
        Assert.Equal(1, rig.SettingsStore.SaveCalls);
        Assert.NotNull(rig.SettingsStore.Saved);
        Assert.Equal("safe.exe", Assert.Single(rig.SettingsStore.Saved.Games).Process);
        Assert.Empty(rig.SettingsStore.Saved.AntiCheat);
    }

    /// <summary>SEC-05：快照配置全部不可写入时跳过，现网配置保持原样。</summary>
    [Fact]
    public void Restore_Settings_OnlyProtectedEntries_LeavesConfigUntouched()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Settings = new SnapshotSettingsSection
            {
                Outcome = SettingsLoadOutcome.Ok,
                Content = """
                    {"schemaVersion":1,
                     "games":[{"Name":"登录进程","Process":"lsass.exe","Cpu":3,"Io":3}],
                     "antiCheat":[{"Name":"服务宿主","Process":"svchost","Priority":"Idle"}]}
                    """,
            },
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == SettingsTarget);
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("全部不得写入", item.Detail);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
        Assert.Null(rig.SettingsStore.Saved);
    }

    /// <summary>SEC-05：快照记录的受保护进程 IFEO 值不得写回（移除分支不受影响）。</summary>
    [Fact]
    public void Restore_Ifeo_ProtectedProcess_IsSkippedWithoutWriting()
    {
        var rig = CreateRig();
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Ifeo =
            [
                new SnapshotIfeoEntry
                {
                    Process = "lsass.exe",
                    CpuPresent = true,
                    IoPresent = true,
                    CpuValue = (int)CpuPriority.High,
                    IoValue = (int)IoPriority.High,
                    OwnedBackup = true,
                },
            ],
        };

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        var item = Assert.Single(result.Items, i => i.Target == "lsass.exe");
        Assert.Equal(StateRestoreItemStatus.Skipped, item.Status);
        Assert.Contains("不得按快照写入", item.Detail);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    // ---- 恢复：失败隔离 ----

    [Fact]
    public void Restore_OneSectionFailure_DoesNotBlockOtherSections()
    {
        var rig = CreateRig();
        rig.Ifeo.NextSetResult = OperationResult.Fail("注入的写入失败");
        var snapshot = rig.Service.Capture();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        rig.Wmi.States.Clear();

        var result = rig.Service.Restore(snapshot, new StateRestoreOptions());

        Assert.False(result.Succeeded);
        Assert.Contains(result.Items, i => i.Target == "gameA.exe" && i.Status == StateRestoreItemStatus.Failed);
        // 其余条目照常执行。
        Assert.Equal(1, rig.SettingsStore.SaveCalls);
        Assert.Contains(rig.Wmi.CreateCalls, c => c.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
    }

    [Fact]
    public void Restore_WorkerPathUnresolvable_SubscriptionItemsFailButOtherSectionsProceed()
    {
        var rig = CreateRig();
        var snapshot = rig.Service.Capture();
        // Worker 路径解析不到（Environment.ProcessPath 为空的形态）：换一个空路径装配的服务执行恢复。
        var serviceWithoutWorker = new StateSnapshotService(
            rig.SettingsStore,
            rig.Ifeo,
            rig.Wmi,
            new PowerPlanService(rig.PowerAdapter, rig.PowerState),
            rig.PowerAdapter,
            rig.Locations,
            new WorkerInstallation(string.Empty));

        var result = serviceWithoutWorker.Restore(snapshot, new StateRestoreOptions());

        Assert.False(result.Succeeded);
        Assert.All(
            result.Items.Where(i => i.Target is KnownIdentifiers.AntiCheatWmiFilterName or KnownIdentifiers.GameAffinityWmiFilterName),
            i => Assert.Equal(StateRestoreItemStatus.Failed, i.Status));
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Equal(1, rig.SettingsStore.SaveCalls);
    }

    // ---- GUI 快照库（FEAT-12） ----

    private StateSnapshotLibraryService CreateLibrary(TestRig rig) =>
        new(rig.Service, CreateBaselineFiles(rig));

    /// <summary>与 <see cref="CreateLibrary"/> 同一托管目录的快照文件存储（写基线 / 造损坏文件用）。</summary>
    private StateSnapshotFileStore CreateBaselineFiles(TestRig rig) =>
        new(Path.Combine(_directory, StateSnapshotFileStore.DefaultDirectoryName));

    [Fact]
    public void Library_CreateListReadDelete_RoundTrips()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);

        var created = library.Create();

        Assert.True(created.Succeeded, created.Error);
        Assert.Equal(Path.Combine(_directory, StateSnapshotFileStore.DefaultDirectoryName), Path.GetDirectoryName(created.Path));
        var file = Assert.Single(library.List().Files);
        Assert.Equal(created.Path, file.Path);
        var read = library.Read(file.Path);
        Assert.Equal(StateSnapshotReadOutcome.Ok, read.Outcome);
        Assert.Equal(SettingsLoadOutcome.Ok, read.Snapshot!.Settings.Outcome);

        Assert.True(library.Delete(file.Path).Succeeded);
        Assert.Empty(library.List().Files);
    }

    [Fact]
    public void Library_Create_AppliesRetentionToManagedDirectory()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        Directory.CreateDirectory(library.DirectoryPath);
        var oldest = Path.Combine(library.DirectoryPath, "state-20260101-000000.json");
        File.WriteAllText(oldest, "{}");
        File.SetLastWriteTime(oldest, new DateTime(2026, 1, 1, 8, 0, 0));
        for (var index = 1; index < StateSnapshotFileStore.RetentionCount; index++)
        {
            var path = Path.Combine(library.DirectoryPath, $"state-20260101-00000{index}.json");
            File.WriteAllText(path, "{}");
            File.SetLastWriteTime(path, new DateTime(2026, 1, 1, 8, index, 0));
        }

        var created = library.Create();

        Assert.True(created.Succeeded, created.Error);
        Assert.Equal([oldest], created.PrunedPaths ?? []);
        Assert.Equal(StateSnapshotFileStore.RetentionCount, library.List().Files.Count);
    }

    [Fact]
    public void Library_PreviewThenConfirmedRestore_WritesOnlyOnConfirm()
    {
        var rig = CreateRig();
        // 快照里 gameA.exe 是本工具写入的值；随后现网值被移除。
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 3, ioValue: 3, ownedBackup: true));
        var library = CreateLibrary(rig);
        var created = library.Create();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));

        var preview = library.Restore(created.Path, new StateRestoreOptions(DryRun: true));

        Assert.True(preview.SnapshotLoaded);
        Assert.NotNull(preview.Confirmation);
        // 有差异的条目给出计划；已一致的条目是跳过（dry-run 下没有任何条目被执行）。
        Assert.Equal(
            StateRestoreItemStatus.Planned,
            preview.Restore!.Items.Single(item => item.Target == "gameA.exe").Status);
        Assert.DoesNotContain(preview.Restore.Items, item => item.Status == StateRestoreItemStatus.Executed);
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);

        var confirmed = library.ConfirmRestore(preview.Confirmation!);

        Assert.True(confirmed.SnapshotLoaded);
        Assert.True(confirmed.Restore!.Succeeded, Describe(confirmed.Restore));
        var setCall = Assert.Single(rig.Ifeo.SetCalls);
        Assert.Equal("gameA.exe", setCall.Process);
    }

    [Fact]
    public void Library_ConfirmationRejectsSnapshotReplacedAtSamePathWithoutWrites()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        var created = library.Create();
        var preview = library.Restore(created.Path, new StateRestoreOptions(DryRun: true));
        Assert.NotNull(preview.Confirmation);

        rig.SettingsStore.LoadResult = new SettingsLoadResult
        {
            Settings = new OptimizerSettings { Games = [], AntiCheat = [] },
        };
        var replacement = CreateBaselineFiles(rig).Write(rig.Service.Capture(), created.Path);
        Assert.True(replacement.Succeeded, replacement.Error);

        var confirmed = library.ConfirmRestore(preview.Confirmation!);

        Assert.False(confirmed.SnapshotLoaded);
        Assert.Contains("内容已变化", confirmed.LoadError);
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
    }

    [Fact]
    public void Library_ForeignIfeoValues_AreSkippedByDefaultAndRestoredWhenConfirmed()
    {
        var rig = CreateRig();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: 2, ioValue: 2, ownedBackup: false));
        var library = CreateLibrary(rig);
        var created = library.Create();
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));

        var skipped = library.Restore(created.Path, new StateRestoreOptions(DryRun: false));

        Assert.True(skipped.Restore!.Succeeded, Describe(skipped.Restore));
        Assert.Equal(StateRestoreItemStatus.Skipped, skipped.Restore.Items.Single(item => item.Target == "gameA.exe").Status);
        Assert.Empty(rig.Ifeo.SetCalls);

        var restored = library.Restore(created.Path, new StateRestoreOptions(DryRun: false, IncludeForeign: true));

        Assert.True(restored.Restore!.Succeeded, Describe(restored.Restore));
        Assert.Single(rig.Ifeo.SetCalls);
    }

    [Fact]
    public void Library_Restore_CorruptSnapshot_IsLoadFailedWithoutWrites()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        Directory.CreateDirectory(library.DirectoryPath);
        var corrupt = Path.Combine(library.DirectoryPath, "state-20260101-000000.json");
        File.WriteAllText(corrupt, "{ not json");

        var outcome = library.Restore(corrupt, new StateRestoreOptions());

        Assert.False(outcome.SnapshotLoaded);
        Assert.Null(outcome.Restore);
        Assert.Contains("解析", outcome.LoadError);
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Empty(rig.Ifeo.RemoveCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Empty(rig.Wmi.RemoveCalls);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
    }

    [Fact]
    public void Library_Restore_OversizedSnapshot_IsLoadFailedWithoutWrites()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        Directory.CreateDirectory(library.DirectoryPath);
        var oversized = Path.Combine(library.DirectoryPath, "state-20260101-000000.json");
        File.WriteAllText(oversized, new string(' ', StateSnapshotFileStore.MaxFileBytes + 1));

        var outcome = library.Restore(oversized, new StateRestoreOptions());

        Assert.False(outcome.SnapshotLoaded);
        Assert.Contains("上限", outcome.LoadError);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
        Assert.Empty(rig.Ifeo.SetCalls);
    }

    // ---- 基线消费（FEAT-20）：RestoreBaseline 只是把最新基线快照喂给既有按路径恢复 ----

    private static StateSnapshotCapture CreateCapture(TestRig rig) =>
        new(rig.SettingsStore, rig.Ifeo, rig.Wmi, rig.PowerAdapter);

    /// <summary>按 FEAT-14 闸的同一管线捕获一份基线快照（写入 <c>state-baseline-*.json</c>）。</summary>
    private static void SeedBaseline(TestRig rig, StateSnapshotFileStore files)
    {
        Directory.CreateDirectory(files.DirectoryPath);
        Assert.True(files.Write(CreateCapture(rig).Capture(), files.BaselinePath()).Succeeded, "写入基线快照失败");
    }

    [Fact]
    public void BaselineRestore_WithoutBaseline_FailsHonestlyWithoutWrites()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);

        var outcome = library.RestoreBaseline(new StateRestoreOptions());

        Assert.False(outcome.SnapshotLoaded);
        Assert.Null(outcome.Restore);
        Assert.Contains("基线快照", outcome.LoadError);
        // 没有基线可恢复时零写入：任何本工具对象都不被触碰，绝不退回"按当前配置猜"。
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Empty(rig.Ifeo.RemoveCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Empty(rig.Wmi.RemoveCalls);
        Assert.Empty(rig.PowerAdapter.SetActiveCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
    }

    [Fact]
    public void BaselineRestore_ConsumesLatestBaseline_ThroughExistingRestorePath()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        SeedBaseline(rig, CreateBaselineFiles(rig));
        Assert.NotNull(library.FindBaselinePath());

        // 基线捕获后系统继续漂移：IFEO 值被移除、反作弊订阅被拆除。
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        rig.Wmi.States.Remove(KnownIdentifiers.AntiCheatWmiFilterName);

        var outcome = library.RestoreBaseline(new StateRestoreOptions(DryRun: false));

        Assert.True(outcome.SnapshotLoaded);
        Assert.True(outcome.Restore!.Succeeded, Describe(outcome.Restore));
        var setCall = Assert.Single(rig.Ifeo.SetCalls);
        Assert.Equal("gameA.exe", setCall.Process);
        Assert.Contains(rig.Wmi.CreateCalls, r => r.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.True(rig.Wmi.States.ContainsKey(KnownIdentifiers.AntiCheatWmiFilterName));
        // 恢复不消费基线文件本身（FEAT-14 保留豁免）：下次"回到一键前"仍然可用。
        Assert.NotNull(library.FindBaselinePath());
    }

    [Fact]
    public void BaselineRestore_DryRun_PlansOnlyWithoutWrites()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        SeedBaseline(rig, CreateBaselineFiles(rig));
        rig.Ifeo.Seed("gameA.exe", IfeoFacts("gameA.exe", cpuValue: null, ioValue: null, ownedBackup: false));
        rig.Wmi.States.Remove(KnownIdentifiers.AntiCheatWmiFilterName);

        var outcome = library.RestoreBaseline(new StateRestoreOptions(DryRun: true));

        Assert.True(outcome.SnapshotLoaded);
        Assert.True(outcome.Restore!.PlannedCount > 0);
        Assert.DoesNotContain(outcome.Restore.Items, item => item.Status == StateRestoreItemStatus.Executed);
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
    }

    [Fact]
    public void BaselineRestore_CorruptBaselineFile_IsLoadFailedWithoutWrites()
    {
        var rig = CreateRig();
        var library = CreateLibrary(rig);
        var files = CreateBaselineFiles(rig);
        Directory.CreateDirectory(files.DirectoryPath);
        File.WriteAllText(files.BaselinePath(), "{ not json");

        var outcome = library.RestoreBaseline(new StateRestoreOptions());

        Assert.False(outcome.SnapshotLoaded);
        Assert.Null(outcome.Restore);
        Assert.Contains("解析", outcome.LoadError);
        Assert.Empty(rig.Ifeo.SetCalls);
        Assert.Empty(rig.Wmi.CreateCalls);
        Assert.Equal(0, rig.SettingsStore.SaveCalls);
    }

    // ---- 替身与夹具 ----

    private sealed class TestRig : IDisposable
    {
        public TestRig(string directory, string workerPath = @"C:\GameOptimizer\Worker\GameOptimizer.Worker.exe")
        {
            Locations = new FakeGameDataLocations(directory);
            SettingsStore = new FakeSettingsStore
            {
                // SET-03：写前备份由设置存储的写入工作单元完成，替身按机器级配置路径模拟。
                FilePath = Locations.GamesJsonPath,
            };
            Ifeo = new FakeIfeoStore();
            Wmi = new FakeWmiManager();
            PowerAdapter = new FakePowerPlanAdapter();
            PowerState = new FakePowerPlanStateStore();
            Service = new StateSnapshotService(
                SettingsStore,
                Ifeo,
                Wmi,
                new PowerPlanService(PowerAdapter, PowerState),
                PowerAdapter,
                Locations,
                new WorkerInstallation(workerPath));
        }

        public FakeGameDataLocations Locations { get; }
        public FakeSettingsStore SettingsStore { get; }
        public FakeIfeoStore Ifeo { get; }
        public FakeWmiManager Wmi { get; }
        public FakePowerPlanAdapter PowerAdapter { get; }
        public FakePowerPlanStateStore PowerState { get; }
        public StateSnapshotService Service { get; }

        public void Dispose()
        {
        }
    }

    private sealed class FakeGameDataLocations(string root) : IGameDataLocations
    {
        public string DataDirectory => root;
        public string GamesJsonPath => Path.Combine(root, "games.json");
        public string ProfilesJsonPath => Path.Combine(root, "profiles.json");
        public string LogsDirectory => Path.Combine(root, "logs");
        public string GuiLogPath => Path.Combine(root, "logs", "gui.log");
        public string WorkerLogPath => Path.Combine(root, "logs", "worker.log");
        public string OptimizationEventsPath => Path.Combine(root, "logs", "optimize-events.jsonl");
    }

    private sealed class FakeSettingsStore : IGameSettingsStore
    {
        public SettingsLoadResult LoadResult { get; set; } = new() { Settings = DefaultSettings.Create() };

        /// <summary>保存后的配置成为新的读取结果（模拟真实存储：恢复写回后核对读到的就是它）。</summary>
        public OptimizerSettings? Saved { get; private set; }
        public int SaveCalls { get; private set; }
        public SettingsSaveResult NextSaveResult { get; set; } = SettingsSaveResult.Ok;

        /// <summary>机器级配置的所在路径（SET-03：写入工作单元的写前备份按它复制现文件）。</summary>
        public string? FilePath { get; set; }

        public SettingsLoadResult Load() =>
            Saved is not null ? new SettingsLoadResult { Settings = Saved } : LoadResult;

        public SettingsSaveResult Save(OptimizerSettings settings)
        {
            SaveCalls++;
            Saved = settings;
            return NextSaveResult;
        }

        /// <summary>与真实存储同语义：备份在写入前完成，失败即取消写回。</summary>
        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
        {
            if (string.IsNullOrEmpty(options.BackupReason) || FilePath is null || !File.Exists(FilePath))
            {
                return Save(settings);
            }

            try
            {
                var backupPath = $"{FilePath}.{options.BackupReason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                File.Copy(FilePath, backupPath, overwrite: true);
                // 与真实存储一致：写入阶段失败时备份可能已写成，路径照样返回。
                return Save(settings) with { BackupPath = backupPath };
            }
            catch (Exception ex)
            {
                SaveCalls++;
                return SettingsSaveResult.Fail($"备份 games.json 失败：{ex.Message}") with { BackupFailed = true };
            }
        }
    }

    private sealed class FakeIfeoStore : IProcessPriorityStore
    {
        private readonly Dictionary<string, GamePriorityStatus> _states = new(StringComparer.OrdinalIgnoreCase);

        public List<string> BackedUpNames { get; } = [];
        public List<(string Process, CpuPriority Cpu, IoPriority Io)> SetCalls { get; } = [];
        public List<string> RemoveCalls { get; } = [];
        public OperationResult NextSetResult { get; set; } = OperationResult.Ok;
        public PriorityRemovalResult NextRemoveResult { get; set; } = PriorityRemovalResult.Removed;

        public void Seed(string process, GamePriorityStatus status) => _states[process] = status;

        public GamePriorityStatus GetPriorityState(string processName) =>
            _states.TryGetValue(processName, out var state) ? state : new GamePriorityStatus { Process = processName };

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
        {
            SetCalls.Add((processName, cpu, io));
            _states[processName] = new GamePriorityStatus
            {
                Process = processName,
                CpuPresent = true,
                IoPresent = true,
                CpuValue = (int)cpu,
                IoValue = (int)io,
                OwnedBackup = true,
            };
            return NextSetResult;
        }

        public PriorityRemovalResult RemovePriority(string processName)
        {
            RemoveCalls.Add(processName);
            _states[processName] = new GamePriorityStatus { Process = processName };
            return NextRemoveResult;
        }

        public IReadOnlyList<string> GetBackedUpProcessNames() => BackedUpNames;
    }

    private sealed class FakeWmiManager : IWmiSubscriptionManager
    {
        public Dictionary<string, WmiSubscriptionState> States { get; } = new();
        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];
        public List<(string Filter, string Consumer)> RemoveCalls { get; } = [];
        public bool ThrowOnInspect { get; set; }
        public WmiOperationResult NextCreateResult { get; set; } = WmiOperationResult.Ok;
        public WmiOperationResult NextRemoveResult { get; set; } = WmiOperationResult.Ok;

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            if (ThrowOnInspect)
            {
                throw new InvalidOperationException("注入的 WMI 查询失败");
            }

            return States.TryGetValue(filterName, out var state)
                ? state
                : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
        }

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls.Add(request);
            States[request.FilterName] = new WmiSubscriptionState
            {
                FilterName = request.FilterName,
                ConsumerName = request.ConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = request.Query,
                ConsumerCommandLine = request.ConsumerCommandLineTemplate,
            };
            return NextCreateResult;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            States.Remove(filterName);
            return NextRemoveResult;
        }
    }

    private sealed class FakePowerPlanAdapter : IPowerPlanAdapter
    {
        public List<PowerPlanScheme> Schemes { get; set; } = [];
        public string? ActiveSchemeGuid { get; set; }
        public bool ThrowOnList { get; set; }
        public List<string> SetActiveCalls { get; } = [];
        public List<string> DeletedSchemes { get; } = [];

        public PowerPlanListResult ListSchemes()
        {
            if (ThrowOnList)
            {
                throw new InvalidOperationException("注入的电源方案枚举失败");
            }

            return new PowerPlanListResult(true, null, Schemes);
        }

        public PowerPlanGuidResult GetActiveScheme() => new(true, 0, ActiveSchemeGuid);

        public PowerPlanGuidResult DuplicateScheme(string templateGuid, string? newSchemeGuid = null)
        {
            var guid = newSchemeGuid ?? Guid.NewGuid().ToString();
            Schemes.Add(new PowerPlanScheme(guid, "复制的方案", IsActive: false));
            return new PowerPlanGuidResult(true, 0, guid);
        }

        public PowerPlanStepResult RenameScheme(string schemeGuid, string name)
        {
            var index = Schemes.FindIndex(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                Schemes[index] = Schemes[index] with { Name = name };
            }

            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult SetActiveScheme(string schemeGuid)
        {
            SetActiveCalls.Add(schemeGuid);
            ActiveSchemeGuid = schemeGuid;
            Schemes = Schemes
                .Select(s => s with { IsActive = string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase) })
                .ToList();
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanStepResult DeleteScheme(string schemeGuid)
        {
            DeletedSchemes.Add(schemeGuid);
            Schemes.RemoveAll(s => string.Equals(s.Guid, schemeGuid, StringComparison.OrdinalIgnoreCase));
            return PowerPlanStepResult.Ok;
        }

        public PowerPlanSettingsApplyResult ApplyOptimizationSettings(string schemeGuid) => PowerPlanSettingsApplyResult.Ok;
    }

    private sealed class FakePowerPlanStateStore : IPowerPlanStateStore
    {
        public string? PreviousActiveSchemeGuid { get; set; }
        public string? SavedPreviousActiveSchemeGuid { get; private set; }

        public string? GetPreviousActiveSchemeGuid() => PreviousActiveSchemeGuid;

        public void SavePreviousActiveSchemeGuid(string guid) => SavedPreviousActiveSchemeGuid = guid;

        public void ClearPreviousActiveSchemeGuid() => PreviousActiveSchemeGuid = null;
    }
}
