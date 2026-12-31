using System.Diagnostics;
using System.Runtime.InteropServices;

using GameOptimizer.App.ViewModels;

using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Logging;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using GameOptimizer.Windows.SystemInterop;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace GameOptimizer.App;

/// <summary>
/// 依赖注入组合根（计划 §3 P2：注册表/WMI 操作不进入 ViewModel 或 XAML 事件处理器，
/// 一切系统访问经由 Core 用例与 Windows 适配器）。
/// </summary>
public partial class App : Application
{
    private MainWindow? _mainWindow;

    /// <summary>
    /// 单实例互斥量的持有者（LIFECYCLE-01）。必须保持引用到进程退出：句柄一旦被回收，
    /// 第二个实例就会认为自己才是唯一实例（托管对象被 GC 时同样会释放句柄）。
    /// </summary>
    private SingleInstanceGuard? _singleInstance;

    /// <summary>单实例互斥量不可用时的原因（无单实例保证，须在日志里留痕）。</summary>
    private string? _singleInstanceFailure;

    /// <summary>DI 容器是否已随窗口关闭释放（RES-01）：释放后的迟到异常处理不再触碰已释放容器。</summary>
    private volatile bool _servicesDisposed;

    /// <summary>UI 未处理异常的分类策略（ERR-03）：纯逻辑，可在 App.Tests 中直接锁定。</summary>
    private readonly UnhandledExceptionPolicy _exceptionPolicy = new();

    /// <summary>
    /// 异常恢复对话框是否已打开（ERR-03）：MessageBox 是系统模态并会泵消息，
    /// 弹窗期间到达的重复异常只记录、不叠加对话框。
    /// </summary>
    private int _exceptionDialogActive;

    public IServiceProvider Services { get; private set; } = default!;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // 单实例必须是第一件事（LIFECYCLE-01）：此后的一切都会经由同一份 games.json 与同一批
        // WMI 订阅写机器级状态，第二个实例没有可以安全降级的形态。
        if (!TryBecomeSingleInstance())
        {
            return;
        }

        Services = BuildServices();

        // 旧配置导入在窗口出现前同步完成（MAINT-11 定案：维持同步 —— 页面读到的列表必须已是导入结果，
        // 否则用户抢先编辑会把旧列表覆盖掉）。只读旧文件 + 一次原子写入；games.json.lock 未被争用时
        // 毫秒级，被其他进程占用时至多等一个 5 秒有界写锁窗口（SET-03 上界，无 UI 反馈）——
        // 以下用 stopwatch 留观察面，锁争用导致的启动延迟在 gui.log 可见。
        var logger = Services.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        if (_singleInstanceFailure is not null)
        {
            logger?.LogWarning("单实例保护未生效，本次运行可能与另一实例并发写系统状态：{Reason}",
                _singleInstanceFailure);
        }

        var importStopwatch = System.Diagnostics.Stopwatch.StartNew();
        Services.GetRequiredService<StartupMaintenanceService>().ImportLegacyUserSettings(logger);
        importStopwatch.Stop();
        logger?.LogInformation("旧版用户配置导入用时 {ElapsedMs} ms（含 games.json 写锁等待）",
            importStopwatch.ElapsedMilliseconds);

        _mainWindow = Services.GetRequiredService<MainWindow>();
        _mainWindow.Activate();

        // FEAT-10：启动时一次更新检查（偏好默认关）。只读 GET，失败已折算为"无法检查"；
        // 不登记 UiBusyTracker（网络检查不得阻塞关窗），调用方也不等待结果。
        _ = Services.GetRequiredService<AboutViewModel>().RunStartupCheckIfEnabledAsync();

        // FEAT-25：新会话通知（偏好默认关）—— 开启时后台启动监视（NET-01 先例：不登记在途、
        // 不延迟关窗；失败只留痕，通知静默停用，不影响其他功能）。
        StartEventNotificationWatcherIfEnabled(Services, logger);

        // 窗口关闭即进程退出（RES-01）：释放 DI 容器（连带其中已解析的 IDisposable 单例如
        // ILoggerFactory / HttpClient 型适配器）。窗口关闭由 UiBusyTracker 门控：启动维护、页面操作与
        // 显式更新下载安装均在途登记（关窗时先请求取消在途更新下载），Closed 触发时在途操作已归零。
        _mainWindow.Closed += (_, _) => DisposeServices();

        // WMI 迁移与订阅核对涉及系统查询，放后台执行，不阻塞窗口显示；但必须先登记在途，
        // 让"启动后立刻关窗"延迟到维护结束而不是把 WMI 替换截断在中间（LIFECYCLE-01）。
        RunStartupMaintenanceInBackground();
    }

    /// <summary>
    /// 释放 DI 容器（RES-01）：ServiceProvider 会释放其中已解析的 IDisposable 单例（包括
    /// ILoggerFactory 以及持有 HttpClient 的更新检查 / 显式更新适配器等）。此后异常处理器不再
    /// 访问容器（<see cref="_servicesDisposed"/> 门控）。
    /// </summary>
    private void DisposeServices()
    {
        _servicesDisposed = true;
        (Services as IDisposable)?.Dispose();
    }

    /// <summary>
    /// FEAT-25：按偏好后台启动新会话通知监视（默认关 = 零监视，FEAT-25 验收面）。
    /// NET-01 先例：后台通知不登记 UiBusyTracker、不延迟关窗；启动失败只留痕。
    /// </summary>
    private static void StartEventNotificationWatcherIfEnabled(IServiceProvider services, ILogger? logger)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var preferences = services.GetRequiredService<Core.Events.IEventNotificationPreferences>();
                if (!preferences.GetEnabled())
                {
                    return;
                }

                services.GetRequiredService<EventNotifications.IEventNotificationWatcher>().Start();
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "新会话通知监视启动失败（通知静默停用，不影响其他功能）");
            }
        });
    }

    /// <summary>
    /// 取得（或确认拿不到）单实例权。<see cref="SingleInstanceStatus.AlreadyRunning"/> 时提示并退出：
    /// 两个实例会各自保存同一份 <c>games.json</c>、各跑一次启动维护并并发替换同一批 WMI 订阅。
    /// 互斥量不可用（权限 / 内核对象异常）时不阻断用户 —— 但要留痕，不能假装有保护。
    /// </summary>
    private bool TryBecomeSingleInstance()
    {
        _singleInstance = SingleInstanceGuard.TryAcquire(
            KnownIdentifiers.AppSingleInstanceMutexName, TimeSpan.FromSeconds(3));

        switch (_singleInstance.Status)
        {
            case SingleInstanceStatus.Primary:
                return true;

            case SingleInstanceStatus.AlreadyRunning:
                MessageBoxW(
                    IntPtr.Zero,
                    "GameOptimizer 已在运行。请在已打开的窗口中操作（同一台机器只允许一个实例，"
                    + "以免两次启动同时改写系统状态）。",
                    "GameOptimizer",
                    MbIconInformation | MbSystemModal);
                // 没有窗口的 WinUI 进程不能靠 return 退出：显式结束，避免留下一个无界面的空进程。
                Environment.Exit(0);
                return false;

            default:
                _singleInstanceFailure = _singleInstance.Reason;
                return true;
        }
    }

    /// <summary>
    /// 启动维护（LIFECYCLE-01）：旧配置导入之后的 WMI 迁移与订阅核对按 MIG-01 的冻结顺序
    /// "迁移 → 核对"在后台执行，并**先**登记为在途工作 —— 窗口关闭会被
    /// <see cref="UiBusyTracker"/> 延迟到维护结束。两步都是幂等空操作直到发现旧数据 / 差异；
    /// 失败只记录、不修改系统。结果写入 gui.log。
    /// </summary>
    private void RunStartupMaintenanceInBackground()
    {
        // 捕获到局部量供后台任务使用
        // （避免对 Services 混用 ?. 与直接访问触发可空流分析警告）。
        var services = Services;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        var tracker = services.GetRequiredService<UiBusyTracker>();
        var startupMaintenance = services.GetRequiredService<StartupMaintenanceService>();

        _ = TrackedBackgroundWork.Run(
            tracker,
            "启动维护（旧 WMI 订阅迁移 + 按当前配置核对 + IFEO 漂移自愈）",
            () =>
            {
                startupMaintenance.MigrateLegacyWmiSubscriptions(logger);
                startupMaintenance.RefreshSubscriptionsFromCurrentSettings(logger);
                // FEAT-32：机器级 opt-in（默认关 = 零查询零写入）；核对收敛后再自愈，
                // 让自愈按"最终配置"归类（顺序与文档的 导入 → 迁移 → 核对 → 自愈 一致）。
                startupMaintenance.RepairIfeoDrift(logger);
            },
            logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    }


    /// <summary>
    /// 组合根（MAINT-15 起为分域注册的编排点）：数据目录供应（ACL-01）先于容器运行；
    /// 注册本体按层拆分在 <see cref="AppComposition"/>（AddWindows / AddCore / AddAppServices /
    /// AddViewModels / AddPages），日志工厂与本机文件日志仍在此建立。
    /// </summary>
    private IServiceProvider BuildServices()
    {
        var locations = new ProgramDataLocations();
        // 数据目录供应（ACL-01）：首次运行创建时即带加固 ACL；已存在时校验并在漂移时按基线修复
        // （安装器 icacls 失败的机器由此收敛），日志在 loggerFactory 建立后补写。
        var provisioning = new DataDirectoryProvisioner().EnsureDataDirectory(locations);
        var settingsStore = new JsonGameSettingsStore(locations.GamesJsonPath);

        var services = new ServiceCollection();
        services.AddWindows(locations, settingsStore);
        services.AddCore(locations, settingsStore);
        services.AddAppServices(settingsStore);
        services.AddViewModels();
        services.AddPages();

        var loggerFactory = LoggerFactory.Create(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Information);
            builder.AddFileLogger(new FileLoggerOptions { FilePath = locations.GuiLogPath });
        });
        services.AddSingleton<ILoggerFactory>(loggerFactory);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));

        var logger = loggerFactory.CreateLogger("GameOptimizer.App");
        // ACL-01：供应器每次启动都校验并修复数据目录 ACL（含关键配置文件），修复动作与失败在此留痕。
        DataDirectoryProvisioner.LogResult(logger, provisioning, locations);
        logger.LogInformation("GameOptimizer App 启动，版本 {Version}", Core.ProductVersion.ResolveFor(typeof(App).Assembly));

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// UI 线程未处理异常的最后一道兜底（ERR-03）。处置由 <see cref="UnhandledExceptionPolicy"/> 分类：
    /// 启动期（主窗口尚未创建）沿用既有可见报错 + 退出码 1；已知可恢复异常只记 Warning 并继续；
    /// 未知异常给出可见错误对话框，由用户选择“退出并重启”或“重新加载当前页继续”；
    /// 同一签名的未知异常在重复窗口内达到上限后只提示退出，避免异常循环。
    /// 处理器自身不得抛出：恢复流程另有独立兜底。
    /// </summary>
    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        var logger = _servicesDisposed
            ? null
            : Services?.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");

        UiExceptionDecision decision;
        try
        {
            decision = _exceptionPolicy.Classify(args.Exception, _mainWindow is not null);
        }
        catch (Exception policyFailure)
        {
            // 分类本身失败时不假设状态安全：按“未知”处理，至少给用户一条可见出口。
            logger?.LogCritical(policyFailure, "UI 异常分类失败，按未知异常处理：{Message}", args.Message);
            decision = new UiExceptionDecision(UiExceptionDisposition.Unknown, "unclassified", 1);
        }

        switch (decision.Disposition)
        {
            case UiExceptionDisposition.StartupFatal:
                // 主窗口尚未创建 = 启动期异常：只标记 Handled 会留下一个无窗口、静默退出的进程
                // （用户视角“双击无反应”，1.0.0 的 MainWindow XamlParseException 即如此）。
                logger?.LogCritical(args.Exception, "UI 未处理异常（启动期致命）：{Message}", args.Message);
                args.Handled = UnhandledExceptionPolicy.ShouldMarkHandled(decision.Disposition, recoveryContinued: false);
                ShowStartupFailure(args);
                break;

            case UiExceptionDisposition.Recoverable:
                args.Handled = UnhandledExceptionPolicy.ShouldMarkHandled(decision.Disposition, recoveryContinued: false);
                logger?.LogWarning(args.Exception, "UI 已知可恢复异常（继续运行）：{Message}", args.Message);
                break;

            default:
                logger?.LogCritical(args.Exception,
                    "UI 未处理异常（{Disposition}，同签名第 {RepeatCount} 次）：{Message}",
                    decision.Disposition, decision.RepeatCount, args.Message);
                var continueRunning = HandleUnknownUiException(decision, args.Exception, logger);
                args.Handled = UnhandledExceptionPolicy.ShouldMarkHandled(decision.Disposition, continueRunning);
                break;
        }
    }

    /// <summary>
    /// 启动期致命错误的可见报错（与 ERR-03 前逐字一致）：此时 ContentDialog 不可用（没有窗口），
    /// 用 Win32 MessageBox 给出可见报错后退出 1，绝不静默退出。
    /// </summary>
    private string? GetLogPathOrNullSafe()
    {
        try
        {
            return _servicesDisposed ? null : Services?.GetService<IGameDataLocations>()?.GuiLogPath;
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    private void ShowStartupFailure(Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        var logPath = GetLogPathOrNullSafe();
        var message = "GameOptimizer 启动失败：" + args.Message
            + (string.IsNullOrEmpty(logPath) ? string.Empty : $"{Environment.NewLine}{Environment.NewLine}详细信息见日志：{logPath}");
        MessageBoxW(IntPtr.Zero, message, "GameOptimizer", MbIconError | MbSystemModal);
        Environment.Exit(1);
    }

    /// <summary>
    /// 未知 / 状态不确定异常的可见恢复入口（ERR-03）：用户选“是”则退出并重启，选“否”则重新加载
    /// 当前页面后继续；重复次数达到上限或页面重载失败时只提供退出。返回值表示“是否恢复后继续运行”，
    /// 供调用方设置 <c>args.Handled</c>；ExitRequired 先于对话框重入判断处理，不被模态框吞掉。
    /// </summary>
    private bool HandleUnknownUiException(UiExceptionDecision decision, Exception exception, ILogger? logger)
    {
        var logPath = GetLogPathOrNullSafe();
        var detail = exception.Message
            + (string.IsNullOrEmpty(logPath)
                ? string.Empty
                : $"{Environment.NewLine}{Environment.NewLine}详细信息见日志：{logPath}");

        // ExitRequired 必须在对话框重入早退之前处理：模态 MessageBox 泵消息期间到达的第 3 次
        // 同签名异常不能被当成重复弹窗忽略，否则进程会在已损坏的界面状态里无限循环。
        if (decision.Disposition == UiExceptionDisposition.ExitRequired)
        {
            MessageBoxW(IntPtr.Zero,
                $"同一界面错误在短时间内已出现 {decision.RepeatCount} 次，继续运行可能反复失败。"
                + Environment.NewLine + Environment.NewLine + detail
                + Environment.NewLine + Environment.NewLine + "点击“确定”退出程序，请重新启动。",
                "GameOptimizer", MbIconError | MbSystemModal);
            Environment.Exit(1);
            return false;
        }

        if (Interlocked.Exchange(ref _exceptionDialogActive, 1) == 1)
        {
            // 模态框重入的其余未知异常：只记录并标 Handled，保持当前恢复对话框流程继续。
            logger?.LogWarning("异常恢复对话框已打开，本次异常只记录不重复弹窗：{Message}", exception.Message);
            return true;
        }

        try
        {
            var choice = MessageBoxW(IntPtr.Zero,
                "GameOptimizer 界面遇到未预期错误，当前页面状态可能已不一致。"
                + Environment.NewLine + Environment.NewLine + detail
                + Environment.NewLine + Environment.NewLine
                + "选择“是”：退出并重启程序。"
                + Environment.NewLine
                + "选择“否”：重新加载当前页面后继续使用。",
                "GameOptimizer", MbIconError | MbSystemModal | MbYesNo);

            if (choice == MessageBoxResultYes)
            {
                // 新实例靠既有的 3 秒单实例等待接管互斥量：本进程随后立即退出，不会留下第二个常驻实例。
                if (!TryRestartApplication(logger))
                {
                    MessageBoxW(IntPtr.Zero,
                        "无法自动重启 GameOptimizer，请手动重新打开程序。",
                        "GameOptimizer", MbIconError | MbSystemModal);
                }

                Environment.Exit(1);
                return false;
            }

            if (_mainWindow?.TryReloadCurrentPage() == true)
            {
                logger?.LogInformation("已按用户选择重新加载当前页面，界面继续运行");
                return true;
            }

            MessageBoxW(IntPtr.Zero,
                "重新加载当前页面失败，请重新启动 GameOptimizer。",
                "GameOptimizer", MbIconError | MbSystemModal);
            Environment.Exit(1);
            return false;
        }
        catch (Exception recoveryFailure)
        {
            // 恢复流程本身失败时不再假装可继续：记录后结束进程。
            logger?.LogCritical(recoveryFailure, "异常恢复流程本身失败，退出程序");
            Environment.Exit(1);
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _exceptionDialogActive, 0);
        }
    }

    /// <summary>
    /// “退出并重启”的具体动作：以当前可执行文件启动一个新实例（同权限、无命令行参数）。
    /// 启动失败只返回 false，由调用方给出可见提示；不在此处吞掉失败。
    /// </summary>
    private static bool TryRestartApplication(ILogger? logger)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            logger?.LogError("无法自动重启：当前进程的可执行文件路径不可用");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true });
            logger?.LogInformation("已请求重新启动：{Executable}", executable);
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "自动重启失败：{Executable}", executable);
            return false;
        }
    }

    private const uint MbIconError = 0x10;       // MB_ICONERROR
    private const uint MbIconInformation = 0x40; // MB_ICONINFORMATION（"已在运行"提示）
    private const uint MbSystemModal = 0x1000;   // MB_SYSTEMMODAL：置顶显示，避免被其他窗口遮挡而再次"看不到报错"
    private const uint MbYesNo = 0x04;           // MB_YESNO（ERR-03 未知异常：是 = 退出并重启，否 = 重新加载当前页）
    private const int MessageBoxResultYes = 6;   // IDYES

    /// <summary>
    /// 启动期致命错误的可见报错（无窗口时 ContentDialog 不可用）。源生成 UTF-16 封送 + 只从 System32
    /// 解析依赖（SEC-04：进程以 requireAdministrator 运行，默认 DLL 搜索顺序构成劫持面）。
    /// </summary>
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs args)
    {
        var logger = _servicesDisposed
            ? null
            : Services?.GetService<ILoggerFactory>()?.CreateLogger("GameOptimizer.App");
        logger?.LogCritical(args.Exception, "未观察的任务异常");
        args.SetObserved();
    }
}
