using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 配置急救与备份管理用例（FEAT-35）：备份清单的命名解析 / 排序、只读预览的差异与损坏识别、
/// 两阶段恢复（写入单元先备份当前 → 原子替换 → 订阅核对）、删除与按原因保留。
/// 全部走用例自建的临时目录，不触碰 %ProgramData%。
/// </summary>
public sealed class SettingsBackupServiceTests : IDisposable
{
    private readonly string _directory;
    private readonly string _settingsPath;
    private readonly JsonGameSettingsStore _store;
    private readonly FakeWmiManager _wmi = new();
    private readonly SettingsBackupService _service;

    public SettingsBackupServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _settingsPath = Path.Combine(_directory, "games.json");
        _store = new JsonGameSettingsStore(_settingsPath);
        var workerExe = Path.Combine(_directory, "GameOptimizer.Worker.exe");
        File.WriteAllText(workerExe, string.Empty);
        _service = new SettingsBackupService(
            new TestLocations(_directory),
            _store,
            new SubscriptionReconciliationCoordinator(
                new AntiCheatSubscriptionRefresher(_wmi),
                new GameAffinitySubscriptionRefresher(_wmi),
                new GameExitSubscriptionRefresher(_wmi),
                new GameLaunchSubscriptionRefresher(_wmi),
                new WorkerInstallation(workerExe)));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ---- 清单 ----

    [Fact]
    public void List_MissingDirectory_ReturnsEmptySuccess()
    {
        var service = new SettingsBackupService(
            new TestLocations(Path.Combine(_directory, "missing")), _store, EmptyReconciler());

        var result = service.List();

        Assert.True(result.Succeeded);
        Assert.Empty(result.Backups);
    }

    [Fact]
    public void List_ParsesReasonAndTimestampAndOrdersNewestFirst()
    {
        var older = Path.Combine(_directory, "games.json.Save-20261201-183000.bak");
        var manual = Path.Combine(_directory, "games.json.manual-copy.bak");
        var unrelated = Path.Combine(_directory, "other.json.Save-20261202-120000.bak");
        File.WriteAllText(older, "{}");
        File.WriteAllText(manual, "{}");
        File.WriteAllText(unrelated, "{}");
        File.SetLastWriteTime(manual, new DateTime(2020, 1, 2, 3, 4, 5));
        File.SetLastWriteTime(unrelated, new DateTime(2020, 1, 2, 3, 4, 5));

        var result = _service.List();

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Backups.Count);
        var save = result.Backups[0];
        Assert.Equal("Save", save.Reason);
        Assert.True(save.Recognized);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 18, 30, 0, TimeSpan.FromHours(8)).Date, save.Timestamp.Date);
        var unrecognized = result.Backups[1];
        Assert.False(unrecognized.Recognized);
        Assert.Equal(string.Empty, unrecognized.Reason);
    }

    [Fact]
    public void List_ParsesMillisecondGuidBackupName()
    {
        var path = Path.Combine(
            _directory,
            $"games.json.Save-20261201-183000-123-{Guid.NewGuid():N}.bak");
        File.WriteAllText(path, "{}");

        var result = _service.List();

        var backup = Assert.Single(result.Backups);
        Assert.True(backup.Recognized);
        Assert.Equal("Save", backup.Reason);
        Assert.Equal(
            new DateTime(2026, 12, 1, 18, 30, 0, 123),
            backup.Timestamp.DateTime);
    }

    // ---- 预览 ----

    [Fact]
    public void Preview_ComputesDiffAgainstCurrentConfiguration()
    {
        _store.Save(CurrentSettings());
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());

        var preview = _service.Preview(backup);

        Assert.True(preview.CanRestore);
        Assert.True(preview.CurrentReadable);
        Assert.Equal(3, preview.GamesInBackup);
        Assert.Equal(1, preview.AntiCheatInBackup);
        // 备份相对当前：新增 game-new，移除 game-only-current，变化 game-one，不变 game-two。
        Assert.Equal(new SettingsBackupDiff(1, 1, 1, 1), preview.Games);
        Assert.Equal(new SettingsBackupDiff(0, 0, 0, 1), preview.AntiCheat);
    }

    [Fact]
    public void Preview_LegacyConfiguration_DoesNotMigrateOrCreateFiles()
    {
        const string legacy = """[{"Name":"游戏","Process":"game.exe","Cpu":3,"Io":3}]""";
        File.WriteAllText(_settingsPath, legacy);
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());
        var before = Directory.GetFiles(_directory).Order().ToList();

        var preview = _service.Preview(backup);

        Assert.True(preview.CurrentReadable);
        Assert.Equal(legacy, File.ReadAllText(_settingsPath));
        Assert.Equal(before, Directory.GetFiles(_directory).Order());
    }

    [Fact]
    public void Preview_CurrentConfigurationCorrupt_StillPreviewableButNoDiff()
    {
        File.WriteAllText(_settingsPath, "{ not json");
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());

        var preview = _service.Preview(backup);

        // 恢复是修复路径：当前配置不可读不阻断恢复，但不对兜底列表计算差异。
        Assert.True(preview.CanRestore);
        Assert.False(preview.CurrentReadable);
        Assert.Empty(Directory.GetFiles(_directory, "games.json.Invalid-*.bak"));
        Assert.Equal(SettingsBackupDiff.Empty, preview.Games);
        Assert.Equal(SettingsBackupDiff.Empty, preview.AntiCheat);
    }

    [Fact]
    public void Preview_CorruptBackup_IsIdentifiedAndNotRestorable()
    {
        File.WriteAllText(Path.Combine(_directory, "games.json.Save-20261201-100000.bak"), "not json");

        var preview = _service.Preview(Path.Combine(_directory, "games.json.Save-20261201-100000.bak"));

        Assert.False(preview.CanRestore);
        Assert.Equal(SettingsBackupPreviewOutcome.Corrupt, preview.Outcome);
        Assert.Contains("JSON", preview.Error);
    }

    [Fact]
    public void Preview_UnsupportedSchemaVersion_DoesNotGuessOldFormat()
    {
        var backup = Path.Combine(_directory, "games.json.Save-20261201-100000.bak");
        File.WriteAllText(backup, """{"schemaVersion": 99, "games": [], "antiCheat": []}""");

        var preview = _service.Preview(backup);

        Assert.False(preview.CanRestore);
        Assert.Equal(SettingsBackupPreviewOutcome.UnsupportedFormat, preview.Outcome);
        Assert.Contains("schemaVersion", preview.Error);
    }

    [Fact]
    public void Preview_LegacyArrayBackup_IsReadableAndMarkedAsMigration()
    {
        var backup = Path.Combine(_directory, "games.json.Legacy-20261201-100000.bak");
        File.WriteAllText(backup, """[{"Name":"旧游戏","Process":"legacy.exe","Cpu":3,"Io":3}]""");

        var preview = _service.Preview(backup);

        Assert.True(preview.CanRestore);
        Assert.Equal(1, preview.GamesInBackup);
        Assert.Contains(preview.Warnings, warning => warning.Contains("旧数组格式"));
    }

    [Fact]
    public void Preview_RejectsLiveFileAndFilesOutsideTheDataDirectory()
    {
        _store.Save(CurrentSettings());
        var outside = Path.Combine(Path.GetTempPath(), $"games.json.Save-{Guid.NewGuid():N}.bak");
        File.WriteAllText(outside, "{}");

        var live = _service.Preview(_settingsPath);
        var foreign = _service.Preview(outside);

        Assert.Equal(SettingsBackupPreviewOutcome.Rejected, live.Outcome);
        Assert.Equal(SettingsBackupPreviewOutcome.Rejected, foreign.Outcome);
        Assert.False(live.CanRestore);
        Assert.False(foreign.CanRestore);
        File.Delete(outside);
    }

    [Fact]
    public void Preview_TooLarge_IsRejectedBeforeReading()
    {
        var backup = Path.Combine(_directory, "games.json.Save-20261201-100000.bak");
        using (var stream = File.Create(backup))
        {
            stream.SetLength(SettingsBackupService.MaxBackupFileBytes + 1);
        }

        var preview = _service.Preview(backup);

        Assert.Equal(SettingsBackupPreviewOutcome.TooLarge, preview.Outcome);
        Assert.False(preview.CanRestore);
    }

    [Fact]
    public void Preview_UnreadableBackup_ReportsReadFailure()
    {
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());
        using var exclusive = new FileStream(backup, FileMode.Open, FileAccess.Read, FileShare.None);

        var preview = _service.Preview(backup);

        Assert.Equal(SettingsBackupPreviewOutcome.Corrupt, preview.Outcome);
        Assert.Contains("读取备份文件失败", preview.Error);
    }

    [Fact]
    public void Preview_InvalidPathsAndNames_AreRejected()
    {
        _store.Save(CurrentSettings());
        var reservedName = Path.Combine(_directory, "games.json.bak");
        File.WriteAllText(reservedName, "{}");

        var empty = _service.Preview(string.Empty);
        var invalid = _service.Preview("C:\\bad\0path\\games.json.Save-20261201-100000.bak");
        var reserved = _service.Preview(reservedName);
        var missing = _service.Preview(Path.Combine(_directory, "games.json.Save-19990101-000000.bak"));

        Assert.All([empty, invalid, reserved, missing], preview =>
        {
            Assert.Equal(SettingsBackupPreviewOutcome.Rejected, preview.Outcome);
            Assert.False(preview.CanRestore);
        });
    }

    [Fact]
    public void Preview_NonObjectRootAndEmptyLegacyArray_AreCorrupt()
    {
        var scalar = Path.Combine(_directory, "games.json.Save-20261201-100000.bak");
        var legacyEmpty = Path.Combine(_directory, "games.json.Legacy-20261201-100001.bak");
        File.WriteAllText(scalar, "42");
        File.WriteAllText(legacyEmpty, "[]");

        Assert.Equal(SettingsBackupPreviewOutcome.Corrupt, _service.Preview(scalar).Outcome);
        Assert.Equal(SettingsBackupPreviewOutcome.Corrupt, _service.Preview(legacyEmpty).Outcome);
    }

    [Fact]
    public void Preview_ExplicitEmptySections_IsALegalEmptyConfiguration()
    {
        var backup = Path.Combine(_directory, "games.json.Save-20261201-100000.bak");
        File.WriteAllText(backup, """{"schemaVersion":1,"games":[],"antiCheat":[]}""");

        var preview = _service.Preview(backup);

        Assert.True(preview.CanRestore);
        Assert.Equal(0, preview.GamesInBackup);
        Assert.Equal(0, preview.AntiCheatInBackup);
    }

    // ---- 恢复 ----

    [Fact]
    public void Restore_WriteUnitFails_ReportsFailureWithoutReconciling()
    {
        var preview = PreviewOf(BackupSettings());
        var store = new StubSettingsStore(CurrentSettings(), SettingsSaveResult.Fail("注入的写入失败"));
        var service = CreateService(store, _wmi);

        var result = service.Restore(preview);

        Assert.False(result.Restored);
        Assert.Contains("恢复配置失败（当前配置未修改）", result.Error);
        Assert.Empty(result.Notes);
    }

    [Fact]
    public void Restore_PreWriteBackupFails_ReportsBackupFailure()
    {
        var preview = PreviewOf(BackupSettings());
        var store = new StubSettingsStore(
            CurrentSettings(), SettingsSaveResult.Fail("注入的备份失败") with { BackupFailed = true });
        var service = CreateService(store, _wmi);

        var result = service.Restore(preview);

        Assert.False(result.Restored);
        Assert.Contains("恢复前备份当前配置失败，已取消恢复", result.Error);
    }

    [Fact]
    public void Restore_ReconciliationThrows_ConfigurationStillWrittenWithNote()
    {
        var preview = PreviewOf(BackupSettings());
        var store = new StubSettingsStore(CurrentSettings(), SettingsSaveResult.Ok);
        _wmi.ThrowOnInspect = true;
        var service = CreateService(store, _wmi);

        var result = service.Restore(preview);

        Assert.True(result.Restored);
        Assert.Contains(result.Notes, note => note.Contains("恢复后订阅核对未执行"));
    }

    [Fact]
    public void Restore_EmptySections_DisablesExistingSubscriptions()
    {
        var preview = new SettingsBackupPreview
        {
            Path = Path.Combine(_directory, "games.json.Save-20261201-100000.bak"),
            FileName = "games.json.Save-20261201-100000.bak",
            Outcome = SettingsBackupPreviewOutcome.Ok,
            Settings = new OptimizerSettings { Games = [], AntiCheat = [] },
        };
        var store = new StubSettingsStore(CurrentSettings(), SettingsSaveResult.Ok);
        _wmi.SeedPartial(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        var service = CreateService(store, _wmi);

        var result = service.Restore(preview);

        Assert.True(result.Restored);
        // WMI-02：空目标列表必须禁用订阅，而不是"无事可做"。
        Assert.Contains(
            _wmi.RemoveCalls,
            call => call.Filter == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains(result.Notes, note => note.Contains("已禁用订阅"));
    }

    // ---- 清单边界 ----

    [Fact]
    public void List_InvalidTimestampFallsBackToLastWriteTime()
    {
        var path = Path.Combine(_directory, "games.json.Save-99999999-999999.bak");
        File.WriteAllText(path, "{}");
        var lastWrite = new DateTime(2021, 5, 6, 7, 8, 9);
        File.SetLastWriteTime(path, lastWrite);

        var entry = Assert.Single(_service.List().Backups);

        Assert.True(entry.Recognized);
        Assert.Equal("Save", entry.Reason);
        Assert.Equal(lastWrite.Date, entry.Timestamp.Date);
    }

    [Fact]
    public void List_DirectoryLessPath_FallsBackToDataDirectory()
    {
        var service = new SettingsBackupService(
            new StubLocations(gameJsonPath: "C:\\", dataDirectory: _directory), _store, EmptyReconciler());
        WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());

        var result = service.List();

        // 根路径没有目录名时回退到数据目录（搜索词为空名，因此这里只验证回退成功而非命中）。
        Assert.True(result.Succeeded);
        Assert.NotNull(result.Backups);
    }

    // ---- 恢复 ----

    [Fact]
    public void Restore_UsesWriteUnitBacksUpCurrentAndReconcilesSubscriptions()
    {
        _store.Save(CurrentSettings());
        // 布置两条结构不完整的订阅：恢复后的核对必须补齐（Absent 按 WMI-02 零写入，不是"未开启"要创建）。
        _wmi.SeedPartial(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        _wmi.SeedPartial(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());
        var preview = _service.Preview(backup);

        var result = _service.Restore(preview);

        Assert.True(result.Restored);
        Assert.Null(result.Error);
        Assert.Equal(3, result.GamesWritten);
        Assert.Equal(1, result.AntiCheatWritten);
        // 恢复动作本身可回退：写入单元先备份了当前文件（FirstAid 原因）。
        Assert.NotNull(result.BackupPath);
        Assert.True(File.Exists(result.BackupPath));
        Assert.Contains(".FirstAid-", Path.GetFileName(result.BackupPath));
        // 现网配置已整份替换为备份内容。
        var loaded = _store.Load();
        Assert.True(loaded.CanApplyToSystem);
        Assert.Contains(loaded.Settings.Games, game => game.Process == "game-new.exe");
        // 恢复后按新配置核对订阅（反作弊与游戏亲和两条监控订阅都被创建）。
        Assert.Contains(_wmi.CreateCalls, request => request.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains(_wmi.CreateCalls, request => request.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
    }

    [Fact]
    public void Restore_AllEntriesForbidden_ZeroWrites()
    {
        _store.Save(CurrentSettings());
        var forbidden = new OptimizerSettings
        {
            Games = [new() { Name = "关键进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.Normal }],
            AntiCheat = [],
        };
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), forbidden);
        var preview = _service.Preview(backup);

        var result = _service.Restore(preview);

        Assert.False(result.Restored);
        Assert.Contains("全部不得写入", result.Error);
        Assert.Empty(_wmi.CreateCalls);
        // 现网配置未被覆盖。
        Assert.Equal("game-one.exe", _store.Load().Settings.Games[0].Process);
    }

    [Fact]
    public void Restore_PartiallyForbidden_FiltersEntriesAndNotesThem()
    {
        _store.Save(CurrentSettings());
        var mixed = new OptimizerSettings
        {
            Games =
            [
                new() { Name = "正常游戏", Process = "game-ok.exe", Cpu = CpuPriority.High, Io = IoPriority.Normal },
                new() { Name = "关键进程", Process = "csrss.exe", Cpu = CpuPriority.High, Io = IoPriority.Normal },
            ],
            AntiCheat = [],
        };
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), mixed);

        var result = _service.Restore(_service.Preview(backup));

        Assert.True(result.Restored);
        Assert.Equal(1, result.GamesWritten);
        Assert.Contains(result.Notes, note => note.Contains("csrss.exe") && note.Contains("过滤"));
        Assert.DoesNotContain(_store.Load().Settings.Games, game => game.Process == "csrss.exe");
    }

    [Fact]
    public void Restore_PreviewRejected_ZeroWrites()
    {
        _store.Save(CurrentSettings());
        var rejected = _service.Preview(_settingsPath);

        var result = _service.Restore(rejected);

        Assert.False(result.Restored);
        Assert.Contains("备份文件", result.Error);
        Assert.Empty(_wmi.CreateCalls);
    }

    // ---- 删除与保留 ----

    [Fact]
    public void Delete_RefusesLiveFileAndRemovesOnlyBackups()
    {
        _store.Save(CurrentSettings());
        var backup = WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());

        var result = _service.Delete([_settingsPath, backup]);

        // 现网文件被拒绝，备份被删除；失败项如实列出。
        Assert.True(File.Exists(_settingsPath));
        Assert.False(File.Exists(backup));
        Assert.Single(result.DeletedFileNames);
        Assert.Single(result.Failures);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void Prune_KeepsMostRecentPerReasonAndNeverTouchesLiveFile()
    {
        _store.Save(CurrentSettings());
        for (var index = 0; index < 3; index++)
        {
            WriteBackup("Save", new DateTime(2026, 12, 1, 10, index, 0), BackupSettings());
        }

        WriteBackup("Import", new DateTime(2026, 12, 1, 11, 0, 0), BackupSettings());
        WriteBackup("Import", new DateTime(2026, 12, 1, 11, 1, 0), BackupSettings());
        var manual = Path.Combine(_directory, "games.json.manual.bak");
        File.WriteAllText(manual, "{}");

        var result = _service.Prune(keepPerReason: 1);

        Assert.True(result.Succeeded);
        Assert.Equal(3, result.Deleted); // 2 个旧 Save + 1 个旧 Import；手工备份自成一类保留。
        var remaining = _service.List().Backups;
        Assert.Single(remaining, entry => entry.Reason == "Save");
        Assert.Single(remaining, entry => entry.Reason == "Import");
        Assert.Single(remaining, entry => !entry.Recognized);
        Assert.True(File.Exists(_settingsPath));
    }

    [Fact]
    public void Prune_NegativeKeep_IsRejectedWithoutDeleting()
    {
        WriteBackup("Save", new DateTime(2026, 12, 1, 10, 0, 0), BackupSettings());

        var result = _service.Prune(keepPerReason: -1);

        Assert.False(result.Succeeded);
        Assert.Single(Directory.GetFiles(_directory, "games.json.*.bak"));
    }

    // ---- 布景 ----

    private static OptimizerSettings CurrentSettings() => new()
    {
        Games =
        [
            new() { Name = "游戏一", Process = "game-one.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new() { Name = "游戏二", Process = "game-two.exe", Cpu = CpuPriority.AboveNormal, Io = IoPriority.Normal },
            new() { Name = "仅当前", Process = "game-only-current.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal },
        ],
        AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
    };

    private static OptimizerSettings BackupSettings() => new()
    {
        Games =
        [
            new() { Name = "游戏一", Process = "game-one.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new() { Name = "游戏二改", Process = "game-two.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Low },
            new() { Name = "新增游戏", Process = "game-new.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
    };

    /// <summary>构造一份已通过预览的直接对象（只测试恢复分支，不依赖备份文件）。</summary>
    private static SettingsBackupPreview PreviewOf(OptimizerSettings settings) => new()
    {
        Path = Path.Combine(Path.GetTempPath(), "games.json.Save-20261201-100000.bak"),
        FileName = "games.json.Save-20261201-100000.bak",
        Outcome = SettingsBackupPreviewOutcome.Ok,
        Settings = settings,
    };

    private SettingsBackupService CreateService(IGameSettingsStore store, IWmiSubscriptionManager manager) => new(
        new TestLocations(_directory),
        store,
        new SubscriptionReconciliationCoordinator(
            new AntiCheatSubscriptionRefresher(manager),
            new GameAffinitySubscriptionRefresher(manager),
            new GameExitSubscriptionRefresher(manager),
            new GameLaunchSubscriptionRefresher(manager),
            new WorkerInstallation(Path.Combine(_directory, "GameOptimizer.Worker.exe"))));

    /// <summary>写一份当前格式的备份（用同一写入器生成，字节形与真实备份一致）。</summary>
    private string WriteBackup(string reason, DateTime stamp, OptimizerSettings settings)
    {
        var path = Path.Combine(_directory, $"games.json.{reason}-{stamp:yyyyMMdd-HHmmss}.bak");
        var result = new JsonGameSettingsStore(path).Save(settings);
        Assert.True(result.Succeeded);
        return path;
    }

    private SubscriptionReconciliationCoordinator EmptyReconciler() => new(
        new AntiCheatSubscriptionRefresher(_wmi),
        new GameAffinitySubscriptionRefresher(_wmi),
        new GameExitSubscriptionRefresher(_wmi),
        new GameLaunchSubscriptionRefresher(_wmi),
        new WorkerInstallation(Path.Combine(_directory, "missing-worker.exe")));

    private sealed class TestLocations(string dataDirectory) : IGameDataLocations
    {
        public string DataDirectory { get; } = dataDirectory;
        public string GamesJsonPath => Path.Combine(DataDirectory, "games.json");
        public string ProfilesJsonPath => Path.Combine(DataDirectory, "profiles.json");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string GuiLogPath => Path.Combine(LogsDirectory, "gui.log");
        public string WorkerLogPath => Path.Combine(LogsDirectory, "worker.log");
        public string OptimizationEventsPath => Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }

    /// <summary>可分别指定 games.json 路径与数据目录的布景（覆盖"根路径无目录名"回退分支）。</summary>
    private sealed class StubLocations(string gameJsonPath, string dataDirectory) : IGameDataLocations
    {
        public string DataDirectory { get; } = dataDirectory;
        public string GamesJsonPath { get; } = gameJsonPath;
        public string ProfilesJsonPath => Path.Combine(DataDirectory, "profiles.json");
        public string LogsDirectory => Path.Combine(DataDirectory, "logs");
        public string GuiLogPath => Path.Combine(LogsDirectory, "gui.log");
        public string WorkerLogPath => Path.Combine(LogsDirectory, "worker.log");
        public string OptimizationEventsPath => Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }

    /// <summary>固定读取结局、固定保存结局的配置存储替身（覆盖恢复正常分支的失败路径）。</summary>
    private sealed class StubSettingsStore(OptimizerSettings current, SettingsSaveResult save) : IGameSettingsStore
    {
        public SettingsLoadResult Load() => new()
        {
            Settings = current,
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
        };

        public SettingsSaveResult Save(OptimizerSettings settings) => save;

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => save;
    }

    /// <summary>内存订阅管理器：记录创建请求，驱动真实 Refresher 的核对语义。</summary>
    private sealed class FakeWmiManager : IWmiSubscriptionManager
    {
        private readonly Dictionary<(string Filter, string Consumer), WmiSubscriptionState> _states = [];

        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];

        public List<(string Filter, string Consumer)> RemoveCalls { get; } = [];

        /// <summary>注入查询异常：恢复后的订阅核对必须降级为备注、不推翻已写入的配置。</summary>
        public bool ThrowOnInspect { get; set; }

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            if (ThrowOnInspect)
            {
                throw new InvalidOperationException("注入的订阅查询异常");
            }

            return _states.TryGetValue((filterName, consumerName), out var state)
                ? state
                : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
        }

        /// <summary>布置"只存在 filter"的部分订阅：核对必须按当前配置补齐。</summary>
        public void SeedPartial(string filterName, string consumerName) =>
            _states[(filterName, consumerName)] = new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
            };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls.Add(request);
            _states[(request.FilterName, request.ConsumerName)] = new WmiSubscriptionState
            {
                FilterName = request.FilterName,
                ConsumerName = request.ConsumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = request.Query,
                ConsumerCommandLine = request.ConsumerCommandLineTemplate,
            };
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            _states.Remove((filterName, consumerName));
            return WmiOperationResult.Ok;
        }
    }
}
