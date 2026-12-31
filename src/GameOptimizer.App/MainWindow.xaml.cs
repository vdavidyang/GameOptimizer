using GameOptimizer.App.EventNotifications;
using GameOptimizer.Core.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 主窗口：导航壳（P5）。页面实例由组合根注入；窗口关闭前检查在途操作，
/// 存在时延迟关闭（计划 §3 P5"窗口关闭行为不打断系统状态写入到一半"）。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly ILogger<MainWindow> _logger;
    private readonly UiBusyTracker _tracker;
    private readonly IServiceProvider _serviceProvider;
    private readonly AboutPage _aboutPage;
    private readonly Dictionary<string, Page> _pages;

    /// <summary>
    /// 已登记"待关闭"。volatile：启动维护在后台线程结束时释放最后一个在途计数并触发
    /// <see cref="UiBusyTracker.Changed"/>，本字段会被 UI 线程之外读到（LIFECYCLE-01）。
    /// </summary>
    private volatile bool _pendingClose;

    public MainWindow(
        StatusPage statusPage,
        AutoOptimizePage autoOptimizePage,
        EventsPage eventsPage,
        GamePriorityPage gamePriorityPage,
        ToolsChecksPage toolsChecksPage,
        ToolsReportsPage toolsReportsPage,
        ToolsRecoveryPage toolsRecoveryPage,
        ToolsCleanupPage toolsCleanupPage,
        LogPage logPage,
        AboutPage aboutPage,
        UiBusyTracker tracker,
        EventNotificationWatcher eventNotificationWatcher,
        ILogger<MainWindow> logger,
        IServiceProvider serviceProvider)
    {
        InitializeComponent();
        _tracker = tracker;
        _logger = logger;
        _serviceProvider = serviceProvider;
        _aboutPage = aboutPage;
        _pages = new Dictionary<string, Page>(StringComparer.Ordinal)
        {
            ["status"] = statusPage,
            ["auto"] = autoOptimizePage,
            ["events"] = eventsPage,
            ["priority"] = gamePriorityPage,
            ["tools"] = toolsChecksPage,
            ["tools-checks"] = toolsChecksPage,
            ["tools-reports"] = toolsReportsPage,
            ["tools-recovery"] = toolsRecoveryPage,
            ["tools-cleanup"] = toolsCleanupPage,
            ["logs"] = logPage,
            ["about"] = aboutPage,
        };

        Title = "GameOptimizer";
        AppWindow.ResizeClient(new global::Windows.Graphics.SizeInt32(1240, 820));

        // 方案 A 拆分工具页面后，工具内容不再需要页内分类栏。重新评估后的最小客户区为 720×600，
        // 其他页面在该尺寸下通过滚动区和自适应列承载内容。
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 720;
            presenter.PreferredMinimumHeight = 600;
        }

        ApplyWindowIcon(logger);

        // FEAT-24：健康提醒卡"转到健康中心" → 选中工具页的检查页面。
        statusPage.HealthCenterNavigationRequested += (_, _) =>
        {
            var toolsGroup = Nav.MenuItems.OfType<NavigationViewItem>()
                .FirstOrDefault(item => AutomationProperties.GetAutomationId(item) == "NavTools");
            if (toolsGroup is not null)
            {
                toolsGroup.IsExpanded = true;
            }
            var checksItem = toolsGroup?.MenuItems.OfType<NavigationViewItem>()
                .FirstOrDefault(item => item.Tag as string == "tools-checks");
            if (checksItem is not null)
            {
                Nav.SelectedItem = checksItem;
            }
        };

        // FEAT-25：新会话通知（opt-in）—— 检测回调在监视器的防抖定时器线程触发，
        // 文案在后台拼好，UI 更新经队列调度；监视器不注册 UiBusyTracker（NET-01 先例：
        // 后台通知不得延迟关窗），因此"通知在途"从不阻塞窗口关闭。
        eventNotificationWatcher.NewSessionsDetected += OnNewSessionsDetected;

        Nav.SelectedItem = Nav.MenuItems[0];
        ContentFrame.Content = statusPage;

        AppWindow.Closing += OnAppWindowClosing;
        _tracker.Changed += OnTrackerChanged;
    }

    /// <summary>
    /// 窗口图标按绝对路径加载（资产随应用目录发布）。图标缺失或格式异常只记录，
    /// 不影响窗口显示 —— 与 P2 报告的图标加载纪律一致（不用 pack URI）。
    /// </summary>
    private void ApplyWindowIcon(ILogger logger)
    {
        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "AppIcon.ico");
            if (File.Exists(iconPath))
            {
                AppWindow.SetIcon(iconPath);
            }
            else
            {
                logger.LogWarning("窗口图标不存在，使用默认图标：{IconPath}", iconPath);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "加载窗口图标失败，使用默认图标");
        }
    }

    private void OnNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item
            && item.Tag is string tag
            && _pages.TryGetValue(tag, out var page))
        {
            ContentFrame.Content = page;
        }
    }

    /// <summary>FEAT-25：新会话检测回调 —— 正文在后台拼好，UI 更新经队列调度到 UI 线程。</summary>
    private void OnNewSessionsDetected(object? sender, IReadOnlyList<OptimizationEventSession> sessions)
    {
        var message = OptimizationEventNotification.DescribeSessions(sessions);
        DispatcherQueue.TryEnqueue(() =>
        {
            EventsNotificationBar.Message = message;
            EventsNotificationBar.IsOpen = true;
        });
    }

    private void OnEventsNotificationClosed(InfoBar sender, object args) => sender.IsOpen = false;

    private void OnEventsNotificationGoToEvents(object sender, RoutedEventArgs e)
    {
        var eventsItem = Nav.MenuItems.OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag as string == "events");
        if (eventsItem is not null)
        {
            Nav.SelectedItem = eventsItem;
        }

        EventsNotificationBar.IsOpen = false;
    }

    /// <summary>
    /// 重新加载当前页面（ERR-03）：未知 UI 异常后用户选择“重新加载当前页”时的恢复动作。
    /// ViewModel 与 Core 用例仍是组合根单例，但页面控件树必须经 DI 新建一个 <see cref="Page"/>
    /// 实例（原页面是单例，摘下再挂回同一实例不会重建 XAML 控件与首刷守卫）；同时替换导航映射中
    /// 所有指向旧实例的标签（含工具分组别名），重建失败返回 false 由调用方给出可见提示并退出。
    /// </summary>
    internal bool TryReloadCurrentPage()
    {
        if (ContentFrame.Content is not Page current)
        {
            _logger.LogWarning("重新加载当前页面失败：当前没有已加载的页面");
            return false;
        }

        try
        {
            var fresh = (Page)ActivatorUtilities.CreateInstance(_serviceProvider, current.GetType());
            foreach (var key in PageReloadPlan.FindKeysToReplace(_pages, current))
            {
                _pages[key] = fresh;
            }

            ContentFrame.Content = fresh;
            _logger.LogInformation("已重新加载当前页面：{Page}", current.GetType().Name);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "重新加载当前页面失败：{Page}", current.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// 存在在途操作时取消本次关闭并登记"待关闭"，操作全部完成后再自动关闭。
    /// 覆盖范围包括启动维护（旧 WMI 迁移 + 订阅核对，LIFECYCLE-01）：它在窗口出现前就登记在途，
    /// 因此"双击启动后立刻关窗"会延迟到维护结束，而不是把 WMI 替换截断在中间。
    /// </summary>
    private void OnAppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        // 关窗先请求取消在途的显式更新下载；其登记在 UiBusyTracker，会取消收敛后再真正关闭，
        // 不会在容器释放 HttpClient 后留下孤儿下载任务。
        _aboutPage.ViewModel.CancelInstallOnWindowClosing();

        if (!_tracker.IsBusy)
        {
            return;
        }

        args.Cancel = true;
        if (_pendingClose)
        {
            return;
        }

        _pendingClose = true;
        DeferredCloseBar.IsOpen = true;
        _logger.LogInformation("窗口关闭延迟：存在进行中的操作，待其完成后自动关闭");
    }

    private void OnTrackerChanged()
    {
        if (!_pendingClose || _tracker.IsBusy)
        {
            return;
        }

        // Changed 在释放最后一个在途计数的线程上同步触发：启动维护经 TrackedBackgroundWork
        // 在线程池线程里释放 scope（与 _pendingClose 的字段文档同口径），ViewModel 操作则在
        // UI 线程触发 —— 本回调不保证在 UI 线程上。统一经队列投递：关闭必须在 UI 线程执行，
        // 同时避免在事件回调栈里直接 Close。
        DispatcherQueue.TryEnqueue(() =>
        {
            _logger.LogInformation("在途操作已全部完成，执行延迟的窗口关闭");
            Close();
        });
    }
}
