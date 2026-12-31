namespace GameOptimizer.App;

/// <summary>
/// UI 未处理异常的处置分类（ERR-03）。分类结果决定 <see cref="App"/> 的全局处理器做什么：
/// 启动期致命错误沿用既有可见报错 + 退出码 1；已知可恢复异常继续运行；未知异常必须给用户
/// 可见的选择（退出并重启 / 重新加载当前页）；同一异常反复出现则只提示退出。
/// </summary>
internal enum UiExceptionDisposition
{
    /// <summary>主窗口尚未创建：没有 ContentDialog 宿主，沿用既有 MessageBox + 退出码 1。</summary>
    StartupFatal,

    /// <summary>已确认状态安全的异常（目前只有用户取消）：记日志后继续运行。</summary>
    Recoverable,

    /// <summary>未知 / 状态不确定异常：给出可见错误对话框，由用户决定重启或重新加载当前页。</summary>
    Unknown,

    /// <summary>同一未知异常在重复窗口内达到上限：不再提供“继续”入口，只提示退出。</summary>
    ExitRequired,
}

/// <summary>
/// 一次分类结果。<see cref="Signature"/> 是异常类型 + 消息 + 抛出成员的稳定标识，
/// <see cref="RepeatCount"/> 是该签名在重复窗口内的出现次数（启动期与可恢复异常恒为 1）。
/// </summary>
internal readonly record struct UiExceptionDecision(
    UiExceptionDisposition Disposition,
    string Signature,
    int RepeatCount);

/// <summary>
/// UI 未处理异常的纯分类策略（ERR-03）：不依赖 WinUI，因此可由 App.Tests 直接锁定
/// “启动期 / 已知可恢复 / 未知”三条分支与重复检测。
/// </summary>
/// <remarks>
/// 判定顺序是固定的：
/// <list type="number">
/// <item>主窗口尚未创建 → 无论异常类型都是 <see cref="UiExceptionDisposition.StartupFatal"/>：
/// 启动期没有可用的对话框宿主，也不能假设页面状态可以继续使用。</item>
/// <item>已知可恢复异常 → <see cref="UiExceptionDisposition.Recoverable"/>，且不进入重复计数
/// （用户取消不是故障循环）。</item>
/// <item>其余一律按未知处理：同一签名在重复窗口内出现达到阈值后升级为
/// <see cref="UiExceptionDisposition.ExitRequired"/>，避免界面在反复抛错的状态里无限循环。</item>
/// </list>
/// 已知可恢复集合刻意保持极窄（只有确认非超时的用户取消）：页面与
/// ViewModel 已经用自己的 try/catch 折算预期失败，全局处理器是最后一道兜底，不把未知异常
/// 当成可恢复。新增类型必须先确认它不会留下不一致的页面状态。
/// 本类按 UI 线程单线程使用，不做跨线程同步。
/// </remarks>
internal sealed class UnhandledExceptionPolicy
{
    /// <summary>同一未知异常签名达到该次数后只提供“退出”（默认 3 次）。</summary>
    public const int DefaultRepeatThreshold = 3;

    /// <summary>重复检测的滑动窗口（默认 1 分钟）：窗口外的旧出现不计入。</summary>
    public static readonly TimeSpan DefaultRepeatWindow = TimeSpan.FromMinutes(1);

    private readonly Func<DateTimeOffset> _clock;
    private readonly int _repeatThreshold;
    private readonly TimeSpan _repeatWindow;

    /// <summary>签名 → 窗口内出现时刻。只随“不同签名”增长，数量受异常种类限制。</summary>
    private readonly Dictionary<string, List<DateTimeOffset>> _recent = new(StringComparer.Ordinal);

    /// <param name="clock">可注入的时钟（测试用）；默认取 UTC 当前时间。</param>
    public UnhandledExceptionPolicy(
        Func<DateTimeOffset>? clock = null,
        int repeatThreshold = DefaultRepeatThreshold,
        TimeSpan? repeatWindow = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(repeatThreshold, 1);

        var window = repeatWindow ?? DefaultRepeatWindow;
        ArgumentOutOfRangeException.ThrowIfLessThan(window, TimeSpan.Zero);

        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _repeatThreshold = repeatThreshold;
        _repeatWindow = window;
    }

    /// <summary>
    /// 对一次 UI 未处理异常给出处置。会为“未知”异常记录一次出现（重复检测），
    /// 启动期与可恢复异常不记录。
    /// </summary>
    public UiExceptionDecision Classify(Exception exception, bool mainWindowCreated)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var signature = BuildSignature(exception);

        // 启动期：既有致命路径逐字保留，不因异常类型而放宽为“继续运行”。
        if (!mainWindowCreated)
        {
            return new UiExceptionDecision(UiExceptionDisposition.StartupFatal, signature, 1);
        }

        if (IsKnownRecoverable(exception))
        {
            return new UiExceptionDecision(UiExceptionDisposition.Recoverable, signature, 1);
        }

        var repeatCount = RecordAndCount(signature);
        var disposition = repeatCount >= _repeatThreshold
            ? UiExceptionDisposition.ExitRequired
            : UiExceptionDisposition.Unknown;
        return new UiExceptionDecision(disposition, signature, repeatCount);
    }

    /// <summary>
    /// 已知可恢复异常的唯一判定点：用户主动取消（带已取消的令牌、或非 TaskCanceledException 的
    /// OperationCanceledException）。超时（HttpClient 超时的 InnerException 为 TimeoutException）或
    /// 未请求取消却抛出的 TaskCanceledException 不视为可恢复，仍走未知异常兜底。
    /// </summary>
    public static bool IsKnownRecoverable(Exception exception) => exception switch
    {
        AggregateException aggregate => aggregate.Flatten().InnerExceptions is { Count: > 0 } inner
            && inner.All(IsKnownRecoverable),
        OperationCanceledException { InnerException: TimeoutException } => false,
        OperationCanceledException oce => oce.GetType() == typeof(OperationCanceledException)
            || (oce.CancellationToken.CanBeCanceled && oce.CancellationToken.IsCancellationRequested),
        _ => false,
    };

    /// <summary>
    /// 是否把异常标为 Handled=true 让进程继续运行。只有可恢复异常、启动期（立即退出）、
    /// 对话框重入忽略，或用户选择重新加载且重载成功时才允许继续运行；退出路径不标 Handled。
    /// </summary>
    public static bool ShouldMarkHandled(UiExceptionDisposition disposition, bool recoveryContinued) =>
        disposition is UiExceptionDisposition.Recoverable or UiExceptionDisposition.StartupFatal
        || (disposition == UiExceptionDisposition.Unknown && recoveryContinued);

    /// <summary>
    /// 异常签名：取最内层异常（<see cref="Exception.GetBaseException"/>）的类型、消息与抛出成员。
    /// 包装异常（例如 <see cref="AggregateException"/>）因此与其内层异常共享同一签名，
    /// 同一故障不会因为包装层次不同而被漏计。
    /// </summary>
    public static string BuildSignature(Exception exception)
    {
        var root = exception.GetBaseException();
        var member = root.TargetSite?.Name ?? "unknown";
        return $"{root.GetType().FullName}|{root.Message}|{member}";
    }

    /// <summary>记录一次出现并返回窗口内的计数（旧于窗口的记录先被丢弃）。</summary>
    private int RecordAndCount(string signature)
    {
        var now = _clock();

        if (!_recent.TryGetValue(signature, out var occurrences))
        {
            occurrences = [];
            _recent[signature] = occurrences;
        }

        occurrences.RemoveAll(seen => now - seen > _repeatWindow);
        occurrences.Add(now);
        return occurrences.Count;
    }
}
