using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 关于页：展示产品信息与只读更新检查。
/// 检查结果不改变系统状态；唯一写入是用户显式切换的启动检查偏好（本工具机器级设置）。
/// </summary>
public sealed partial class AboutPage : Page
{
    public AboutViewModel ViewModel { get; }

    public AboutPage(AboutViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
    }

    private Visibility ToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;
}
