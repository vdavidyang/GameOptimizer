using GameOptimizer.Core.Profiles;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

public sealed class JsonGameScenarioStateStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "GameOptimizerTests",
        "scenario-state-" + Guid.NewGuid().ToString("N"));

    public JsonGameScenarioStateStoreTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言。
        }
    }

    private string FilePath => Path.Combine(_directory, "scenario-state.json");

    private JsonGameScenarioStateStore Store => new(FilePath, TimeSpan.FromSeconds(5), TimeSpan.Zero);

    [Fact]
    public void SaveThenLoad_RoundTripsAllFields()
    {
        var expected = new GameScenarioState
        {
            ActiveProfileId = "p-game",
            PreviousProfileId = "p-daily",
            ActiveGameCount = 2,
            ParticipatingProcesses = ["game-one", "game-two"],
        };

        Store.Save(expected);
        var loaded = Store.Load();

        Assert.Equal(expected.ActiveProfileId, loaded.ActiveProfileId);
        Assert.Equal(expected.PreviousProfileId, loaded.PreviousProfileId);
        Assert.Equal(expected.ActiveGameCount, loaded.ActiveGameCount);
        Assert.Equal(expected.ParticipatingProcesses, loaded.ParticipatingProcesses);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyStateWithoutCreatingStateFile()
    {
        var loaded = Store.Load();

        Assert.Null(loaded.ActiveProfileId);
        Assert.Null(loaded.PreviousProfileId);
        Assert.Equal(0, loaded.ActiveGameCount);
        Assert.Empty(loaded.ParticipatingProcesses);
        Assert.False(File.Exists(FilePath));
    }

    [Theory]
    [InlineData("{ broken json")]
    [InlineData("")]
    [InlineData("   \r\n  ")]
    [InlineData("null")]
    [InlineData("[1, 2]")]
    public void Load_CorruptOrEmptyContent_QuarantinesAndReturnsSafeEmptyState(string raw)
    {
        File.WriteAllText(FilePath, raw);

        var loaded = Store.Load();

        Assert.Null(loaded.ActiveProfileId);
        Assert.Empty(loaded.ParticipatingProcesses);
        Assert.False(File.Exists(FilePath));
        var quarantine = Assert.Single(Directory.GetFiles(_directory, "scenario-state.json.corrupt-*"));
        Assert.Equal(raw, File.ReadAllText(quarantine));

        // 隔离后再次读取按正常缺失处理，不重复产生隔离副本；之后可立即正常 Save。
        Assert.Null(Store.Load().ActiveProfileId);
        Assert.Single(Directory.GetFiles(_directory, "scenario-state.json.corrupt-*"));
        Store.Save(new GameScenarioState { ActiveProfileId = "p-new", ActiveGameCount = 1 });
        Assert.Equal("p-new", Store.Load().ActiveProfileId);
    }

    [Fact]
    public void Load_NullParticipatingProcesses_NormalizesToEmptyWithoutQuarantining()
    {
        File.WriteAllText(FilePath, "{\"ActiveProfileId\":\"p-1\",\"ParticipatingProcesses\":null}");

        var loaded = Store.Load();

        Assert.Equal("p-1", loaded.ActiveProfileId);
        Assert.NotNull(loaded.ParticipatingProcesses);
        Assert.Empty(loaded.ParticipatingProcesses);
        Assert.True(File.Exists(FilePath));
        Assert.Empty(Directory.GetFiles(_directory, "scenario-state.json.corrupt-*"));
    }

    [Fact]
    public void Load_TransientSharingViolation_ThrowsInsteadOfTreatingAsEmptyOrQuarantining()
    {
        Store.Save(new GameScenarioState { ActiveProfileId = "p-held" });

        using (new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var store = new JsonGameScenarioStateStore(FilePath, TimeSpan.FromSeconds(2), TimeSpan.Zero);
            Assert.ThrowsAny<IOException>(() => store.Load());
        }

        Assert.Equal("p-held", Store.Load().ActiveProfileId);
        Assert.Empty(Directory.GetFiles(_directory, "scenario-state.json.corrupt-*"));
    }

    [Fact]
    public void Clear_IsIdempotentAndTolerantOfAlreadyMissingFile()
    {
        Store.Clear();
        Store.Clear();
        Assert.False(File.Exists(FilePath));

        Store.Save(new GameScenarioState { ActiveProfileId = "p-game" });
        Assert.True(File.Exists(FilePath));

        Store.Clear();
        Store.Clear();

        Assert.False(File.Exists(FilePath));
        Assert.Null(Store.Load().ActiveProfileId);
    }

    [Fact]
    public async Task RapidConcurrentSaveAndClearAcrossInstances_LeavesValidOrCleanlyAbsentState()
    {
        var instances = Enumerable.Range(0, 4)
            .Select(_ => new JsonGameScenarioStateStore(FilePath, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(5)))
            .ToArray();

        var tasks = instances.Select((store, index) => Task.Run(() =>
        {
            for (var i = 0; i < 25; i++)
            {
                if (i % 3 == 2)
                {
                    store.Clear();
                }
                else
                {
                    store.Save(new GameScenarioState
                    {
                        ActiveProfileId = $"p-{index}",
                        ActiveGameCount = i,
                        ParticipatingProcesses = [$"game-{index}"],
                    });
                }

                var observed = store.Load();
                if (observed.ActiveProfileId is not null)
                {
                    Assert.StartsWith("p-", observed.ActiveProfileId);
                }
            }
        })).ToArray();
        await Task.WhenAll(tasks);

        // 并发收尾：一次干净写入后立刻读回应精确一致；全程无 0 字节 / 截断文件。
        var expected = new GameScenarioState { ActiveProfileId = "p-final", ActiveGameCount = 7, ParticipatingProcesses = ["final"] };
        Store.Save(expected);
        Assert.Equal("p-final", Store.Load().ActiveProfileId);
        Assert.Equal(7, Store.Load().ActiveGameCount);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        Assert.Empty(Directory.GetFiles(_directory, "scenario-state.json.corrupt-*"));

        Store.Clear();
        Store.Clear();
        Assert.False(File.Exists(FilePath));
        Assert.Equal("p-final", expected.ActiveProfileId);
    }

    [Fact]
    public void Clear_WhenAnotherWriterHoldsLock_WaitsAndThenClearsOnceReleased()
    {
        Store.Save(new GameScenarioState { ActiveProfileId = "p-locked" });
        var impatient = new JsonGameScenarioStateStore(FilePath, TimeSpan.FromMilliseconds(80), TimeSpan.FromMilliseconds(10));

        using (new FileStream(FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => impatient.Clear());
        }

        Assert.True(File.Exists(FilePath));
        impatient.Clear();
        Assert.False(File.Exists(FilePath));
    }
}
