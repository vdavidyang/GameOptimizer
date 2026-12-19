using GameOptimizer.Core.Events;
using GameOptimizer.Core.Logging;
using GameOptimizer.Windows.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.Worker;

/// <summary>共享命令族依赖。handler 只消费 Worker 的 Core 接缝和日志。</summary>
internal sealed record WorkerCommandContext(
    ILogger Logger,
    ProgramDataLocations Locations,
    IWorkerUseCases UseCases,
    IOptimizationEventLog Events,
    FileLoggerProvider? FileLogger,
    Func<string, int> UsageError);
