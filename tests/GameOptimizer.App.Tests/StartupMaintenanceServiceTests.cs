using GameOptimizer.App.Tests.TestInfrastructure;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.App.Tests;

/// <summary>
/// 启动维护编排折算矩阵（MAINT-11）：组合根外提的 <see cref="StartupMaintenanceService"/> 的
/// 导入 / 迁移 / 核对三步的结局折算与文案单源锁定 —— 全部经由内存假件，不触碰 WMI / 注册表 /
/// 真实机器级数据目录（导入候选经委托接缝注入，迁移走 Worker 缺失的既有安全门，零 WMI 访问）。
/// </summary>
public sealed class StartupMaintenanceServiceTests
{
    /// <summary>记录型 logger（折算矩阵断言的观察面）。</summary>
    private sealed class RecordingLogger : ILogger
    {
        private readonly List<(LogLevel Level, string Message)> _entries = [];

        public IReadOnlyList<(LogLevel Level, string Message)> Entries =>
            _entries.ToList();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            _entries.Add((logLevel, formatter(state, exception)));
    }

    private const string LegacyFileContent = """
        { "schemaVersion": 1, "games": [ { "Name": "旧配置游戏", "Process": "legacy-game.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
        """;

    private static string WriteLegacyFile(string directory, string fileName = "games.json")
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, fileName);
        File.WriteAllText(path, LegacyFileContent);
        return path;
    }

    private static StartupMaintenanceService CreateService(
        AppTestHarness harness,
        Func<IReadOnlyList<LegacySettingsCandidate>>? findCandidates = null)
    {
        // 迁移用例走 Worker 缺失的既有安全门（AppTestHarness.WorkerExePath 不存在）——
        // finder / remover 永不被调用，零 WMI 访问。
        var finder = new GameOptimizer.Windows.SystemInterop.LegacyWmiSubscriptionFinder();
        var migrator = new WmiLegacySubscriptionMigrator(harness.WmiManager, finder, finder, harness.SettingsStore);
        var importer = new LegacyUserSettingsImporter(harness.SettingsStore.FilePath, harness.SettingsStore);

        return new StartupMaintenanceService(
            importer,
            migrator,
            harness.Worker,
            harness.SettingsStore,
            harness.Reconciler,
            findCandidates ?? (() => []));
    }

    private static LegacySettingsCandidate InstallDirectoryCandidate(string filePath) =>
        new(filePath, "安装目录", File.GetLastWriteTimeUtc(filePath), LegacySettingsSource.InstallDirectory);

    // ---- 导入（旧版用户级配置 → 机器级配置；SEC-02 信任边界在导入器内） ----

    /// <summary>无候选（全新安装）：导入跳过并留痕，不写机器级配置。</summary>
    [Fact]
    public void Import_NoCandidates_LogsSkipWithoutWriting()
    {
        var harness = new AppTestHarness();
        var service = CreateService(harness);
        var logger = new RecordingLogger();

        service.ImportLegacyUserSettings(logger);

        Assert.Contains(logger.Entries, e => e.Message.Contains("旧版用户配置导入跳过"));
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    /// <summary>安装目录候选（可信来源）：导入执行并逐项折算来源 / 备份留痕。</summary>
    [Fact]
    public void Import_InstallDirectoryCandidate_PerformsAndLogsOriginsAndBackup()
    {
        var harness = new AppTestHarness();
        var tempDir = Path.Combine(Path.GetTempPath(), $"GameOptimizer.Maint11.{Guid.NewGuid():N}");
        try
        {
            var legacyPath = WriteLegacyFile(tempDir);
            var service = CreateService(harness, () => [InstallDirectoryCandidate(legacyPath)]);
            var logger = new RecordingLogger();

            service.ImportLegacyUserSettings(logger);

            Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information
                && e.Message.Contains("旧版用户配置导入完成：游戏 1 项"));
            Assert.Contains(logger.Entries, e => e.Message.Contains("旧配置条目来源") && e.Message.Contains("安装目录"));
            Assert.Contains(logger.Entries, e => e.Message.Contains("旧配置文件已备份保留"));
            Assert.Contains(harness.SettingsStore.Current.Games, g => g.Process == "legacy-game.exe");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    /// <summary>异常折算：候选探测抛出时按"导入未执行"留 Error，不影响后续迁移 / 核对步骤。</summary>
    [Fact]
    public void Import_CandidateProbeThrows_LogsErrorAndKeepsGoing()
    {
        var harness = new AppTestHarness();
        var service = CreateService(harness, () => throw new InvalidOperationException("探测失败（注入）"));
        var logger = new RecordingLogger();

        service.ImportLegacyUserSettings(logger);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error
            && e.Message.Contains("旧版用户配置导入未执行"));
        Assert.Equal(0, harness.SettingsStore.SaveCalls);
    }

    // ---- 迁移（MIG-01 安全门；App.Tests 走 Worker 缺失分支，零 WMI 访问） ----

    /// <summary>Worker 缺失（App.Tests 布景）：迁移如实失败并留 Error，绝不触碰 WMI。</summary>
    [Fact]
    public void Migrate_WorkerMissing_LogsFailureWithoutTouchingWmi()
    {
        var harness = new AppTestHarness();
        var service = CreateService(harness);
        var logger = new RecordingLogger();

        service.MigrateLegacyWmiSubscriptions(logger);

        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Error
            && e.Message.Contains("旧 WMI 订阅迁移失败"));
        Assert.Empty(harness.WmiManager.CreateCalls);
        Assert.Empty(harness.WmiManager.RemoveCalls);
    }

    // ---- 核对（RECON-01 协调器路径；文案单源 = FailureNotes / ChangedNotes） ----

    /// <summary>未开启订阅 + 配置可读：四条订阅逐条"一致（未修改）"，零写入（刻意差异位文案）。</summary>
    [Fact]
    public void Refresh_NoEnabledSubscriptions_LogsPerSubjectUnchangedLines()
    {
        var harness = new AppTestHarness();
        var service = CreateService(harness);
        var logger = new RecordingLogger();

        service.RefreshSubscriptionsFromCurrentSettings(logger);

        Assert.Contains(logger.Entries, e => e.Message.Contains("反作弊订阅与当前配置一致（未修改）"));
        Assert.Contains(logger.Entries, e => e.Message.Contains("游戏相关性订阅与当前配置一致（未修改）"));
        Assert.Contains(logger.Entries, e => e.Message.Contains("游戏退出还原订阅与当前配置一致（未修改）"));
        Assert.Contains(logger.Entries, e => e.Message.Contains("游戏启动激活订阅与当前配置一致（未修改）"));
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    /// <summary>CFG-01 门禁拒绝：失败说明直接消费协调器 FailureNotes 的单源文案，零写入。</summary>
    [Fact]
    public void Refresh_ConfigUnreadable_LogsCoordinatorFailureNoteVerbatim()
    {
        var harness = new AppTestHarness();
        harness.SettingsStore.Outcome = SettingsLoadOutcome.Corrupt;
        harness.SettingsStore.FallbackReason = "games.json 解析失败（注入）";
        var service = CreateService(harness);
        var logger = new RecordingLogger();

        service.RefreshSubscriptionsFromCurrentSettings(logger);

        var note = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error
            && e.Message.Contains("启动订阅核对")).Message;
        // 与页面保存 / 导入路径同一措辞（协调器 FailureNotes 单源）：拒绝原因 + 收敛承诺。
        Assert.Contains("配置不可作为系统写入依据", note);
        Assert.Contains("games.json 解析失败（注入）", note);
        Assert.Contains("（下次启动会再次核对）", note);
        Assert.Empty(harness.WmiManager.CreateCalls);
    }

    /// <summary>订阅漂移：改动说明直接消费协调器 ChangedNotes 的单源文案，并随 FEAT-14 基线留痕。</summary>
    [Fact]
    public void Refresh_DriftedSubscription_LogsCoordinatorChangedNoteAndBaseline()
    {
        var harness = new AppTestHarness();
        // 先按一个与当前配置不同的列表开启反作弊订阅（漂移源）。
        var drifted = new OptimizerSettings
        {
            Games = [],
            AntiCheat = [new() { Name = "漂移反作弊", Process = "drift-guard.exe", Priority = AntiCheatPriority.Idle }],
        };
        harness.AntiCheatSubscriptions.Enable(
            drifted.AntiCheat,
            WorkerCallbackCommand.Create(AppTestHarness.WorkerExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat));

        // 手动 Enable 已触发 FEAT-14 基线捕获 —— 清掉快照目录，让核对重建的 Ensure 走"首次创建"路径
        // （聚合 Baseline 只取 Created / Failed，Present 不留痕）。
        var snapshotDir = Path.Combine(harness.Locations.DataDirectory, StateSnapshotFileStore.DefaultDirectoryName);
        if (Directory.Exists(snapshotDir))
        {
            Directory.Delete(snapshotDir, recursive: true);
        }

        var service = CreateService(harness);
        var logger = new RecordingLogger();

        service.RefreshSubscriptionsFromCurrentSettings(logger);

        // 当前配置（两游戏一反作弊）与漂移订阅内容不一致 → 核对重建，说明来自协调器 ChangedNotes。
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information
            && e.Message.Contains("已按当前配置重建"));
        Assert.Contains(logger.Entries, e => e.Message.Contains("订阅核对触发自动基线快照"));
    }
}
