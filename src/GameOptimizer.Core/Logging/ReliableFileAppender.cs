using System.Collections.Concurrent;
using System.Text;

namespace GameOptimizer.Core.Logging;

/// <summary>
/// 一次追加的结局（LOG-01）：<see cref="Succeeded"/> 表示本批次是否整体写入；
/// <see cref="Error"/> 是写入失败原因（共享冲突重试耗尽、权限拒绝、磁盘满等）；
/// <see cref="RotationError"/> 是轮转失败原因 —— 轮转失败**不**阻挡追加（沿用既有政策：
/// 宁可暂时超出上限，也不丢掉这次日志 / 事件），但必须由调用方留痕，不再静默。
/// </summary>
public sealed record FileAppendOutcome(bool Succeeded, string? Error, string? RotationError)
{
    public static readonly FileAppendOutcome Ok = new(true, null, null);
}

/// <summary>
/// 单个追加器实例的写入统计（LOG-01 的失败可见性面）：成功 / 失败 / 轮转失败计数与最近失败原因，
/// 供 <c>selfcheck</c> 与诊断呈现"日志写入本身失败"这一事实。
/// </summary>
public sealed record FileAppendStatistics(
    long SucceededWrites,
    long FailedWrites,
    long RotationFailures,
    string? LastFailureError,
    DateTimeOffset? LastFailureAtUtc)
{
    public bool HasFailures => FailedWrites > 0 || RotationFailures > 0;
}

/// <summary>
/// 高可靠的整批文件追加器（LOG-01）：统一日志（<c>gui.log</c> / <c>worker.log</c>）与优化事件记录
/// （<c>optimize-events.jsonl</c>）共用的唯一写入实现，把 LIFECYCLE-01 已验证的取向提升为共享契约：
/// <list type="bullet">
/// <item>跨进程串行化靠**文件句柄的共享模式**：写入以 <see cref="FileShare.Read"/> 打开（只允许别人读），
/// 第二个写者拿到共享冲突后有限重试；Core 不依赖 Windows 专有原语，读方（日志页 / 事件面板）仍可随时打开。</item>
/// <item>重试只对共享冲突（ERROR_SHARING_VIOLATION 32 / ERROR_LOCK_VIOLATION 33）；路径不可写、磁盘满等
/// 确定性失败立即如实返回，不做无谓等待，也不无限期阻塞 Worker 回调。</item>
/// <item>轮转判定与追加在**同一临界区**内完成；轮转失败继续追加原文件并返回 <see cref="FileAppendOutcome.RotationError"/>。</item>
/// <item>一个批次在一个句柄持有期内写完，因此不会出现两个写者交错出半行。</item>
/// <item>失败计数与最近原因可在 <see cref="Statistics"/> 读取，让"日志写入失败"从被吞掉的异常变成可见事实。</item>
/// </list>
/// 文件名、UTF-8 无 BOM 与 5 MB / 2 份备份的既有口径不变。
/// </summary>
public sealed class ReliableFileAppender
{
    /// <summary>与既有统一日志口径一致的单文件上限。</summary>
    public const long DefaultMaxBytes = 5 * 1024 * 1024;

    /// <summary>与既有统一日志口径一致的备份份数（<c>.1</c> / <c>.2</c>）。</summary>
    public const int DefaultMaxBackups = 2;

    /// <summary>默认的追加重试次数（配合 <see cref="DefaultAppendRetryDelay"/> ≈ 500 ms 上限）。</summary>
    public const int DefaultAppendAttempts = 20;

    /// <summary>默认的追加重试间隔：另一个写者正在写一批日志的时间量级，远小于一次回调的容忍度。</summary>
    public static readonly TimeSpan DefaultAppendRetryDelay = TimeSpan.FromMilliseconds(25);

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// 按文件路径的进程内写者门闩：同一进程里可能存在多个实例（App 只有一个，但测试与事件面板会），
    /// 按实例加锁会让它们互相看不到对方；真正的串行点是跨进程的文件句柄，这里只省掉无谓的重试。
    /// </summary>
    private static readonly ConcurrentDictionary<string, object> WriteGates = new(StringComparer.OrdinalIgnoreCase);

    private readonly string _filePath;
    private readonly long _maxBytes;
    private readonly int _maxBackups;
    private readonly int _appendAttempts;
    private readonly TimeSpan _appendRetryDelay;

    private long _succeededWrites;
    private long _failedWrites;
    private long _rotationFailures;
    private long _lastFailureAtUtcTicks;
    private volatile string? _lastFailureError;

    public ReliableFileAppender(string filePath)
        : this(filePath, DefaultMaxBytes, DefaultMaxBackups, DefaultAppendAttempts, DefaultAppendRetryDelay)
    {
    }

    public ReliableFileAppender(
        string filePath,
        long maxBytes,
        int maxBackups,
        int appendAttempts = DefaultAppendAttempts,
        TimeSpan? appendRetryDelay = null)
    {
        _filePath = filePath;
        _maxBytes = Math.Max(1, maxBytes);
        _maxBackups = Math.Max(0, maxBackups);
        _appendAttempts = Math.Max(1, appendAttempts);
        _appendRetryDelay = appendRetryDelay ?? DefaultAppendRetryDelay;
    }

    public string FilePath => _filePath;

    /// <summary>本实例的写入统计快照（线程安全，只读）。</summary>
    public FileAppendStatistics Statistics
    {
        get
        {
            var lastFailureTicks = Interlocked.Read(ref _lastFailureAtUtcTicks);
            return new(
                Interlocked.Read(ref _succeededWrites),
                Interlocked.Read(ref _failedWrites),
                Interlocked.Read(ref _rotationFailures),
                _lastFailureError,
                lastFailureTicks == 0 ? null : new DateTimeOffset(lastFailureTicks, TimeSpan.Zero));
        }
    }

    /// <summary>
    /// 追加一批行（每行以 <see cref="Environment.NewLine"/> 结尾，整批一次句柄写完）。
    /// 从不抛出：失败只如实返回原因，由调用方决定如何留痕。
    /// </summary>
    public FileAppendOutcome Append(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return FileAppendOutcome.Ok;
        }

        var gate = WriteGates.GetOrAdd(_filePath, static _ => new object());
        Exception? lastError = null;
        Exception? lastRotationError = null;

        for (var attempt = 1; attempt <= _appendAttempts; attempt++)
        {
            Exception? error;
            Exception? rotationError;
            lock (gate)
            {
                error = TryAppend(lines, out rotationError);
            }

            lastRotationError = rotationError;
            if (error is null)
            {
                Interlocked.Increment(ref _succeededWrites);
                if (rotationError is not null)
                {
                    RecordRotationFailure(rotationError);
                }

                return new FileAppendOutcome(true, null, rotationError?.Message);
            }

            lastError = error;
            if (!IsSharingViolation(error) || attempt == _appendAttempts)
            {
                break;
            }

            Thread.Sleep(_appendRetryDelay);
        }

        Interlocked.Increment(ref _failedWrites);
        _lastFailureError = lastError?.Message;
        Interlocked.Exchange(ref _lastFailureAtUtcTicks, DateTimeOffset.UtcNow.Ticks);
        if (lastRotationError is not null)
        {
            RecordRotationFailure(lastRotationError);
        }

        return new FileAppendOutcome(false, lastError?.Message ?? "追加文件失败", lastRotationError?.Message);
    }

    /// <summary>一次完整的"轮转判定 + 追加"；成功返回 null，失败返回异常（共享冲突由调用方重试）。</summary>
    private Exception? TryAppend(IReadOnlyList<string> lines, out Exception? rotationError)
    {
        rotationError = null;
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            if (File.Exists(_filePath) && new FileInfo(_filePath).Length > _maxBytes)
            {
                rotationError = Rotate();
            }

            // FileShare.Read：允许日志页 / 事件面板读（它们用 FileShare.ReadWrite），拒绝第二个写者 ——
            // 这就是跨进程的追加锁。轮转在上面、句柄之外完成，失败按既有政策继续追加原文件。
            using var stream = new FileStream(_filePath, FileMode.Append, FileAccess.Write, FileShare.Read);
            using var writer = new StreamWriter(stream, Utf8NoBom);
            foreach (var line in lines)
            {
                writer.WriteLine(line);
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    /// <summary>
    /// 轮转（与既有政策一致：<c>.1</c> / <c>.2</c>）。失败不抛出，返回异常供调用方留痕：
    /// 调用方继续追加原文件，宁可暂时超出上限，也不丢掉这次写入。
    /// </summary>
    private Exception? Rotate()
    {
        try
        {
            for (var backup = _maxBackups; backup >= 1; backup--)
            {
                var source = backup == 1 ? _filePath : $"{_filePath}.{backup - 1}";
                var target = $"{_filePath}.{backup}";
                if (File.Exists(source))
                {
                    File.Move(source, target, overwrite: true);
                }
            }

            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    private void RecordRotationFailure(Exception error)
    {
        Interlocked.Increment(ref _rotationFailures);
        _lastFailureError = error.Message;
        Interlocked.Exchange(ref _lastFailureAtUtcTicks, DateTimeOffset.UtcNow.Ticks);
    }

    /// <summary>
    /// 只有共享冲突（ERROR_SHARING_VIOLATION 32 / ERROR_LOCK_VIOLATION 33）才值得重试：
    /// 那是"另一个进程正在写"，等一会儿就轮到我们；其余失败（路径不可写、磁盘满）重试也无用。
    /// </summary>
    private static bool IsSharingViolation(Exception error) =>
        error is IOException && (error.HResult & 0xFFFF) is 32 or 33;
}
