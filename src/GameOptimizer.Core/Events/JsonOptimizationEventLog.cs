using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Operations;

namespace GameOptimizer.Core.Events;

/// <summary>
/// 文件版优化事件记录（FEAT-01 形态 B）：一行一条 JSON，写在机器级数据目录的
/// <c>logs\optimize-events.jsonl</c> 里。与 <see cref="Settings.JsonGameSettingsStore"/> 同一形态 ——
/// Core 拥有格式与文件读写，路径由调用方给出；UTF-8 无 BOM、非 ASCII 不转义。
/// 大小上限与轮转备份沿用统一日志口径（5 MB、保留 <c>.1</c> / <c>.2</c>），因为同一个 Worker
/// 在同一个已加固的 <c>logs\</c> 目录里写两个文件，两套轮转语义必须一致。
/// **写入是跨进程串行的（LIFECYCLE-01）**：与统一日志共用 <see cref="ReliableFileAppender"/>（LOG-01）——
/// 共享冲突有界重试、整批一次句柄写完、轮转与追加同一临界区；轮转失败继续追加原文件。
/// 追加失败只如实返回原因、从不抛出：事件面板是诊断的镜像，权威记录仍是 <c>worker.log</c>。
/// </summary>
public sealed class JsonOptimizationEventLog : IOptimizationEventLog
{
    /// <summary>与 <see cref="Logging.FileLoggerOptions"/> 一致的单文件上限。</summary>
    public const long MaxBytes = ReliableFileAppender.DefaultMaxBytes;

    /// <summary>与 <see cref="Logging.FileLoggerOptions"/> 一致的备份份数（<c>.1</c> / <c>.2</c>）。</summary>
    public const int MaxBackups = ReliableFileAppender.DefaultMaxBackups;

    /// <summary>默认的追加重试次数（配合 <see cref="DefaultAppendRetryDelay"/> ≈ 500 ms 上限）。</summary>
    public const int DefaultAppendAttempts = ReliableFileAppender.DefaultAppendAttempts;

    /// <summary>默认的追加重试间隔：另一个写者正在写一行的时间量级，远小于一次回调的容忍度。</summary>
    public static readonly TimeSpan DefaultAppendRetryDelay = ReliableFileAppender.DefaultAppendRetryDelay;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _filePath;
    private readonly ReliableFileAppender _appender;

    public JsonOptimizationEventLog(string filePath)
        : this(filePath, DefaultAppendAttempts, DefaultAppendRetryDelay)
    {
    }

    /// <summary>测试接缝：缩短重试窗口，确定性验证"另一个写者持有文件"时的行为。</summary>
    internal JsonOptimizationEventLog(string filePath, int appendAttempts, TimeSpan appendRetryDelay)
    {
        _filePath = filePath;
        _appender = new ReliableFileAppender(filePath, MaxBytes, MaxBackups, appendAttempts, appendRetryDelay);
    }

    /// <summary>
    /// 追加一批事件。跨进程串行化、共享冲突有界重试与整批写入由
    /// <see cref="ReliableFileAppender"/> 统一承担：重试只在共享冲突时进行，路径不可写等确定性失败
    /// 立即如实返回，不做无谓等待。每次写入都以一个完整批次（每条一行）落在一次句柄持有期内，
    /// 因此不会出现两个写者交错出半行。
    /// </summary>
    public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
    {
        if (events.Count == 0)
        {
            return OptimizationEventAppendResult.Ok;
        }

        var lines = new string[events.Count];
        for (var i = 0; i < events.Count; i++)
        {
            lines[i] = SerializeLine(events[i]);
        }

        var outcome = _appender.Append(lines);
        return outcome.Succeeded
            ? OptimizationEventAppendResult.Ok
            : new OptimizationEventAppendResult(false, outcome.Error ?? "追加优化事件失败");
    }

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
