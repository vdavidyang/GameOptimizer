using System.Collections.Concurrent;
using System.Diagnostics;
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
/// 高可靠的整批文件追加器（LOG-01 / LOG-02）：统一日志（<c>gui.log</c> / <c>worker.log</c>）与优化事件记录
/// （<c>optimize-events.jsonl</c>）共用的唯一写入实现，把 LIFECYCLE-01 已验证的取向提升为共享契约：
/// <list type="bullet">
/// <item>跨进程串行化靠**同目录锁文件（<c>&lt;日志&gt;.lock</c>）的独占句柄**（LOG-02）：一次写入的
/// "大小检查 → 轮转 → 追加"全过程在同一临界区内完成 —— 此前轮转发生在追加句柄之外，两个进程可能同时
/// 通过大小检查并各自轮转，出现重复轮转 / 代际覆盖。锁等待有界（默认 ≈ 500 ms，与追加重试预算同量级），
/// 拿不到锁时明确失败并计入可见统计，不无限阻塞 Worker 回调；锁文件长期保留（不参与轮转、不删除），
/// 数据目录 ACL 的 (OI) 继承使其与日志同权。</item>
/// <item>写入句柄仍以 <see cref="FileShare.Read"/> 打开（只允许别人读）：读方（日志页 / 事件面板）随时可开，
/// 偶发的外部独占持有者（非常规工具）按既有 20 × 25 ms 预算重试。Core 不依赖 Windows 专有原语。</item>
/// <item>重试只对共享冲突（ERROR_SHARING_VIOLATION 32 / ERROR_LOCK_VIOLATION 33）；路径不可写、磁盘满等
/// 确定性失败立即如实返回，不做无谓等待，也不无限期阻塞 Worker 回调。</item>
/// <item>轮转失败继续追加原文件并返回 <see cref="FileAppendOutcome.RotationError"/>（宁可暂时超出上限，不丢行）。</item>
/// <item>一个批次在一个句柄持有期内写完，因此不会出现两个写者交错出半行。</item>
/// <item>失败计数与最近原因可在 <see cref="Statistics"/> 读取，让"日志写入失败"从被吞掉的异常变成可见事实。</item>
/// </list>
/// 锁序：本锁文件是叶子锁 —— 持有期间只做文件追加，从不获取 <c>games.json.lock</c>（SET-03）或
/// WMI 的 <c>Global\GameOptimizer.SystemState</c>（LIFECYCLE-01），也不反向（那两把锁的持有者若写日志，
/// 各自独立拿本锁，无嵌套）。文件名、UTF-8 无 BOM 与 5 MB / 2 份备份的既有口径不变。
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
    /// 按实例加锁会让它们互相看不到对方；真正的串行点是跨进程的锁文件句柄，这里只省掉无谓的重试。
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
    /// "大小检查 → 轮转 → 追加"全过程在跨进程锁文件临界区内完成（LOG-02）；锁等待有界，
    /// 拿不到锁时明确失败并计入可见统计。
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
            FileStream? crossProcessLock;
            lock (gate)
            {
                (crossProcessLock, error) = TryAcquireCrossProcessLock();
                if (crossProcessLock is null)
                {
                    // 锁等待超时 / 锁文件不可用：明确失败（不进入追加，也不做无谓重试 —— 预算已在锁内耗尽）。
                    rotationError = null;
                    lastError = error!;
                    break;
                }

                using (crossProcessLock)
                {
                    error = TryAppend(lines, out rotationError);
                }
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

    /// <summary>
    /// 跨进程写入锁文件（<c>&lt;日志&gt;.lock</c>）的独占句柄：覆盖"大小检查 → 轮转 → 追加"全过程。
    /// 共享冲突按与追加同一预算（<see cref="DefaultAppendAttempts"/> × <see cref="DefaultAppendRetryDelay"/>
    /// ≈ 500 ms）做有界等待；耗尽后返回 null 并携带失败原因。其余异常（目录 / 锁文件本身不可用）是
    /// 确定性失败，立即返回。锁文件长期保留，从不删除、从不轮转。
    /// </summary>
    private (FileStream? Handle, Exception? Error) TryAcquireCrossProcessLock()
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
        }
        catch (Exception ex)
        {
            return (null, ex);
        }

        var budget = TimeSpan.FromTicks(_appendAttempts * _appendRetryDelay.Ticks);
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return (new FileStream(_filePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None), null);
            }
            catch (Exception ex) when (IsSharingViolation(ex))
            {
                var remaining = budget - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero || _appendRetryDelay <= TimeSpan.Zero)
                {
                    return (null, new IOException(
                        $"等待日志写入锁超时（{budget.TotalMilliseconds:0} ms）：另一进程正在写入 {Path.GetFileName(_filePath)}", ex));
                }

                Thread.Sleep(_appendRetryDelay > remaining ? remaining : _appendRetryDelay);
            }
            catch (Exception ex)
            {
                return (null, ex);
            }
        }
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

            // FileShare.Read：允许日志页 / 事件面板读（它们用 FileShare.ReadWrite）。写者之间的串行由
            // 上面的跨进程锁文件保证（LOG-02），追加句柄的共享模式只服务读者；轮转失败按既有政策继续追加原文件。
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
