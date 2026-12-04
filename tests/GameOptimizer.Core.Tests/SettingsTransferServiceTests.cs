using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 配置导出 / 导入用例（FEAT-03）：导出文本与 games.json 同 schema（同一写入器）、
/// 导入的逐条校验与差异三分支、确认前不写盘、写盘前必备份、合并语义（同名覆盖 / 不动的条目保持）
/// 与导入成功后的订阅核对。全部走用例自建的临时目录，不触碰 %ProgramData%。
/// </summary>
public sealed class SettingsTransferServiceTests : IDisposable
{
    private const string WorkerExePath = @"C:\App\Worker\GameOptimizer.Worker.exe";

    private readonly string _directory;
    private readonly string _settingsPath;
    private readonly string _importPath;
    private readonly JsonGameSettingsStore _store;
    private readonly FakeWmiManager _wmi = new();
    private readonly SettingsTransferService _service;

    public SettingsTransferServiceTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _settingsPath = Path.Combine(_directory, "games.json");
        _importPath = Path.Combine(_directory, "imported-config.json");
        _store = new JsonGameSettingsStore(_settingsPath);
        _service = new SettingsTransferService(
            _store,
            new SubscriptionReconciliationCoordinator(
                new AntiCheatSubscriptionRefresher(_wmi),
                new GameAffinitySubscriptionRefresher(_wmi),
                new GameExitSubscriptionRefresher(_wmi),
                new GameLaunchSubscriptionRefresher(_wmi),
                new WorkerInstallation(WorkerExePath)));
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

    // ---- 导出：schema 与写盘 ----

    [Fact]
    public void PreviewImport_MalformedEntryShapes_ReturnsPerEntryFailuresWithoutWriting()
    {
        File.WriteAllText(_importPath, """{"schemaVersion":1,"games":[42,null,[],{"Name":"valid","Process":"valid.exe","Cpu":3,"Io":2}],"antiCheat":[{"Name":"ac","Process":"ac.exe","Priority":false}]}""");
        var preview = _service.PreviewImport(_importPath);
        Assert.True(preview.Succeeded);
        Assert.Equal(4, preview.InvalidCount);
        Assert.Single(preview.Candidate.Games);
        Assert.False(File.Exists(_settingsPath));
    }

    [Fact]
    public void BuildExportContent_UsesTheGamesJsonSchemaByteForByte()
    {
        var content = _service.BuildExportContent(Sample());

        Assert.Equal(1, content.GamesExported);
        Assert.Equal(1, content.AntiCheatExported);
        // 与 JsonGameSettingsStore 同一写入器：根小写、条目 PascalCase、缩进两格、非 ASCII 不转义、无尾随换行。
        // 换行符取平台的 Environment.NewLine（写入器默认），与 Save 落盘的内容逐字节同形。
        Assert.Equal(
            """
            {
              "schemaVersion": 1,
              "games": [
                {
                  "Name": "英雄联盟",
                  "Process": "League of Legends.exe",
                  "Cpu": 3,
                  "Io": 3
                }
              ],
              "antiCheat": [
                {
                  "Name": "TX反作弊-SGuard",
                  "Process": "SGuard",
                  "Priority": "Idle"
                }
              ]
            }
            """.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
            content.Text);
        // 导出只是序列化：不写任何文件。
        Assert.False(File.Exists(_importPath));
    }

    [Fact]
    public void WriteExport_WritesUtf8WithoutBom()
    {
        var content = _service.BuildExportContent(Sample());

        var result = _service.WriteExport(_importPath, content);

        Assert.True(result.Succeeded);
        Assert.Equal(Encoding.UTF8.GetBytes(content.Text), File.ReadAllBytes(_importPath));
        Assert.False(File.ReadAllBytes(_importPath).AsSpan().StartsWith(Encoding.UTF8.GetPreamble()));
    }

    [Fact]
    public void BuildExportContent_StripsInstallRootConstraintsButKeepsEntryCounts()
    {
        // FEAT-18 隐私定案：安装目录约束是本机绝对路径，不随导出离开本机；条目本身照常导出。
        var settings = Sample();
        settings.Games[0] = new GameDefinition
        {
            Name = settings.Games[0].Name,
            Process = settings.Games[0].Process,
            Cpu = settings.Games[0].Cpu,
            Io = settings.Games[0].Io,
            InstallRoot = @"C:\Games\League",
        };
        settings.AntiCheat[0] = new AntiCheatDefinition
        {
            Name = settings.AntiCheat[0].Name,
            Process = settings.AntiCheat[0].Process,
            Priority = settings.AntiCheat[0].Priority,
            InstallRoot = @"C:\Games\League",
        };

        var content = _service.BuildExportContent(settings);

        Assert.DoesNotContain("InstallRoot", content.Text);
        Assert.Equal(1, content.GamesExported);
        Assert.Equal(1, content.AntiCheatExported);
    }

    [Fact]
    public void Export_ThenLoad_RoundTripsThroughTheStoreReader()
    {
        var exported = _service.BuildExportContent(Sample());
        Assert.True(_service.WriteExport(_importPath, exported).Succeeded);

        var loaded = new JsonGameSettingsStore(_importPath).Load();

        Assert.Equal(SettingsSource.File, loaded.Source);
        Assert.Empty(loaded.Warnings);
        Assert.Equal("英雄联盟", Assert.Single(loaded.Settings.Games).Name);
        Assert.Equal(CpuPriority.High, loaded.Settings.Games[0].Cpu);
        Assert.Equal(IoPriority.High, loaded.Settings.Games[0].Io);
        Assert.Equal("SGuard", Assert.Single(loaded.Settings.AntiCheat).Process);
    }

    [Fact]
    public void WriteExport_UnwritableTarget_ReportsFailureWithoutThrowing()
    {
        // 目标路径是已存在的目录：写入必然失败，用例层不抛异常（结果对象贯穿）。
        var result = _service.WriteExport(_directory, _service.BuildExportContent(Sample()));

        Assert.False(result.Succeeded);
        Assert.Contains("写入导出文件失败", result.Error);
    }

    [Fact]
    public void WriteExport_ReplaceFailsWhileTargetIsLocked_ExistingFilePreserved()
    {
        // FILE-01：导出经共享的原子写入单元 —— 目标被外部句柄独占时替换失败，
        // 已有导出文件逐字节不变，且不留本次临时文件。
        var exported = _service.BuildExportContent(Sample());
        Assert.True(_service.WriteExport(_importPath, exported).Succeeded);
        var originalBytes = File.ReadAllBytes(_importPath);
        var failingService = new SettingsTransferService(
            _store,
            new SubscriptionReconciliationCoordinator(
                new AntiCheatSubscriptionRefresher(_wmi),
                new GameAffinitySubscriptionRefresher(_wmi),
                new GameExitSubscriptionRefresher(_wmi),
                new GameLaunchSubscriptionRefresher(_wmi),
                new WorkerInstallation(WorkerExePath)),
            new GameOptimizer.Core.IO.AtomicTextFileWriter(TimeSpan.Zero));

        using (var lockHandle = new FileStream(_importPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = failingService.WriteExport(_importPath, failingService.BuildExportContent(Sample()));
            Assert.False(result.Succeeded);
            Assert.Contains("写入导出文件失败", result.Error);
        }

        Assert.Equal(originalBytes, File.ReadAllBytes(_importPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    // ---- 导入预览：候选文件不可用 ----

    [Fact]
    public void PreviewImport_MissingFile_ReportsErrorWithoutWriting()
    {
        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains("导入文件不存在", preview.Error);
        Assert.Empty(preview.Items.Items);
        Assert.Equal(0, preview.WritableCount);
        Assert.False(File.Exists(_settingsPath));
    }

    [Fact]
    public void PreviewImport_EmptyPath_ReportsError()
    {
        Assert.Equal("导入文件路径为空", _service.PreviewImport("  ").Error);
    }

    [Fact]
    public void PreviewImport_BrokenJson_ReportsParseError()
    {
        File.WriteAllText(_importPath, "{ \"games\": [");

        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains("导入文件解析失败", preview.Error);
    }

    [Fact]
    public void PreviewImport_LegacyArrayRoot_RejectedAsNotCurrentFormat()
    {
        // 旧数组格式由升级导入路径（LegacyUserSettingsImporter / Load 的迁移）处理，不在此重复一套迁移。
        File.WriteAllText(_importPath, """[{"Name":"旧条目","Process":"legacy.exe","Cpu":3,"Io":3}]""");

        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains("根节点必须是对象", preview.Error);
    }

    [Fact]
    public void PreviewImport_DoesNotTouchTheSettingsFile()
    {
        Assert.True(_store.Save(Sample()).Succeeded);
        var before = File.ReadAllBytes(_settingsPath);
        File.WriteAllText(_importPath, """
            {"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.True(preview.Succeeded);
        Assert.Equal(1, preview.AddedCount);
        Assert.Equal(before, File.ReadAllBytes(_settingsPath));
        // 读取损坏文件本身仍可留下存储层的 .Invalid 诊断备份；统一门控不得再生成导入写入单元的备份。
        Assert.Empty(Directory.GetFiles(_directory, "games.json.Import-*.bak"));
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
    }

    // ---- 导入预览：差异三分支 ----

    [Fact]
    public void PreviewImport_ComputesTheThreeDifferenceKindsAndKeepsOnlyWritableEntries()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[
               {"Name":"游戏一改","Process":"GAME1.EXE","Cpu":1,"Io":0},
               {"Name":"游戏二","Process":"game2.exe","Cpu":6,"Io":2},
               {"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3},
               {"Name":"","Process":"","Cpu":3,"Io":3},
               {"Name":"越界","Process":"bad.exe","Cpu":9,"Io":3}],
             "antiCheat":[{"Name":"反作弊","Process":"sguard.exe","Priority":"Idle"}]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.True(preview.Succeeded);
        // 新增 1（new.exe）；跳过 3 = 冲突 1（game1 值不同按导入覆盖）+ 完全相同的 2（game2 与反作弊）；
        // 无效 2（空条目、越界优先级）。
        Assert.Equal(1, preview.AddedCount);
        Assert.Equal(3, preview.ConflictCount);
        Assert.Equal(2, preview.InvalidCount);
        Assert.Equal(
            [OperationStatus.Skipped, OperationStatus.Skipped, OperationStatus.Succeeded, OperationStatus.Failed, OperationStatus.Failed, OperationStatus.Skipped],
            preview.Items.Items.Select(item => item.Status));
        Assert.Contains("按导入文件覆盖：GAME1.EXE", preview.Items.Items[0].Message);
        Assert.Equal("游戏一改", preview.Items.Items[0].Target);
        Assert.Contains("已存在完全相同配置", preview.Items.Items[1].Message);
        Assert.Equal("游戏二", preview.Items.Items[1].Target);
        Assert.Contains("将新增 new.exe", preview.Items.Items[2].Message);
        Assert.Contains("无效条目", preview.Items.Items[3].Message);
        // 无效条目也要能被回显定位（Name/Process 都缺时用序号）。
        Assert.Equal("游戏第 4 项", preview.Items.Items[3].Target);
        Assert.Contains("无效条目", preview.Items.Items[4].Message);
        Assert.Equal("越界", preview.Items.Items[4].Target);
        // 只有需要写入的条目进候选（新增的游戏三 + 覆盖的 game1，无效与同值条目不在内）。
        Assert.Equal(["GAME1.EXE", "new.exe"], preview.Candidate.Games.Select(g => g.Process));
        Assert.Equal(CpuPriority.Idle, preview.Candidate.Games[0].Cpu);
        Assert.Empty(preview.Candidate.AntiCheat);
        Assert.Equal(2, preview.WritableCount);
    }

    [Fact]
    public void PreviewImport_DuplicateProcessNameInsideFile_KeepsFirstAndRejectsLater()
    {
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[
               {"Name":"首次","Process":"dup.exe","Cpu":3,"Io":3},
               {"Name":"重复","Process":"DUP.EXE","Cpu":1,"Io":0}],
             "antiCheat":[]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.Equal(OperationStatus.Succeeded, preview.Items.Items[0].Status);
        Assert.Equal(OperationStatus.Failed, preview.Items.Items[1].Status);
        Assert.Contains("文件内重复进程名：DUP.EXE", preview.Items.Items[1].Message);
        Assert.Equal(["dup.exe"], preview.Candidate.Games.Select(g => g.Process));
        Assert.Equal(CpuPriority.High, preview.Candidate.Games[0].Cpu);
    }

    /// <summary>SET-07：只差 FEAT-19 覆盖字段的导入如实计入"将覆盖"，确认后按导入文件写回。</summary>
    [Fact]
    public void PreviewImport_DifferingOnlyInPolicyOverride_CountsAsOverwriteAndApplies()
    {
        var current = CurrentSettings();
        current.Games[0] = new GameDefinition
        {
            Name = "游戏一",
            Process = "game1.exe",
            Cpu = CpuPriority.High,
            Io = IoPriority.High,
            AffinityPolicyOverride = GameAffinityPolicyOverride.Standard,
        };
        Assert.True(_store.Save(current).Succeeded);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"游戏一","Process":"game1.exe","Cpu":3,"Io":3}],
             "antiCheat":[]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.Equal(0, preview.UnchangedCount);
        Assert.Equal(1, preview.OverwriteCount);
        Assert.Contains("按导入文件覆盖：game1.exe", preview.Items.Items[0].Message);
        Assert.Single(preview.Candidate.Games);

        var applied = _service.ApplyImport(preview);

        Assert.True(applied.Performed, applied.Reason);
        Assert.Equal(1, applied.OverwrittenCount);
        var saved = _store.Load().Settings;
        Assert.Equal(GameAffinityPolicyOverride.Inherit, Assert.Single(saved.Games, g => g.Process == "game1.exe").AffinityPolicyOverride);
    }

    /// <summary>SET-07：只差 FEAT-18 身份约束的导入同样计入"将覆盖"（约束值参与语义相等）。</summary>
    [Fact]
    public void PreviewImport_DifferingOnlyInInstallRoot_CountsAsOverwrite()
    {
        var current = CurrentSettings();
        current.Games[1] = new GameDefinition
        {
            Name = "游戏二",
            Process = "game2.exe",
            Cpu = CpuPriority.AboveNormal,
            Io = IoPriority.Normal,
            InstallRoot = @"C:\Games\Game2",
        };
        Assert.True(_store.Save(current).Succeeded);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"游戏二","Process":"game2.exe","Cpu":6,"Io":2}],
             "antiCheat":[]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.Equal(0, preview.UnchangedCount);
        Assert.Equal(1, preview.OverwriteCount);
        Assert.Single(preview.Candidate.Games);
    }

    /// <summary>SET-07：去重键为归一化进程名 —— 与现有条目按映像匹配，文件内 "dup" / "DUP.EXE" 判重。</summary>
    [Fact]
    public void PreviewImport_NormalizedProcessNames_MatchExistingAndRejectFileInternalDuplicates()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[
               {"Name":"游戏二","Process":"GAME2","Cpu":6,"Io":2},
               {"Name":"首次","Process":"dup","Cpu":3,"Io":3},
               {"Name":"重复","Process":"DUP.EXE","Cpu":1,"Io":0}],
             "antiCheat":[]}
            """);

        var preview = _service.PreviewImport(_importPath);

        // GAME2 与现有 game2.exe 是同一映像且值相同 → 无需改动；dup / DUP.EXE 归一化后重复 → 后者失败。
        Assert.Equal(1, preview.UnchangedCount);
        Assert.Equal(0, preview.OverwriteCount);
        Assert.Equal(1, preview.AddedCount);
        Assert.Equal(1, preview.InvalidCount);
        Assert.Contains("文件内重复进程名：DUP.EXE", preview.Items.Items[2].Message);
        Assert.Equal(["dup"], preview.Candidate.Games.Select(g => g.Process));
    }

    /// <summary>SET-07：按裸进程名导入覆盖现有 .exe 条目时不产生第二个条目。</summary>
    [Fact]
    public void ApplyImport_BareNameOverwritesExistingExeEntryWithoutDuplicating()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"游戏二改","Process":"game2","Cpu":1,"Io":0}],
             "antiCheat":[]}
            """);
        var preview = _service.PreviewImport(_importPath);
        Assert.Equal(1, preview.OverwriteCount);

        var applied = _service.ApplyImport(preview);

        Assert.True(applied.Performed, applied.Reason);
        var merged = _store.Load().Settings;
        Assert.Equal(2, merged.Games.Count);
        var game = Assert.Single(merged.Games, g => GameSettingsSemantics.SameProcess(g.Process, "game2.exe"));
        Assert.Equal("game2", game.Process);
        Assert.Equal(CpuPriority.Idle, game.Cpu);
    }

    /// <summary>SEC-05：导入预览与新增 / 编辑同一套准入 —— 受保护进程与路径形态进程名失败且不进候选。</summary>
    [Fact]
    public void PreviewImport_ProtectedAndPathEntries_FailedAndExcludedFromCandidate()
    {
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[
               {"Name":"注入登录进程","Process":"lsass.exe","Cpu":3,"Io":3},
               {"Name":"路径形态","Process":"C:\\Games\\evil.exe","Cpu":3,"Io":3},
               {"Name":"安全游戏","Process":"safe.exe","Cpu":3,"Io":3}],
             "antiCheat":[{"Name":"注入服务控制","Process":"svchost","Priority":"Idle"}]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.True(preview.Succeeded);
        Assert.Equal(3, preview.InvalidCount);
        Assert.Equal(1, preview.AddedCount);
        Assert.Contains("关键系统进程", preview.Items.Items[0].Message);
        Assert.Contains("进程名不合法", preview.Items.Items[1].Message);
        Assert.Contains("关键系统进程", preview.Items.Items[3].Message);
        Assert.Equal(["safe.exe"], preview.Candidate.Games.Select(g => g.Process));
        Assert.Empty(preview.Candidate.AntiCheat);

        // 应用同一份预览：机器级配置只写入安全条目，受保护进程不落盘。
        var applied = _service.ApplyImport(preview);
        Assert.True(applied.Performed, applied.Reason);
        Assert.Equal(1, applied.AddedCount);
        var saved = new JsonGameSettingsStore(_settingsPath).Load();
        Assert.Contains(saved.Settings.Games, g => g.Process == "safe.exe");
        Assert.DoesNotContain(saved.Settings.Games, g => string.Equals(g.Process, "lsass.exe", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(saved.Settings.AntiCheat, a => string.Equals(a.Process, "svchost", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void PreviewImport_MissingSegments_YieldEmptyDiff()
    {
        WriteImportFile("""{"schemaVersion":1}""");

        var preview = _service.PreviewImport(_importPath);

        Assert.True(preview.Succeeded);
        Assert.Empty(preview.Items.Items);
        Assert.Equal(0, preview.WritableCount);
    }

    // ---- 导入边界（SET-02）：跨种类同名、大小 / schemaVersion / 条目数闸 ----

    [Fact]
    public void PreviewImport_SameProcessNameAcrossKinds_ClassifiedIndependently()
    {
        // 机器级 CRUD 的进程名去重按种类各自独立（游戏查游戏列表、反作弊查反作弊列表），
        // 预览共用 seen 会把跨种类同名误报为"文件内重复"（SET-02）。
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"同名游戏","Process":"abc.exe","Cpu":3,"Io":3}],
             "antiCheat":[{"Name":"同名反作弊","Process":"ABC.EXE","Priority":"Idle"}]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.True(preview.Succeeded);
        Assert.All(preview.Items.Items, item => Assert.Equal(OperationStatus.Succeeded, item.Status));
        Assert.Equal(["abc.exe"], preview.Candidate.Games.Select(g => g.Process));
        Assert.Equal(["ABC.EXE"], preview.Candidate.AntiCheat.Select(a => a.Process));
        Assert.Equal(2, preview.WritableCount);
    }

    [Fact]
    public void PreviewImport_FileAboveTheSizeCap_RejectedBeforeReading()
    {
        // 超过 5 MB 的文件在整读进内存之前就被拒绝：错误是"大小上限"而不是解析失败（内容甚至不必是合法 JSON）。
        File.WriteAllText(_importPath, new string('x', (int)SettingsTransferService.MaxImportFileBytes + 1));

        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains("大小超过上限", preview.Error);
        Assert.Empty(preview.Items.Items);
        Assert.Equal(0, preview.WritableCount);
    }

    [Fact]
    public void PreviewImport_FutureSchemaVersion_RejectedAsWhole()
    {
        // 导入是显式的数据注入路径：非当前 schema 的条目映射规则可能不同，整份拒绝而不是按当前规则"猜"。
        WriteImportFile("""
            {"schemaVersion":2,
             "games":[{"Name":"未来版本","Process":"future.exe","Cpu":3,"Io":3}],"antiCheat":[]}
            """);

        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains("schemaVersion=2 不是当前支持的版本 1", preview.Error);
        Assert.Empty(preview.Items.Items);
        Assert.Equal(0, preview.WritableCount);
        Assert.False(File.Exists(_settingsPath));
    }

    [Fact]
    public void PreviewImport_MissingSchemaVersion_RejectedAsWhole()
    {
        WriteImportFile("""{"games":[{"Name":"缺版本","Process":"no-version.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");

        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains("缺少有效的 schemaVersion", preview.Error);
        Assert.Empty(preview.Items.Items);
    }

    [Fact]
    public void PreviewImport_SegmentAboveTheEntryCap_RejectedAsWhole()
    {
        var games = string.Join(",",
            Enumerable.Range(0, SettingsTransferService.MaxImportEntriesPerSegment + 1)
                .Select(i => $$"""{"Name":"游戏{{i}}","Process":"g{{i}}.exe","Cpu":3,"Io":3}"""));
        WriteImportFile($$"""{"schemaVersion":1,"games":[{{games}}],"antiCheat":[]}""");

        var preview = _service.PreviewImport(_importPath);

        Assert.False(preview.Succeeded);
        Assert.Contains($"games 段条目数（{SettingsTransferService.MaxImportEntriesPerSegment + 1}）超过上限", preview.Error);
        Assert.Empty(preview.Items.Items);
    }

    // ---- 导入应用：确认前不写、写前必备份 ----

    [Fact]
    public void ApplyImport_FailedPreview_RefusesWithoutWriting()
    {
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.False(result.Performed);
        Assert.Contains("导入文件不存在", result.Reason);
        Assert.Null(result.BackupPath);
        Assert.False(File.Exists(_settingsPath));
    }

    [Fact]
    public void ApplyImport_NoValidEntries_RefusesWithoutWriting()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        var before = File.ReadAllBytes(_settingsPath);
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"","Process":"","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.False(result.Performed);
        Assert.Contains("没有可用的有效条目", result.Reason);
        Assert.Equal(before, File.ReadAllBytes(_settingsPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
    }

    [Fact]
    public void ApplyImport_AllEntriesIdentical_ReportsNoDifferenceWithoutWriting()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        var before = File.ReadAllBytes(_settingsPath);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"游戏一","Process":"game1.exe","Cpu":3,"Io":3}],
             "antiCheat":[{"Name":"反作弊","Process":"sguard.exe","Priority":"Idle"}]}
            """);
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.Equal(2, preview.ConflictCount);
        Assert.False(result.Performed);
        Assert.Contains("没有差异", result.Reason);
        Assert.Equal(before, File.ReadAllBytes(_settingsPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
    }

    [Fact]
    public void ApplyImport_BacksUpTheCurrentFileThenMergesByProcessName()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        var before = File.ReadAllBytes(_settingsPath);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[
               {"Name":"游戏一改","Process":"game1.exe","Cpu":1,"Io":0},
               {"Name":"新游戏","Process":"new.exe","Cpu":6,"Io":2}],
             "antiCheat":[{"Name":"新反作弊","Process":"newac.exe","Priority":"High"}]}
            """);
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.True(result.Performed);
        Assert.Null(result.Reason);
        // 合并语义：game1 按导入文件覆盖、new 追加、导入文件里没有的 game2 / sguard 保持原位。
        var merged = _store.Load().Settings;
        Assert.Equal(["game1.exe", "game2.exe", "new.exe"], merged.Games.Select(g => g.Process));
        Assert.Equal("游戏一改", merged.Games[0].Name);
        Assert.Equal(CpuPriority.Idle, merged.Games[0].Cpu);
        Assert.Equal(["sguard.exe", "newac.exe"], merged.AntiCheat.Select(a => a.Process));
        // 本次导入的写入计数（SET-02）：新增 2（new.exe 游戏 + newac.exe 反作弊）、覆盖 1（game1）——
        // 不是合并后的机器配置总数（3 个游戏 / 2 个反作弊）。
        Assert.Equal(2, result.AddedCount);
        Assert.Equal(1, result.OverwrittenCount);
        // 备份在覆盖之前产生且内容是覆盖前的原文件。
        Assert.NotNull(result.BackupPath);
        Assert.Matches(@"games\.json\.Import-\d{8}-\d{6}-\d{3}-[0-9a-f]{32}\.bak$", result.BackupPath);
        Assert.Equal(before, File.ReadAllBytes(result.BackupPath!));
    }

    [Fact]
    public void ApplyImport_NoExistingSettingsFile_MergesIntoTheBuiltInDefaultsWithoutBackup()
    {
        // 机器上还没有 games.json：当前配置的两种口径（界面所见 / 既有编辑路径的起点）都是内置默认，
        // 因此导入按同一口径合并进去（与 AddGame 首次落盘的行为同形），没有现文件可备份。
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.True(result.Performed);
        Assert.Null(result.BackupPath);
        var written = _store.Load();
        Assert.Equal(SettingsSource.File, written.Source);
        Assert.Contains(written.Settings.Games, g => g.Process == "new.exe");
        Assert.True(written.Settings.Games.Count > 1);
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
    }

    [Fact]
    public void ApplyImport_WhenCurrentFileCannotBeRead_RefusesBeforeBackupWithoutTouchingTheCurrentFile()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        var before = File.ReadAllBytes(_settingsPath);
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = _service.PreviewImport(_importPath);

        using (var hold = new FileStream(_settingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = _service.ApplyImport(preview);

            Assert.False(result.Performed);
            Assert.Contains("当前配置不可作为导入基准", result.Reason);
            Assert.Null(result.BackupPath);
        }

        Assert.Equal(before, File.ReadAllBytes(_settingsPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.bak"));
    }

    [Fact]
    public void ApplyImport_WhenCurrentFileIsCorrupt_RefusesBeforeBackupWithoutTouchingTheCurrentFile()
    {
        const string corrupt = "{ this is not valid json";
        File.WriteAllText(_settingsPath, corrupt);
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.False(result.Performed);
        Assert.Contains("当前配置不可作为导入基准", result.Reason);
        Assert.Contains("配置损坏", result.Reason);
        Assert.Null(result.BackupPath);
        Assert.Equal(corrupt, File.ReadAllText(_settingsPath));
        // Load records the malformed source as an .Invalid diagnostic backup; no Import write-unit backup is allowed.
        Assert.Empty(Directory.GetFiles(_directory, "games.json.Import-*.bak"));
        Assert.Single(Directory.GetFiles(_directory, "games.json.Invalid-*.bak"));
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
    }

    [Fact]
    public void ApplyImport_SaveFailure_ReportsFailureAndKeepsTheBackup()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        var before = File.ReadAllBytes(_settingsPath);
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var failing = new FailingStore(_store, _settingsPath);
        var service = new SettingsTransferService(
            failing,
            new SubscriptionReconciliationCoordinator(
                new AntiCheatSubscriptionRefresher(_wmi),
                new GameAffinitySubscriptionRefresher(_wmi),
                new GameExitSubscriptionRefresher(_wmi),
                new GameLaunchSubscriptionRefresher(_wmi),
                new WorkerInstallation(WorkerExePath)));
        var preview = service.PreviewImport(_importPath);

        var result = service.ApplyImport(preview);

        Assert.False(result.Performed);
        Assert.Contains("写入机器级配置失败", result.Reason);
        Assert.Contains("备份保留在", result.Reason);
        Assert.NotNull(result.BackupPath);
        Assert.Equal(before, File.ReadAllBytes(result.BackupPath!));
        Assert.Equal(before, File.ReadAllBytes(_settingsPath));
        Assert.Empty(_wmi.CreateCalls);
    }

    // ---- 导入应用：订阅核对 ----

    [Fact]
    public void ApplyImport_ReconcilesBothSubscriptionsFromTheImportedLists()
    {
        Assert.True(_store.Save(CurrentSettings()).Succeeded);
        _wmi.SeedComplete(KnownIdentifiers.AntiCheatWmiFilterName, KnownIdentifiers.AntiCheatWmiConsumerName);
        _wmi.SeedComplete(KnownIdentifiers.GameAffinityWmiFilterName, KnownIdentifiers.GameAffinityWmiConsumerName);
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],
             "antiCheat":[{"Name":"新反作弊","Process":"newac.exe","Priority":"High"}]}
            """);
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.True(result.Performed);
        Assert.Empty(result.Notes);
        Assert.Equal(2, _wmi.CreateCalls.Count);
        var antiCheatRequest = Assert.Single(_wmi.CreateCalls, r => r.FilterName == KnownIdentifiers.AntiCheatWmiFilterName);
        Assert.Contains("newac.exe", antiCheatRequest.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandOptimizeAntiCheat, antiCheatRequest.ConsumerCommandLineTemplate);
        var affinityRequest = Assert.Single(_wmi.CreateCalls, r => r.FilterName == KnownIdentifiers.GameAffinityWmiFilterName);
        Assert.Contains("game1.exe", affinityRequest.Query);
        Assert.Contains("new.exe", affinityRequest.Query);
        Assert.Contains(KnownIdentifiers.WorkerCommandOptimizeGameAffinity, affinityRequest.ConsumerCommandLineTemplate);
    }

    [Fact]
    public void ApplyImport_DisabledSubscriptions_ProducesNoWmiWrites()
    {
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.True(result.Performed);
        Assert.Empty(result.Notes);
        Assert.Empty(_wmi.CreateCalls);
        Assert.Empty(_wmi.RemoveCalls);
    }

    [Fact]
    public void ApplyImport_SubscriptionInspectFailure_StillPerformsWithNotes()
    {
        _wmi.InspectError = "注入的查询失败";
        WriteImportFile("""{"schemaVersion":1,"games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],"antiCheat":[]}""");
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        // 配置已写入且不回滚；按变更分节（RECON-01：本候选只有游戏段）核对的三条游戏相关订阅
        // 全部失败并逐条记备注（下次启动的既有核对会再次收敛）；反作弊订阅不在本次分节内，不产生备注。
        Assert.True(result.Performed);
        Assert.Equal(3, result.Notes.Count);
        Assert.Contains(result.Notes, note => note.Contains("游戏相关性订阅未完成按新列表的核对"));
        Assert.Contains(result.Notes, note => note.Contains("游戏退出还原订阅未完成按新列表的核对"));
        Assert.Contains(result.Notes, note => note.Contains("游戏启动激活订阅未完成按新列表的核对"));
        Assert.DoesNotContain(result.Notes, note => note.Contains("反作弊订阅"));
        Assert.All(result.Notes, note => Assert.Contains("下次启动会再次核对", note));
        Assert.Empty(_wmi.CreateCalls);
        Assert.Contains(_store.Load().Settings.Games, g => g.Process == "new.exe");
    }

    /// <summary>RECON-01：候选两段都写入时（InspectError 注入）四条订阅都核对、都失败、逐条记备注。</summary>
    [Fact]
    public void ApplyImport_BothSegmentsWritten_AllFourSubscriptionsReconciledAndReported()
    {
        _wmi.InspectError = "注入的查询失败";
        WriteImportFile("""
            {"schemaVersion":1,
             "games":[{"Name":"新游戏","Process":"new.exe","Cpu":3,"Io":3}],
             "antiCheat":[{"Name":"新反作弊","Process":"newac.exe","Priority":"High"}]}
            """);
        var preview = _service.PreviewImport(_importPath);

        var result = _service.ApplyImport(preview);

        Assert.True(result.Performed);
        Assert.Equal(4, result.Notes.Count);
        Assert.Contains(result.Notes, note => note.Contains("反作弊订阅未完成按新列表的核对"));
        Assert.Contains(result.Notes, note => note.Contains("游戏相关性订阅未完成按新列表的核对"));
        Assert.Contains(result.Notes, note => note.Contains("游戏退出还原订阅未完成按新列表的核对"));
        Assert.Contains(result.Notes, note => note.Contains("游戏启动激活订阅未完成按新列表的核对"));
    }

    // ---- 导出 → 导入 的完整往返（用户场景：迁移 / 恢复） ----

    [Fact]
    public void ExportThenImport_RestoresTheExportedConfiguration()
    {
        Assert.True(_store.Save(Sample()).Succeeded);
        var exported = _service.BuildExportContent(_store.Load().Settings);
        Assert.True(_service.WriteExport(_importPath, exported).Succeeded);
        // 机器上的配置随后被改坏 / 改动：导入导出文件应把它恢复成导出时的样子。
        Assert.True(_store.Save(new OptimizerSettings
        {
            Games = [new() { Name = "别的游戏", Process = "other.exe", Cpu = CpuPriority.Normal, Io = IoPriority.Low }],
        }).Succeeded);

        var preview = _service.PreviewImport(_importPath);
        var result = _service.ApplyImport(preview);

        Assert.True(result.Performed);
        var restored = _store.Load().Settings;
        // 合并而非替换：导入文件里没有的 other.exe 保持原位（现有条目的位置不动），导出的条目追加在后。
        Assert.Equal(["other.exe", "League of Legends.exe"], restored.Games.Select(g => g.Process));
        Assert.Equal("英雄联盟", restored.Games[1].Name);
        Assert.Equal("SGuard", Assert.Single(restored.AntiCheat).Process);
    }

    // ---- 布景 ----

    private static OptimizerSettings Sample() => new()
    {
        Games =
        [
            new() { Name = "英雄联盟", Process = "League of Legends.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
        ],
        AntiCheat =
        [
            new() { Name = "TX反作弊-SGuard", Process = "SGuard", Priority = AntiCheatPriority.Idle },
        ],
    };

    private static OptimizerSettings CurrentSettings() => new()
    {
        Games =
        [
            new() { Name = "游戏一", Process = "game1.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            new() { Name = "游戏二", Process = "game2.exe", Cpu = CpuPriority.AboveNormal, Io = IoPriority.Normal },
        ],
        AntiCheat = [new() { Name = "反作弊", Process = "sguard.exe", Priority = AntiCheatPriority.Idle }],
    };

    private void WriteImportFile(string json) => File.WriteAllText(_importPath, json);

    /// <summary>
    /// 导入写入失败的注入面（真实存储没有失败注入点）：保留真实读取，只让保存失败；
    /// SET-03 的写前备份仍按真实存储的命名形态生成（否则"失败时备份保留"这个断言就没有意义）。
    /// </summary>
    private sealed class FailingStore(IGameSettingsStore inner, string filePath) : IGameSettingsStore
    {
        public SettingsLoadResult Load() => inner.Load();

        public SettingsSaveResult Save(OptimizerSettings settings) => SettingsSaveResult.Fail("注入的保存失败");

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
        {
            if (string.IsNullOrEmpty(options.BackupReason) || !File.Exists(filePath))
            {
                return Save(settings);
            }

            try
            {
                var backupPath = $"{filePath}.{options.BackupReason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                File.Copy(filePath, backupPath, overwrite: true);
                return SettingsSaveResult.Fail("注入的保存失败") with { BackupPath = backupPath };
            }
            catch (Exception ex)
            {
                return SettingsSaveResult.Fail($"备份 games.json 失败：{ex.Message}") with { BackupFailed = true };
            }
        }
    }

    /// <summary>内存订阅管理器：只记录创建请求与三要素现场，驱动真实 Refresher 的核对语义。</summary>
    private sealed class FakeWmiManager : IWmiSubscriptionManager
    {
        private readonly Dictionary<(string Filter, string Consumer), WmiSubscriptionState> _states = [];

        public string? InspectError { get; set; }

        public List<WmiSubscriptionRequest> CreateCalls { get; } = [];

        public List<(string Filter, string Consumer)> RemoveCalls { get; } = [];

        public WmiSubscriptionState Inspect(string filterName, string consumerName)
        {
            if (InspectError is not null)
            {
                return WmiSubscriptionState.Failed(filterName, consumerName, InspectError);
            }

            return _states.TryGetValue((filterName, consumerName), out var state)
                ? state
                : new WmiSubscriptionState { FilterName = filterName, ConsumerName = consumerName };
        }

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

        /// <summary>布置一条"三要素齐全但查询/命令行已过期"的订阅：核对必须发现漂移并重建。</summary>
        public void SeedComplete(string filterName, string consumerName) =>
            _states[(filterName, consumerName)] = new WmiSubscriptionState
            {
                FilterName = filterName,
                ConsumerName = consumerName,
                FilterExists = true,
                ConsumerExists = true,
                BindingExists = true,
                FilterQuery = "stale query",
                ConsumerCommandLine = "stale command",
            };
    }
}
