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
/// 追加失败只如实返回原因、从不抛出：事件面板是诊断的镜像，权威记录仍是 <c>worker.log</c>。
/// </summary>
public sealed class JsonOptimizationEventLog : IOptimizationEventLog
{
    /// <summary>与 <see cref="Logging.FileLoggerOptions"/> 一致的单文件上限。</summary>
    public const long MaxBytes = 5 * 1024 * 1024;

    /// <summary>与 <see cref="Logging.FileLoggerOptions"/> 一致的备份份数（<c>.1</c> / <c>.2</c>）。</summary>
    public const int MaxBackups = 2;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _sync = new();
    private readonly string _filePath;

    public JsonOptimizationEventLog(string filePath) => _filePath = filePath;

    public OptimizationEventAppendResult Append(IReadOnlyList<OptimizationEvent> events)
    {
        if (events.Count == 0)
        {
            return OptimizationEventAppendResult.Ok;
        }

        try
        {
            lock (_sync)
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

                // FileShare.ReadWrite：面板可能正在读同一个文件，双方都不得把对方挤掉。
                using var stream = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(stream, Utf8NoBom);
                foreach (var entry in events)
                {
                    writer.WriteLine(SerializeLine(entry));
                }
            }

            return OptimizationEventAppendResult.Ok;
        }
        catch (Exception ex)
        {
            return new OptimizationEventAppendResult(false, ex.Message);
        }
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
