using System.Reflection;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 审计回归：导入预览 / 应用与备份恢复在确认前已验证、确认时伪造或状态漂移的情况下仍保持零写入；
/// <see cref="GameSettingsService.SaveSettings"/> 收为仅测试可见的内部接缝。
/// </summary>
public sealed class SettingsImportValidationRegressionTests : IDisposable
{
    private readonly string _directory;
    private readonly string _importPath;
    private readonly RecordingWmiManager _wmi = new();

    public SettingsImportValidationRegressionTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _importPath = Path.Combine(_directory, "import.json");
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

    // ---- 1. 预览基准与写入基准的 CanApplyToSystem 门禁 ----

    [Fact]
    public void PreviewImport_TransientBaseline_FailsPreviewAndNeverWritesEvenWhenStoreWouldRecoverAtApply()
    {
        // 回退默认恰好包含导入文件中的条目：若按回退默认算差异，该条目会被误判"同值无需改动"而漏出候选。
        var fallback = new OptimizerSettings
        {
            Games = [new() { Name = "默认游戏", Process = "default-game.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
        };
        var realCurrent = new OptimizerSettings
        {
            Games = [new() { Name = "用户真实游戏", Process = "user-game.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }],
        };
        var store = new ScriptedSettingsStore(
            LoadResult(SettingsLoadOutcome.Transient, fallback, "注入的文件占用"),
            LoadResult(SettingsLoadOutcome.Ok, realCurrent));
        var service = CreateTransfer(store);
        File.WriteAllText(_importPath, """
            {"schemaVersion":1,"games":[{"Name":"默认游戏","Process":"default-game.exe","Cpu":3,"Io":3}],"antiCheat":[]}
            """);

        var preview = service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.NotNull(preview.Error);
        Assert.Contains("当前配置不可作为导入基准", preview.Error);
        Assert.Contains("配置读取失败", preview.Error);
        Assert.Empty(preview.Items.Items);
        Assert.Equal(0, preview.WritableCount);
        Assert.Empty(preview.Candidate.Games);

        // 即使存储在 Apply 时已恢复为 Ok，失败的预览也不能进入写入路径。
        var applied = service.ApplyImport(preview);

        Assert.False(applied.Performed);
        Assert.NotNull(applied.Reason);
        Assert.Contains("当前配置不可作为导入基准", applied.Reason);
        Assert.Null(applied.BackupPath);
        Assert.Equal(0, store.SaveCalls);
        Assert.Null(store.LastSaved);
        Assert.Equal(1, store.LoadCalls);
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
        Assert.Equal([_importPath], Directory.GetFiles(_directory));
    }

    [Fact]
    public void PreviewImport_CorruptBaseline_FailsPreviewWithoutWriting()
    {
        var store = new ScriptedSettingsStore(LoadResult(SettingsLoadOutcome.Corrupt, CurrentSettings(), "语法错误"));
        var service = CreateTransfer(store);
        File.WriteAllText(_importPath, """
            {"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}
            """);

        var preview = service.PreviewImport(_importPath);
        var applied = service.ApplyImport(preview);

        Assert.False(preview.Succeeded);
        Assert.Contains("配置损坏", preview.Error);
        Assert.False(applied.Performed);
        Assert.Equal(0, store.SaveCalls);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal([_importPath], Directory.GetFiles(_directory));
    }

    [Fact]
    public void PreviewImport_WhenRealSettingsFileLockedAtPreview_FailsPreviewAndLeavesFileByteIdentical()
    {
        var settingsPath = Path.Combine(_directory, "games.json");
        var realStore = new JsonGameSettingsStore(settingsPath, TimeSpan.Zero);
        Assert.True(realStore.Save(CurrentSettings()).Succeeded);
        var before = File.ReadAllBytes(settingsPath);
        File.WriteAllText(_importPath, """
            {"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}
            """);
        var service = CreateTransfer(realStore);

        using (new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var preview = service.PreviewImport(_importPath);

            Assert.False(preview.Succeeded);
            Assert.Contains("配置读取失败", preview.Error);

            var applied = service.ApplyImport(preview);
            Assert.False(applied.Performed);
        }

        Assert.Equal(before, File.ReadAllBytes(settingsPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
    }

    [Fact]
    public void ApplyImport_OkAtPreviewButTransientAtApply_RechecksLoadAndRefusesWithoutWriting()
    {
        var store = new ScriptedSettingsStore(
            LoadResult(SettingsLoadOutcome.Ok, CurrentSettings()),
            LoadResult(SettingsLoadOutcome.Transient, new OptimizerSettings(), "文件在确认期间被占用"));
        var service = CreateTransfer(store);
        File.WriteAllText(_importPath, """
            {"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}
            """);

        var preview = service.PreviewImport(_importPath);
        Assert.True(preview.Succeeded, preview.Error);
        Assert.Single(preview.Candidate.Games);

        var applied = service.ApplyImport(preview);

        Assert.False(applied.Performed);
        Assert.NotNull(applied.Reason);
        Assert.Contains("当前配置不可作为导入基准", applied.Reason);
        Assert.Contains("配置读取失败", applied.Reason);
        Assert.Null(applied.BackupPath);
        Assert.Equal(2, store.LoadCalls);
        Assert.Equal(0, store.SaveCalls);
        Assert.Null(store.LastSaved);
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
        Assert.Equal([_importPath], Directory.GetFiles(_directory));
    }

    // ---- 2. ApplyImport 对公开可写 preview.Candidate 的复核 ----

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(99)]
    [InlineData(-1)]
    public void ApplyImport_ForgedCpuOutOfRange_FailsWithZeroWrites(int cpu)
    {
        var candidate = new OptimizerSettings
        {
            Games = [new() { Name = "伪造", Process = "forged.exe", Cpu = (CpuPriority)cpu, Io = IoPriority.High }],
        };
        AssertForgedCandidateRejected(candidate, expectedText: "Cpu");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(99)]
    public void ApplyImport_ForgedIoOutOfRange_FailsWithZeroWrites(int io)
    {
        var candidate = new OptimizerSettings
        {
            Games = [new() { Name = "伪造", Process = "forged.exe", Cpu = CpuPriority.High, Io = (IoPriority)io }],
        };
        AssertForgedCandidateRejected(candidate, expectedText: "Io");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    [InlineData(99)]
    public void ApplyImport_ForgedAntiCheatPriorityOutOfRange_FailsWithZeroWrites(int priority)
    {
        var candidate = new OptimizerSettings
        {
            AntiCheat = [new() { Name = "伪造反作弊", Process = "ac-forged.exe", Priority = (AntiCheatPriority)priority }],
        };
        AssertForgedCandidateRejected(candidate, expectedText: "Priority");
    }

    [Theory]
    [InlineData("lsass.exe")]
    [InlineData("svchost")]
    [InlineData("C:\\Games\\evil.exe")]
    [InlineData("evil:name.exe")]
    public void ApplyImport_ForgedProcessTargetPolicyViolation_FailsWithZeroWrites(string process)
    {
        var candidate = new OptimizerSettings
        {
            Games = [new() { Name = "受保护或非法进程", Process = process, Cpu = CpuPriority.High, Io = IoPriority.High }],
        };
        AssertForgedCandidateRejected(candidate, expectedText: "不得写入");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApplyImport_ForgedSegmentAboveEntryCap_FailsWithZeroWrites(bool overflowGames)
    {
        var count = SettingsTransferService.MaxImportEntriesPerSegment + 1;
        var candidate = overflowGames
            ? new OptimizerSettings
            {
                Games = Enumerable.Range(0, count)
                    .Select(i => new GameDefinition { Name = $"游戏{i}", Process = $"g{i}.exe", Cpu = CpuPriority.High, Io = IoPriority.High })
                    .ToList(),
            }
            : new OptimizerSettings
            {
                AntiCheat = Enumerable.Range(0, count)
                    .Select(i => new AntiCheatDefinition { Name = $"反作弊{i}", Process = $"ac{i}.exe", Priority = AntiCheatPriority.Idle })
                    .ToList(),
            };
        AssertForgedCandidateRejected(candidate, expectedText: $"超过上限 {SettingsTransferService.MaxImportEntriesPerSegment}");
    }

    [Fact]
    public void ApplyImport_ForgedMixedValidAndInvalidCandidate_RejectsWholeCandidateWithoutWriting()
    {
        var candidate = new OptimizerSettings
        {
            Games =
            [
                new() { Name = "合法", Process = "good.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                new() { Name = "越界", Process = "bad.exe", Cpu = (CpuPriority)99, Io = IoPriority.High },
            ],
            AntiCheat = [new() { Name = "合法反作弊", Process = "good-ac.exe", Priority = AntiCheatPriority.Normal }],
        };

        AssertForgedCandidateRejected(candidate, expectedText: "Cpu");
    }

    [Fact]
    public void ApplyImport_ForgedInstallRootAndPolicyOverride_RejectsLikeGamesJsonMapping()
    {
        AssertForgedCandidateRejected(
            new OptimizerSettings
            {
                Games = [new() { Name = "相对路径约束", Process = "rel.exe", InstallRoot = @"relative\games" }],
            },
            expectedText: "绝对路径");
        AssertForgedCandidateRejected(
            new OptimizerSettings
            {
                Games = [new() { Name = "未知覆盖枚举", Process = "enum.exe", AffinityPolicyOverride = (GameAffinityPolicyOverride)99 }],
            },
            expectedText: "枚举");
    }

    [Fact]
    public void ApplyImport_ValidBoundaryPriorities_StillApplyNormally()
    {
        var store = new ScriptedSettingsStore(LoadResult(SettingsLoadOutcome.Ok, new OptimizerSettings()));
        var service = CreateTransfer(store);
        var preview = new SettingsImportPreview
        {
            SourcePath = _importPath,
            Candidate = new OptimizerSettings
            {
                Games =
                [
                    new() { Name = "下限", Process = "min.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow },
                    new() { Name = "上限", Process = "max.exe", Cpu = CpuPriority.AboveNormal, Io = IoPriority.High },
                ],
                AntiCheat =
                [
                    new() { Name = "反作弊下限", Process = "acmin.exe", Priority = AntiCheatPriority.Idle },
                    new() { Name = "反作弊上限", Process = "acmax.exe", Priority = AntiCheatPriority.High },
                ],
            },
        };

        var result = service.ApplyImport(preview);

        Assert.True(result.Performed, result.Reason);
        Assert.Equal(1, store.SaveCalls);
        Assert.NotNull(store.LastSaved);
        Assert.Equal(2, store.LastSaved.Games.Count);
        Assert.Equal(2, store.LastSaved.AntiCheat.Count);
        Assert.Equal(CpuPriority.Idle, store.LastSaved.Games.Single(g => g.Process == "min.exe").Cpu);
        Assert.Equal(IoPriority.High, store.LastSaved.Games.Single(g => g.Process == "max.exe").Io);
        Assert.Equal(AntiCheatPriority.High, store.LastSaved.AntiCheat.Single(a => a.Process == "acmax.exe").Priority);
    }

    // ---- 3. SettingsBackupService.Restore 对伪造预览 Settings 的复核 ----

    public static IEnumerable<object[]> InvalidBackupSettings()
    {
        yield return
        [
            new OptimizerSettings
            {
                Games =
                [
                    new() { Name = "合法", Process = "ok.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                    new() { Name = "Cpu越界", Process = "bad-cpu.exe", Cpu = (CpuPriority)99, Io = IoPriority.High },
                ],
            },
        ];
        yield return
        [
            new OptimizerSettings
            {
                Games = [new() { Name = "Io越界", Process = "bad-io.exe", Cpu = CpuPriority.High, Io = (IoPriority)4 }],
            },
        ];
        yield return
        [
            new OptimizerSettings
            {
                Games = [new() { Name = "Cpu下限越界", Process = "cpu-zero.exe", Cpu = (CpuPriority)0, Io = IoPriority.Normal }],
            },
        ];
        yield return
        [
            new OptimizerSettings
            {
                Games = [new() { Name = "合法游戏", Process = "ok2.exe", Cpu = CpuPriority.High, Io = IoPriority.Normal }],
                AntiCheat = [new() { Name = "反作弊越界", Process = "bad-ac.exe", Priority = (AntiCheatPriority)99 }],
            },
        ];
        yield return
        [
            new OptimizerSettings
            {
                AntiCheat = [new() { Name = "反作弊负值", Process = "neg-ac.exe", Priority = (AntiCheatPriority)(-1) }],
            },
        ];
    }

    [Theory]
    [MemberData(nameof(InvalidBackupSettings))]
    public void Restore_ForgedInvalidValues_FailsWholeRestoreWithZeroWrites(OptimizerSettings backupSettings)
    {
        var store = new ScriptedSettingsStore(LoadResult(SettingsLoadOutcome.Ok, CurrentSettings()));
        var service = CreateBackupService(store);
        var preview = new SettingsBackupPreview
        {
            Path = Path.Combine(_directory, "games.json.Save-20261201-100000.bak"),
            FileName = "games.json.Save-20261201-100000.bak",
            Outcome = SettingsBackupPreviewOutcome.Ok,
            Settings = backupSettings,
        };

        var result = service.Restore(preview);

        Assert.False(result.Restored);
        Assert.NotNull(result.Error);
        Assert.Contains("备份包含无效条目", result.Error);
        Assert.Contains("当前配置保持不变", result.Error);
        Assert.Null(result.BackupPath);
        Assert.Equal(0, store.SaveCalls);
        Assert.Equal(0, store.LoadCalls);
        Assert.Null(store.LastSaved);
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Restore_ValidBoundaryValuesInForgedPreview_StillRestores()
    {
        var store = new ScriptedSettingsStore(LoadResult(SettingsLoadOutcome.Ok, CurrentSettings()));
        var service = CreateBackupService(store);
        var preview = new SettingsBackupPreview
        {
            Path = Path.Combine(_directory, "games.json.Save-20261201-100000.bak"),
            FileName = "games.json.Save-20261201-100000.bak",
            Outcome = SettingsBackupPreviewOutcome.Ok,
            Settings = new OptimizerSettings
            {
                Games = [new() { Name = "边界", Process = "boundary.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow }],
                AntiCheat = [new() { Name = "边界反作弊", Process = "boundary-ac.exe", Priority = AntiCheatPriority.High }],
            },
        };

        var result = service.Restore(preview);

        Assert.True(result.Restored, result.Error);
        Assert.Equal(1, store.SaveCalls);
        Assert.NotNull(store.LastSaved);
        Assert.Single(store.LastSaved.Games);
        Assert.Single(store.LastSaved.AntiCheat);
    }

    // ---- 4. SaveSettings 收为内部测试接缝 ----

    [Fact]
    public void SaveSettings_IsInternalNotPublicAndRemainsCallableByCoreTests()
    {
        Assert.Null(typeof(GameSettingsService).GetMethod("SaveSettings", BindingFlags.Public | BindingFlags.Instance));
        var internalMethod = typeof(GameSettingsService).GetMethod("SaveSettings", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(internalMethod);
        Assert.True(internalMethod.IsAssembly);

        var store = new ScriptedSettingsStore(LoadResult(SettingsLoadOutcome.Ok, CurrentSettings()));
        var result = new GameSettingsService(store).SaveSettings(new OptimizerSettings());

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(1, store.SaveCalls);
    }

    // ---- 布景 ----

    private void AssertForgedCandidateRejected(OptimizerSettings candidate, string expectedText)
    {
        var store = new ScriptedSettingsStore(LoadResult(SettingsLoadOutcome.Ok, CurrentSettings()));
        var service = CreateTransfer(store);
        var preview = new SettingsImportPreview
        {
            SourcePath = _importPath,
            Candidate = candidate,
        };
        Assert.True(preview.Succeeded);

        var result = service.ApplyImport(preview);

        Assert.False(result.Performed);
        Assert.NotNull(result.Reason);
        Assert.Contains(expectedText, result.Reason);
        Assert.Contains("未修改任何数据", result.Reason);
        Assert.Null(result.BackupPath);
        Assert.Equal(0, result.AddedCount);
        Assert.Equal(0, result.OverwrittenCount);
        Assert.Equal(0, store.SaveCalls);
        Assert.Equal(0, store.LoadCalls);
        Assert.Null(store.LastSaved);
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
        Assert.Empty(Directory.GetFiles(_directory));
    }

    private SettingsTransferService CreateTransfer(IGameSettingsStore store) =>
        new(store, CreateReconciler());

    private SettingsBackupService CreateBackupService(IGameSettingsStore store) =>
        new(new TestLocations(_directory), store, CreateReconciler());

    private SubscriptionReconciliationCoordinator CreateReconciler() => new(
        new AntiCheatSubscriptionRefresher(_wmi),
        new GameAffinitySubscriptionRefresher(_wmi),
        new GameExitSubscriptionRefresher(_wmi),
        new GameLaunchSubscriptionRefresher(_wmi),
        new WorkerInstallation(Path.Combine(_directory, "GameOptimizer.Worker.exe")));

    private static SettingsLoadResult LoadResult(SettingsLoadOutcome outcome, OptimizerSettings settings, string? fallbackReason = null) => new()
    {
        Settings = settings,
        Source = outcome == SettingsLoadOutcome.Ok ? SettingsSource.File : SettingsSource.Defaults,
        Outcome = outcome,
        FallbackReason = outcome == SettingsLoadOutcome.Ok ? null : fallbackReason ?? "注入的回退原因",
    };

    private static OptimizerSettings CurrentSettings() => new()
    {
        Games = [new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
        AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
    };

    private sealed class ScriptedSettingsStore(params SettingsLoadResult[] loads) : IGameSettingsStore
    {
        private readonly Queue<SettingsLoadResult> _loads = new(loads);
        private SettingsLoadResult? _lastLoad;

        public int LoadCalls { get; private set; }

        public int SaveCalls { get; private set; }

        public OptimizerSettings? LastSaved { get; private set; }

        public SettingsLoadResult Load()
        {
            LoadCalls++;
            if (_loads.Count > 0)
            {
                _lastLoad = _loads.Dequeue();
            }

            return _lastLoad ?? throw new InvalidOperationException("未为测试配置 Load 结果");
        }

        public SettingsSaveResult Save(OptimizerSettings settings)
        {
            SaveCalls++;
            LastSaved = settings;
            return SettingsSaveResult.Ok;
        }

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => Save(settings);
    }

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

    private sealed class RecordingWmiManager : IWmiSubscriptionManager
    {
        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];

        public List<(string Filter, string Consumer)> RemoveCalls { get; } = [];

        public WmiSubscriptionState Inspect(string filterName, string consumerName) =>
            new() { FilterName = filterName, ConsumerName = consumerName };

        public WmiOperationResult Create(WmiSubscriptionRequest request)
        {
            CreateCalls.Add(request);
            return WmiOperationResult.Ok;
        }

        public WmiOperationResult Remove(string filterName, string consumerName)
        {
            RemoveCalls.Add((filterName, consumerName));
            return WmiOperationResult.Ok;
        }
    }
}
