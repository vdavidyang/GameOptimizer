using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>游戏列表增删改查用例（P3-1）：校验、重复进程名拒绝、持久化回读。</summary>
public sealed class GameSettingsServiceTests : IDisposable
{
    private readonly string _filePath;
    private readonly JsonGameSettingsStore _store;
    private readonly GameSettingsService _service;

    public GameSettingsServiceTests()
    {
        _filePath = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"), "games.json");
        Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
        _store = new JsonGameSettingsStore(_filePath);
        _service = new GameSettingsService(_store);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_filePath)!, recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    [Fact]
    public void AddGame_ValidInstallRoot_PersistsAndRoundTrips()
    {
        var save = _service.AddGame(new GameDefinition
        {
            Name = "约束游戏",
            Process = "constrained.exe",
            Cpu = CpuPriority.Normal,
            Io = IoPriority.Normal,
            InstallRoot = @"C:\Games\Constrained",
        });

        Assert.True(save.Succeeded, save.Error);
        Assert.Equal(@"C:\Games\Constrained", Assert.Single(_service.Load().Settings.Games, game => game.Process == "constrained.exe").InstallRoot);
    }

    [Fact]
    public void AddGame_InvalidInstallRoot_IsRejectedWithoutWriting()
    {
        // FEAT-18：约束写错等于该条目永远不被优化 —— 保存入口当场拒绝，不写半有效配置。
        var save = _service.AddGame(new GameDefinition
        {
            Name = "坏约束",
            Process = "badroot.exe",
            Cpu = CpuPriority.Normal,
            Io = IoPriority.Normal,
            InstallRoot = "Games\\Relative",
        });

        Assert.False(save.Succeeded);
        Assert.Contains("绝对路径", save.Error);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void UpdateGame_InvalidInstallRoot_IsRejected()
    {
        Assert.True(_service.AddGame(new GameDefinition { Name = "游戏", Process = "g.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }).Succeeded);

        var save = _service.UpdateGame("g.exe", new GameDefinition
        {
            Name = "游戏",
            Process = "g.exe",
            Cpu = CpuPriority.Normal,
            Io = IoPriority.Normal,
            InstallRoot = @"C:\Games\My*Game",
        });

        Assert.False(save.Succeeded);
        Assert.Contains("不合法", save.Error);
    }

    [Fact]
    public void AddGamesAndAntiCheats_InvalidInstallRoot_FailsThatItemWithoutBlockingOthers()
    {
        var batch = _service.AddGamesAndAntiCheats(
        [
            new GameDefinition { Name = "坏", Process = "badroot.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal, InstallRoot = @"C:\Games\A*" },
            new GameDefinition { Name = "好", Process = "goodroot.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal, InstallRoot = @"C:\Games\Good" },
        ],
        []);

        Assert.Equal(OperationStatus.Failed, batch.Items[0].Status);
        Assert.Equal(OperationStatus.Succeeded, batch.Items[1].Status);
        var games = _service.Load().Settings.Games;
        Assert.Null(games.Find(game => game.Process == "badroot.exe"));
        Assert.NotNull(games.Find(game => game.Process == "goodroot.exe"));
    }

    [Fact]
    public void AddGame_ValidEntry_PersistsToFile()
    {
        var save = _service.AddGame(new GameDefinition { Name = "新游戏", Process = "new.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal });

        Assert.True(save.Succeeded, save.Error);
        var reloaded = _service.Load();
        Assert.Contains(reloaded.Settings.Games, g => g.Process == "new.exe" && g.Cpu == CpuPriority.Normal);
    }

    [Fact]
    public void AddGame_DuplicateProcessName_Rejected()
    {
        var first = _service.AddGame(new GameDefinition { Name = "A", Process = "dup.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var second = _service.AddGame(new GameDefinition { Name = "B", Process = "DUP.EXE", Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.True(first.Succeeded);
        Assert.False(second.Succeeded);
        Assert.Contains("相同进程名", second.Error);
    }

    /// <summary>SET-07：去重键是归一化进程名（缺省 .exe）——"game" 与 "game.exe" 是同一映像，两个方向都拒绝。</summary>
    [Theory]
    [InlineData("game", "game.exe")]
    [InlineData("game.exe", "game")]
    public void AddGame_ProcessNameNormalizesToSameImage_RejectedAsDuplicate(string first, string second)
    {
        var countBefore = _service.Load().Settings.Games.Count;
        var added = _service.AddGame(new GameDefinition { Name = "A", Process = first, Cpu = CpuPriority.High, Io = IoPriority.High });

        var duplicate = _service.AddGame(new GameDefinition { Name = "B", Process = second, Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.True(added.Succeeded, added.Error);
        Assert.False(duplicate.Succeeded);
        Assert.Contains("相同进程名", duplicate.Error);
        Assert.Equal(countBefore + 1, _service.Load().Settings.Games.Count);
    }

    [Fact]
    public void AddAntiCheat_ProcessNameNormalizesToSameImage_RejectedAsDuplicate()
    {
        var added = _service.AddAntiCheat(new AntiCheatDefinition { Name = "A", Process = "acprobe.exe", Priority = AntiCheatPriority.Idle });

        var duplicate = _service.AddAntiCheat(new AntiCheatDefinition { Name = "B", Process = "acprobe", Priority = AntiCheatPriority.Idle });

        Assert.True(added.Succeeded, added.Error);
        Assert.False(duplicate.Succeeded);
        Assert.Contains("相同进程名", duplicate.Error);
    }

    [Fact]
    public void AddGame_InvalidEntry_RejectedWithoutWrite()
    {
        var save = _service.AddGame(new GameDefinition { Name = "", Process = "x.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.False(save.Succeeded);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void UpdateGame_ExistingProcess_UpdatesFields()
    {
        _service.AddGame(new GameDefinition { Name = "旧名", Process = "game.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var save = _service.UpdateGame("game.exe", new GameDefinition { Name = "新名", Process = "game.exe", Cpu = CpuPriority.Idle, Io = IoPriority.VeryLow });

        Assert.True(save.Succeeded, save.Error);
        var game = _service.Load().Settings.Games.Single(g => g.Process == "game.exe");
        Assert.Equal("新名", game.Name);
        Assert.Equal(CpuPriority.Idle, game.Cpu);
    }

    [Fact]
    public void UpdateGame_MissingProcess_Rejected()
    {
        var save = _service.UpdateGame("missing.exe", new GameDefinition { Name = "X", Process = "missing.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        Assert.False(save.Succeeded);
    }

    [Fact]
    public void RemoveGame_ExistingProcess_Removes()
    {
        _service.AddGame(new GameDefinition { Name = "目标", Process = "gone.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var save = _service.RemoveGame("gone.exe");

        Assert.True(save.Succeeded, save.Error);
        Assert.DoesNotContain(_service.Load().Settings.Games, g => g.Process == "gone.exe");
    }

    [Fact]
    public void RemoveGame_BareName_RemovesExeEntry()
    {
        // SET-07：删除同样按归一化进程名匹配 —— "gone" 指向已存在的 "gone.exe"。
        _service.AddGame(new GameDefinition { Name = "目标", Process = "gone.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var save = _service.RemoveGame("gone");

        Assert.True(save.Succeeded, save.Error);
        Assert.DoesNotContain(_service.Load().Settings.Games, g => GameSettingsSemantics.SameProcess(g.Process, "gone.exe"));
    }

    [Fact]
    public void RemoveGame_MissingProcess_ReturnsError()
    {
        var save = _service.RemoveGame("never.exe");

        Assert.False(save.Succeeded);
        Assert.Contains("未找到", save.Error);
    }

    // ---- 反作弊增补与批量形态（FEAT-02） ----

    [Fact]
    public void AddAntiCheat_ValidEntry_PersistsToFile()
    {
        var save = _service.AddAntiCheat(new AntiCheatDefinition { Name = "第三方反作弊", Process = "BEService", Priority = AntiCheatPriority.Idle });

        Assert.True(save.Succeeded, save.Error);
        var reloaded = _service.Load();
        Assert.Contains(reloaded.Settings.AntiCheat, entry => entry.Process == "BEService" && entry.Priority == AntiCheatPriority.Idle);
    }

    [Fact]
    public void AddAntiCheat_DuplicateProcessName_RejectedCaseInsensitively()
    {
        var first = _service.AddAntiCheat(new AntiCheatDefinition { Name = "A", Process = "BEService", Priority = AntiCheatPriority.Idle });

        var second = _service.AddAntiCheat(new AntiCheatDefinition { Name = "B", Process = "beservice", Priority = AntiCheatPriority.Idle });

        Assert.True(first.Succeeded, first.Error);
        Assert.False(second.Succeeded);
        Assert.Contains("相同进程名", second.Error);
    }

    [Fact]
    public void AddAntiCheat_InvalidEntry_RejectedWithoutWrite()
    {
        var save = _service.AddAntiCheat(new AntiCheatDefinition { Name = "", Process = "x", Priority = AntiCheatPriority.Idle });

        Assert.False(save.Succeeded);
        Assert.Contains("反作弊条目无效", save.Error);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void AddGamesAndAntiCheats_MixedBatch_FoldsPerEntryOutcome()
    {
        // 起点是内置兜底列表（无 games.json 时 Load 即回退默认），断言只针对本用例涉及的条目。
        _service.AddGame(new GameDefinition { Name = "既有", Process = "existing.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var batch = _service.AddGamesAndAntiCheats(
        [
            new GameDefinition { Name = "新增一", Process = "new1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "重复既有", Process = "EXISTING.EXE", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "重复批内", Process = "new1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "", Process = "invalid.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "新增二", Process = "new2.exe", Cpu = CpuPriority.AboveNormal, Io = IoPriority.Normal },
        ], []);

        // 逐条折算：新增成功 / 与既有列表重复跳过 / 与批内先到条目重复跳过 / 无效失败 / 新增成功。
        Assert.Equal(
            [OperationStatus.Succeeded, OperationStatus.Skipped, OperationStatus.Skipped, OperationStatus.Failed, OperationStatus.Succeeded],
            batch.Items.Select(i => i.Status));
        // 目标名取条目名；条目名为空时回退进程名（无效条目也必须能被回显定位）。
        Assert.Equal(["新增一", "重复既有", "重复批内", "invalid.exe", "新增二"], batch.Items.Select(i => i.Target));
        Assert.Equal(2, batch.SucceededCount);
        Assert.Equal(2, batch.SkippedCount);
        Assert.Equal(1, batch.FailedCount);
        Assert.True(batch.HasFailures);

        // 重复与无效条目不改动列表（各进程名恰好一份）；无效条目按校验错误报告原因。
        var games = _service.Load().Settings.Games;
        Assert.Single(games, g => string.Equals(g.Process, "new1.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Single(games, g => string.Equals(g.Process, "existing.exe", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(games, g => g.Process == "new2.exe" && g.Cpu == CpuPriority.AboveNormal);
        Assert.DoesNotContain(games, g => g.Process == "invalid.exe");
        Assert.Contains("已存在相同进程名的游戏条目", batch.Items[1].Message);
        Assert.Contains("游戏条目无效", batch.Items[3].Message);
    }

    [Fact]
    public void AddGamesAndAntiCheats_MixedAntiCheatBatch_FoldsPerEntryOutcome()
    {
        var batch = _service.AddGamesAndAntiCheats([],
        [
            new AntiCheatDefinition { Name = "新增反作弊", Process = "BEService", Priority = AntiCheatPriority.Idle },
            new AntiCheatDefinition { Name = "重复", Process = "BESERVICE", Priority = AntiCheatPriority.Idle },
        ]);

        Assert.Equal([OperationStatus.Succeeded, OperationStatus.Skipped], batch.Items.Select(i => i.Status));
        Assert.Single(_service.Load().Settings.AntiCheat, a => string.Equals(a.Process, "BEService", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AddGamesAndAntiCheats_EmptyBatch_WritesNothing()
    {
        var batch = _service.AddGamesAndAntiCheats([], []);

        Assert.Empty(batch.Items);
        Assert.Equal(0, batch.SucceededCount + batch.FailedCount + batch.SkippedCount);
        Assert.False(File.Exists(_filePath));
    }

    /// <summary>SET-01 验收：30 个预设一次读盘 + 一次原子落盘（旧实现逐条 Load + Save）。</summary>
    [Fact]
    public void AddGamesAndAntiCheats_ThirtyPresets_LoadsAndSavesExactlyOnce()
    {
        var store = new FakeStore();

        var batch = new GameSettingsService(store).AddGamesAndAntiCheats(
            Enumerable.Range(1, 30)
                .Select(i => new GameDefinition { Name = $"预设{i}", Process = $"preset{i}.exe", Cpu = CpuPriority.High, Io = IoPriority.High })
                .ToList(),
            []);

        Assert.All(batch.Items, item => Assert.Equal(OperationStatus.Succeeded, item.Status));
        Assert.Equal(30, batch.SucceededCount);
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(1, store.SaveCalls);
    }

    [Fact]
    public void AddGamesAndAntiCheats_SaveFailure_ReportsEveryAddedEntryAsFailedWithoutClaimingSuccess()
    {
        var store = new FakeStore { SaveFails = true };

        var batch = new GameSettingsService(store).AddGamesAndAntiCheats(
        [
            new GameDefinition { Name = "一", Process = "one.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "二", Process = "two.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        [new AntiCheatDefinition { Name = "反作弊", Process = "BEService", Priority = AntiCheatPriority.Idle }]);

        Assert.All(batch.Items, item => Assert.Equal(OperationStatus.Failed, item.Status));
        Assert.Contains("保存失败", batch.Items[0].Message);
        // 一次读取、一次保存：保存失败时原文件未被改动（原子替换由存储实现保证），不谎报成功。
        Assert.Equal(1, store.LoadCalls);
        Assert.Equal(1, store.SaveCalls);
    }

    // ---- SEC-05 关键系统进程准入 ----

    [Fact]
    public void AddGame_ProtectedSystemProcess_RejectedWithoutWrite()
    {
        var save = _service.AddGame(new GameDefinition
        {
            Name = "注入的登录进程",
            Process = "lsass.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.False(save.Succeeded);
        Assert.Contains("关键系统进程", save.Error);
        Assert.Contains("lsass.exe", save.Error);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void AddGame_PathLikeProcess_RejectedWithoutWrite()
    {
        var save = _service.AddGame(new GameDefinition
        {
            Name = "路径形态进程",
            Process = @"C:\Games\evil.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.False(save.Succeeded);
        Assert.Contains("进程名不合法", save.Error);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void AddAntiCheat_ProtectedSystemProcess_RejectedWithoutWrite()
    {
        var save = _service.AddAntiCheat(new AntiCheatDefinition
        {
            Name = "注入的服务控制进程",
            Process = "services",
            Priority = AntiCheatPriority.Idle,
        });

        Assert.False(save.Succeeded);
        Assert.Contains("关键系统进程", save.Error);
        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void UpdateGame_RenamingToProtectedProcess_RejectedWithoutWrite()
    {
        _service.AddGame(new GameDefinition { Name = "安全条目", Process = "safe.exe", Cpu = CpuPriority.High, Io = IoPriority.High });

        var save = _service.UpdateGame("safe.exe", new GameDefinition
        {
            Name = "改名",
            Process = "winlogon.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.False(save.Succeeded);
        Assert.Contains("关键系统进程", save.Error);
        Assert.Equal("safe.exe", Assert.Single(_service.Load().Settings.Games, g => g.Process == "safe.exe").Process);
    }

    /// <summary>手工编辑进配置的受保护条目必须能通过编辑改成合法进程名（修复入口，不是新增写入面）。</summary>
    [Fact]
    public void UpdateGame_HandEditedProtectedEntry_CanBeRenamedToSafeProcess()
    {
        _store.Save(new OptimizerSettings
        {
            Games = [new() { Name = "注入条目", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
        });

        var save = _service.UpdateGame("lsass.exe", new GameDefinition
        {
            Name = "已修正",
            Process = "game.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
        });

        Assert.True(save.Succeeded, save.Error);
        var game = Assert.Single(_service.Load().Settings.Games);
        Assert.Equal("game.exe", game.Process);
    }

    [Fact]
    public void AddGamesAndAntiCheats_ProtectedAndPathEntries_FailedWhileValidEntriesPersisted()
    {
        var batch = _service.AddGamesAndAntiCheats(
        [
            new GameDefinition { Name = "新增一", Process = "batch-ok1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "注入登录进程", Process = "lsass.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "路径形态", Process = @"C:\Games\evil.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new GameDefinition { Name = "新增二", Process = "batch-ok2.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        [new AntiCheatDefinition { Name = "注入服务控制", Process = "svchost", Priority = AntiCheatPriority.Idle }]);

        Assert.Equal(
            [OperationStatus.Succeeded, OperationStatus.Failed, OperationStatus.Failed, OperationStatus.Succeeded, OperationStatus.Failed],
            batch.Items.Select(i => i.Status));
        Assert.Contains("关键系统进程", batch.Items[1].Message);
        Assert.Contains("进程名不合法", batch.Items[2].Message);
        Assert.Contains("关键系统进程", batch.Items[4].Message);
        Assert.Equal(2, batch.SucceededCount);
        Assert.Equal(3, batch.FailedCount);

        var settings = _service.Load().Settings;
        Assert.Contains(settings.Games, g => g.Process == "batch-ok1.exe");
        Assert.Contains(settings.Games, g => g.Process == "batch-ok2.exe");
        Assert.DoesNotContain(settings.Games, g => string.Equals(g.Process, "lsass.exe", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(settings.Games, g => g.Process == @"C:\Games\evil.exe");
        Assert.DoesNotContain(settings.AntiCheat, a => string.Equals(a.Process, "svchost", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>内存存储：专门驱动"保存失败如实报告、不谎报成功"与"一次读盘一次落盘"分支（真实实现无注入面）。</summary>
    private sealed class FakeStore : IGameSettingsStore
    {
        public bool SaveFails { get; init; }

        /// <summary>加载结局注入（CFG-04 门禁用例）：非 Ok / Missing 时用例必须零写盘。</summary>
        public SettingsLoadOutcome Outcome { get; init; } = SettingsLoadOutcome.Ok;

        public int LoadCalls { get; private set; }

        public int SaveCalls { get; private set; }

        public SettingsLoadResult Load()
        {
            LoadCalls++;
            return new SettingsLoadResult
            {
                Settings = DefaultSettings.Create(),
                Outcome = Outcome,
                FallbackReason = Outcome == SettingsLoadOutcome.Ok ? null : "注入的不可用结局",
            };
        }

        public SettingsSaveResult Save(OptimizerSettings settings)
        {
            SaveCalls++;
            return SaveFails ? SettingsSaveResult.Fail("注入的保存失败") : SettingsSaveResult.Ok;
        }

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options) => Save(settings);
    }

    // ---------- CFG-04：配置不可用时所有变更入口零写盘 ----------

    [Theory]
    [InlineData(SettingsLoadOutcome.Corrupt, "配置损坏")]
    [InlineData(SettingsLoadOutcome.Transient, "配置读取失败")]
    public void Mutations_WhenConfigurationUnavailable_RefuseWithoutSaving(SettingsLoadOutcome outcome, string expected)
    {
        var store = new FakeStore { Outcome = outcome };
        var service = new GameSettingsService(store);

        var add = service.AddGame(new GameDefinition { Name = "新增", Process = "new.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal });
        var antiCheat = service.AddAntiCheat(new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.Idle });
        var update = service.UpdateGame("any.exe", new GameDefinition { Name = "改", Process = "any.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal });
        var remove = service.RemoveGame("any.exe");
        var whole = service.SaveSettings(new OptimizerSettings());

        foreach (var result in new[] { add, antiCheat, update, remove, whole })
        {
            Assert.False(result.Succeeded);
            Assert.Contains(expected, result.Error);
            Assert.Contains("本次未改写 games.json", result.Error);
        }

        Assert.Equal(0, store.SaveCalls);
    }

    [Fact]
    public void BatchAdd_WhenConfigurationUnavailable_FailsEveryItemWithoutSaving()
    {
        var store = new FakeStore { Outcome = SettingsLoadOutcome.Corrupt };
        var service = new GameSettingsService(store);

        var batch = service.AddGamesAndAntiCheats(
            [new GameDefinition { Name = "新增", Process = "new.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal }],
            [new AntiCheatDefinition { Name = "反作弊", Process = "ac.exe", Priority = AntiCheatPriority.Idle }]);

        Assert.Equal([OperationStatus.Failed, OperationStatus.Failed], batch.Items.Select(item => item.Status));
        Assert.All(batch.Items, item => Assert.Contains("配置损坏", item.Message));
        Assert.Equal(0, store.SaveCalls);
    }

    /// <summary>真实文件回归：损坏的 games.json 在编辑被拒绝后逐字节不变（不被"内置默认 ± 编辑"覆盖）。</summary>
    [Fact]
    public void AddGame_WhenFileIsCorrupt_LeavesTheFileByteIdentical()
    {
        const string corrupt = "{ this is not valid json";
        File.WriteAllText(_filePath, corrupt);

        var save = _service.AddGame(new GameDefinition { Name = "新增", Process = "new.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal });

        Assert.False(save.Succeeded);
        Assert.Contains("配置损坏", save.Error);
        Assert.Equal(corrupt, File.ReadAllText(_filePath));
    }

    /// <summary>瞬时读取失败（文件被独占）同样拒绝编辑；释放锁后文件内容保持原样。</summary>
    [Fact]
    public void AddGame_WhenFileIsLocked_RefusesAndKeepsTheFile()
    {
        const string original = """{"schemaVersion":1,"games":[{"Name":"原配置","Process":"original.exe","Cpu":3,"Io":3}],"antiCheat":[]}""";
        File.WriteAllText(_filePath, original);
        var service = new GameSettingsService(new JsonGameSettingsStore(_filePath, TimeSpan.Zero));

        using (new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var save = service.AddGame(new GameDefinition { Name = "新增", Process = "new.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Normal });

            Assert.False(save.Succeeded);
            Assert.Contains("配置读取失败", save.Error);
        }

        Assert.Equal(original, File.ReadAllText(_filePath));
    }
}
