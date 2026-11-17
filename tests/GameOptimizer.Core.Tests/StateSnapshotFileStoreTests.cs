using System.Text.Json;
using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Status;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 状态快照文件格式（FEAT-06）：v1 格式序列化 → 解析的全字段往返、文件存储的结构闸
/// （大小上限 / schemaVersion / 结构损坏）与原子写入、默认路径落点。
/// </summary>
public sealed class StateSnapshotFileStoreTests : IDisposable
{
    private readonly string _directory;

    public StateSnapshotFileStoreTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "GameOptimizerSnapshotFileTests", Guid.NewGuid().ToString("N"));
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

    private string PathOf(params string[] segments) => Path.Combine([_directory, .. segments]);

    [Fact]
    public void Write_Read_RoundTripsAllSections()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("snapshot.json");
        var snapshot = new StateSnapshot
        {
            CreatedAt = new DateTimeOffset(2026, 10, 24, 12, 0, 0, TimeSpan.FromHours(8)),
            ToolVersion = "1.2.3",
            Settings = new SnapshotSettingsSection
            {
                Outcome = SettingsLoadOutcome.Ok,
                Content = JsonGameSettingsStore.Serialize(new OptimizerSettings
                {
                    Games = [new GameDefinition { Name = "游戏A", Process = "gameA.exe", Cpu = CpuPriority.High, Io = IoPriority.High }],
                    AntiCheat = [new AntiCheatDefinition { Name = "反作弊A", Process = "sguard", Priority = AntiCheatPriority.Idle }],
                }),
            },
            Ifeo =
            [
                new SnapshotIfeoEntry
                {
                    Process = "gameA.exe",
                    CpuPresent = true,
                    IoPresent = true,
                    CpuValue = (int)CpuPriority.High,
                    IoValue = (int)IoPriority.High,
                    OwnedBackup = true,
                    Ownership = IfeoPriorityOwnership.Owned,
                },
                new SnapshotIfeoEntry
                {
                    Process = "foreign.exe",
                    CpuPresent = true,
                    CpuValue = 2,
                    OwnedBackup = false,
                    Ownership = IfeoPriorityOwnership.Foreign,
                },
                new SnapshotIfeoEntry
                {
                    Process = "broken.exe",
                    QuerySucceeded = false,
                    Error = "注入的查询失败",
                },
            ],
            WmiSubscriptions =
            [
                new SnapshotWmiSubscription
                {
                    FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                    ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
                    FilterExists = true,
                    ConsumerExists = true,
                    BindingExists = true,
                    FilterQuery = "SELECT * FROM __InstanceCreationEvent",
                    ConsumerCommandLine = @"""C:\Worker\GameOptimizer.Worker.exe"" optimize-anticheat",
                },
                new SnapshotWmiSubscription
                {
                    FilterName = KnownIdentifiers.GameAffinityWmiFilterName,
                    ConsumerName = KnownIdentifiers.GameAffinityWmiConsumerName,
                    QuerySucceeded = false,
                    Error = "注入的 WMI 查询失败",
                },
            ],
            PowerPlan = new SnapshotPowerPlan
            {
                Exists = true,
                Name = KnownIdentifiers.PowerPlanName,
                IsActive = true,
                ActiveSchemeGuid = "11111111-2222-3333-4444-555555555555",
            },
        };

        var written = store.Write(snapshot, path);

        Assert.True(written.Succeeded, written.Error);
        var read = store.Read(path);

        Assert.Equal(StateSnapshotReadOutcome.Ok, read.Outcome);
        var restored = read.Snapshot!;
        Assert.Equal(StateSnapshot.CurrentSchemaVersion, restored.SchemaVersion);
        Assert.Equal(snapshot.CreatedAt, restored.CreatedAt);
        Assert.Equal("1.2.3", restored.ToolVersion);

        Assert.Equal(SettingsLoadOutcome.Ok, restored.Settings.Outcome);
        Assert.Equal(snapshot.Settings.Content, restored.Settings.Content);
        Assert.Null(restored.Settings.FallbackReason);

        Assert.Equal(3, restored.Ifeo.Count);
        Assert.Equal("gameA.exe", restored.Ifeo[0].Process);
        Assert.True(restored.Ifeo[0].CpuPresent);
        Assert.Equal((int)CpuPriority.High, restored.Ifeo[0].CpuValue);
        Assert.Equal((int)IoPriority.High, restored.Ifeo[0].IoValue);
        Assert.True(restored.Ifeo[0].OwnedBackup);
        Assert.Equal(IfeoPriorityOwnership.Owned, restored.Ifeo[0].Ownership);
        Assert.False(restored.Ifeo[1].IoPresent);
        Assert.Equal(IfeoPriorityOwnership.Foreign, restored.Ifeo[1].Ownership);
        Assert.False(restored.Ifeo[2].QuerySucceeded);
        Assert.Equal("注入的查询失败", restored.Ifeo[2].Error);

        Assert.Equal(2, restored.WmiSubscriptions.Count);
        Assert.True(restored.WmiSubscriptions[0].FilterExists);
        Assert.Equal("SELECT * FROM __InstanceCreationEvent", restored.WmiSubscriptions[0].FilterQuery);
        Assert.Equal(WmiSubscriptionCompleteness.Complete, restored.WmiSubscriptions[0].Completeness);
        Assert.False(restored.WmiSubscriptions[1].QuerySucceeded);
        Assert.Equal(WmiSubscriptionCompleteness.Unknown, restored.WmiSubscriptions[1].Completeness);

        Assert.True(restored.PowerPlan.QuerySucceeded);
        Assert.True(restored.PowerPlan.Exists);
        Assert.Equal(KnownIdentifiers.PowerPlanName, restored.PowerPlan.Name);
        Assert.True(restored.PowerPlan.IsActive);
        Assert.Equal("11111111-2222-3333-4444-555555555555", restored.PowerPlan.ActiveSchemeGuid);
    }

    [Fact]
    public void Write_EmbedsSettingsContentAsReadableJsonObject()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("snapshot.json");
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            ToolVersion = "1.0.0",
            Settings = new SnapshotSettingsSection
            {
                Outcome = SettingsLoadOutcome.Ok,
                Content = JsonGameSettingsStore.Serialize(DefaultSettings.Create()),
            },
        };

        Assert.True(store.Write(snapshot, path).Succeeded);

        // 内容是内嵌 JSON 对象而不是转义字符串：支持人员用文本编辑器就能直接读配置。
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var content = document.RootElement.GetProperty("settings").GetProperty("content");
        Assert.Equal(JsonValueKind.Object, content.ValueKind);
        Assert.Equal(1, content.GetProperty("schemaVersion").GetInt32());
        Assert.True(content.GetProperty("games").GetArrayLength() > 0);
    }

    [Fact]
    public void Read_MissingFile_ReturnsNotFound()
    {
        var store = new StateSnapshotFileStore(_directory);

        var read = store.Read(PathOf("missing.json"));

        Assert.Equal(StateSnapshotReadOutcome.NotFound, read.Outcome);
        Assert.Null(read.Snapshot);
        Assert.NotNull(read.Error);
    }

    [Fact]
    public void Read_MalformedJson_ReturnsCorrupt()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("broken.json");
        File.WriteAllText(path, "{ not valid json");

        var read = store.Read(path);

        Assert.Equal(StateSnapshotReadOutcome.Corrupt, read.Outcome);
        Assert.NotNull(read.Error);
    }

    [Fact]
    public void Read_RootNotObject_ReturnsCorrupt()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("array.json");
        File.WriteAllText(path, "[]");

        Assert.Equal(StateSnapshotReadOutcome.Corrupt, store.Read(path).Outcome);
    }

    [Fact]
    public void Read_UnknownSchemaVersion_ReturnsUnsupportedVersion()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("future.json");
        File.WriteAllText(path, "{\"schemaVersion\":99}");

        var read = store.Read(path);

        Assert.Equal(StateSnapshotReadOutcome.UnsupportedVersion, read.Outcome);
        Assert.Contains("99", read.Error);
    }

    [Fact]
    public void Read_MissingSchemaVersion_ReturnsCorrupt()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("noversion.json");
        File.WriteAllText(path, "{}");

        Assert.Equal(StateSnapshotReadOutcome.Corrupt, store.Read(path).Outcome);
    }

    [Fact]
    public void Read_StructuralViolation_ReturnsCorrupt()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("badstructure.json");
        File.WriteAllText(path, "{\"schemaVersion\":1,\"createdAt\":\"not-a-time\"}");

        var read = store.Read(path);

        Assert.Equal(StateSnapshotReadOutcome.Corrupt, read.Outcome);
    }

    [Fact]
    public void Read_OversizedFile_IsRejectedWithoutReadingContent()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("huge.json");
        File.WriteAllText(path, new string(' ', StateSnapshotFileStore.MaxFileBytes + 1));

        var read = store.Read(path);

        Assert.Equal(StateSnapshotReadOutcome.TooLarge, read.Outcome);
    }

    [Fact]
    public void Write_CreatesMissingDirectoryAtomically()
    {
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("nested", "deeper", "snapshot.json");

        var written = store.Write(new StateSnapshot { CreatedAt = DateTimeOffset.Now }, path);

        Assert.True(written.Succeeded, written.Error);
        Assert.Equal(StateSnapshotReadOutcome.Ok, store.Read(path).Outcome);
        // 临时文件不残留。
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Fact]
    public void DefaultPath_LandsUnderSnapshotsDirectoryWithTimestampName()
    {
        // 真实用法：服务把数据目录下的 snapshots 子目录交给存储，默认路径落在其中。
        var store = new StateSnapshotFileStore(Path.Combine(_directory, StateSnapshotFileStore.DefaultDirectoryName));

        var path = store.DefaultPath();

        Assert.StartsWith(
            Path.Combine(_directory, StateSnapshotFileStore.DefaultDirectoryName, "state-"),
            path,
            StringComparison.Ordinal);
        Assert.EndsWith(".json", path, StringComparison.Ordinal);
        Assert.Matches(@"^state-\d{8}-\d{6}\.json$", Path.GetFileName(path));
    }

    [Fact]
    public void Read_CompletenessDerivesFromExistenceFlags()
    {
        // Partial 与 Absent 的判定随字段往返保持：恢复与核对都依赖它分派。
        var store = new StateSnapshotFileStore(_directory);
        var path = PathOf("partial.json");
        var snapshot = new StateSnapshot
        {
            CreatedAt = DateTimeOffset.Now,
            Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Missing },
            WmiSubscriptions =
            [
                new SnapshotWmiSubscription
                {
                    FilterName = KnownIdentifiers.AntiCheatWmiFilterName,
                    ConsumerName = KnownIdentifiers.AntiCheatWmiConsumerName,
                    FilterExists = true,
                },
            ],
        };

        Assert.True(store.Write(snapshot, path).Succeeded);
        var restored = store.Read(path).Snapshot!;

        Assert.Equal(SettingsLoadOutcome.Missing, restored.Settings.Outcome);
        Assert.Equal(WmiSubscriptionCompleteness.Partial, restored.WmiSubscriptions[0].Completeness);
    }

    // ---- GUI 快照库（FEAT-12）：列表 / 删除 / 保留策略 / 默认路径冲突 ----

    private static StateSnapshot MinimalSnapshot() => new()
    {
        CreatedAt = DateTimeOffset.Now,
        ToolVersion = "1.0.0",
        Settings = new SnapshotSettingsSection { Outcome = SettingsLoadOutcome.Missing },
    };

    private static string ManagedDirectory(string root) =>
        Path.Combine(root, StateSnapshotFileStore.DefaultDirectoryName);

    [Fact]
    public void List_MissingDirectory_ReturnsEmptySuccess()
    {
        var store = new StateSnapshotFileStore(PathOf("not-created"));

        var listed = store.List();

        Assert.True(listed.Succeeded, listed.Error);
        Assert.Empty(listed.Files);
    }

    [Fact]
    public void List_ReturnsManagedSnapshotFilesNewestFirst()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);
        WriteAt(store, Path.Combine(managed, "state-20260101-000001.json"), new DateTime(2026, 1, 1, 0, 0, 1));
        WriteAt(store, Path.Combine(managed, "state-20260101-000003.json"), new DateTime(2026, 1, 1, 0, 0, 3));
        WriteAt(store, Path.Combine(managed, "state-20260101-000002.json"), new DateTime(2026, 1, 1, 0, 0, 2));
        // 非快照文件与子目录里的同名文件都不进列表。
        File.WriteAllText(Path.Combine(managed, "notes.txt"), "x");
        Directory.CreateDirectory(Path.Combine(managed, "nested"));
        File.WriteAllText(Path.Combine(managed, "nested", "state-20260101-000004.json"), "{}");

        var listed = store.List();

        Assert.True(listed.Succeeded, listed.Error);
        Assert.Equal(
            ["state-20260101-000003.json", "state-20260101-000002.json", "state-20260101-000001.json"],
            listed.Files.Select(file => file.FileName));
        Assert.All(listed.Files, file => Assert.True(file.SizeBytes > 0));
    }

    [Fact]
    public void DefaultPath_WhenSameSecondFileExists_AppendsNumericSuffix()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);

        // DefaultPath 直接取 DateTime.Now（无时钟注入）：秒边界落在三次调用之间时，
        // 后续调用会合法地返回下一秒的无后缀名——那是跨秒情形，不是本用例钉住的
        // "同秒文件已存在时追加序号"。以有界重试把三次调用收敛到同一秒（REL-01
        // 门禁运行中实测命中一次该竞态；按 flaky 政策修复同步条件而不是重跑到绿）。
        for (var attempt = 1; ; attempt++)
        {
            var first = store.DefaultPath();
            File.WriteAllText(first, "{}");
            var second = store.DefaultPath();
            File.WriteAllText(second, "{}");
            var third = store.DefaultPath();
            if (Stamp(first) == Stamp(second) && Stamp(second) == Stamp(third))
            {
                Assert.NotEqual(first, second);
                Assert.Matches(@"^state-\d{8}-\d{6}-2\.json$", Path.GetFileName(second));
                Assert.Matches(@"^state-\d{8}-\d{6}-3\.json$", Path.GetFileName(third));
                return;
            }
            File.Delete(first);
            File.Delete(second);
            Assert.True(attempt < 20, $"DefaultPath 连续 20 次跨过秒边界，无法收敛到同一秒：{first} / {second}");
        }
    }

    /// <summary>提取快照 / 基线文件名中的时间戳段（state- 前缀后的 yyyyMMdd-HHmmss），跨秒判定用。</summary>
    private static string Stamp(string path) =>
        Regex.Match(Path.GetFileName(path), @"^state-(?:baseline-)?(\d{8}-\d{6})").Groups[1].Value;

    [Fact]
    public void Write_ManagedDirectory_PrunesOldestBeyondRetentionAndReportsPruned()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);
        var oldest = new List<string>();
        for (var index = 0; index < StateSnapshotFileStore.RetentionCount; index++)
        {
            var path = Path.Combine(managed, $"state-20260101-00000{index}.json");
            Assert.True(store.Write(MinimalSnapshot(), path).Succeeded);
            File.SetLastWriteTime(path, new DateTime(2026, 1, 1, 8, index, 0));
            oldest.Add(path);
        }

        var newest = Path.Combine(managed, "state-20261101-120000.json");
        var written = store.Write(MinimalSnapshot(), newest);

        Assert.True(written.Succeeded, written.Error);
        Assert.Equal([oldest[0]], written.PrunedPaths ?? []);
        Assert.Empty(written.RetentionFailures ?? []);
        var listed = store.List();
        Assert.Equal(StateSnapshotFileStore.RetentionCount, listed.Files.Count);
        Assert.DoesNotContain(oldest[0], listed.Files.Select(file => file.Path));
        Assert.Contains(newest, listed.Files.Select(file => file.Path));
    }

    [Fact]
    public void Write_ExplicitPathOutsideManagedDirectory_DoesNotPruneManagedSnapshots()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        for (var index = 0; index < StateSnapshotFileStore.RetentionCount + 1; index++)
        {
            File.WriteAllText(Path.Combine(managed, $"state-20260101-00000{index}.json"), "{}");
        }

        var store = new StateSnapshotFileStore(managed);
        var written = store.Write(MinimalSnapshot(), PathOf("exports", "manual.json"));

        Assert.True(written.Succeeded, written.Error);
        Assert.Empty(written.PrunedPaths ?? []);
        Assert.Equal(StateSnapshotFileStore.RetentionCount + 1, Directory.GetFiles(managed, "state-*.json").Length);
    }

    [Fact]
    public void DeleteManaged_RemovesManagedSnapshotAndIsIdempotent()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);
        var path = Path.Combine(managed, "state-20260101-000000.json");
        Assert.True(store.Write(MinimalSnapshot(), path).Succeeded);

        var deleted = store.DeleteManaged(path);

        Assert.True(deleted.Succeeded, deleted.Error);
        Assert.False(File.Exists(path));
        // 文件已不在：删除是幂等的成功，而不是失败。
        Assert.True(store.DeleteManaged(path).Succeeded);
    }

    [Fact]
    public void DeleteManaged_RejectsPathsOutsideManagedDirectory()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);
        var outside = PathOf("state-outside.json");
        File.WriteAllText(outside, "{}");
        var nested = Path.Combine(managed, "nested", "state-nested.json");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(nested, "{}");

        var outsideResult = store.DeleteManaged(outside);
        var nestedResult = store.DeleteManaged(nested);

        Assert.False(outsideResult.Succeeded);
        Assert.Contains("snapshots", outsideResult.Error);
        Assert.True(File.Exists(outside));
        Assert.False(nestedResult.Succeeded);
        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Write_LeavesNoTemporaryFileBehind()
    {
        var managed = ManagedDirectory(_directory);
        var store = new StateSnapshotFileStore(managed);

        Assert.True(store.Write(MinimalSnapshot(), store.DefaultPath()).Succeeded);

        // 唯一临时文件（GUID 命名）在成功路径上同样不残留。
        Assert.Empty(Directory.GetFiles(managed, "*.tmp"));
        Assert.Single(Directory.GetFiles(managed, "state-*.json"));
    }

    private static void WriteAt(StateSnapshotFileStore store, string path, DateTime lastWrite)
    {
        Assert.True(store.Write(MinimalSnapshot(), path).Succeeded);
        File.SetLastWriteTime(path, lastWrite);
    }

    // ---- 基线快照（FEAT-14）：命名、查找与保留豁免 ----

    [Fact]
    public void BaselinePath_LandsUnderManagedDirectoryWithTimestampName()
    {
        var managed = ManagedDirectory(_directory);
        var store = new StateSnapshotFileStore(managed);

        var path = store.BaselinePath();

        Assert.StartsWith(managed, path, StringComparison.Ordinal);
        Assert.Matches(@"^state-baseline-\d{8}-\d{6}\.json$", Path.GetFileName(path));
    }

    [Fact]
    public void BaselinePath_SameSecondCollision_AppendsNumericSuffix()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);

        // 种子文件名与 BaselinePath 内部的 DateTime.Now 各取一次时间：秒边界落在
        // 两者之间时会合法地返回下一秒的无后缀名——跨秒情形，不是本用例钉住的
        // "同秒冲突追加序号"。以有界重试把两者收敛到同一秒（与 DefaultPath 的
        // 同秒用例同一竞态形态与修复方式）。
        for (var attempt = 1; ; attempt++)
        {
            var seed = Path.Combine(managed, $"state-baseline-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.WriteAllText(seed, "{}");
            var path = store.BaselinePath();
            if (Path.GetFileName(path) == $"state-baseline-{Stamp(seed)}-2.json")
            {
                Assert.StartsWith(managed, path, StringComparison.Ordinal);
                Assert.Matches(@"^state-baseline-\d{8}-\d{6}-2\.json$", Path.GetFileName(path));
                return;
            }
            File.Delete(seed);
            Assert.True(attempt < 20, $"BaselinePath 连续 20 次跨过秒边界，无法收敛到同一秒：seed={seed}，path={path}");
        }
    }

    [Fact]
    public void FindBaselinePath_MissingDirectory_ReturnsNull()
    {
        var store = new StateSnapshotFileStore(PathOf("not-created"));

        Assert.Null(store.FindBaselinePath());
    }

    [Fact]
    public void FindBaselinePath_ReturnsLatestBaselineOnly()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);
        // 普通快照与基线并存：查找只认 state-baseline- 前缀，普通快照不算基线。
        File.WriteAllText(Path.Combine(managed, "state-20260101-000000.json"), "{}");
        File.WriteAllText(Path.Combine(managed, "state-baseline-20260101-000000.json"), "{}");
        File.WriteAllText(Path.Combine(managed, "state-baseline-20260102-000000.json"), "{}");

        Assert.EndsWith($"state-baseline-20260102-000000.json", store.FindBaselinePath(), StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ManagedDirectory_RetentionNeverPrunesBaseline()
    {
        var managed = ManagedDirectory(_directory);
        Directory.CreateDirectory(managed);
        var store = new StateSnapshotFileStore(managed);
        // 先写基线（最旧的一份），再写满 RetentionCount 份普通快照，随后再写一份触发淘汰。
        var baseline = store.BaselinePath();
        Assert.True(store.Write(MinimalSnapshot(), baseline).Succeeded);
        File.SetLastWriteTime(baseline, new DateTime(2026, 1, 1, 8, 0, 0));
        for (var index = 0; index < StateSnapshotFileStore.RetentionCount; index++)
        {
            var path = Path.Combine(managed, $"state-20260201-00000{index}.json");
            WriteAt(store, path, new DateTime(2026, 2, 1, 8, index, 0));
        }

        var newer = Path.Combine(managed, "state-20261101-120000.json");
        var written = store.Write(MinimalSnapshot(), newer);

        Assert.True(written.Succeeded, written.Error);
        Assert.Equal([Path.Combine(managed, "state-20260201-000000.json")], written.PrunedPaths ?? []);
        // 基线不被淘汰：普通快照收敛到 RetentionCount 份，基线始终保留。
        Assert.True(File.Exists(baseline));
        Assert.Equal(StateSnapshotFileStore.RetentionCount, Directory.GetFiles(managed, "state-????????-??????.json").Length);
        Assert.Single(Directory.GetFiles(managed, "state-baseline-*.json"));
    }
}
