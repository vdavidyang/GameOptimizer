using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>关于页：纯展示（不修改系统状态）。</summary>
public sealed partial class AboutPage : Page
{
    public AboutViewModel ViewModel { get; }

    public AboutPage(AboutViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
    }
}
