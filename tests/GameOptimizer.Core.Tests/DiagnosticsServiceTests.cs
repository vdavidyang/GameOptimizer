using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 只读诊断聚合用例回归（FEAT-04）：分节容错（任一节失败只影响该节、报告仍完整产出并如实
/// 标注失败原因）、系统能力判定的结构化报告、Worker 可达性与配置来源/警告的携带，
/// 以及"全程只读"的边界锁定。全部检查面为内存假件，不触碰 WMI / 注册表 / 文件系统。
/// </summary>
public sealed class DiagnosticsServiceTests
{
    private static readonly string TempRoot =
        Path.Combine(Path.GetTempPath(), $"GameOptimizer.DiagnosticsTests.{Guid.NewGuid():N}");

    [Fact]
    public void Report_AllSectionsHealthy_ProducesCompleteReport()
    {
        var store = new FakePriorityStore();
        store.BackedUp.Add("game1.exe");
        var settings = new FakeSettingsStore();
        var workerPath = Path.Combine(TempRoot, "Worker", "GameOptimizer.Worker.exe");
        var service = CreateService(
            priorityStore: store,
            settingsStore: settings,
            workerPath: workerPath, // 真实存在的目录内文件探测目标
            wmiInspector: FakeWmiInspector.Matching(settings, workerPath));

        var report = service.GetReport();

        Assert.Matches(@"^\d+\.\d+\.\d+$", report.Version);
        Assert.False(string.IsNullOrEmpty(report.UserName));
        Assert.InRange(report.GeneratedAt, DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddMinutes(1));
        Assert.Equal(TempRoot, report.DataDirectory);
        Assert.True(report.System.QuerySucceeded);
        Assert.Equal(8, report.System.Value!.LogicalProcessorCount);
        Assert.False(report.System.Value.Exceeds64LogicalProcessors);
        Assert.True(report.PowerSupply.QuerySucceeded);
        Assert.Equal(PowerSupplyState.Ac, report.PowerSupply.Value!.State);
        Assert.True(report.ProcessorTopology.QuerySucceeded);
        Assert.False(report.ProcessorTopology.Value!.IsHybrid);
        Assert.True(report.AntiCheatWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, report.AntiCheatWmi.ContentCompleteness);
        Assert.True(report.GameAffinityWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, report.GameAffinityWmi.ContentCompleteness);
        // FEAT-13：启动激活订阅在同一份报告中呈现，内容归属与另两条同一套归类。
        Assert.True(report.GameLaunchWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, report.GameLaunchWmi.ContentCompleteness);
        // FEAT-27：退出还原订阅纳入同一份报告，内容归属与另几条同一套归类。
        Assert.True(report.GameExitWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, report.GameExitWmi.ContentCompleteness);
        Assert.True(report.PowerPlan.Exists && report.PowerPlan.IsActive == true);
        Assert.True(report.IfeoBackups.QuerySucceeded);
        Assert.Equal(["game1.exe"], report.IfeoBackups.Value);
        Assert.True(report.IfeoOwnership.QuerySucceeded);
        Assert.True(report.IfeoOwnership.Value!.ConfigUsable);
        Assert.Equal(2, report.IfeoOwnership.Value.Priorities.Count);
        Assert.True(report.Worker.QuerySucceeded);
        Assert.NotNull(report.Worker.Value!.ExePath);
        Assert.True(report.DataDirectoryAcl.Hardened);
        Assert.True(report.Settings.QuerySucceeded);
        Assert.Equal(SettingsSource.File, report.Settings.Value!.Source);
        Assert.Equal(2, report.Settings.Value.GameCount);
        Assert.Equal(1, report.Settings.Value.AntiCheatCount);
    }

    // ---- FEAT-07 冲突检测：WMI 订阅内容归属归类 ----

    [Fact]
    public void Report_CallbackPointsAtOtherWorker_ClassifiesForeign()
    {
        // 现网订阅回调指向旧安装路径（FEAT-07 的"回调指向非当前 Worker"冲突形态）。
        var foreignCommandLine = $@"""D:\OldInstall\Worker\GameOptimizer.Worker.exe"" {KnownIdentifiers.WorkerCommandOptimizeAntiCheat}";
        var inspector = FakeWmiInspector.With(
            (KnownIdentifiers.AntiCheatWmiFilterName, (FilterQuery: "SELECT * FROM Win32_ProcessStartTrace", CommandLine: (string?)foreignCommandLine)));

        var report = CreateService(wmiInspector: inspector).GetReport();

        Assert.True(report.AntiCheatWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Foreign, report.AntiCheatWmi.ContentCompleteness);
    }

    [Fact]
    public void Report_SameNameForeignWql_ClassifiesForeign()
    {
        // 其他工具用本工具的固定对象名写入同名订阅（WQL 不是当前配置生成的）。
        var inspector = FakeWmiInspector.With(
            (KnownIdentifiers.AntiCheatWmiFilterName, (FilterQuery: (string?)"SELECT * FROM SomeOtherTool", CommandLine: (string?)"other.exe")));

        var report = CreateService(wmiInspector: inspector).GetReport();

        Assert.True(report.AntiCheatWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Foreign, report.AntiCheatWmi.ContentCompleteness);
    }

    [Fact]
    public void Report_GameExitForeignWql_ClassifiesForeign()
    {
        // FEAT-27：退出还原订阅的分节与另几条同一套归类 —— 同名订阅 / 旧内容归为 Foreign。
        var inspector = FakeWmiInspector.With(
            (KnownIdentifiers.GameExitWmiFilterName, (FilterQuery: (string?)"SELECT * FROM SomeOtherTool", CommandLine: (string?)"other.exe")));

        var report = CreateService(wmiInspector: inspector).GetReport();

        Assert.True(report.GameExitWmi.IsComplete);
        Assert.Equal(WmiSubscriptionCompleteness.Foreign, report.GameExitWmi.ContentCompleteness);
    }

    [Fact]
    public void Report_GameExitQueryFailure_IsolatedToItsSection()
    {
        // 分节容错：仅退出还原分节查询失败，其余分节照常产出（FEAT-27 新分节沿用同一纪律）。
        var inspector = new FakeWmiInspector { FailingFilter = KnownIdentifiers.GameExitWmiFilterName };

        var report = CreateService(wmiInspector: inspector).GetReport();

        Assert.False(report.GameExitWmi.QuerySucceeded);
        Assert.False(string.IsNullOrEmpty(report.GameExitWmi.Error));
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.GameAffinityWmi.QuerySucceeded);
        Assert.True(report.GameLaunchWmi.QuerySucceeded);
    }

    [Fact]
    public void Report_ConfigUnusable_WmiStaysUnclassifiedAndOwnershipSkipped()
    {
        // CFG-01：配置存在但损坏 → 兜底列表只是展示值，内容归类与归属检查都不做
        // （按兜底列表归类会把"读取失败"误报成"内容冲突"）。
        var settings = new FakeSettingsStore
        {
            Result = new SettingsLoadResult
            {
                Settings = DefaultSettings.Create(),
                Source = SettingsSource.Defaults,
                Outcome = SettingsLoadOutcome.Corrupt,
                FallbackReason = "games.json 解析失败",
            },
        };
        var inspector = FakeWmiInspector.With(
            (KnownIdentifiers.AntiCheatWmiFilterName, (FilterQuery: (string?)"外部内容", CommandLine: (string?)"other.exe")));

        var report = CreateService(wmiInspector: inspector, settingsStore: settings).GetReport();

        Assert.True(report.AntiCheatWmi.IsComplete);
        Assert.Null(report.AntiCheatWmi.ContentCompleteness);
        Assert.True(report.GameAffinityWmi.IsComplete);
        Assert.Null(report.GameAffinityWmi.ContentCompleteness);
        Assert.True(report.IfeoOwnership.QuerySucceeded);
        Assert.False(report.IfeoOwnership.Value!.ConfigUsable);
        Assert.Empty(report.IfeoOwnership.Value.Priorities);
        // 配置分节照常产出并标注损坏。
        Assert.True(report.Settings.QuerySucceeded);
        Assert.Equal(SettingsLoadOutcome.Corrupt, report.Settings.Value!.Outcome);
    }

    [Fact]
    public void Report_MissingConfig_StillClassifiesAgainstBuiltinDefaults()
    {
        // Missing = 内置默认就是机器基线（CFG-01）：允许作为归类依据。
        var settings = new FakeSettingsStore
        {
            Result = new SettingsLoadResult
            {
                Settings = new OptimizerSettings
                {
                    Games = [new GameDefinition { Name = "g", Process = "game1.exe" }],
                    AntiCheat = [new AntiCheatDefinition { Name = "反作弊", Process = "sguard.exe" }],
                },
                Source = SettingsSource.Defaults,
                Outcome = SettingsLoadOutcome.Missing,
                FallbackReason = "配置文件缺失",
            },
        };
        var inspector = FakeWmiInspector.Matching(settings, Path.Combine(TempRoot, "Worker", "GameOptimizer.Worker.exe"));

        var report = CreateService(wmiInspector: inspector, settingsStore: settings).GetReport();

        Assert.Equal(WmiSubscriptionCompleteness.Complete, report.AntiCheatWmi.ContentCompleteness);
        Assert.True(report.IfeoOwnership.Value!.ConfigUsable);
    }

    // ---- FEAT-07 冲突检测：IFEO 归属（外部值 / 漂移） ----

    [Fact]
    public void Report_IfeoOwnership_ClassifiesEachConfiguredGame()
    {
        var store = new FakePriorityStore();
        // game1：本工具写入且与配置一致（cpu=3 / io=3）→ Owned。
        store.States["game1.exe"] = new GamePriorityStatus
        {
            Process = "game1.exe", CpuPresent = true, IoPresent = true, CpuValue = 3, IoValue = 3, OwnedBackup = true,
        };
        // game2：现网有值但无本工具备份 → Foreign（其他工具或用户手写）。
        store.States["game2.exe"] = new GamePriorityStatus
        {
            Process = "game2.exe", CpuPresent = true, IoPresent = false, CpuValue = 2, OwnedBackup = false,
        };
        // sguard.exe 是反作弊项，不进 IFEO 归属分节（IFEO 只覆盖 games 列表）。

        var report = CreateService(priorityStore: store).GetReport();

        var section = report.IfeoOwnership;
        Assert.True(section.QuerySucceeded);
        Assert.True(section.Value!.ConfigUsable);
        Assert.Equal(2, section.Value.Priorities.Count);
        Assert.Equal(IfeoPriorityOwnership.Owned, section.Value.Priorities[0].Ownership);
        Assert.Equal(IfeoPriorityOwnership.Foreign, section.Value.Priorities[1].Ownership);
    }

    [Fact]
    public void Report_IfeoOwnership_DriftAndPerEntryFailure_AreIsolated()
    {
        var store = new FakePriorityStore();
        // 有备份但值与当前配置不一致 → Drift。
        store.States["game1.exe"] = new GamePriorityStatus
        {
            Process = "game1.exe", CpuPresent = true, IoPresent = true, CpuValue = 1, IoValue = 3, OwnedBackup = true,
        };
        store.ThrowingProcess = "game2.exe";

        var report = CreateService(priorityStore: store).GetReport();

        var priorities = report.IfeoOwnership.Value!.Priorities;
        Assert.Equal(2, priorities.Count);
        Assert.Equal(IfeoPriorityOwnership.Drift, priorities[0].Ownership);
        Assert.False(priorities[1].QuerySucceeded);
        Assert.Equal("注入的注册表查询失败", priorities[1].Error);
    }

    [Fact]
    public void Report_WmiInspectorFailure_IsolatedToItsOwnSection()
    {
        var inspector = new FakeWmiInspector();
        // 只让反作弊订阅的查询失败：同一次检查里相关性订阅的分节必须不受影响。
        inspector.FailingFilter = KnownIdentifiers.AntiCheatWmiFilterName;

        var report = CreateService(wmiInspector: inspector).GetReport();

        Assert.False(report.AntiCheatWmi.QuerySucceeded);
        Assert.Equal("注入的 WMI 查询失败", report.AntiCheatWmi.Error);
        Assert.True(report.GameAffinityWmi.QuerySucceeded);
        Assert.True(report.GameAffinityWmi.IsComplete);
        // 其余分节照常产出。
        Assert.True(report.System.QuerySucceeded);
        Assert.True(report.PowerPlan.QuerySucceeded);
        Assert.True(report.IfeoBackups.QuerySucceeded);
        Assert.True(report.DataDirectoryAcl.Hardened);
        Assert.True(report.Settings.QuerySucceeded);
    }

    [Fact]
    public void Report_PowerPlanInspectorThrows_IsolatedToItsSection()
    {
        var powerPlan = new FakePowerPlanInspector { Throwing = new InvalidOperationException("注入的电源查询失败") };

        var report = CreateService(powerPlanInspector: powerPlan).GetReport();

        Assert.False(report.PowerPlan.QuerySucceeded);
        Assert.Equal("注入的电源查询失败", report.PowerPlan.Error);
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.System.QuerySucceeded);
        Assert.True(report.IfeoBackups.QuerySucceeded);
        Assert.True(report.Settings.QuerySucceeded);
        Assert.True(report.DataDirectoryAcl.QuerySucceeded);
    }

    [Fact]
    public void Report_IfeoBackupEnumerationThrows_IsolatedToItsSection()
    {
        var store = new FakePriorityStore { EnumeratingThrowing = new InvalidOperationException("注入的备份枚举失败") };

        var report = CreateService(priorityStore: store).GetReport();

        Assert.False(report.IfeoBackups.QuerySucceeded);
        Assert.Equal("注入的备份枚举失败", report.IfeoBackups.Error);
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.PowerPlan.QuerySucceeded);
        Assert.True(report.System.QuerySucceeded);
        Assert.True(report.Settings.QuerySucceeded);
    }

    [Fact]
    public void Report_SystemInfoThrows_IsolatedToItsSection()
    {
        var system = new FakeSystemInfo { Throwing = new InvalidOperationException("注入的查询失败") };

        var report = CreateService(systemInformation: system).GetReport();

        Assert.False(report.System.QuerySucceeded);
        Assert.Equal("注入的查询失败", report.System.Error);
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.PowerPlan.QuerySucceeded);
        Assert.True(report.IfeoBackups.QuerySucceeded);
        Assert.True(report.Worker.QuerySucceeded);
        Assert.True(report.DataDirectoryAcl.QuerySucceeded);
        Assert.True(report.Settings.QuerySucceeded);
    }

    /// <summary>PWR-04：供电 / 拓扑查询失败只隔离到各自分节，报告其余部分照常产出。</summary>
    [Fact]
    public void Report_HardwareInspectorThrows_IsolatedToItsOwnSections()
    {
        var hardware = new FakeHardwareInspector
        {
            PowerSupplyThrowing = new InvalidOperationException("注入的供电查询失败"),
            TopologyThrowing = new InvalidOperationException("注入的拓扑查询失败"),
        };

        var report = CreateService(hardwareInspector: hardware).GetReport();

        Assert.False(report.PowerSupply.QuerySucceeded);
        Assert.Equal("注入的供电查询失败", report.PowerSupply.Error);
        Assert.False(report.ProcessorTopology.QuerySucceeded);
        Assert.Equal("注入的拓扑查询失败", report.ProcessorTopology.Error);
        Assert.True(report.System.QuerySucceeded);
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.PowerPlan.QuerySucceeded);
        Assert.True(report.Settings.QuerySucceeded);
    }

    [Fact]
    public void Report_SettingsStoreThrows_IsolatedToItsSection()
    {
        var settings = new FakeSettingsStore { Throwing = new InvalidOperationException("注入的配置读取失败") };

        var report = CreateService(settingsStore: settings).GetReport();

        Assert.False(report.Settings.QuerySucceeded);
        Assert.Equal("注入的配置读取失败", report.Settings.Error);
        Assert.True(report.System.QuerySucceeded);
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.PowerPlan.QuerySucceeded);
        Assert.True(report.IfeoBackups.QuerySucceeded);
        Assert.True(report.DataDirectoryAcl.QuerySucceeded);
    }

    [Fact]
    public void Report_AclInspectorThrows_IsolatedToItsSection()
    {
        var acl = new FakeAclInspector { Throwing = new InvalidOperationException("注入的 ACL 查询失败") };

        var report = CreateService(aclInspector: acl).GetReport();

        Assert.False(report.DataDirectoryAcl.QuerySucceeded);
        Assert.Equal("注入的 ACL 查询失败", report.DataDirectoryAcl.Error);
        Assert.False(report.DataDirectoryAcl.Hardened);
        Assert.True(report.System.QuerySucceeded);
        Assert.True(report.AntiCheatWmi.QuerySucceeded);
        Assert.True(report.PowerPlan.QuerySucceeded);
        Assert.True(report.Settings.QuerySucceeded);
    }

    [Fact]
    public void Report_WorkerReachability_ReflectsFilePresence()
    {
        var existingFile = Path.Combine(TempRoot, "worker-present.exe");
        Directory.CreateDirectory(TempRoot);
        File.WriteAllText(existingFile, "stub");
        try
        {
            var present = CreateService(workerPath: existingFile).GetReport();
            Assert.True(present.Worker.Value!.Exists);
            Assert.Equal(existingFile, present.Worker.Value.ExePath);

            var absent = CreateService(workerPath: Path.Combine(TempRoot, "missing-worker.exe")).GetReport();
            Assert.False(absent.Worker.Value!.Exists);
        }
        finally
        {
            File.Delete(existingFile);
        }
    }

    [Fact]
    public void Report_Exceeds64LogicalProcessors_IsReportedStructurally()
    {
        var over = CreateService(systemInformation: new FakeSystemInfo { Count = 128 }).GetReport();
        Assert.True(over.System.Value!.Exceeds64LogicalProcessors);

        var atLimit = CreateService(systemInformation: new FakeSystemInfo { Count = 64 }).GetReport();
        Assert.False(atLimit.System.Value!.Exceeds64LogicalProcessors);
    }

    [Fact]
    public void Report_SettingsFallback_CarriesSourceReasonWarningsAndCounts()
    {
        var settings = new FakeSettingsStore
        {
            Result = new SettingsLoadResult
            {
                Settings = new OptimizerSettings { Games = [new GameDefinition { Name = "g", Process = "g.exe" }] },
                Source = SettingsSource.Defaults,
                Outcome = SettingsLoadOutcome.Missing,
                FallbackReason = "配置文件缺失",
                Warnings = ["第 3 项无效，已跳过"],
            },
        };

        var report = CreateService(settingsStore: settings).GetReport();

        var section = report.Settings.Value!;
        Assert.Equal(SettingsSource.Defaults, section.Source);
        Assert.Equal(SettingsLoadOutcome.Missing, section.Outcome);
        Assert.Equal("配置文件缺失", section.FallbackReason);
        Assert.Equal(["第 3 项无效，已跳过"], section.Warnings);
        Assert.Equal(1, section.GameCount);
        Assert.Equal(0, section.AntiCheatCount);
    }

    [Fact]
    public void Report_ReadsNoSystemWrites()
    {
        var priorityStore = new FakePriorityStore();
        var settingsStore = new FakeSettingsStore();

        CreateService(priorityStore: priorityStore, settingsStore: settingsStore).GetReport();

        // 全程只读：IFEO 写入 / 移除与配置保存一概不发生。
        Assert.Equal(0, priorityStore.SetCalls);
        Assert.Equal(0, priorityStore.RemoveCalls);
        Assert.Equal(0, settingsStore.SaveCalls);
    }

    private static DiagnosticsService CreateService(
        FakeWmiInspector? wmiInspector = null,
        FakePowerPlanInspector? powerPlanInspector = null,
        FakePriorityStore? priorityStore = null,
        FakeSystemInfo? systemInformation = null,
        FakeHardwareInspector? hardwareInspector = null,
        FakeSettingsStore? settingsStore = null,
        FakeAclInspector? aclInspector = null,
        string? workerPath = null,
        IOptimizationEventLog? eventLog = null) => new(
            wmiInspector ?? new FakeWmiInspector(),
            powerPlanInspector ?? new FakePowerPlanInspector(),
            priorityStore ?? new FakePriorityStore(),
            systemInformation ?? new FakeSystemInfo(),
            hardwareInspector ?? new FakeHardwareInspector(),
            settingsStore ?? new FakeSettingsStore(),
            new TestLocations(),
            aclInspector ?? new FakeAclInspector(),
            // FEAT-29：系统体检分节的替身（默认"未设置"事实；体检矩阵由 SystemHealthCheckServiceTests 专测）。
            new SystemHealthCheckService(new FakeSystemHealthProbe()),
            new WorkerInstallation(workerPath ?? Path.Combine(TempRoot, "Worker", "GameOptimizer.Worker.exe")),
            eventLog);


    /// <summary>FEAT-32：报告的 [IFEO 归属] 分节携带最近一次自愈行（事件记录尾部聚合；无自愈行时该字段为 null）。</summary>
    [Fact]
    public void GetReport_IfeoOwnershipCarriesLastRepairNote()
    {
        var eventsPath = Path.Combine(TempRoot, $"events-{Guid.NewGuid():N}.jsonl");
        var eventLog = new JsonOptimizationEventLog(eventsPath);
        var now = DateTimeOffset.Now;
        _ = eventLog.Append(
        [
            new(now, KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, "a.exe", 0, OperationStatus.Succeeded),
            new(now.AddSeconds(1), KnownIdentifiers.OptimizationEventOperationIfeoDriftRepair, "b.exe", 0, OperationStatus.Failed),
            new(now.AddSeconds(2), KnownIdentifiers.WorkerCommandOptimizeAntiCheat, "x", 0, OperationStatus.Succeeded),
        ]);

        var report = CreateService(eventLog: eventLog).GetReport();

        Assert.True(report.IfeoOwnership.QuerySucceeded);
        Assert.NotNull(report.IfeoOwnership.Value!.LastRepairNote);
        Assert.Contains("重写 1 项", report.IfeoOwnership.Value.LastRepairNote);
        Assert.Contains("失败 1 项", report.IfeoOwnership.Value.LastRepairNote);

        // 无自愈行的记录：分节里不出现该行（LastRepairNote 为 null）。
        var empty = CreateService(eventLog: new JsonOptimizationEventLog(
            Path.Combine(TempRoot, $"events-{Guid.NewGuid():N}.jsonl"))).GetReport();
        Assert.Null(empty.IfeoOwnership.Value!.LastRepairNote);
    }

    private sealed class FakeSystemHealthProbe : ISystemHealthProbe
    {
        public SystemHealthProbeFacts ReadFacts() => new();
    }

    private sealed class FakeWmiInspector : IWmiSubscriptionInspector
    {
        /// <summary>仅该 filter 名的查询失败（分节隔离现场）。</summary>
        public string? FailingFilter { get; set; }

        public Exception? Throwing { get; set; }

        /// <summary>按 filter 名给出现网内容（WQL / 回调命令行）；未给出的 filter 齐全但内容为空。</summary>
        private readonly Dictionary<string, (string? Query, string? CommandLine)> _content = [];

        public FakeWmiInspector()
        {
        }

        public static FakeWmiInspector With(params (string Filter, (string? Query, string? CommandLine) Content)[] entries)
        {
            var inspector = new FakeWmiInspector();
            foreach (var (filter, content) in entries)
            {
                inspector._content[filter] = content;
            }

            return inspector;
        }

        /// <summary>四条订阅的内容都与当前配置期望一致（健康现场；两条 opt-in 订阅默认关、开启时同形核对 —— FEAT-27）。</summary>
        public static FakeWmiInspector Matching(FakeSettingsStore settings, string workerPath) => With(
            (KnownIdentifiers.AntiCheatWmiFilterName,
                (AntiCheatSubscriptionService.BuildQuery(settings.Result.Settings.AntiCheat),
                 WorkerCallbackCommand.Create(workerPath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat).CommandLine)),
            (KnownIdentifiers.GameAffinityWmiFilterName,
                (GameAffinitySubscriptionService.BuildQuery(settings.Result.Settings.Games),
                 WorkerCallbackCommand.Create(workerPath, KnownIdentifiers.WorkerCommandOptimizeGameAffinity).CommandLine)),
            (KnownIdentifiers.GameExitWmiFilterName,
                (GameExitSubscriptionService.BuildQuery(settings.Result.Settings.Games),
                 WorkerCallbackCommand.Create(workerPath, KnownIdentifiers.WorkerCommandRestorePowerPlan).CommandLine)),
            (KnownIdentifiers.GameLaunchWmiFilterName,
                (GameLaunchSubscriptionService.BuildQuery(settings.Result.Settings.Games),
                 WorkerCallbackCommand.Create(workerPath, KnownIdentifiers.WorkerCommandActivatePowerPlan).CommandLine)));

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            if (Throwing is not null || string.Equals(FailingFilter, filterName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("注入的 WMI 查询失败");
            }

            var (query, commandLine) = _content.TryGetValue(filterName, out var content) ? content : (null, null);
            return new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = query,
                ConsumerCommandLine = commandLine,
            };
        }
    }

    private sealed class FakePowerPlanInspector : IPowerPlanInspector
    {
        public Exception? Throwing { get; set; }

        public PowerPlanStatus GetStatus()
        {
            if (Throwing is not null)
            {
                throw Throwing;
            }

            return new PowerPlanStatus { Exists = true, Guid = KnownIdentifiers.GamePowerPlanGuid, IsActive = true };
        }
    }

    private sealed class FakePriorityStore : IProcessPriorityStore
    {
        public List<string> BackedUp { get; } = [];

        /// <summary>按进程名预置的现网 IFEO 事实（归属归类的输入）。</summary>
        public Dictionary<string, GamePriorityStatus> States { get; } = [];

        /// <summary>该进程名的 GetPriorityState 抛异常（逐条目失败隔离现场）。</summary>
        public string? ThrowingProcess { get; set; }

        public Exception? EnumeratingThrowing { get; set; }

        public int SetCalls { get; private set; }

        public int RemoveCalls { get; private set; }

        public OperationResult SetPriority(string processName, CpuPriority cpu, IoPriority io)
        {
            SetCalls++;
            return OperationResult.Ok;
        }

        public PriorityRemovalResult RemovePriority(string processName)
        {
            RemoveCalls++;
            return PriorityRemovalResult.NotOwned;
        }

        public GamePriorityStatus GetPriorityState(string processName)
        {
            if (string.Equals(ThrowingProcess, processName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("注入的注册表查询失败");
            }

            return States.TryGetValue(processName, out var state) ? state : new GamePriorityStatus { Process = processName };
        }

        public IReadOnlyList<string> GetBackedUpProcessNames()
        {
            if (EnumeratingThrowing is not null)
            {
                throw EnumeratingThrowing;
            }

            return [.. BackedUp];
        }
    }

    private sealed class FakeHardwareInspector : ISystemHardwareInspector
    {
        public PowerSupplyStatus PowerSupply { get; init; } = new()
        {
            State = PowerSupplyState.Ac,
            HasBattery = true,
            BatteryPercent = 100,
        };

        public ProcessorTopology Topology { get; init; } = new()
        {
            LogicalProcessorCount = 8,
            PhysicalCoreCount = 4,
            EfficiencyClasses = [0],
            PerformanceCoreCount = 4,
            ProcessorGroupCount = 1,
            MaxProcessorsPerGroup = 64,
            CurrentProcessAffinityMask = 0xFF,
            CurrentAffinityKnown = true,
        };

        public Exception? PowerSupplyThrowing { get; init; }

        public Exception? TopologyThrowing { get; init; }

        public PowerSupplyStatus GetPowerSupply() =>
            PowerSupplyThrowing is null ? PowerSupply : throw PowerSupplyThrowing;

        public ProcessorTopology GetProcessorTopology() =>
            TopologyThrowing is null ? Topology : throw TopologyThrowing;
    }

    private sealed class FakeSystemInfo : ISystemInformation
    {
        public int Count { get; init; } = 8;

        public Exception? Throwing { get; init; }

        public int GetLogicalProcessorCount()
        {
            if (Throwing is not null)
            {
                throw Throwing;
            }

            return Count;
        }
    }

    private sealed class FakeSettingsStore : IGameSettingsStore
    {
        public SettingsLoadResult Result { get; set; } = new()
        {
            Settings = new OptimizerSettings
            {
                Games =
                [
                    new GameDefinition { Name = "游戏一", Process = "game1.exe" },
                    new GameDefinition { Name = "游戏二", Process = "game2.exe" },
                ],
                AntiCheat = [new AntiCheatDefinition { Name = "反作弊", Process = "sguard.exe" }],
            },
            Source = SettingsSource.File,
        };

        public Exception? Throwing { get; set; }

        public int SaveCalls { get; private set; }

        public SettingsLoadResult Load()
        {
            if (Throwing is not null)
            {
                throw Throwing;
            }

            return Result;
        }

        public SettingsSaveResult Save(OptimizerSettings settings)
        {
            SaveCalls++;
            return SettingsSaveResult.Ok;
        }

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => Save(settings);
    }

    private sealed class FakeAclInspector : IDataDirectoryAclInspector
    {
        public Exception? Throwing { get; set; }

        public DataDirectoryAclStatus Inspect(IGameDataLocations locations)
        {
            if (Throwing is not null)
            {
                throw Throwing;
            }

            return new DataDirectoryAclStatus
            {
                DirectoryExists = true,
                InheritanceDisabled = true,
                SystemFullControl = true,
                AdministratorsFullControl = true,
                UsersReadOnly = true,
            };
        }
    }

    private sealed class TestLocations : IGameDataLocations
    {
        public string DataDirectory => TempRoot;

        public string GamesJsonPath => Path.Combine(TempRoot, "games.json");

        public string ProfilesJsonPath => Path.Combine(TempRoot, "profiles.json");

        public string LogsDirectory => Path.Combine(TempRoot, "logs");

        public string GuiLogPath => Path.Combine(LogsDirectory, "gui.log");

        public string WorkerLogPath => Path.Combine(LogsDirectory, "worker.log");

        public string OptimizationEventsPath => Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }
}
