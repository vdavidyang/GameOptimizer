using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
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
        var service = CreateService(
            priorityStore: store,
            settingsStore: settings,
            workerPath: AppContext.BaseDirectory); // 真实存在的目录内文件探测目标

        var report = service.GetReport();

        Assert.Matches(@"^\d+\.\d+\.\d+$", report.Version);
        Assert.False(string.IsNullOrEmpty(report.UserName));
        Assert.InRange(report.GeneratedAt, DateTimeOffset.Now.AddMinutes(-1), DateTimeOffset.Now.AddMinutes(1));
        Assert.Equal(TempRoot, report.DataDirectory);
        Assert.True(report.System.QuerySucceeded);
        Assert.Equal(8, report.System.Value!.LogicalProcessorCount);
        Assert.False(report.System.Value.Exceeds64LogicalProcessors);
        Assert.True(report.AntiCheatWmi.IsComplete);
        Assert.True(report.GameAffinityWmi.IsComplete);
        Assert.True(report.PowerPlan.Exists && report.PowerPlan.IsActive == true);
        Assert.True(report.IfeoBackups.QuerySucceeded);
        Assert.Equal(["game1.exe"], report.IfeoBackups.Value);
        Assert.True(report.Worker.QuerySucceeded);
        Assert.NotNull(report.Worker.Value!.ExePath);
        Assert.True(report.DataDirectoryAcl.Hardened);
        Assert.True(report.Settings.QuerySucceeded);
        Assert.Equal(SettingsSource.File, report.Settings.Value!.Source);
        Assert.Equal(2, report.Settings.Value.GameCount);
        Assert.Equal(1, report.Settings.Value.AntiCheatCount);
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
        FakeSettingsStore? settingsStore = null,
        FakeAclInspector? aclInspector = null,
        string? workerPath = null) => new(
            wmiInspector ?? new FakeWmiInspector(),
            powerPlanInspector ?? new FakePowerPlanInspector(),
            priorityStore ?? new FakePriorityStore(),
            systemInformation ?? new FakeSystemInfo(),
            settingsStore ?? new FakeSettingsStore(),
            new TestLocations(),
            aclInspector ?? new FakeAclInspector(),
            new WorkerInstallation(workerPath ?? Path.Combine(TempRoot, "Worker", "GameOptimizer.Worker.exe")));

    private sealed class FakeWmiInspector : IWmiSubscriptionInspector
    {
        /// <summary>仅该 filter 名的查询失败（分节隔离现场）。</summary>
        public string? FailingFilter { get; set; }

        public Exception? Throwing { get; set; }

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            if (Throwing is not null || string.Equals(FailingFilter, filterName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("注入的 WMI 查询失败");
            }

            return new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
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

        public GamePriorityStatus GetPriorityState(string processName) => new() { Process = processName };

        public IReadOnlyList<string> GetBackedUpProcessNames()
        {
            if (EnumeratingThrowing is not null)
            {
                throw EnumeratingThrowing;
            }

            return [.. BackedUp];
        }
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

        public string LogsDirectory => Path.Combine(TempRoot, "logs");

        public string GuiLogPath => Path.Combine(LogsDirectory, "gui.log");

        public string WorkerLogPath => Path.Combine(LogsDirectory, "worker.log");

        public string OptimizationEventsPath => Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }
}
