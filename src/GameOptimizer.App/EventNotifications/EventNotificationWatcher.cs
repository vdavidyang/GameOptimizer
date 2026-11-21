using System.Threading;
using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.EventNotifications;

/// <summary>
/// 文件监视版新会话通知（FEAT-25）：FileSystemWatcher 监视机器级 logs 目录的
/// optimize-events.jsonl 变更，防抖（one-shot 定时器，见 <see cref="Debounce"/>）合并
/// 一次写入的多次变更通知，然后复用 <see cref="IOptimizationEventLog"/> 尾读 +
/// <see cref="OptimizationEventSessions"/> 分组 + <see cref="OptimizationEventNotificationTracker"/>
/// 水位线检测。文件缺失按空、半行 / 损坏行被读取器丢弃（FEAT-01 既有读取契约）——
/// 读取异常时本轮无通知并留痕，不重试风暴（下一次文件变更自然再试）；
/// 监视器自身出错（Error 事件）时停止监视并留痕（"通知静默停用"，计划的失败恢复口径）。
/// 不注册 <see cref="UiBusyTracker"/>（NET-01 先例：后台通知不得延迟关窗）；
/// 检测回调在防抖定时器的线程池线程触发，订阅方（主窗口）经 DispatcherQueue 调度 UI 更新。
/// </summary>
public sealed class EventNotificationWatcher : IEventNotificationWatcher, IDisposable
{
    /// <summary>
    /// 文件变更后的防抖窗口：吸收一次写入的多次 Changed 事件，并给相邻回调的追加
    /// 留出合并机会。不承诺"完整会话"—— 同一会话的后续追加不重复提醒（去抖以水位线为准），
    /// 通知文案覆盖"截至通知时刻已看到的事件"，明细以事件页刷新为准。
    /// </summary>
    internal static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);

    private readonly IOptimizationEventLog _eventLog;
    private readonly string _eventsFileDirectory;
    private readonly string _eventsFileName;
    private readonly ILogger<EventNotificationWatcher> _logger;
    private readonly object _gate = new();

    private FileSystemWatcher? _watcher;
    private Timer? _debounceTimer;
    private OptimizationEventNotificationTracker? _tracker;
    private volatile bool _running;

    public EventNotificationWatcher(IOptimizationEventLog eventLog, IGameDataLocations locations, ILogger<EventNotificationWatcher> logger)
    {
        _eventLog = eventLog;
        _eventsFileDirectory = Path.GetDirectoryName(locations.OptimizationEventsPath) ?? locations.LogsDirectory;
        _eventsFileName = Path.GetFileName(locations.OptimizationEventsPath);
        _logger = logger;
    }

    public bool IsRunning => _running;

    public event EventHandler<IReadOnlyList<OptimizationEventSession>>? NewSessionsDetected;

    /// <summary>启动监视（幂等）：先做基线尾读抬高水位线（锁内完成 —— 启动 / 停止不是热路径）。</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _tracker = new OptimizationEventNotificationTracker(
                OptimizationEventSessions.Group(_eventLog.ReadRecent(EventsViewModel.MaxEvents)));
            var watcher = new FileSystemWatcher(_eventsFileDirectory, _eventsFileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            watcher.Changed += OnEventsFileChanged;
            watcher.Created += OnEventsFileChanged;
            watcher.Error += OnWatcherError;
            _debounceTimer = new Timer(_ => ReadAndNotify(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _watcher = watcher;
            watcher.EnableRaisingEvents = true;
            _running = true;
        }

        _logger.LogInformation("新会话通知监视已启动：{Path}", _eventsFileName);
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }

            _running = false;
            // LIFECYCLE-03：先停事件投递再 Dispose —— 之后到达的 Changed / Created 不再触发处理器；
            // 已在投递途中的处理器会在 _gate 上等待，进锁后读到 _running=false 直接返回。
            if (_watcher is not null)
            {
                _watcher.EnableRaisingEvents = false;
            }

            _debounceTimer?.Dispose();
            _debounceTimer = null;
            _watcher?.Dispose();
            _watcher = null;
            _tracker = null;
        }

        _logger.LogInformation("新会话通知监视已停止");
    }

    public void Dispose() => Stop();

    /// <summary>
    /// 文件变更 → 重置 one-shot 防抖定时器（连续变更合并为一次尾读）。
    /// LIFECYCLE-03：读取与 <see cref="Timer.Change"/> 全程取 <see cref="_gate"/> —— 与 <see cref="Stop"/>
    /// 的"停投递 → 释放定时器"序列同锁互斥，消除"处理器捕获到 Dispose 前引用、随后 Change 抛
    /// <see cref="ObjectDisposedException"/> 且无人接住 → 整进程崩溃"的 TOCTOU；internal 供并发判别用例
    /// 手动触发（不依赖真实文件系统竞态）。
    /// </summary>
    internal void OnEventsFileChanged(object sender, FileSystemEventArgs args)
    {
        lock (_gate)
        {
            if (!_running)
            {
                return;
            }

            try
            {
                _debounceTimer?.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
            catch (ObjectDisposedException ex)
            {
                // 防御（理论不可达 —— Change 与 Dispose 同锁互斥）：本轮变更忽略并留痕，
                // 合并进下一次文件事件的防抖窗口（ERR-04：每个 catch 必须留痕）。
                _logger.LogDebug(ex, "防抖定时器已被释放，本轮文件变更忽略");
            }
        }
    }

    /// <summary>监视器自身出错：停止监视并留痕（通知静默停用；偏好不变，下次启动重新尝试）。</summary>
    private void OnWatcherError(object sender, ErrorEventArgs args)
    {
        _logger.LogWarning(args.GetException(), "新会话通知监视器出错，停止监视（通知静默停用）");
        Stop();
    }

    private void ReadAndNotify()
    {
        OptimizationEventNotificationTracker? tracker;
        lock (_gate)
        {
            tracker = _running ? _tracker : null;
        }

        if (tracker is null)
        {
            return;
        }

        try
        {
            var events = _eventLog.ReadRecent(EventsViewModel.MaxEvents);
            var newSessions = tracker.DetectNew(OptimizationEventSessions.Group(events));
            if (newSessions.Count > 0)
            {
                NewSessionsDetected?.Invoke(this, newSessions);
            }
        }
        catch (Exception ex)
        {
            // 读取失败本轮无通知并留痕（ERR-01 同口径：读不到 ≠ 没有事件，不重试风暴）。
            _logger.LogWarning(ex, "新会话通知尾读失败，本轮跳过");
        }
    }
}
