using Microsoft.Extensions.Logging;

namespace GameOptimizer.Core.Logging;

/// <summary>
/// 日志页的纯客户端过滤条件（FEAT-26）：<see cref="MinimumLevel"/>（<see cref="LogLevel.Trace"/> =
/// 不过滤级别）与大小写不敏感的关键字。无筛选条件时零过滤（返回原列表）。
/// </summary>
public sealed record LogLineFilterCriteria
{
    public LogLevel MinimumLevel { get; init; } = LogLevel.Trace;

    public string Keyword { get; init; } = string.Empty;

    /// <summary>无筛选（全部级别 + 空关键字）。</summary>
    public static LogLineFilterCriteria None { get; } = new();
}

/// <summary>
/// 统一文件日志行格式的纯客户端过滤（FEAT-26）：行头形如
/// <c>[yyyy-MM-dd HH:mm:ss.fff] [LEVEL] [category] message</c>（<see cref="FileLoggerProvider"/> 的契约）。
/// 级别判定取**第二个**中括号段（时间戳之后）；无级别前缀的行（异常堆栈等）视为上一条带前缀行的
/// 延续，随其头部一起保留或丢弃 —— 级别过滤不会把 ERROR 行的异常堆栈裁掉；开头就没有头部行的
/// 延续（尾部截断恰好落在堆栈中段）按"未保留"处理。关键字对整行大小写不敏感匹配。
/// 只读不写：不改日志文件格式 / 轮转 / 读取路径（FEAT-26 边界）。
/// </summary>
public static class LogLineFilter
{
    /// <summary>
    /// 识别行头的级别前缀（第二个中括号段，与 <see cref="FileLoggerProvider"/> 写出的级别词一致）；
    /// 不识别的行（延续行 / 空行）返回 false 且不猜（"1" / "warning" 一律不认）。
    /// </summary>
    public static bool TryParseLevel(string line, out LogLevel level)
    {
        level = LogLevel.None;
        var timestampEnd = line.IndexOf(']');
        if (timestampEnd < 0)
        {
            return false;
        }

        var levelStart = line.IndexOf('[', timestampEnd);
        if (levelStart < 0)
        {
            return false;
        }

        var levelEnd = line.IndexOf(']', levelStart);
        if (levelEnd < 0)
        {
            return false;
        }

        var token = line[(levelStart + 1)..levelEnd];
        level = token switch
        {
            "TRACE" => LogLevel.Trace,
            "DEBUG" => LogLevel.Debug,
            "INFO" => LogLevel.Information,
            "WARN" => LogLevel.Warning,
            "ERROR" => LogLevel.Error,
            "FATAL" => LogLevel.Critical,
            _ => LogLevel.None,
        };
        return level != LogLevel.None;
    }

    /// <summary>
    /// 按条件过滤（FEAT-26）：带前缀的行按"级别达标且命中关键字"判定；延续行随上一条头部行。
    /// <see cref="LogLineFilterCriteria.None"/>（或等效条件）直接返回原列表（零拷贝）。
    /// </summary>
    public static IReadOnlyList<string> Apply(IReadOnlyList<string> lines, LogLineFilterCriteria criteria)
    {
        ArgumentNullException.ThrowIfNull(lines);
        ArgumentNullException.ThrowIfNull(criteria);

        var keywordEmpty = string.IsNullOrEmpty(criteria.Keyword);
        if (criteria.MinimumLevel <= LogLevel.Trace && keywordEmpty)
        {
            return lines;
        }

        var result = new List<string>(lines.Count);
        var keepBlock = false;
        foreach (var line in lines)
        {
            if (TryParseLevel(line, out var level))
            {
                keepBlock = level >= criteria.MinimumLevel
                    && (keywordEmpty || line.Contains(criteria.Keyword, StringComparison.OrdinalIgnoreCase));
            }

            if (keepBlock)
            {
                result.Add(line);
            }
        }

        return result;
    }
}
