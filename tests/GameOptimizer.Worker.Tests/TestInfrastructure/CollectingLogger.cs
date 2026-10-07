using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker.Tests.TestInfrastructure;

/// <summary>
/// 最小 <see cref="ILogger"/> 替身：按级别收集渲染后的消息。
/// 退出码之外还需要钉住"失败必须留痕"的日志契约（结构性拒绝原因、迁移 / 卸载步骤失败、
/// 配置回退与逐项警告），否则删掉这些日志循环测试仍会通过。
/// </summary>
internal sealed class CollectingLogger : ILogger
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));

    /// <summary>该级别是否存在包含指定片段的日志。</summary>
    public bool Has(LogLevel level, string fragment) =>
        Entries.Any(e => e.Level == level && e.Message.Contains(fragment, StringComparison.Ordinal));
}
