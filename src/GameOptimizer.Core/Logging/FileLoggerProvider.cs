using System.Text;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Core.Logging;

/// <summary>统一文件日志的配置（对齐 PowerShell 版：5MB 滚动、保留 2 份备份、UTF-8 无 BOM）。</summary>
public sealed class FileLoggerOptions
{
    public required string FilePath { get; init; }
    public long MaxBytes { get; init; } = 5 * 1024 * 1024;
    public int MaxBackups { get; init; } = 2;
    public LogLevel MinimumLevel { get; init; } = LogLevel.Information;
}

/// <summary>
/// 极简文件日志提供器：GUI 与 Worker 共用（“统一日志”要求）。
/// 写失败不影响主流程（吞掉异常，与 PS 版 Write-Log 语义一致）。
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly FileLoggerOptions _options;
    private readonly object _sync = new();

    public FileLoggerProvider(FileLoggerOptions options) => _options = options;

    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

    public void Dispose() { }

    private void WriteLine(string line)
    {
        try
        {
            lock (_sync)
            {
                var path = _options.FilePath;
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                if (File.Exists(path) && new FileInfo(path).Length > _options.MaxBytes)
                {
                    Rotate(path);
                }

                File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // 日志写入失败不影响主流程（对齐 PS 版 Write-Log 行为）。
        }
    }

    private void Rotate(string path)
    {
        try
        {
            for (var backup = _options.MaxBackups; backup >= 1; backup--)
            {
                var source = backup == 1 ? path : $"{path}.{backup - 1}";
                var target = $"{path}.{backup}";
                if (File.Exists(source))
                {
                    File.Move(source, target, overwrite: true);
                }
            }
        }
        catch
        {
            // 轮转失败时保留原文件继续追加。
        }
    }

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
