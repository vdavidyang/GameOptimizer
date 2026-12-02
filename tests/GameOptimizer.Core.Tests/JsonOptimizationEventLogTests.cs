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

    // ---- PERF-03：尾部块读的多字节跨块与轮转补读 ----

    /// <summary>手工构造事件行的模板（字节长度可精确计算；JSON 形态与 <see cref="ValidLine"/> 同构）。</summary>
    private const string LineTemplate =
        """{"timestamp":"2026-10-08T16:20:31.0000000+08:00","operation":"optimize-anticheat","target":"{tgt}","processId":{pid},"status":"Succeeded"}""";

    /// <summary>手工构造事件行（占位符替换 —— 目标串不含大括号，测试内的目标都是纯文本）。</summary>
    private static string MakeLine(int processId, string target) =>
        LineTemplate.Replace("{tgt}", target).Replace("{pid}", processId.ToString());

    [Fact]
    public void ReadRecent_MultibyteCharAcrossBlockBoundary_IsNotCorrupted()
    {
        // 构造一个 8 KB 块边界恰落在"字"三字节中间的文件：尾部块读先分块再合并解码，
        // 多字节跨块的正确性由"合并后解码"保证；若按块独立解码，跨块字符会碎成替换符、JSON 解析失败。
        const string theChar = "字";
        var paddedLine = MakeLine(200, theChar);
        var middleLine = MakeLine(300, "尾");
        var newline = Environment.NewLine;
        // "字"之后到文件尾的固定字节 = 该行剩余部分 + 行尾 + 中间行 + 可调行（pad=0 形态）。
        var charStart = paddedLine.IndexOf(theChar, StringComparison.Ordinal);
        var restAfterChar = paddedLine[(charStart + theChar.Length)..];
        var fixedAfter = System.Text.Encoding.UTF8.GetByteCount(
            restAfterChar + newline + middleLine + newline + MakeLine(301, "") + newline);
        var padLength = JsonOptimizationEventLog.TailReadBlockSize - 1 - fixedAfter;
        Assert.True(padLength > 0, $"边界对齐计算失败：fixedAfter={fixedAfter}");
        var tailLine = MakeLine(301, new string('a', padLength));

        File.WriteAllText(
            _filePath,
            paddedLine + newline + middleLine + newline + tailLine + newline);

        var result = new JsonOptimizationEventLog(_filePath).ReadRecent(10);

        // 三行全部可解析（跨块的"字"完好），目标字符未被块界切碎。
        Assert.Equal([200, 300, 301], result.Select(e => e.ProcessId));
        Assert.Equal(theChar, result.Single(e => e.ProcessId == 200).Target);
    }

    [Fact]
    public void ReadRecent_SupplementsFromRotatedBackupTail_WhenCurrentFileIsShorter()
    {
        // 轮转刚发生：.1 有 5 条旧事件，当前文件只有 2 条新事件 —— 不足 N 行时补读 .1 的尾部，
        // 旧→新顺序跨文件连续。
        File.WriteAllText(
            $"{_filePath}.1",
            string.Concat(Enumerable.Range(0, 5).Select(i => MakeLine(i, "旧") + Environment.NewLine)));
        File.WriteAllText(
            _filePath,
            string.Concat(Enumerable.Range(10, 2).Select(i => MakeLine(i, "新") + Environment.NewLine)));

        var result = new JsonOptimizationEventLog(_filePath).ReadRecent(10);

        Assert.Equal([0, 1, 2, 3, 4, 10, 11], result.Select(e => e.ProcessId));
    }

    [Fact]
    public void ReadRecent_DoesNotTouchBackup_WhenCurrentFileHasEnoughLines()
    {
        File.WriteAllText(
            $"{_filePath}.1",
            string.Concat(Enumerable.Range(0, 5).Select(i => MakeLine(i, "旧") + Environment.NewLine)));
        File.WriteAllText(
            _filePath,
            string.Concat(Enumerable.Range(10, 10).Select(i => MakeLine(i, "新") + Environment.NewLine)));

        var result = new JsonOptimizationEventLog(_filePath).ReadRecent(10);

        // 当前文件已满足 N 行：轮转备份不参与（面板只要"最近"，不去翻更早的备份）。
        Assert.Equal(Enumerable.Range(10, 10), result.Select(e => e.ProcessId));
    }

    [Fact]
    public void ReadRecent_SupplementSkipsTornTailLineInBackup()
    {
        // .1 的尾行被切断（无换行结尾的残行）：占一个行槽但解析时跳过，不影响其余行。
        File.WriteAllText(
            $"{_filePath}.1",
            string.Concat(Enumerable.Range(0, 3).Select(i => MakeLine(i, "旧") + Environment.NewLine))
            + """{"timestamp":"2026-10-08T16:20:31.0000000+08:00","oper""");
        File.WriteAllText(_filePath, MakeLine(11, "新") + Environment.NewLine);

        var result = new JsonOptimizationEventLog(_filePath).ReadRecent(10);

        Assert.Equal([0, 1, 2, 11], result.Select(e => e.ProcessId));
    }

    [Fact]
    public void ReadRecent_TailBlockStopsExactlyAtMaxCountNewlines_StillReturnsMaxCountCompleteLines()
    {
        // 倒读停止规则（换行数 ≤ maxCount 时继续读）：最后一个 8 KB 块恰好含 maxCount 个换行
        // 且块界切在某行中间时，必须再读一块 —— 否则丢弃首半行后只剩 maxCount-1 个完整行槽，
        // 窗口会缺一条完整行（无 .1 时直接少一条事件）。
        var nl = Environment.NewLine;
        static int ByteLen(int processId, string target) =>
            System.Text.Encoding.UTF8.GetByteCount(MakeLine(processId, target)) + Environment.NewLine.Length;

        // 目标行（PID 0..9，单字符 PID）含行尾恰 850 字节；填充行（PID 100）恰 2000 字节
        // —— 总长 10500，块界 10500-8192=2308 落在第一条目标行（[2000, 2850)）中间。
        var targetLength = 850 - nl.Length - ByteLen(0, "");
        var fillerLength = 2000 - nl.Length - ByteLen(100, "");
        Assert.True(targetLength > 0 && fillerLength > 0, $"长度对齐失败：target={targetLength}, filler={fillerLength}");
        var filler = MakeLine(100, new string('f', fillerLength));
        var body = string.Concat(
            Enumerable.Range(0, 10).Select(i => MakeLine(i, new string('a', targetLength)) + nl));
        File.WriteAllText(_filePath, filler + nl + body);

        // 对齐自证：块界确实落在第一条目标行中间（该行首字节之后、行尾字节之前）。
        var boundary = new FileInfo(_filePath).Length - JsonOptimizationEventLog.TailReadBlockSize;
        var firstTargetStart = System.Text.Encoding.UTF8.GetByteCount(filler + nl);
        Assert.True(firstTargetStart < boundary, "块界未落在填充行之后");
        Assert.True(boundary < firstTargetStart + 850 - nl.Length, "块界未落在第一条目标行中间");

        var result = new JsonOptimizationEventLog(_filePath).ReadRecent(10);

        // 10 个完整行槽一个不缺（窗口不含填充行 100）。
        Assert.Equal(Enumerable.Range(0, 10), result.Select(e => e.ProcessId));
    }

    [Fact]
    public void Append_WhilePanelHoldsReadHandle_StillAppends()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        log.Append([Event()]);

        // 面板刷新与回调可能同时打开同一个文件：写方以 FileShare.Read 打开，读方用 FileShare.ReadWrite，
        // 两者互不挤掉（写方的跨进程追加锁只拒绝第二个写者，不拒绝读者）。
        using var reader = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Assert.True(log.Append([Event(offset: 1)]).Succeeded);

        Assert.Equal(2, File.ReadAllLines(_filePath).Length);
    }

    [Fact]
    public void Append_WhileAnotherWriterHoldsTheFile_FailsHonestlyWithoutTouchingContent()
    {
        // LIFECYCLE-01：另一个写者（另一条进程 / 另一条句柄）持有写权时，追加必须等有限次后如实失败，
        // 绝不插进去写出半行或截断既有内容。
        var log = new JsonOptimizationEventLog(_filePath, appendAttempts: 3, appendRetryDelay: TimeSpan.FromMilliseconds(10));
        Assert.True(log.Append([Event()]).Succeeded);
        var before = File.ReadAllText(_filePath);

        // 竞争者按"不配合的旧写者"打开（FileShare.ReadWrite）：这正是旧实现的形态，
        // 我们自己的 FileShare.Read 必须挡住它 —— 若写方改成 FileShare.ReadWrite，本用例立刻失败。
        var competitor = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        try
        {
            var result = log.Append([Event(offset: 1)]);

            Assert.False(result.Succeeded);
            Assert.False(string.IsNullOrWhiteSpace(result.Error));
        }
        finally
        {
            competitor.Dispose();
        }

        // 未写入任何内容：既没有半行也没有截断。
        Assert.Equal(before, File.ReadAllText(_filePath));

        // 竞争者退出后同一个实例仍然可用（重试耗尽不是永久损坏）。
        Assert.True(log.Append([Event(offset: 2)]).Succeeded);
        Assert.Equal(2, File.ReadAllLines(_filePath).Length);
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public async Task Append_WaitsForACompetingWriterThatFinishesInTime()
    {
        var log = new JsonOptimizationEventLog(_filePath, appendAttempts: 100, appendRetryDelay: TimeSpan.FromMilliseconds(20));
        Assert.True(log.Append([Event()]).Succeeded);

        using var blocker = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var pending = Task.Run(() => log.Append([Event(offset: 1)]));

        await Task.Delay(80);
        Assert.False(pending.IsCompleted, "竞争者仍持有写权时追加不应提前完成");

        blocker.Dispose(); // 释放写权，重试窗口内的下一次尝试应当成功
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(2, File.ReadAllLines(_filePath).Length);
    }

    [Fact]
    [Trait("Category", "Concurrency")]
    public async Task Append_TwoInstancesConcurrently_KeepsEveryLineIntact()
    {
        // 两条回调命令可能同时触发（两个 Worker 进程各持一个实例）：既不能丢事件，也不能写出半行。
        var first = new JsonOptimizationEventLog(_filePath, appendAttempts: 200, appendRetryDelay: TimeSpan.FromMilliseconds(10));
        var second = new JsonOptimizationEventLog(_filePath, appendAttempts: 200, appendRetryDelay: TimeSpan.FromMilliseconds(10));

        var a = Task.Run(() => Enumerable.Range(0, 40).Select(i => first.Append([Event(i)]).Succeeded).ToList());
        var b = Task.Run(() => Enumerable.Range(100, 40).Select(i => second.Append([Event(i)]).Succeeded).ToList());

        var results = await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.All(results.SelectMany(perCall => perCall), Assert.True);

        Assert.Equal(80, File.ReadAllLines(_filePath).Length);
        Assert.Equal(80, first.ReadRecent(200).Count); // 每一行都是可解析的完整事件
    }

    [Fact]
    public void Append_PastSizeCap_RotatesAndKeepsOlderEventsInBackup()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        var filler = new string('字', 2_000);
        var batch = Enumerable.Range(0, 900)
            .Select(i => new OptimizationEvent(Stamp, Operation, filler + i, i, OperationStatus.Succeeded))
            .ToList();
        File.WriteAllLines(_filePath, batch.Select(entry => System.Text.Json.JsonSerializer.Serialize(new
        { timestamp = entry.Timestamp, operation = entry.Operation, target = entry.Target, processId = entry.ProcessId, status = entry.Status.ToString() })));
        Assert.True(new FileInfo(_filePath).Length > JsonOptimizationEventLog.MaxBytes);

        Assert.True(log.Append([Event()]).Succeeded);

        Assert.Equal(batch.Count, File.ReadLines($"{_filePath}.1").Count());
        // PERF-03：当前文件不足 N 行时补读 .1 尾部 —— 旧→新 = .1 最后 9 条（PID 891..899）+ 新文件的 4021。
        var kept = log.ReadRecent(10);
        Assert.Equal(Enumerable.Range(891, 9).Append(4021), kept.Select(e => e.ProcessId));
    }

    [Fact]
    public void Append_RotationBlocked_StillAppendsInsteadOfDroppingEvents()
    {
        // .1 被占成目录：File.Move 必然失败。政策与统一日志一致 —— 继续追加，宁可暂时超出上限，
        // 也不丢掉这次回调的事件（两条命令同时触发时 .1 正在被搬走就是这一形态）。
        var log = new JsonOptimizationEventLog(_filePath);
        File.WriteAllText(_filePath, new string('x', (int)JsonOptimizationEventLog.MaxBytes + 1) + "\n");
        Directory.CreateDirectory($"{_filePath}.1");

        var result = log.Append([Event()]);

        Assert.True(result.Succeeded);
        Assert.True(new FileInfo(_filePath).Length > JsonOptimizationEventLog.MaxBytes);
        Assert.Equal([("反作弊", 4021)], log.ReadRecent(1).Select(e => (e.Target, e.ProcessId)));
    }

    private static OptimizationEvent Event(int offset = 0) =>
        new(Stamp.AddSeconds(offset), Operation, "反作弊", 4021 + offset, OperationStatus.Succeeded);

    [Fact]
    public void ExtendedAndHistoricalRows_RoundTripWithoutInventingMissingFacts()
    {
        var batch = new OptimizationEventBatch(Operation, OptimizationEventSource.Worker);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        batch.Add("反作弊", 4021, OperationStatus.Succeeded,
            OptimizationExplanation.Measured(OptimizationAction.Priority, OptimizationReason.Applied, started));
        var row = Assert.Single(batch.Complete());
        var log = new JsonOptimizationEventLog(_filePath);
        Assert.True(log.Append([Event(), row]).Succeeded);

        var read = log.ReadRecent(10);
        Assert.Null(read[0].Version);
        Assert.Null(read[0].Explanation);
        Assert.Equal(row, read[1]);
        Assert.InRange(read[1].Explanation!.DurationMs!.Value, 0, 86_400_000);
        // Wall-clock timestamps can move in either direction; persisted action duration stays identical.
        Assert.True(log.Append([row with { Timestamp = Stamp.AddYears(-1) }]).Succeeded);
        Assert.Equal(row.Explanation!.DurationMs, log.ReadRecent(1)[0].Explanation!.DurationMs);
        var json = File.ReadAllLines(_filePath)[1];
        Assert.Contains("\"version\":2", json);
        Assert.Contains("\"reason\":\"Applied\"", json);
    }

    [Fact]
    public void StartupToActionLatency_RoundTripsAndOutOfRangeIsNotCollected()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        var row = Event() with
        {
            Version = 2,
            Explanation = new()
            {
                Action = OptimizationAction.Affinity,
                Reason = OptimizationReason.Applied,
                StartupToActionMs = 1234.5,
            },
        };
        Assert.True(log.Append([row]).Succeeded);
        Assert.Equal(1234.5, log.ReadRecent(1)[0].Explanation!.StartupToActionMs);

        // 负值 / 超过 30 天的值不可信：按未采集折算，基础结局仍在（FEAT-37 兼容规则）。
        File.WriteAllLines(_filePath,
        [
            ValidLine[..^1] + ",\"version\":2,\"explanation\":{\"startupToActionMs\":-0.5}}",
            ValidLine[..^1] + ",\"version\":2,\"explanation\":{\"startupToActionMs\":2592000001}}",
        ]);
        var read = log.ReadRecent(10);
        Assert.Equal(2, read.Count);
        Assert.All(read, entry => Assert.Null(entry.Explanation!.StartupToActionMs));
    }

    [Theory]
    [InlineData("\"version\":2", false)]
    [InlineData("\"version\":999,\"explanation\":{\"reason\":\"Applied\"}", false)]
    [InlineData("\"version\":2,\"explanation\":{\"reason\":\"FutureReason\"}", false)]
    [InlineData("\"version\":2,\"explanation\":{\"action\":\"FutureAction\"}", false)]
    [InlineData("\"version\":2,\"explanation\":[]", false)]
    [InlineData("\"version\":2,\"source\":\"9\",\"correlationId\":\"invalid\",\"explanation\":{\"durationMs\":-1,\"omittedEvents\":0}", true)]
    [InlineData("\"version\":2,\"explanation\":{\"reason\":\"Applied\",\"future\":\"ignored\"}", true)]
    [InlineData("\"version\":2,\"explanation\":{\"startupToActionMs\":-1}", true)]
    [InlineData("\"version\":2,\"explanation\":{\"startupToActionMs\":2592000001}", true)]
    public void FutureOrIncompleteExtensions_KeepBaseOutcome(string extension, bool hasDetail)
    {
        File.WriteAllLines(_filePath, [ValidLine, ValidLine[..^1] + "," + extension + "}", "not-json", "{\"timestamp\":"]);
        var read = new JsonOptimizationEventLog(_filePath).ReadRecent(10);
        Assert.Equal(2, read.Count);
        Assert.Equal(OperationStatus.Succeeded, read[1].Status);
        Assert.Equal(4021, read[1].ProcessId);
        Assert.Equal(hasDetail, read[1].Explanation is not null);
        Assert.Null(read[1].Source);
        Assert.Null(read[1].CorrelationId);
        Assert.Null(read[1].Explanation?.DurationMs);
    }

    [Fact]
    public void BatchAndLineLimits_FailWithoutWriting_AndProducerReportsOmission()
    {
        var log = new JsonOptimizationEventLog(_filePath);
        Assert.False(log.Append(Enumerable.Repeat(Event(), 257).ToList()).Succeeded);
        Assert.False(log.Append([Event(), Event() with { Target = new string('字', 4096) }]).Succeeded);
        Assert.False(File.Exists(_filePath));

        var batch = new OptimizationEventBatch(Operation, OptimizationEventSource.Worker);
        for (var i = 0; i < 300; i++)
        {
            batch.Add("目标", i, OperationStatus.Succeeded, new() { Reason = OptimizationReason.Applied });
        }
        var rows = batch.Complete();
        Assert.Equal(256, rows.Count);
        Assert.Equal(45, rows[^1].Explanation?.OmittedEvents);
        Assert.Equal(OptimizationReason.LimitReached, rows[^1].Explanation?.Reason);
        Assert.True(log.Append(rows).Succeeded);
        Assert.All(File.ReadAllLines(_filePath), line => Assert.True(System.Text.Encoding.UTF8.GetByteCount(line) <= 4096));
    }

    [Fact]
    public void GiantTruncatedTail_IsBoundedAndDoesNotInventAnEvent()
    {
        File.WriteAllText(_filePath, ValidLine + "\n" + new string('x', JsonOptimizationEventLog.MaxTailBytes + 8192));
        Assert.Empty(new JsonOptimizationEventLog(_filePath).ReadRecent(int.MaxValue));
    }

    [Fact]
    public async Task ConcurrentExtendedBatches_AcrossRotation_PreserveCorrelationAndDetails()
    {
        File.WriteAllText(_filePath, new string('x', (int)JsonOptimizationEventLog.MaxBytes + 1) + "\n");
        var a = new OptimizationEventBatch(Operation, OptimizationEventSource.Worker);
        var b = new OptimizationEventBatch(Operation, OptimizationEventSource.Worker);
        foreach (var batch in new[] { a, b })
        {
            batch.Add("目标", 123, OperationStatus.Succeeded, new() { Action = OptimizationAction.Priority, Reason = OptimizationReason.Applied });
            batch.Add("目标", 123, OperationStatus.Failed, new() { Action = OptimizationAction.Affinity, Reason = OptimizationReason.AccessFailed });
        }
        Assert.NotEqual(a.CorrelationId, b.CorrelationId);
        var writes = await Task.WhenAll(new[] { a, b }.Select(batch => Task.Run(() =>
            new JsonOptimizationEventLog(_filePath, 100, TimeSpan.FromMilliseconds(5)).Append(batch.Complete()))));
        Assert.All(writes, write => Assert.True(write.Succeeded, write.Error));
        var rows = new JsonOptimizationEventLog(_filePath).ReadRecent(4);
        Assert.Equal(4, rows.Count);
        Assert.All(rows.GroupBy(row => row.CorrelationId), group => Assert.Equal(2, group.Count()));
        Assert.Equal(2, rows.Count(row => row.Explanation?.Reason == OptimizationReason.AccessFailed));
    }
}
