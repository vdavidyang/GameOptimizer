using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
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
    private readonly Dictionary<string, Page> _pages;
    private bool _pendingClose;

    public MainWindow(
        StatusPage statusPage,
        AutoOptimizePage autoOptimizePage,
        EventsPage eventsPage,
        GamePriorityPage gamePriorityPage,
        ToolsPage toolsPage,
        LogPage logPage,
        AboutPage aboutPage,
        UiBusyTracker tracker,
        ILogger<MainWindow> logger)
    {
        InitializeComponent();
        _tracker = tracker;
        _logger = logger;
        _pages = new Dictionary<string, Page>(StringComparer.Ordinal)
        {
            ["status"] = statusPage,
            ["auto"] = autoOptimizePage,
            ["events"] = eventsPage,
            ["priority"] = gamePriorityPage,
            ["tools"] = toolsPage,
            ["logs"] = logPage,
            ["about"] = aboutPage,
        };

        Title = "GameOptimizer";
        AppWindow.ResizeClient(new global::Windows.Graphics.SizeInt32(1040, 720));
        ApplyWindowIcon(logger);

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

    /// <summary>存在在途操作时取消本次关闭并登记"待关闭"，操作全部完成后再自动关闭。</summary>
    private void OnAppWindowClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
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

        // Changed 事件在 UI 线程触发；仍经队列投递，避免在事件回调里关闭窗口。
        DispatcherQueue.TryEnqueue(() =>
        {
            _logger.LogInformation("在途操作已全部完成，执行延迟的窗口关闭");
            Close();
        });
    }
}
