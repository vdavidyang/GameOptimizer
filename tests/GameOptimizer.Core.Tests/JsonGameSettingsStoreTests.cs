using System.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class JsonGameSettingsStoreTests : IDisposable
{
    private readonly string _directory;
    private readonly string _filePath;

    public JsonGameSettingsStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, "games.json");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void Load_DirectoryAtFilePath_IsUnusableInsteadOfMissing()
    {
        Directory.CreateDirectory(_filePath);
        var result = new JsonGameSettingsStore(_filePath, TimeSpan.Zero).Load();
        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.False(result.CanApplyToSystem);
    }

    [Fact]
    public void Load_InvalidPath_IsUnusableInsteadOfMissing()
    {
        var result = new JsonGameSettingsStore(_filePath + "\0", TimeSpan.Zero).Load();
        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.False(result.CanApplyToSystem);
    }

    [Fact]
    public void Load_FileReplacedByDirectory_PreservesLastKnownGoodWithoutWritePermission()
    {
        File.WriteAllText(_filePath, """{"games":[{"Name":"Mine","Process":"mine.exe","Cpu":3,"Io":2}],"antiCheat":[]}""");
        var store = new JsonGameSettingsStore(_filePath, TimeSpan.Zero);
        Assert.Equal(SettingsLoadOutcome.Ok, store.Load().Outcome);
        File.Delete(_filePath);
        Directory.CreateDirectory(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.LastKnownGood, result.Source);
        Assert.False(result.CanApplyToSystem);
        Assert.Equal("mine.exe", Assert.Single(result.Settings.Games).Process);
    }

    [Fact]
    public void Load_ParentIsUnavailable_DoesNotAuthorizeDefaultWrites()
    {
        var result = new JsonGameSettingsStore(Path.Combine(_directory, "absent", "games.json"), TimeSpan.Zero).Load();
        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.False(result.CanApplyToSystem);
    }

    [Fact]
    public void Load_FileRemovedDuringRetry_IsConfirmedMissing()
    {
        File.WriteAllText(_filePath, "locked");
        using var handle = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var remover = new Thread(() =>
        {
            Thread.Sleep(20); // 模拟读取已开始后文件被移除；与既有锁释放用例相同的外部时序。
            handle.Dispose();
            File.Delete(_filePath);
        });
        var store = new JsonGameSettingsStore(_filePath, TimeSpan.FromSeconds(1));
        try
        {
            remover.Start();
            Assert.Equal(SettingsLoadOutcome.Missing, store.Load().Outcome);
        }
        finally
        {
            Assert.True(remover.Join(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public void Load_MissingFile_FallsBackToDefaults()
    {
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.NotNull(result.FallbackReason);
        Assert.Equal(12, result.Settings.Games.Count);
        Assert.Equal(3, result.Settings.AntiCheat.Count);
    }

    [Fact]
    public void LoadReadOnly_LegacyArrayDoesNotMigrateOrCreateBackup()
    {
        var legacy = """
            [
              { "Name": "只读游戏", "Process": "readonly.exe", "Cpu": 3, "Io": 3 }
            ]
            """;
        File.WriteAllText(_filePath, legacy);

        var result = new JsonGameSettingsStore(_filePath).LoadReadOnly();

        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        Assert.Equal("readonly.exe", Assert.Single(result.Settings.Games).Process);
        Assert.Equal(legacy, File.ReadAllText(_filePath));
        Assert.Empty(Directory.GetFiles(_directory, "games.json.*.bak"));
    }

    [Fact]
    public void SaveAfterLoad_RejectsExternalChangeByRevision()
    {
        var firstStore = new JsonGameSettingsStore(_filePath);
        Assert.True(firstStore.Save(new OptimizerSettings()).Succeeded);
        var loaded = firstStore.Load();
        var secondStore = new JsonGameSettingsStore(_filePath);
        Assert.True(secondStore.Save(new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "外部修改", Process = "external.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
        }).Succeeded);

        var result = SettingsWriteGate.SaveAfterLoad(
            firstStore,
            loaded,
            new OptimizerSettings
            {
                Games = [new GameDefinition { Name = "本次修改", Process = "local.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            });

        Assert.False(result.Succeeded);
        Assert.Equal(SettingsSaveReasonCode.ConfigurationChanged, result.ReasonCode);
        Assert.Equal("external.exe", Assert.Single(firstStore.Load().Settings.Games).Process);
    }

    [Fact]
    public void SaveAfterLoad_MissingFileRevisionRejectsFileCreatedAfterLoad()
    {
        var firstStore = new JsonGameSettingsStore(_filePath);
        var loaded = firstStore.Load();
        Assert.Equal(SettingsLoadOutcome.Missing, loaded.Outcome);

        Assert.True(new JsonGameSettingsStore(_filePath).Save(new OptimizerSettings()).Succeeded);

        var result = SettingsWriteGate.SaveAfterLoad(firstStore, loaded, new OptimizerSettings());

        Assert.False(result.Succeeded);
        Assert.Equal(SettingsSaveReasonCode.ConfigurationChanged, result.ReasonCode);
    }

    [Fact]
    public void Load_InstallRootConstraint_RoundTripsAndStaysAbsentWhenUnset()
    {
        // FEAT-18：可选字段缺省不落盘（旧文件往返逐字节不变）；带约束的条目往返保留约束。
        var withConstraint = new OptimizerSettings
        {
            Games =
            [
                new() { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High, InstallRoot = @"C:\Games\A" },
                new() { Name = "游戏B", Process = "gameB.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal },
            ],
            AntiCheat =
            [
                new() { Name = "反作弊A", Process = "acA", Priority = AntiCheatPriority.Idle, InstallRoot = @"C:\Games\A" },
            ],
        };
        Assert.True(new JsonGameSettingsStore(_filePath).Save(withConstraint).Succeeded);
        var text = File.ReadAllText(_filePath);
        // JSON 文本中的反斜杠是转义形态（\\）。
        Assert.Contains("\"InstallRoot\": \"C:\\\\Games\\\\A\"", text);

        var loaded = new JsonGameSettingsStore(_filePath).Load();
        var loadedSettings = loaded.Settings;
        Assert.Equal(@"C:\Games\A", loadedSettings.Games[0].InstallRoot);
        Assert.Null(loadedSettings.Games[1].InstallRoot);
        Assert.Equal(@"C:\Games\A", loadedSettings.AntiCheat[0].InstallRoot);
    }

    [Fact]
    public void Load_OldFileWithoutInstallRoot_ReadsWithoutWarningsAndNullConstraint()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [ { "Name": "旧游戏", "Process": "old.exe", "Cpu": 3, "Io": 3 } ],
              "antiCheat": [ { "Name": "旧反作弊", "Process": "oldac", "Priority": "Idle" } ]
            }
            """);

        var loaded = new JsonGameSettingsStore(_filePath).Load();

        Assert.Empty(loaded.Warnings);
        Assert.Null(loaded.Settings.Games[0].InstallRoot);
        Assert.Null(loaded.Settings.AntiCheat[0].InstallRoot);
    }

    [Fact]
    public void Load_InvalidInstallRoot_MakesTheWholeEntryInvalidWithWarning()
    {
        // FEAT-18：约束写错的条目不能按进程名静默优化 —— 整条跳过并警告。
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "坏约束", "Process": "bad.exe", "Cpu": 3, "Io": 3, "InstallRoot": "Games\\MyGame" },
                { "Name": "好条目", "Process": "good.exe", "Cpu": 3, "Io": 3 }
              ],
              "antiCheat": []
            }
            """);

        var loaded = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(["good.exe"], loaded.Settings.Games.Select(game => game.Process));
        Assert.Contains(loaded.Warnings, warning => warning.Contains("games 段存在无效条目"));
    }

    [Fact]
    public void Load_ValidRootObject_ParsesGamesAndAntiCheat()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "英雄联盟", "Process": "League of Legends.exe", "Cpu": 3, "Io": 3 },
                { "Name": "CSGO2", "Process": "cs2.exe", "Cpu": 1, "Io": 0 }
              ],
              "antiCheat": [
                { "Name": "TX反作弊-SGuard", "Process": "SGuard", "Priority": "Idle" }
              ]
            }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Null(result.FallbackReason);
        Assert.Equal(2, result.Settings.Games.Count);
        var lol = result.Settings.Games[0];
        Assert.Equal(CpuPriority.High, lol.Cpu);
        Assert.Equal(IoPriority.High, lol.Io);
        var cs2 = result.Settings.Games[1];
        Assert.Equal(CpuPriority.Idle, cs2.Cpu);
        Assert.Equal(IoPriority.VeryLow, cs2.Io);
        var entry = Assert.Single(result.Settings.AntiCheat);
        Assert.Equal("SGuard", entry.Process);
        Assert.Equal(AntiCheatPriority.Idle, entry.Priority);
    }

    /// <summary>P1 缺陷回归：AntiCheat 段在末位/任意位置都能读到，且字符串优先级名（"Idle"）正确解析。</summary>
    [Fact]
    public void Load_CustomAntiCheatEntries_Preserved()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [ { "Name": "守望先锋", "Process": "Overwatch.exe", "Cpu": 3, "Io": 3 } ],
              "antiCheat": [
                { "Name": "自定义反作弊", "Process": "MyAntiCheat.exe", "Priority": "BelowNormal" },
                { "Name": "ACE-BASE", "Process": "ACE-BASE.sys", "Priority": "Normal" }
              ]
            }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Equal(2, result.Settings.AntiCheat.Count);
        Assert.Equal(AntiCheatPriority.BelowNormal, result.Settings.AntiCheat[0].Priority);
        Assert.Equal(AntiCheatPriority.Normal, result.Settings.AntiCheat[1].Priority);
    }

    /// <summary>
    /// 根节点既非对象也非旧数组（此处为数字）：如实回退内置默认并说明原因（MAINT-03 把这三段
    /// 拆成了 Load 的分派 + ParseRootObject / LoadLegacyArray / Defaults 三条路径）。
    /// </summary>
    [Fact]
    public void Load_RootIsNotObject_FallsBackWithReason()
    {
        File.WriteAllText(_filePath, "42");
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.Contains("根节点不是对象", result.FallbackReason);
        Assert.Equal(12, result.Settings.Games.Count);
    }

    /// <summary>schemaVersion 缺失记为 0 并警告，条目仍按当前规则解析（不因此回退默认）。</summary>
    [Fact]
    public void Load_MissingSchemaVersion_WarnsAndStillParses()
    {
        File.WriteAllText(_filePath, """
            { "games": [ { "Name": "合法项", "Process": "good.exe", "Cpu": 2, "Io": 1 } ], "antiCheat": [] }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Null(result.FallbackReason);
        var game = Assert.Single(result.Settings.Games);
        Assert.Equal("good.exe", game.Process);
        Assert.Equal(
            $"schemaVersion=0 非当前版本 {OptimizerSettings.CurrentSchemaVersion}，按当前规则解析",
            Assert.Single(result.Warnings));
    }

    /// <summary>高版本 schema fail-closed：不猜未知字段，不更新 last-known-good，也不改写 / 备份原文件。</summary>
    [Fact]
    public void Load_NewerSchemaVersion_IsCorruptAndPreservesFile()
    {
        var original = """
            {
              "schemaVersion": 99,
              "games": [ { "Name": "合法项", "Process": "good.exe", "Cpu": 2, "Io": 1, "futurePolicy": { "mode": "unknown" } } ],
              "antiCheat": [],
              "futureSection": { "keepMe": true }
            }
            """;
        File.WriteAllText(_filePath, original);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.False(result.CanApplyToSystem);
        Assert.Empty(result.Warnings);
        Assert.Contains("高于当前支持版本", result.FallbackReason);
        Assert.Equal(original, File.ReadAllText(_filePath));
        Assert.Empty(Directory.GetFiles(_directory, "games.json.*.bak"));
    }

    [Fact]
    public void SaveMutation_HigherSchemaVersion_IsBlockedWithoutBackupOrRewrite()
    {
        var original = """{ "schemaVersion": 99, "games": [], "antiCheat": [], "future": true }""";
        File.WriteAllText(_filePath, original);
        var service = new GameSettingsService(new JsonGameSettingsStore(_filePath, TimeSpan.Zero));

        var result = service.AddGame(new GameDefinition
        {
            Name = "新游戏",
            Process = "new.exe",
            Cpu = CpuPriority.Normal,
            Io = IoPriority.Normal,
        });

        Assert.False(result.Succeeded);
        Assert.Contains("schemaVersion", result.Error);
        Assert.Equal(original, File.ReadAllText(_filePath));
        Assert.Empty(Directory.GetFiles(_directory, "games.json.*.bak"));
    }

    [Fact]
    public void Load_CorruptJson_FallsBackWithoutThrowing()
    {
        File.WriteAllText(_filePath, "{ not valid json !!!");
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.NotNull(result.FallbackReason);
        Assert.Contains("解析失败", result.FallbackReason);
        Assert.Equal(12, result.Settings.Games.Count);
    }

    /// <summary>旧数组格式：P2 阶段明确报告“旧格式”并回退默认（迁移器在 P3 落地），不得静默按对象解析。</summary>
    [Fact]
    /// <summary>P3 语义：旧数组格式在加载时自动迁移为新根对象格式（P2 阶段为显式回退，计划 P3-1 改为迁移）。</summary>
    public void Load_LegacyArrayFormat_MigratesInPlaceToRootObject()
    {
        var legacy = """
            [
              { "Name": "英雄联盟", "Process": "League of Legends.exe", "Cpu": 3, "Io": 3 }
            ]
            """;
        File.WriteAllText(_filePath, legacy);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Null(result.FallbackReason);
        Assert.Single(result.Settings.Games);
        Assert.Contains("旧数组格式", result.Warnings[0]);
        // 原文件已备份且当前文件已被迁移为新格式。
        Assert.NotEmpty(Directory.GetFiles(_directory, "games.json.Legacy-*.bak"));
        var migrated = File.ReadAllText(_filePath);
        Assert.Contains("\"schemaVersion\": 1", migrated);
        Assert.Contains("\"antiCheat\": []", migrated);
    }

    /// <summary>条目级失败跳过、其余保留（对齐 旧版实现 Import-GameList 语义），并产生警告。</summary>
    [Fact]
    public void Load_InvalidEntries_SkippedWithWarnings()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [
                { "Name": "", "Process": "bad1.exe", "Cpu": 3, "Io": 3 },
                { "Name": "越界Cpu", "Process": "bad2.exe", "Cpu": 9, "Io": 3 },
                { "Name": "越界Io", "Process": "bad3.exe", "Cpu": 3, "Io": 7 },
                { "Name": "合法项", "Process": "good.exe", "Cpu": 2, "Io": 1 }
              ],
              "antiCheat": []
            }
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        var game = Assert.Single(result.Settings.Games);
        Assert.Equal("good.exe", game.Process);
        Assert.Equal(CpuPriority.Normal, game.Cpu);
        Assert.Equal(IoPriority.Low, game.Io);
        Assert.Equal(3, result.Warnings.Count);
    }

    /// <summary>
    /// CFG-05：两段都是显式空数组 = 用户主动清空列表，是合法配置（可驱动系统写入，订阅随之禁用）；
    /// 不再是"内容不可用"，否则删空列表后自动优化会永久暂停。
    /// </summary>
    [Fact]
    public void Load_ExplicitEmptyArrays_IsOkAndApplicableEmptyConfiguration()
    {
        File.WriteAllText(_filePath, """{ "schemaVersion": 1, "games": [], "antiCheat": [] }""");
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        Assert.True(result.CanApplyToSystem);
        Assert.Equal(SettingsSource.File, result.Source);
        Assert.Empty(result.Settings.Games);
        Assert.Empty(result.Settings.AntiCheat);
    }

    // ---------- P3：保存与迁移 ----------

    [Fact]
    public void Save_Then_Load_RoundTripsAllFields()
    {
        var store = new JsonGameSettingsStore(_filePath);
        var settings = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "测试游戏", Process = "test.exe", Cpu = CpuPriority.BelowNormal, Io = IoPriority.Low }],
            AntiCheat = [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.High }],
        };

        var save = store.Save(settings);
        var load = store.Load();

        Assert.True(save.Succeeded, save.Error);
        Assert.Equal(SettingsSource.File, load.Source);
        var game = Assert.Single(load.Settings.Games);
        Assert.Equal("测试游戏", game.Name);
        Assert.Equal("test.exe", game.Process);
        Assert.Equal(CpuPriority.BelowNormal, game.Cpu);
        Assert.Equal(IoPriority.Low, game.Io);
        var antiCheat = Assert.Single(load.Settings.AntiCheat);
        Assert.Equal(AntiCheatPriority.High, antiCheat.Priority);
    }

    // ---------- SET-03：配置写入工作单元（跨进程串行 / 唯一临时文件 / 锁内备份） ----------

    /// <summary>
    /// 判别性用例（时钟无关）：旧版本共用的 <c>games.json.tmp</c> 被独占持有也不影响本次写入 ——
    /// 旧实现固定写这个路径，会直接失败；新实现使用进程 ID + GUID 的唯一临时文件。
    /// </summary>
    [Fact]
    public void Save_DoesNotDependOnTheLegacySharedTempPath()
    {
        File.WriteAllText(_filePath + ".tmp", "旧版本残留的临时文件");
        var store = new JsonGameSettingsStore(_filePath);

        SettingsSaveResult save;
        using (new FileStream(_filePath + ".tmp", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            save = store.Save(DefaultSettings.Create());
        }

        Assert.True(save.Succeeded, save.Error);
        Assert.Equal("旧版本残留的临时文件", File.ReadAllText(_filePath + ".tmp"));
    }

    /// <summary>成功写入后不留下自己的临时文件；写锁文件按约定长期保留（持有句柄即持有锁）。</summary>
    [Fact]
    public void Save_LeavesNoOwnTempFileBehind()
    {
        var save = new JsonGameSettingsStore(_filePath).Save(DefaultSettings.Create());

        Assert.True(save.Succeeded, save.Error);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        Assert.True(File.Exists(_filePath + ".lock"));
    }

    /// <summary>
    /// 目标文件被独占打开：替换只有共享 / 锁定冲突的有界重试，等不到即明确失败（不无限等待），
    /// 原文件逐字节不变，且不残留自己的临时文件。
    /// </summary>
    [Fact]
    public void Save_TargetHeldExclusively_FailsWithinBoundedRetriesAndKeepsTheOriginal()
    {
        var original = """{"schemaVersion":1,"games":[{"Name":"原配置","Process":"original.exe","Cpu":3,"Io":3}],"antiCheat":[]}""";
        File.WriteAllText(_filePath, original);
        var store = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5));

        // FileShare.Read 允许写前备份读取原文件，但阻止替换（删除 / 覆盖）→ 覆盖替换重试的有界失败路径。
        using (new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var save = store.Save(DefaultSettings.Create());

            Assert.False(save.Succeeded);
            Assert.Contains("保存 games.json 失败", save.Error);
        }

        Assert.Equal(original, File.ReadAllText(_filePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>另一个写者持有配置写入锁时，等待有上限：超时即明确失败且不写盘。</summary>
    [Fact]
    [Trait("Category", "Concurrency")]
    public void Save_WriteLockHeld_FailsAfterTheBoundedWait()
    {
        var store = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5));
        using var lockHandle = new FileStream(
            _filePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var elapsed = Stopwatch.StartNew();
        var save = store.Save(DefaultSettings.Create());
        elapsed.Stop();

        Assert.False(save.Succeeded);
        Assert.Contains("等待配置写入锁超时", save.Error);
        Assert.True(elapsed.Elapsed < TimeSpan.FromSeconds(2), $"有界等待不应持续 {elapsed.Elapsed}：{save.Error}");
        Assert.False(File.Exists(_filePath));
    }

    /// <summary>写锁在等待窗口内释放：本次写入继续进行并成功（与读取重试同一取向，不把瞬时占用降级成失败）。</summary>
    [Fact]
    [Trait("Category", "Concurrency")]
    public void Save_WriteLockReleasedWithinTheWaitWindow_Recovers()
    {
        // REL-02 远端 runner 取证：并行套件占满线程池时 Task.Delay 续体会饿过等待窗口
        // （RetryableFile 用例 6.7 倍裕量在 CI 上翻车一次）—— 释放改专用线程（不依赖池调度），
        // 写锁等待窗口加宽到 2 s（释放时刻约 66 倍裕量）。语义不变：窗口内释放 → 本次写入成功。
        var store = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(2000), TimeSpan.FromMilliseconds(10));
        var lockHandle = new FileStream(_filePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var releaser = new Thread(() =>
        {
            Thread.Sleep(30); // TEST-06：模拟外部阻塞（锁被别的进程持有一小段），不是等待结果——
                              // 结果由写锁等待窗口与释放的实际时序自然决定。
            lockHandle.Dispose();
        })
        {
            IsBackground = true,
        };
        try
        {
            releaser.Start();

            var save = store.Save(DefaultSettings.Create());
            releaser.Join();

            Assert.True(save.Succeeded, save.Error);
        }
        finally
        {
            lockHandle.Dispose();
        }
    }

    /// <summary>
    /// 两个写者并发保存：写入单元把两者串行，双方都成功且最终文件始终可解析、不残留临时文件
    /// （旧实现在固定临时路径上互相覆盖 / 冲突）。
    /// </summary>
    [Fact]
    public async Task Save_TwoWritersRacing_SerializeAndLeaveAParseableFile()
    {
        var writerA = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(5));
        var writerB = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(5));
        var settingsA = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "写者A", Process = "writer-a.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
        };
        var settingsB = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "写者B", Process = "writer-b.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow }],
        };

        var runs = await Task.WhenAll(
            Task.Run(() => Enumerable.Range(0, 10).Select(_ => writerA.Save(settingsA)).ToArray()),
            Task.Run(() => Enumerable.Range(0, 10).Select(_ => writerB.Save(settingsB)).ToArray()));

        Assert.All(runs.SelectMany(r => r), save => Assert.True(save.Succeeded, save.Error));
        var final = new JsonGameSettingsStore(_filePath, TimeSpan.Zero).Load();
        Assert.Equal(SettingsLoadOutcome.Ok, final.Outcome);
        var game = Assert.Single(final.Settings.Games);
        Assert.Contains(game.Process, new[] { "writer-a.exe", "writer-b.exe" });
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>写前备份与写入在同一临界区：备份内容是替换前的那份现文件，路径经结果返回。</summary>
    [Fact]
    public void Save_WithBackupReason_CopiesTheCurrentContentBeforeReplacing()
    {
        var original = """{"schemaVersion":1,"games":[{"Name":"原配置","Process":"original.exe","Cpu":3,"Io":3}],"antiCheat":[]}""";
        File.WriteAllText(_filePath, original);
        var before = File.ReadAllBytes(_filePath);

        var save = new JsonGameSettingsStore(_filePath).Save(
            DefaultSettings.Create(), new SettingsWriteOptions { BackupReason = "Test" });

        Assert.True(save.Succeeded, save.Error);
        Assert.NotNull(save.BackupPath);
        Assert.Matches(@"games\.json\.Test-\d{8}-\d{6}-\d{3}-[0-9a-f]{32}\.bak$", save.BackupPath);
        Assert.Equal(before, File.ReadAllBytes(save.BackupPath!));
        Assert.NotEqual(before, File.ReadAllBytes(_filePath));
    }

    /// <summary>备份失败即取消写回：原文件不变、无临时文件、结果为单独标记的备份失败。</summary>
    [Fact]
    public void Save_BackupFailure_CancelsTheWriteAndKeepsTheOriginal()
    {
        var original = """{"schemaVersion":1,"games":[{"Name":"原配置","Process":"original.exe","Cpu":3,"Io":3}],"antiCheat":[]}""";
        File.WriteAllText(_filePath, original);
        var store = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5));

        using (new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var save = store.Save(DefaultSettings.Create(), new SettingsWriteOptions { BackupReason = "Import" });

            Assert.False(save.Succeeded);
            Assert.True(save.BackupFailed);
            Assert.Null(save.BackupPath);
            Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
        }

        Assert.Equal(original, File.ReadAllText(_filePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>要求备份但原文件不存在（首次保存）：正常写入，并如实返回"没有备份路径"。</summary>
    [Fact]
    public void Save_BackupReasonWithMissingFile_WritesWithoutBackupPath()
    {
        var save = new JsonGameSettingsStore(_filePath).Save(
            DefaultSettings.Create(), new SettingsWriteOptions { BackupReason = "Import" });

        Assert.True(save.Succeeded, save.Error);
        Assert.Null(save.BackupPath);
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
    }

    /// <summary>CFG-04：普通保存（未显式给原因）替换既有文件时也先备份，默认原因记作 <c>Save</c>。</summary>
    [Fact]
    public void Save_ExistingFile_BacksUpByDefault()
    {
        var original = """{"schemaVersion":1,"games":[{"Name":"原配置","Process":"original.exe","Cpu":3,"Io":3}],"antiCheat":[]}""";
        File.WriteAllText(_filePath, original);
        var before = File.ReadAllBytes(_filePath);

        var save = new JsonGameSettingsStore(_filePath).Save(DefaultSettings.Create());

        Assert.True(save.Succeeded, save.Error);
        Assert.NotNull(save.BackupPath);
        Assert.Matches(@"games\.json\.Save-\d{8}-\d{6}-\d{3}-[0-9a-f]{32}\.bak$", save.BackupPath);
        Assert.Equal(before, File.ReadAllBytes(save.BackupPath!));
        Assert.NotEqual(before, File.ReadAllBytes(_filePath));
    }

    /// <summary>CFG-04：默认备份失败同样取消写回 —— 普通保存不会在没有可回退副本时覆盖原文件。</summary>
    [Fact]
    public void Save_ExistingFile_DefaultBackupFailureCancelsTheWrite()
    {
        var original = """{"schemaVersion":1,"games":[{"Name":"原配置","Process":"original.exe","Cpu":3,"Io":3}],"antiCheat":[]}""";
        File.WriteAllText(_filePath, original);
        var store = new JsonGameSettingsStore(
            _filePath, TimeSpan.Zero, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(5));

        using (new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var save = store.Save(DefaultSettings.Create());

            Assert.False(save.Succeeded);
            Assert.True(save.BackupFailed);
            Assert.Null(save.BackupPath);
            Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
        }

        Assert.Equal(original, File.ReadAllText(_filePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    /// <summary>CFG-04 边界：首次保存（原文件不存在）没有可备份内容，BackupPath 为 null。</summary>
    [Fact]
    public void Save_NewFile_DefaultBackupProducesNoBackup()
    {
        var save = new JsonGameSettingsStore(_filePath).Save(DefaultSettings.Create());

        Assert.True(save.Succeeded, save.Error);
        Assert.Null(save.BackupPath);
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
    }

    [Fact]
    public void Save_ConsecutiveReplacements_CreateUniqueBackupsWithoutOverwriting()
    {
        var store = new JsonGameSettingsStore(_filePath);
        var first = new OptimizerSettings
        {
            Games = [new() { Name = "第一份", Process = "first.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }],
            AntiCheat = [],
        };
        var second = new OptimizerSettings
        {
            Games = [new() { Name = "第二份", Process = "second.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [],
        };
        var third = new OptimizerSettings
        {
            Games = [new() { Name = "第三份", Process = "third.exe", Cpu = CpuPriority.AboveNormal, Io = IoPriority.Low }],
            AntiCheat = [],
        };

        Assert.True(store.Save(first).Succeeded);
        var secondSave = store.Save(second);
        var thirdSave = store.Save(third);

        Assert.True(secondSave.Succeeded, secondSave.Error);
        Assert.True(thirdSave.Succeeded, thirdSave.Error);
        var backups = Directory.GetFiles(_directory, "games.json.Save-*.bak");
        Assert.Equal(2, backups.Length);
        Assert.NotEqual(secondSave.BackupPath, thirdSave.BackupPath);
        Assert.Contains(backups, path => File.ReadAllText(path).Contains("first.exe", StringComparison.Ordinal));
        Assert.Contains(backups, path => File.ReadAllText(path).Contains("second.exe", StringComparison.Ordinal));
    }

    /// <summary>保存为 UTF-8 无 BOM，属性名与既有 games.json 完全一致（根小写、条目 PascalCase）。</summary>
    [Fact]
    public void Save_WritesUtf8NoBom_WithCanonicalPropertyNames()
    {
        var store = new JsonGameSettingsStore(_filePath);

        store.Save(DefaultSettings.Create());

        var bytes = File.ReadAllBytes(_filePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "不应写入 BOM");
        var json = File.ReadAllText(_filePath);
        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains("\"games\": [", json);
        Assert.Contains("\"antiCheat\": [", json);
        Assert.Contains("\"Name\": \"英雄联盟\"", json);
        Assert.Contains("\"Priority\": \"Idle\"", json);
    }

    /// <summary>P1 缺陷回归（P3 迁移版）：旧数组末位 AntiCheat 迁移后保留，自定义优先级不丢。</summary>
    [Fact]
    public void Load_LegacyArray_WithTrailingAntiCheat_MigratesAllEntries()
    {
        File.WriteAllText(_filePath, """
            [
              { "Name": "自定义游戏", "Process": "mygame.exe", "Cpu": 5, "Io": 1 },
              { "AntiCheat": [ { "Process": "SGuard", "Priority": "Idle" }, { "Name": "自定义AC", "Process": "myac.exe", "Priority": "High" } ] }
            ]
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.File, result.Source);
        var game = Assert.Single(result.Settings.Games);
        Assert.Equal(CpuPriority.BelowNormal, game.Cpu);
        Assert.Equal(IoPriority.Low, game.Io);
        Assert.Equal(2, result.Settings.AntiCheat.Count);
        Assert.Equal("SGuard", result.Settings.AntiCheat[0].Process);
        Assert.Equal(AntiCheatPriority.Idle, result.Settings.AntiCheat[0].Priority);
        // 旧格式允许 Name 缺失：以 Process 兜底，避免迁移丢项。
        Assert.Equal("自定义AC", result.Settings.AntiCheat[1].Name);
        // 原文件已备份，当前文件已是新格式。
        Assert.NotEmpty(Directory.GetFiles(_directory, "games.json.Legacy-*.bak"));
        Assert.Contains("\"antiCheat\": [", File.ReadAllText(_filePath));
    }

    /// <summary>旧数组中的非法条目跳过并告警，其余迁移（对齐 PS 条目级语义）。</summary>
    [Fact]
    public void Load_LegacyArray_InvalidEntries_SkippedWithWarnings()
    {
        File.WriteAllText(_filePath, """
            [
              { "Name": "有效游戏", "Process": "ok.exe", "Cpu": 3, "Io": 3 },
              { "Name": "越界游戏", "Process": "bad.exe", "Cpu": 9, "Io": 3 }
            ]
            """);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        var game = Assert.Single(result.Settings.Games);
        Assert.Equal("ok.exe", game.Process);
        Assert.Contains(result.Warnings, w => w.Contains("无效游戏条目"));
    }

    /// <summary>P1 语义（P3 保持）：损坏文件备份为 .Invalid、原文件逐字节不动、回退默认。</summary>
    [Fact]
    public void Load_CorruptFile_BackedUpAsInvalid_OriginalUntouched()
    {
        var corrupt = "{ \"schemaVersion\": 1, \"games\": [ BROKEN";
        File.WriteAllText(_filePath, corrupt);
        var store = new JsonGameSettingsStore(_filePath);

        var result = store.Load();

        Assert.Equal(SettingsSource.Defaults, result.Source);
        Assert.Contains("解析失败", result.FallbackReason);
        Assert.Equal(corrupt, File.ReadAllText(_filePath));
        Assert.NotEmpty(Directory.GetFiles(_directory, "games.json.Invalid-*.bak"));
    }

    /// <summary>
    /// SET-02：同一份损坏内容在反复 Load 下只备份一次 —— Worker 回调以秒级频率触发 Load，
    /// 按时间戳命名的 .Invalid 备份不再按秒累积（本例锁定"密集连发"形态的不变量）。
    /// </summary>
    [Fact]
    public void Load_CorruptFile_RepeatedLoads_CreateOnlyOneBackup()
    {
        var corrupt = "{ \"schemaVersion\": 1, \"games\": [ BROKEN";
        File.WriteAllText(_filePath, corrupt);
        var store = new JsonGameSettingsStore(_filePath);

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var result = store.Load();
            Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        }

        var backup = Assert.Single(Directory.GetFiles(_directory, "games.json.Invalid-*.bak"));
        Assert.Equal(corrupt, File.ReadAllText(backup));
        Assert.Equal(corrupt, File.ReadAllText(_filePath));
    }

    /// <summary>
    /// SET-02 的判别性用例（时钟无关）：已存在内容相同的 .Invalid 备份时，再次 Load 不产生第二份备份。
    /// 旧实现无条件按当前时间戳复制，会留下两份 —— 本用例在旧实现上失败。
    /// </summary>
    [Fact]
    public void Load_CorruptFile_ExistingBackupWithSameContent_IsNotDuplicated()
    {
        var corrupt = "{ broken content, already backed up";
        var stalePath = Path.Combine(_directory, "games.json.Invalid-20000101-000000.bak");
        File.WriteAllText(_filePath, corrupt);
        File.WriteAllText(stalePath, corrupt);
        var store = new JsonGameSettingsStore(_filePath);

        store.Load();

        Assert.Equal(stalePath, Assert.Single(Directory.GetFiles(_directory, "games.json.Invalid-*.bak")));
        Assert.Equal(corrupt, File.ReadAllText(stalePath));
    }

    /// <summary>
    /// SET-02 的判别性用例（时钟无关）：损坏内容变化（新一轮损坏）时旧备份被清理，
    /// 目录里始终只保留当前这份损坏内容的备份。旧实现不清理、留两份 —— 本用例在旧实现上失败。
    /// </summary>
    [Fact]
    public void Load_CorruptFile_NewContent_ReplacesTheStaleBackup()
    {
        var current = "{ broken two with different content";
        var stalePath = Path.Combine(_directory, "games.json.Invalid-20000101-000000.bak");
        File.WriteAllText(_filePath, current);
        File.WriteAllText(stalePath, "{ broken one from an earlier round");
        var store = new JsonGameSettingsStore(_filePath);

        store.Load();

        var backup = Assert.Single(Directory.GetFiles(_directory, "games.json.Invalid-*.bak"));
        Assert.NotEqual(stalePath, backup);
        Assert.Equal(current, File.ReadAllText(backup));
        Assert.Equal(current, File.ReadAllText(_filePath));
    }

    // ---------- CFG-01：加载结局与"能否驱动系统写入" ----------

    /// <summary>读到并解析成功是唯一"文件形态"的可写入结局。</summary>
    [Fact]
    public void Load_ValidFile_OutcomeIsOkAndApplicable()
    {
        File.WriteAllText(_filePath, """
            { "schemaVersion": 1, "games": [ { "Name": "合法项", "Process": "good.exe", "Cpu": 2, "Io": 1 } ], "antiCheat": [] }
            """);

        var result = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        Assert.True(result.CanApplyToSystem);
    }

    /// <summary>文件不存在：内置默认列表就是本机基线，仍可作为系统写入依据（既有行为保持）。</summary>
    [Fact]
    public void Load_MissingFile_OutcomeIsMissingAndApplicable()
    {
        var result = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(SettingsLoadOutcome.Missing, result.Outcome);
        Assert.True(result.CanApplyToSystem);
        Assert.Equal(SettingsSource.Defaults, result.Source);
    }

    /// <summary>内容不可用（语法损坏 / 根节点不支持 / 条目存在但全部无效）不算可写入：内置默认只是兜底展示值。</summary>
    [Theory]
    [InlineData("{ not valid json !!!")]
    [InlineData("42")]
    [InlineData("""{ "schemaVersion": 1, "games": [ { "Name": "", "Process": "" } ], "antiCheat": [] }""")]
    [InlineData("""{ "schemaVersion": 1 }""")]
    public void Load_UnusableContent_OutcomeIsCorruptAndNotApplicable(string content)
    {
        File.WriteAllText(_filePath, content);

        var result = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.False(result.CanApplyToSystem);
    }

    /// <summary>CFG-05 边界：一段显式为空、另一段缺失不算"两段都是空数组"（不猜用户意图），仍按内容不可用处理。</summary>
    [Fact]
    public void Load_EmptyArrayWithMissingOtherSection_RemainsCorrupt()
    {
        File.WriteAllText(_filePath, """{ "schemaVersion": 1, "games": [] }""");

        var result = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.False(result.CanApplyToSystem);
    }

    [Theory]
    [InlineData("{ \"schemaVersion\": 1, \"games\": [ { \"Name\": \"游戏\", \"Process\": \"game.exe\", \"Cpu\": 3, \"Io\": 3 } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"antiCheat\": [ { \"Name\": \"反作弊\", \"Process\": \"ac.exe\", \"Priority\": \"Idle\" } ] }")]
    [InlineData("{ \"schemaVersion\": 1, \"games\": {}, \"antiCheat\": [] }")]
    [InlineData("{ \"schemaVersion\": 1, \"games\": [], \"antiCheat\": \"not-an-array\" }")]
    public void Load_MissingOrNonArrayRequiredSegment_IsCorruptAndNotApplicable(string content)
    {
        File.WriteAllText(_filePath, content);

        var result = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(SettingsLoadOutcome.Corrupt, result.Outcome);
        Assert.False(result.CanApplyToSystem);
        Assert.Contains("games / antiCheat 数组段", result.FallbackReason);
    }

    [Fact]
    public void Load_OneExplicitlyEmptySegmentAndOneValidSegment_IsOk()
    {
        File.WriteAllText(_filePath, """
            {
              "schemaVersion": 1,
              "games": [],
              "antiCheat": [ { "Name": "反作弊", "Process": "ac.exe", "Priority": "Idle" } ]
            }
            """);

        var result = new JsonGameSettingsStore(_filePath).Load();

        Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
        Assert.True(result.CanApplyToSystem);
        Assert.Empty(result.Settings.Games);
        Assert.Single(result.Settings.AntiCheat);
    }

    /// <summary>CFG-05 边界：空列表保存后再次加载仍为 Ok（写出的正是两段空数组，语义闭合）。</summary>
    [Fact]
    public void Save_EmptyConfiguration_RoundTripsAsOk()
    {
        var store = new JsonGameSettingsStore(_filePath);
        var empty = new OptimizerSettings();

        var save = store.Save(empty);
        var reload = new JsonGameSettingsStore(_filePath).Load();

        Assert.True(save.Succeeded);
        Assert.Equal(SettingsLoadOutcome.Ok, reload.Outcome);
        Assert.True(reload.CanApplyToSystem);
        Assert.Empty(reload.Settings.Games);
        Assert.Empty(reload.Settings.AntiCheat);
    }

    /// <summary>
    /// 文件被独占占用（杀软扫描 / 并发写）：有限重试后仍读不到 → Transient。
    /// 没有上次成功读取的缓存时回退内置默认，但结局已标明它不能驱动系统写入。
    /// </summary>
    [Fact]
    public void Load_FileLocked_ReturnsTransientWithoutSystemWritePermission()
    {
        File.WriteAllText(_filePath, """
            { "schemaVersion": 1, "games": [ { "Name": "我的游戏", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var store = new JsonGameSettingsStore(_filePath, TimeSpan.Zero);

        using var lockHandle = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var result = store.Load();

        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.False(result.CanApplyToSystem);
        Assert.Contains("读取 games.json 失败", result.FallbackReason);
        Assert.Equal(SettingsSource.Defaults, result.Source);
        // 磁盘上明明有一个游戏，但结果不能声称"用户配置为空"：默认列表只是兜底展示值。
        Assert.DoesNotContain(result.Settings.Games, g => g.Process == "mine.exe");
    }

    /// <summary>
    /// 同一进程内上次成功读取的配置用于兜底展示（界面不会突然变成 12 个内置游戏），
    /// 但它同样不能把系统写入重新变成允许 —— 结局仍是 Transient。
    /// </summary>
    [Fact]
    public void Load_FileBecomesUnreadable_AfterSuccess_ReturnsLastKnownGoodButStaysUnusable()
    {
        File.WriteAllText(_filePath, """
            { "schemaVersion": 1, "games": [ { "Name": "我的游戏", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        var store = new JsonGameSettingsStore(_filePath, TimeSpan.Zero);
        Assert.Equal(SettingsLoadOutcome.Ok, store.Load().Outcome);
        // 磁盘内容已换成另一份配置，但本次读不到：应当返回上次成功读取的那份。
        File.WriteAllText(_filePath, """
            { "schemaVersion": 1, "games": [ { "Name": "新游戏", "Process": "new.exe", "Cpu": 2, "Io": 1 } ], "antiCheat": [] }
            """);

        using var lockHandle = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var result = store.Load();

        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.Equal(SettingsSource.LastKnownGood, result.Source);
        Assert.False(result.CanApplyToSystem);
        var game = Assert.Single(result.Settings.Games);
        Assert.Equal("mine.exe", game.Process);
    }

    [Fact]
    public void Load_AfterSuccessfulSave_UsesSavedSettingsAsLastKnownGood()
    {
        var store = new JsonGameSettingsStore(_filePath, TimeSpan.Zero);
        var saved = new OptimizerSettings
        {
            Games = [new() { Name = "已保存", Process = "saved.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
            AntiCheat = [],
        };

        Assert.True(store.Save(saved).Succeeded);
        using var lockHandle = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None);

        var result = store.Load();

        Assert.Equal(SettingsLoadOutcome.Transient, result.Outcome);
        Assert.Equal(SettingsSource.LastKnownGood, result.Source);
        Assert.Equal("saved.exe", Assert.Single(result.Settings.Games).Process);
    }

    /// <summary>瞬时占用（扫描窗口）在重试内结束后必须恢复为正常读取，而不是降级成"不可用"。
    /// 重试间隔取宽余量（500 ms ≫ 20 ms 释放延迟）：全量套件并行负载下计时线程可能被饿，窄窗口会偶发误报。</summary>
    [Fact]
    [Trait("Category", "Concurrency")]
    public async Task Load_TransientLockReleasedWithinRetryWindow_Recovers()
    {
        File.WriteAllText(_filePath, """
            { "schemaVersion": 1, "games": [ { "Name": "我的游戏", "Process": "mine.exe", "Cpu": 3, "Io": 3 } ], "antiCheat": [] }
            """);
        // REL-02 同口径：释放改专用线程（池线程饿过窗口的风险），读取重试窗口加宽到 2 s。
        var store = new JsonGameSettingsStore(_filePath, TimeSpan.FromMilliseconds(2000));
        var lockHandle = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None);
        var releaser = new Thread(() =>
        {
            Thread.Sleep(20); // TEST-06：模拟外部阻塞（读占用短占后释放），不是等待结果——
                              // 结果由读取重试窗口与释放的实际时序自然决定。
            lockHandle.Dispose();
        })
        {
            IsBackground = true,
        };
        try
        {
            releaser.Start();

            var result = store.Load();   // 首次失败，重试窗口内占用已释放
            releaser.Join();

            Assert.Equal(SettingsLoadOutcome.Ok, result.Outcome);
            Assert.Equal("mine.exe", Assert.Single(result.Settings.Games).Process);
        }
        finally
        {
            lockHandle.Dispose();
        }
    }
}

public class DefaultSettingsTests
{
    /// <summary>兜底列表必须沿用旧版实现的兜底列表（12 游戏 + 3 反作弊）。</summary>
    [Fact]
    public void Defaults_MatchPowerShellBaseline()
    {
        var settings = DefaultSettings.Create();

        Assert.Equal(OptimizerSettings.CurrentSchemaVersion, settings.SchemaVersion);
        Assert.Equal(12, settings.Games.Count);
        Assert.All(settings.Games, g => Assert.True(GameSettingsValidator.IsValid(g)));
        Assert.Equal(3, settings.AntiCheat.Count);
        Assert.All(settings.AntiCheat, a => Assert.True(GameSettingsValidator.IsValid(a)));

        Assert.Contains(settings.Games, g => g.Process == "League of Legends.exe" && g.Cpu == CpuPriority.High && g.Io == IoPriority.High);
        Assert.All(settings.AntiCheat, a => Assert.Equal(AntiCheatPriority.Idle, a.Priority));
    }
}
