using GameOptimizer.Core.Events;
using GameOptimizer.Core.Operations;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 优化事件记录的格式、尾部读取与轮转契约（FEAT-01 形态 B：Worker 写、界面读的那台"中间文件"）。
/// 全部走用例自建的临时目录，不触碰 %ProgramData%。
/// </summary>
public sealed class JsonOptimizationEventLogTests : IDisposable
{
    private const string Operation = "optimize-anticheat";

    /// <summary><see cref="Stamp"/> 那条事件应有的整行 JSON（字段名与顺序即机器级数据契约）。</summary>
    private const string ValidLine =
        """{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","target":"反作弊","processId":4021,"status":"Succeeded"}""";

    private static readonly DateTimeOffset Stamp = new(2026, 10, 8, 16, 20, 31, TimeSpan.FromHours(8));

    private readonly string _directory;
    private readonly string _filePath;

    public JsonOptimizationEventLogTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "go-core-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
        _filePath = Path.Combine(_directory, "optimize-events.jsonl");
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

    [Fact]
    public void Append_WritesOneJsonLinePerEvent_WithStructuredFieldsOnly()
    {
        var log = new JsonOptimizationEventLog(_filePath);

        var result = log.Append([Event()]);

        Assert.True(result.Succeeded);
        Assert.Equal(ValidLine, File.ReadAllLines(_filePath).Single());
    }

    [Fact]
    public void Append_ThenReadRecent_RoundTripsEveryStatusAndFields()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        var written = new[]
        {
            new OptimizationEvent(Stamp, Operation, "反作弊", 1, OperationStatus.Succeeded),
            new OptimizationEvent(Stamp.AddSeconds(1), "optimize-game-affinity", "游戏", 0, OperationStatus.Skipped),
            new OptimizationEvent(Stamp.AddSeconds(2), "optimize-game-affinity", "游戏", 2, OperationStatus.Failed),
            new OptimizationEvent(Stamp.AddSeconds(3), Operation, string.Empty, 0, OperationStatus.EnumerationFailed),
        };

        Assert.True(log.Append(written).Succeeded);

        Assert.Equal(written, log.ReadRecent(10));
    }

    [Fact]
    public void Append_EmptyBatch_TouchesNothing()
    {
        var log = new JsonOptimizationEventLog(_filePath);

        Assert.True(log.Append([]).Succeeded);

        Assert.False(File.Exists(_filePath));
    }

    [Fact]
    public void Append_CreatesMissingDirectory()
    {
        var nested = Path.Combine(_directory, "logs", "optimize-events.jsonl");
        var log = new JsonOptimizationEventLog(nested);

        Assert.True(log.Append([Event()]).Succeeded);

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Append_UnwritablePath_ReportsFailureWithoutThrowing()
    {
        // 把目录当文件路径用：追加必然失败，但诊断面不得把回调流程带倒（权威记录仍是 worker.log）。
        var log = new JsonOptimizationEventLog(_directory);

        var result = log.Append([Event()]);

        Assert.False(result.Succeeded);
        Assert.NotEmpty(result.Error!);
    }

    [Fact]
    public void ReadRecent_MissingFile_ReturnsEmpty()
    {
        var log = new JsonOptimizationEventLog(Path.Combine(_directory, "absent.jsonl"));

        Assert.Empty(log.ReadRecent(10));
    }

    [Fact]
    public void ReadRecent_EmptyFile_ReturnsEmpty()
    {
        File.WriteAllText(_filePath, string.Empty);
        var log = new JsonOptimizationEventLog(_filePath);

        Assert.Empty(log.ReadRecent(10));
    }

    [Fact]
    public void ReadRecent_ReturnsTheNewestTailInWriteOrder()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        Assert.True(log.Append(Enumerable.Range(1, 6)
            .Select(i => new OptimizationEvent(Stamp.AddSeconds(i), Operation, $"目标{i}", i, OperationStatus.Succeeded))
            .ToList()).Succeeded);

        var tail = log.ReadRecent(2);

        Assert.Equal([("目标5", 5), ("目标6", 6)], tail.Select(e => (e.Target, e.ProcessId)));
    }

    [Fact]
    public void ReadRecent_NonPositiveCount_ReturnsEmpty()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        log.Append([Event()]);

        Assert.Empty(log.ReadRecent(0));
        Assert.Empty(log.ReadRecent(-1));
    }

    [Theory]
    // 并发追加被切断的尾行、轮转中断的残行、非 JSON、空行。
    [InlineData("""{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-""")]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    // 缺操作名 / 时间戳不可解析：整条跳过，不猜。
    [InlineData("""{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"","target":"反作弊","processId":1,"status":"Succeeded"}""")]
    [InlineData("""{"timestamp":"not-a-time","operation":"optimize-anticheat","target":"反作弊","processId":1,"status":"Succeeded"}""")]
    [InlineData("""{"operation":"optimize-anticheat","target":"反作弊","processId":1,"status":"Succeeded"}""")]
    // 结局字段只认 OperationStatus 的原样名称：数字、大小写不符、未知成员一律不认 —— 认不出来就不报结局。
    [InlineData("""{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","target":"反作弊","processId":1,"status":"1"}""")]
    [InlineData("""{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","target":"反作弊","processId":1,"status":"succeeded"}""")]
    [InlineData("""{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","target":"反作弊","processId":1,"status":"Unknown"}""")]
    // 缺字段格式的行：目标名与 PID 可以缺（回调整体事件目标为空串），但操作名与结局不可缺。
    [InlineData("""{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","processId":1}""")]
    public void ReadRecent_SkipsUnparseableLinesWithoutThrowing(string corruptLine)
    {
        File.WriteAllText(_filePath, corruptLine + Environment.NewLine + ValidLine + Environment.NewLine);
        var log = new JsonOptimizationEventLog(_filePath);

        var result = log.ReadRecent(10);

        Assert.Equal([("反作弊", 4021)], result.Select(e => (e.Target, e.ProcessId)));
    }

    [Fact]
    public void ReadRecent_SkipsTornTailButKeepsCompleteLines()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        log.Append([Event(), Event(offset: 1)]);
        File.AppendAllText(_filePath, """{"timestamp":"2026-10-08T16:20:31.0000000+08:00","oper""");

        var result = log.ReadRecent(10);

        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Append_WhilePanelHoldsReadHandle_StillAppends()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        log.Append([Event()]);

        // 面板刷新与回调可能同时打开同一个文件：双方都必须用 FileShare.ReadWrite，否则写方或读方会被挤掉。
        using var reader = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(log.Append([Event(offset: 1)]).Succeeded);

        Assert.Equal(2, File.ReadAllLines(_filePath).Length);
    }

    [Fact]
    public void Append_PastSizeCap_RotatesAndKeepsOlderEventsInBackup()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        var filler = new string('字', 2_000);
        var batch = Enumerable.Range(0, 900)
            .Select(i => new OptimizationEvent(Stamp, Operation, filler + i, i, OperationStatus.Succeeded))
            .ToList();
        Assert.True(log.Append(batch).Succeeded);
        Assert.True(new FileInfo(_filePath).Length > JsonOptimizationEventLog.MaxBytes);

        Assert.True(log.Append([Event()]).Succeeded);

        Assert.Equal(batch.Count, File.ReadLines($"{_filePath}.1").Count());
        var kept = log.ReadRecent(10);
        Assert.Equal([("反作弊", 4021)], kept.Select(e => (e.Target, e.ProcessId)));
    }

    [Fact]
    public void Append_RotationBlocked_StillAppendsInsteadOfDroppingEvents()
    {
        // .1 被占成目录：File.Move 必然失败。政策与统一日志一致 —— 继续追加，宁可暂时超出上限，
        // 也不丢掉这次回调的事件（两条命令同时触发时 .1 正在被搬走就是这一形态）。
        var log = new JsonOptimizationEventLog(_filePath);
        var filler = new string('字', 2_000);
        Assert.True(log.Append(Enumerable.Range(0, 900)
            .Select(i => new OptimizationEvent(Stamp, Operation, filler + i, i, OperationStatus.Succeeded))
            .ToList()).Succeeded);
        Directory.CreateDirectory($"{_filePath}.1");

        var result = log.Append([Event()]);

        Assert.True(result.Succeeded);
        Assert.True(new FileInfo(_filePath).Length > JsonOptimizationEventLog.MaxBytes);
        Assert.Equal([("反作弊", 4021)], log.ReadRecent(1).Select(e => (e.Target, e.ProcessId)));
    }

    private static OptimizationEvent Event(int offset = 0) =>
        new(Stamp.AddSeconds(offset), Operation, "反作弊", 4021 + offset, OperationStatus.Succeeded);
}
