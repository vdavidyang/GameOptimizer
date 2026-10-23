using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 文件版优化事件记录（FEAT-01 形态 B）：一行一条 JSON，写在机器级数据目录的
/// <c>logs\optimize-events.jsonl</c> 里。与 <see cref="Settings.JsonGameSettingsStore"/> 同一形态 ——
/// Core 拥有格式与文件读写，路径由调用方给出；UTF-8 无 BOM、非 ASCII 不转义。
/// 大小上限与轮转备份沿用统一日志口径（5 MB、保留 <c>.1</c> / <c>.2</c>），因为同一个 Worker
/// 在同一个已加固的 <c>logs\</c> 目录里写两个文件，两套轮转语义必须一致。
/// **写入是跨进程串行的（LIFECYCLE-01）**：见 <see cref="Append"/> 的说明。
/// 追加失败只如实返回原因、从不抛出：事件面板是诊断的镜像，权威记录仍是 <c>worker.log</c>。
/// </summary>
public sealed class JsonOptimizationEventLog : IOptimizationEventLog
{
    /// <summary>与 <see cref="Logging.FileLoggerOptions"/> 一致的单文件上限。</summary>
    public const long MaxBytes = 5 * 1024 * 1024;

    /// <summary>与 <see cref="Logging.FileLoggerOptions"/> 一致的备份份数（<c>.1</c> / <c>.2</c>）。</summary>
    public const int MaxBackups = 2;

    /// <summary>默认的追加重试次数（配合 <see cref="DefaultAppendRetryDelay"/> ≈ 500 ms 上限）。</summary>
    public const int DefaultAppendAttempts = 20;

    /// <summary>默认的追加重试间隔：另一个写者正在写一行的时间量级，远小于一次回调的容忍度。</summary>
    public static readonly TimeSpan DefaultAppendRetryDelay = TimeSpan.FromMilliseconds(25);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 进程内写者门闩（静态）：同一进程里可能存在多个实例（App 只有一个，但测试与将来的多面板会），
    /// 按实例加锁会让它们互相看不到对方，跨进程的文件句柄互斥才是真正的串行点，这里只省掉无谓的重试。
    /// </summary>
    private static readonly object WriteGate = new();

    private readonly string _filePath;
    private readonly int _appendAttempts;
    private readonly TimeSpan _appendRetryDelay;

    public JsonOptimizationEventLog(string filePath)
        : this(filePath, DefaultAppendAttempts, DefaultAppendRetryDelay)
    {
    }

    /// <summary>测试接缝：缩短重试窗口，确定性验证"另一个写者持有文件"时的行为。</summary>
    internal JsonOptimizationEventLog(string filePath, int appendAttempts, TimeSpan appendRetryDelay)
    {
        _filePath = filePath;
        _appendAttempts = Math.Max(1, appendAttempts);
        _appendRetryDelay = appendRetryDelay;
    }

    /// <summary>
    /// 追加一批事件。跨进程串行化靠**文件句柄的共享模式**而不是命名互斥量：写入以
    /// <see cref="FileShare.Read"/> 打开（只允许别人读），第二个写者会拿到共享冲突并重试有限次 ——
    /// Core 不依赖 Windows 专有原语，读方（事件面板）仍可随时打开同一个文件。
    /// 重试只在共享冲突时进行；路径不可写等确定性失败立即如实返回，不做无谓等待。
    /// 每次写入都以一个完整批次（每条一行）落在一次句柄持有期内，因此不会出现两个写者交错出半行。
    /// </summary>
    public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
    {
        if (events.Count == 0)
        {
            return OptimizationEventAppendResult.Ok;
        }

        Exception? lastError = null;
        for (var attempt = 1; attempt <= _appendAttempts; attempt++)
        {
            lock (WriteGate)
            {
                lastError = TryAppend(events);
            }

            if (lastError is null)
            {
                return OptimizationEventAppendResult.Ok;
            }

            if (!IsSharingViolation(lastError) || attempt == _appendAttempts)
            {
                break;
            }

            Thread.Sleep(_appendRetryDelay);
        }

        return new OptimizationEventAppendResult(false, lastError?.Message ?? "追加优化事件失败");
    }

    /// <summary>一次完整的"轮转判定 + 追加"；成功返回 null，失败返回异常（共享冲突由调用方重试）。</summary>
    private Exception? TryAppend(IReadOnlyList<OptimizationEvent> events)
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(_filePath) && new FileInfo(_filePath).Length > MaxBytes)
            {
                Rotate();
            }

            // FileShare.Read：允许面板读（它用 FileShare.ReadWrite 打开），拒绝第二个写者 ——
            // 这就是跨进程的追加锁。轮转在上面、句柄之外完成，失败按既有政策吞掉并继续追加。
            using var stream = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, Utf8NoBom);
            foreach (var entry in events)
            {
                writer.WriteLine(SerializeLine(entry));
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>
    /// 只有共享冲突（ERROR_SHARING_VIOLATION 32 / ERROR_LOCK_VIOLATION 33）才值得重试：
    /// 那是"另一个进程正在写"，等一会儿就轮到我们；其余失败（路径不可写、磁盘满）重试也无用。
    /// </summary>
    private static bool IsSharingViolation(Exception error) =>
        error is IOException && (error.HResult & 0xFFFF) is 32 or 33;

    public IReadOnlyList<OptimizationEvent> ReadRecent(int maxCount)
    {
        if (maxCount <= 0 || !File.Exists(_filePath))
        {
            return [];
        }

        var tail = new Queue<string>(maxCount);
        using (var stream = new FileStream(_filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            while (reader.ReadLine() is { } line)
            {
                if (tail.Count >= maxCount)
                {
                    tail.Dequeue();
                }

                tail.Enqueue(line);
            }
        }

        var events = new List<OptimizationEvent>(tail.Count);
        foreach (var line in tail)
        {
            // 不可解析的行（并发追加被切断的尾行、轮转中断的残行）按"没有这条事件"处理：
            // 面板不能凭半行 JSON 声称某个进程的命运。
            if (ParseLine(line) is { } entry)
            {
                events.Add(entry);
            }
        }

        return events;
    }

    private void Rotate()
    {
        // 与 FileLoggerProvider 同一政策：轮转失败就继续往原文件追加（宁可暂时超出上限，
        // 也不丢掉这次回调的事件）。
        try
        {
            for (var backup = MaxBackups; backup >= 1; backup--)
            {
                var source = backup == 1 ? _filePath : $"{_filePath}.{backup - 1}";
                var target = $"{_filePath}.{backup}";
                if (File.Exists(source))
                {
                    File.Move(source, target, overwrite: true);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string SerializeLine(OptimizationEvent entry) =>
        JsonSerializer.Serialize(
            new EventLine
            {
                Timestamp = entry.Timestamp.ToString("O", CultureInfo.InvariantCulture),
                Operation = entry.Operation,
                Target = entry.Target,
                ProcessId = entry.ProcessId,
                Status = entry.Status.ToString(),
            },
            SerializerOptions);

    private static OptimizationEvent? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        EventLine? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<EventLine>(line, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (parsed is null || string.IsNullOrEmpty(parsed.Operation))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(parsed.Timestamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp))
        {
            return null;
        }

        // 结局字段只认 OperationStatus 的原样名称：认不出来就不猜（"1" / "succeeded" 一律跳过）。
        if (!Enum.TryParse<OperationStatus>(parsed.Status, ignoreCase: false, out var status)
            || status.ToString() != parsed.Status)
        {
            return null;
        }

        return new OptimizationEvent(
            timestamp,
            parsed.Operation,
            parsed.Target ?? string.Empty,
            parsed.ProcessId,
            status);
    }

    /// <summary>文件行格式（字段名是机器级数据契约，改名即改格式，见 docs/data-and-migrations.md）。</summary>
    private sealed class EventLine
    {
        [JsonPropertyName("timestamp")]
        public string Timestamp { get; set; } = string.Empty;

        [JsonPropertyName("operation")]
        public string Operation { get; set; } = string.Empty;

        [JsonPropertyName("target")]
        public string? Target { get; set; }

        [JsonPropertyName("processId")]
        public int ProcessId { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;
    }
}
