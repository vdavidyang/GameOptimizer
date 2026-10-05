using GameOptimizer.App.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace GameOptimizer.App;

/// <summary>
/// 主窗口：只读状态页。系统访问全部经由 StatusViewModel → Core 用例 → Windows 适配器，
/// 代码后置与 XAML 不直接触碰注册表/WMI（计划 §3 P2 约束）。
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly ILogger<MainWindow> _logger;

    public StatusViewModel ViewModel { get; }

    public MainWindow(StatusViewModel viewModel, ILogger<MainWindow> logger)
    {
        InitializeComponent();
        ViewModel = viewModel;
        _logger = logger;

        Title = "GameOptimizer";
        AppWindow.ResizeClient(new global::Windows.Graphics.SizeInt32(960, 700));

        // 内容就绪后做首次状态刷新（窗口无 Loaded 事件，挂内容控件）。
        ((FrameworkElement)Content).Loaded += (_, _) =>
        {
            _logger.LogInformation("状态页加载完成，触发首次状态刷新");
            ViewModel.RefreshCommand.Execute(null);
        };
    }
}
