using GameOptimizer.App.ViewModels;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 状态总览页：系统访问全部经由 StatusViewModel → Core 用例 → Windows 适配器。
/// XAML 代码后置类位于根命名空间 GameOptimizer.App（WinAppSDK 2.5.1 XAML 编译器限制，见 P2 报告）。
/// </summary>
public sealed partial class StatusPage : AppPageBase
{
    private readonly ILogger<StatusPage> _logger;
    private bool _autoRefreshed;

    public StatusViewModel ViewModel { get; }

    /// <summary>FEAT-24：健康提醒卡"转到健康中心"的导航请求（宿主窗口订阅后切换到工具页）。</summary>
    public event EventHandler? HealthCenterNavigationRequested;

    public StatusPage(StatusViewModel viewModel, ILogger<StatusPage> logger)
    {
        InitializeComponent();
        ViewModel = viewModel;
        _logger = logger;

        // 窗口无 Loaded 事件，挂内容控件：首次加载时触发一次状态刷新（切回本页不重复刷）。
        ((FrameworkElement)Content).Loaded += (_, _) =>
        {
            if (_autoRefreshed)
            {
                return;
            }

            _autoRefreshed = true;
            _logger.LogInformation("状态页首次加载，触发状态刷新");
            ViewModel.RefreshCommand.Execute(null);
        };
    }

    /// <summary>FEAT-15：亲和性策略下拉的用户选择转发（程序化回填在 ViewModel 内有守卫，不触发写回）。</summary>
    private void OnAffinityPolicySelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ViewModel.ApplyAffinityPolicySelection(AffinityPolicySelector.SelectedIndex);

    /// <summary>FEAT-21：Foreign 订阅"只报告"开关的用户操作转发（程序化回填在 ViewModel 内有守卫，不触发写回）。</summary>
    private void OnForeignPolicyToggleChanged(object sender, RoutedEventArgs e) =>
        ViewModel.ApplyForeignPolicyToggle(ForeignPolicyToggle.IsChecked == true);

    /// <summary>FEAT-37：心跳检查开关的用户操作转发（程序化回填在 ViewModel 内有守卫，不触发写回）。</summary>
    private void OnHeartbeatToggleChanged(object sender, RoutedEventArgs e) =>
        ViewModel.ApplyHeartbeatToggle(HeartbeatToggle.IsChecked == true);

    /// <summary>FEAT-24：健康提醒卡"转到健康中心"按钮（导航是宿主职责，页面不触碰导航壳）。</summary>
    private void OnHealthCenterNavigationClick(object sender, RoutedEventArgs e) =>
        HealthCenterNavigationRequested?.Invoke(this, EventArgs.Empty);
}
