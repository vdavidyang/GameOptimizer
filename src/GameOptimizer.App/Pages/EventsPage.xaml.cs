using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 优化事件页（FEAT-01）：读取与脱敏呈现全部经 <see cref="EventsViewModel"/>，
/// 代码后置只负责"页面可见即刷新一次"，不触碰文件系统与系统状态。
/// FEAT-25：新会话通知开关的切换经事件转发给 ViewModel（回填与保存全部在 VM 内）。
/// </summary>
public sealed partial class EventsPage : AppPageBase
{
    public EventsViewModel ViewModel { get; }

    public EventsPage(EventsViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        // 本页刷新 = 页面可见时读一次 + 手动「刷新」；不引入定时器（无人值守回调写在机器级事件记录里，
        // 面板只在用户查看时读取）。
        ((FrameworkElement)Content).Loaded += (_, _) => ViewModel.RefreshCommand.Execute(null);
    }

    private void OnEventNotificationToggled(object sender, RoutedEventArgs e) =>
        ViewModel.ApplyEventNotificationToggle(((ToggleSwitch)sender).IsOn);
}
