using System.Globalization;
using System.Text;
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
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public const int MaxEventBytes = 4096;
    internal const int MaxTailBytes = 4 * 1024 * 1024;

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

        if (events.Count > OptimizationEventBatch.MaxEvents)
        {
            return new(false, "优化事件批次超过 256 条上限");
        }
        var lines = new string[events.Count];
        for (var i = 0; i < events.Count; i++)
        {
            if (events[i].Operation.Length > 128 || events[i].Target.Length > 512)
            {
                return new(false, "优化事件操作名或目标名过长（整批未写入）");
            }
            lines[i] = SerializeLine(events[i]);
            if (Encoding.UTF8.GetByteCount(lines[i]) > MaxEventBytes)
            {
                return new(false, "优化事件单行超过 4096 字节上限（整批未写入）");
            }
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
        maxCount = Math.Min(maxCount, 10_000);

        // PERF-03：尾部块读，只取最后 maxCount 行；当前文件不足时补读 .1 轮转备份的尾部
        // （轮转刚发生时面板不再只看到新文件的少量事件；.2 及更早的备份超出"最近事件"面板
        // 的目的，不补读）。行数按"行槽"计（含空行 / 坏行），与逐行读取的 Queue 窗口口径一致。
        var lines = ReadTailLines(maxCount, _filePath);
        if (lines.Count < maxCount)
        {
            var backupPath = $"{_filePath}.1";
            if (File.Exists(backupPath))
            {
                lines.InsertRange(0, ReadTailLines(maxCount - lines.Count, backupPath));
            }
        }

        var events = new List<OptimizationEvent>(lines.Count);
        foreach (var line in lines)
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

    /// <summary>尾部块读的单次块大小（PERF-03）：典型事件行约 150–250 字节，8 KB 一块
    /// 覆盖多数"最近 N 条"请求的一两次块循环。</summary>
    internal const int TailReadBlockSize = 8192;

    /// <summary>
    /// 从文件尾部按块倒读，返回最后最多 <paramref name="maxCount"/> 行（旧→新；UTF-8）。
    /// 以字节级换行（0x0A —— UTF-8 多字节序列不含此字节）为界向后累积到
    /// <paramref name="maxCount"/> + 1 个换行（保证丢弃首段半行后仍有足够完整行）或到达文件头，
    /// 再把累积字节一次性解码 —— 多字节字符跨块边界的正确性由"合并后解码"保证。
    /// 行切分与 <see cref="StreamReader.ReadLine"/> 同口径（\n 结尾剥一个 \r）；
    /// 孤 \r 不作为行界 —— 本文件的写入器只写 JSON 行，控制字符全部转义，不产生孤 \r。
    /// 打不开文件（如访问受阻）如实抛出（接口契约，ERR-01 同口径）。
    /// </summary>
    private static List<string> ReadTailLines(int maxCount, string path)
    {
        // FileShare.Delete lets the writer rotate this file while this read handle is still open;
        // the handle continues reading the old inode, while the path receives the new generation.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var readEnd = stream.Length;
        if (readEnd == 0)
        {
            return [];
        }

        var blocks = new List<byte[]>();
        var totalBytes = 0L;
        var newlineCount = 0;
        var reachedStart = false;
        while (newlineCount <= maxCount && !reachedStart && totalBytes < MaxTailBytes)
        {
            var size = (int)Math.Min(TailReadBlockSize, readEnd);
            var block = new byte[size];
            stream.Position = readEnd - size;
            stream.ReadExactly(block);
            blocks.Add(block);
            totalBytes += size;
            readEnd -= size;
            reachedStart = readEnd == 0;
            foreach (var value in block)
            {
                if (value == 0x0A)
                {
                    newlineCount++;
                }
            }
        }

        var buffer = new byte[totalBytes];
        var offset = 0;
        for (var i = blocks.Count - 1; i >= 0; i--)
        {
            Buffer.BlockCopy(blocks[i], 0, buffer, offset, blocks[i].Length);
            offset += blocks[i].Length;
        }

        var text = Encoding.UTF8.GetString(buffer);
        if (!reachedStart)
        {
            // 首段是从块边界截出的行前缀（半行）：丢弃 —— 倒读要求 maxCount + 1 个换行，
            // 正是为丢弃后仍留有 maxCount 个完整行槽。
            var firstNewline = text.IndexOf('\n');
            text = firstNewline >= 0 ? text[(firstNewline + 1)..] : string.Empty;
        }

        var segments = text.Split('\n');
        // 文件以换行结尾时 Split 产生末尾空段：ReadLine 不会把"最后一个换行后的 EOF"当作一行。
        var tailPadding = text.EndsWith('\n') ? 1 : 0;
        var lines = new List<string>(Math.Min(maxCount, segments.Length));
        for (var i = segments.Length - 1 - tailPadding; i >= 0 && lines.Count < maxCount; i--)
        {
            var line = segments[i];
            lines.Add(line.EndsWith('\r') ? line[..^1] : line);
        }

        lines.Reverse();
        return lines;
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
                Version = entry.Version,
                Source = entry.Source?.ToString(),
                CorrelationId = entry.CorrelationId?.ToString("N"),
                Explanation = entry.Explanation is null ? null : JsonSerializer.SerializeToElement(entry.Explanation, SerializerOptions),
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
            status)
        {
            Version = parsed.Version,
            Source = parsed.Version == 2 && Enum.TryParse<OptimizationEventSource>(parsed.Source, out var source)
                && Enum.IsDefined(source) && source.ToString() == parsed.Source ? source : null,
            CorrelationId = parsed.Version == 2 && Guid.TryParseExact(parsed.CorrelationId, "N", out var id) ? id : null,
            Explanation = ReadExplanation(parsed),
        };
    }

    private static OptimizationExplanation? ReadExplanation(EventLine parsed)
    {
        if (parsed.Version != 2 || parsed.Explanation is not { ValueKind: JsonValueKind.Object } json)
        {
            return null;
        }
        try
        {
            var detail = json.Deserialize<OptimizationExplanation>(SerializerOptions);
            return detail is null || !Known(detail.Action) || !Known(detail.Reason) || !Known(detail.PolicySource)
                || !Known(detail.RequestedPolicy) || !Known(detail.AppliedPolicy) || !Known(detail.Fallback)
                || !Known(detail.SchedulingPolicyReason) ? null : detail with
            {
                DurationMs = detail.DurationMs is >= 0 and <= 86_400_000 ? detail.DurationMs : null,
                OmittedEvents = detail.OmittedEvents is > 0 ? detail.OmittedEvents : null,
                // FEAT-37：启动时延只在 0–30 天内可信；越界 / 负值按未采集（旧记录缺字段本就是 null）。
                StartupToActionMs = detail.StartupToActionMs is >= 0 and <= OptimizationExplanation.MaxStartupToActionMs
                    ? detail.StartupToActionMs : null,
            };
        }
        catch (JsonException)
        {
            // Future reason / policy codes or malformed optional fields: retain the five-field event,
            // explicitly show unknown details instead of guessing or hiding the original outcome.
            return null;
        }
    }

    private static bool Known<T>(T? value) where T : struct, Enum => value is null || Enum.IsDefined(value.Value);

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

        public int? Version { get; set; }
        public string? Source { get; set; }
        public string? CorrelationId { get; set; }
        public JsonElement? Explanation { get; set; }
    }
}
