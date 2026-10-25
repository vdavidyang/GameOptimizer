using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 自动优化页：开关的 Toggled 事件转发给 ViewModel（回填由 ViewModel 比对已知状态后忽略，
/// 不会触发系统修改）。代码后置不直接触碰系统 API。
/// </summary>
public sealed partial class AutoOptimizePage : Page
{
    public AutoOptimizeViewModel ViewModel { get; }

    public AutoOptimizePage(AutoOptimizeViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        ((FrameworkElement)Content).Loaded += (_, _) => ViewModel.RefreshStatesCommand.Execute(null);
    }

    private void OnAntiCheatToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyAntiCheatToggle(toggle.IsOn);
        }
    }

    private void OnGameAffinityToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyGameAffinityToggle(toggle.IsOn);
        }
    }

    private void OnPowerPlanToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyPowerPlanToggle(toggle.IsOn);
        }
    }

    private void OnGameExitToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyGameExitToggle(toggle.IsOn);
        }
    }

    private Visibility ToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;
}
