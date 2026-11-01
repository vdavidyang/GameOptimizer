using Microsoft.Extensions.Logging;

namespace GameOptimizer.Core.Logging;

/// <summary>统一文件日志的配置（对齐 旧版实现：5MB 滚动、保留 2 份备份、UTF-8 无 BOM）。</summary>
public sealed class FileLoggerOptions
{
    public required string FilePath { get; init; }
    public long MaxBytes { get; init; } = ReliableFileAppender.DefaultMaxBytes;
    public int MaxBackups { get; init; } = ReliableFileAppender.DefaultMaxBackups;
    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;
}

/// <summary>
/// 极简文件日志提供器：GUI 与 Worker 共用（“统一日志”要求）。
/// LOG-01：写入与轮转复用 <see cref="ReliableFileAppender"/>（共享冲突有界重试、整批写入、轮转与追加同一临界区），
/// 写失败不再静默 —— 失败计数与原因经 <see cref="GetWriteStatistics"/> 暴露给 <c>selfcheck</c>，
/// 并在下一次成功写入时先落一条 WARN 行（<c>worker.log</c> / <c>gui.log</c> 自身可观察）。
/// 写失败仍不影响主流程（沿用旧版实现的日志语义：从不抛出）。
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly FileLoggerOptions _options;
    private readonly ReliableFileAppender _appender;
    private readonly object _sync = new();

    // 上一次失败后尚未在日志里留痕的计数（成功写入一条 WARN 通知后清零）。
    private int _failuresToReport;
    private int _rotationsToReport;
    private string? _lastFailureError;
    private string? _lastRotationError;

    public FileLoggerProvider(FileLoggerOptions options)
        : this(options, ReliableFileAppender.DefaultAppendAttempts, ReliableFileAppender.DefaultAppendRetryDelay)
    {
    }

    /// <summary>测试接缝：缩短共享冲突重试窗口，确定性验证"另一个写者持有文件"时的行为。</summary>
    internal FileLoggerProvider(FileLoggerOptions options, int appendAttempts, TimeSpan appendRetryDelay)
    {
        _options = options;
        _appender = new ReliableFileAppender(options.FilePath, options.MaxBytes, options.MaxBackups, appendAttempts, appendRetryDelay);
    }

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    /// <summary>日志文件本身的写入统计（selfcheck 的诊断面：日志失败不再只存在于被吞掉的 catch 里）。</summary>
    public FileAppendStatistics GetWriteStatistics() => _appender.Statistics;

    private void WriteLine(string line)
    {
        lock (_sync)
        {
            var notice = BuildFailureNotice();
            var batch = notice is null ? new[] { line } : new[] { notice, line };
            var outcome = _appender.Append(batch);

            if (outcome.Succeeded)
            {
                if (notice is not null)
                {
                    // 失败已在下一次成功写入里落盘留痕：清零待报告计数。
                    _failuresToReport = 0;
                    _rotationsToReport = 0;
                    _lastFailureError = null;
                    _lastRotationError = null;
                }

                if (outcome.RotationError is not null)
                {
                    // 轮转失败不阻挡本次追加，但必须留下可见记录（随下一次成功写入一起落盘）。
                    _rotationsToReport++;
                    _lastRotationError = outcome.RotationError;
                }

                return;
            }

            _failuresToReport++;
            _lastFailureError = outcome.Error;
            if (outcome.RotationError is not null)
            {
                _rotationsToReport++;
                _lastRotationError = outcome.RotationError;
            }
        }
    }

    /// <summary>
    /// 把尚未留痕的失败拼成一条 WARN 日志行（单行，便于检索）；没有待报告失败时返回 null。
    /// 只在"写入恢复后"出现一次，避免日志不可写时反复尝试写失败通知。
    /// </summary>
    private string? BuildFailureNotice()
    {
        if (_failuresToReport == 0 && _rotationsToReport == 0)
        {
            return null;
        }

        var parts = new List<string>(2);
        if (_failuresToReport > 0)
        {
            parts.Add($"日志写入失败 {_failuresToReport} 次（最近一次：{Flatten(_lastFailureError)}）");
        }

        if (_rotationsToReport > 0)
        {
            parts.Add($"日志轮转失败 {_rotationsToReport} 次（最近一次：{Flatten(_lastRotationError)}），已继续追加原文件");
        }

        var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
        return $"[{timestamp}] [WARN] [GameOptimizer.Log] {string.Join("；", parts)}";
    }

    /// <summary>失败原因来自异常消息，可能带换行；日志行必须单行可检索。</summary>
    private static string Flatten(string? text) =>
        string.IsNullOrEmpty(text) ? "未知原因" : text.Replace("\r", string.Empty).Replace("\n", " ");

    private sealed class FileLogger(FileLoggerProvider owner, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= owner._options.MinimumLevel && logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
            var level = logLevel switch
            {
                LogLevel.Trace => "TRACE",
                LogLevel.Debug => "DEBUG",
                LogLevel.Information => "INFO",
                LogLevel.Warning => "WARN",
                LogLevel.Error => "ERROR",
                LogLevel.Critical => "FATAL",
                _ => logLevel.ToString().ToUpperInvariant(),
            };

            var message = formatter(state, exception);
            var line = $"[{timestamp}] [{level}] [{categoryName}] {message}";
            if (exception is not null)
            {
                line += Environment.NewLine + exception;
            }

            owner.WriteLine(line);
        }
    }
}

public static class FileLoggerBuilderExtensions
{
    /// <summary>向日志工厂注册文件日志（GUI / Worker 共用的统一日志出口）。</summary>
    public static ILoggingBuilder AddFileLogger(this ILoggingBuilder builder, FileLoggerOptions options)
    {
        builder.AddProvider(new FileLoggerProvider(options));
        return builder;
    }
}
