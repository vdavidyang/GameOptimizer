using GameOptimizer.Core.Logging;
using Microsoft.Extensions.Logging;
using Xunit;

namespace GameOptimizer.Core.Tests;

/// <summary>
/// 统一文件日志行过滤（FEAT-26）：纯客户端筛选 —— 级别判定取行头第二个中括号段
/// （<see cref="FileLoggerProvider"/> 的行格式契约）、延续行（异常堆栈）随头部行保留或丢弃
/// （级别过滤不裁异常堆栈）、关键字整行大小写不敏感。无筛选条件时零拷贝返回原列表。
/// </summary>
public sealed class LogLineFilterTests
{
    private static string Line(string level, string message) =>
        $"[2026-11-20 14:30:00.000] [{level}] [GameOptimizer.Test] {message}";

    [Fact]
    public void TryParseLevel_RecognizesTheFileLoggerLevelTokens()
    {
        Assert.True(LogLineFilter.TryParseLevel(Line("TRACE", "t"), out var trace));
        Assert.Equal(LogLevel.Trace, trace);
        Assert.True(LogLineFilter.TryParseLevel(Line("DEBUG", "d"), out var debug));
        Assert.Equal(LogLevel.Debug, debug);
        Assert.True(LogLineFilter.TryParseLevel(Line("INFO", "i"), out var info));
        Assert.Equal(LogLevel.Information, info);
        Assert.True(LogLineFilter.TryParseLevel(Line("WARN", "w"), out var warn));
        Assert.Equal(LogLevel.Warning, warn);
        Assert.True(LogLineFilter.TryParseLevel(Line("ERROR", "e"), out var error));
        Assert.Equal(LogLevel.Error, error);
        Assert.True(LogLineFilter.TryParseLevel(Line("FATAL", "f"), out var fatal));
        Assert.Equal(LogLevel.Critical, fatal);
    }

    [Fact]
    public void TryParseLevel_DoesNotGuessUnknownOrMissingPrefixes()
    {
        // 级别段不认识就不猜（"1" / "warning" 一律不认）；消息文本里的 "[WARN]" 不在第二段位置，
        // 不应被误判 —— 级别判定只看时间戳之后的第二个中括号段。
        Assert.False(LogLineFilter.TryParseLevel("[2026-11-20 14:30:00.000] [1] [GameOptimizer.Test] 消息", out _));
        Assert.False(LogLineFilter.TryParseLevel("[2026-11-20 14:30:00.000] [warning] [GameOptimizer.Test] 消息", out _));
        Assert.False(LogLineFilter.TryParseLevel("   at GameOptimizer.Core.Logging.FileLogger.Write()", out _));
        Assert.False(LogLineFilter.TryParseLevel("", out _));
    }

    [Fact]
    public void Apply_NoCriteria_ReturnsTheSameListInstance()
    {
        var lines = new[] { Line("INFO", "启动"), Line("ERROR", "失败") };

        var filtered = LogLineFilter.Apply(lines, LogLineFilterCriteria.None);

        Assert.Same(lines, filtered);
    }

    [Fact]
    public void Apply_InfoThreshold_KeepsInfoAndAbove()
    {
        var lines = new[]
        {
            Line("DEBUG", "调试细节"),
            Line("INFO", "常规"),
            Line("WARN", "警告"),
            Line("ERROR", "错误"),
        };

        var filtered = LogLineFilter.Apply(lines, new LogLineFilterCriteria { MinimumLevel = LogLevel.Information });

        Assert.Equal([lines[1], lines[2], lines[3]], filtered);
    }

    [Fact]
    public void Apply_WarnThreshold_KeepsTheExceptionStackOfKeptBlocks()
    {
        var stack1 = "   at GameOptimizer.Core.Logging.FileLogger.Write()";
        var stack2 = "   at GameOptimizer.Worker.Program.Main()";
        var lines = new[]
        {
            Line("INFO", "常规"),
            Line("WARN", "轮转失败"),
            stack1,
            Line("ERROR", "错误"),
            stack2,
        };

        var filtered = LogLineFilter.Apply(lines, new LogLineFilterCriteria { MinimumLevel = LogLevel.Warning });

        // 级别过滤不把保留块的异常堆栈裁掉（延续行随头部行）。
        Assert.Equal([lines[1], stack1, lines[3], stack2], filtered);
    }

    [Fact]
    public void Apply_ErrorThreshold_DropsLowerLevelBlocksWithTheirStacks()
    {
        var stack = "   at GameOptimizer.Core.Logging.FileLogger.Write()";
        var lines = new[]
        {
            Line("WARN", "警告"),
            stack,
            Line("ERROR", "错误"),
        };

        var filtered = LogLineFilter.Apply(lines, new LogLineFilterCriteria { MinimumLevel = LogLevel.Error });

        Assert.Equal([lines[2]], filtered);
    }

    [Fact]
    public void Apply_Keyword_MatchesTheWholeLineCaseInsensitively()
    {
        var lines = new[]
        {
            Line("INFO", "订阅核对完成"),
            Line("INFO", "SUBSCRIPTION reconciled"),
            Line("INFO", "无关行"),
        };

        var filtered = LogLineFilter.Apply(lines, new LogLineFilterCriteria { Keyword = "subscription" });

        // 大小写不敏感（OrdinalIgnoreCase），消息里的大写命中小写关键字。
        Assert.Equal([lines[1]], filtered);
    }

    [Fact]
    public void Apply_KeywordOnlyChecksTheHeaderLine_ContinuationFollowsItsBlock()
    {
        var stack = "   at GameOptimizer.Core.GamePriorityService.Write()";
        var lines = new[]
        {
            Line("ERROR", "写入失败"),
            stack,
        };

        var filtered = LogLineFilter.Apply(lines, new LogLineFilterCriteria { Keyword = "写入失败" });

        // 关键字只对头部行判定：头部命中则整块保留（堆栈行不含关键字仍随块保留）。
        Assert.Equal(lines, filtered);

        var filteredMiss = LogLineFilter.Apply(lines, new LogLineFilterCriteria { Keyword = "不存在" });
        Assert.Empty(filteredMiss);
    }

    [Fact]
    public void Apply_CombinedLevelAndKeyword_RequiresBoth()
    {
        var lines = new[]
        {
            Line("INFO", "订阅核对完成"),
            Line("ERROR", "订阅核对失败"),
        };

        var filtered = LogLineFilter.Apply(
            lines, new LogLineFilterCriteria { MinimumLevel = LogLevel.Error, Keyword = "订阅核对" });

        Assert.Equal([lines[1]], filtered);
    }

    [Fact]
    public void Apply_OrphanContinuationsAtTheTailStart_AreDropped()
    {
        // 尾部截断恰好落在堆栈中段：开头没有头部行的延续按"未保留"处理（如实，不猜测归属）。
        var lines = new[]
        {
            "   at GameOptimizer.Core.Logging.FileLogger.Write()",
            Line("INFO", "常规"),
        };

        var filtered = LogLineFilter.Apply(lines, new LogLineFilterCriteria { MinimumLevel = LogLevel.Information });

        Assert.Equal([lines[1]], filtered);
    }

    [Fact]
    public void Apply_EmptyInput_ReturnsEmpty()
    {
        var filtered = LogLineFilter.Apply([], LogLineFilterCriteria.None);

        Assert.Empty(filtered);
    }
}
