using System.Text.Json;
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
}
