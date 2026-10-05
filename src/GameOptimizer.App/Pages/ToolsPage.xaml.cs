using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>其他工具页：系统操作全部经由 ToolsViewModel → Core 用例。</summary>
public sealed partial class ToolsPage : Page
{
    public ToolsViewModel ViewModel { get; }

    public ToolsPage(ToolsViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
    }

    private bool HasMessage(string message) =>
        !string.IsNullOrEmpty(message);

    private Visibility ToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;
}
