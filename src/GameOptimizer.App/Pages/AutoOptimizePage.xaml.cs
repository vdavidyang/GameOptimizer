using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 自动优化页：开关的 Toggled 事件转发给 ViewModel（回填由 ViewModel 比对已知状态后忽略，
/// 不会触发系统修改）。代码后置不直接触碰系统 API；FEAT-11 的档位选择 / 删除确认同样只转发意图。
/// </summary>
public sealed partial class AutoOptimizePage : AppPageBase
{
    public AutoOptimizeViewModel ViewModel { get; }

    public AutoOptimizePage(AutoOptimizeViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        // 状态刷新与档位读取串行：两者共用页面的独占执行器（并发会被忙碌门控拒绝）。
        ((FrameworkElement)Content).Loaded += async (_, _) =>
        {
            await ViewModel.RefreshStatesCommand.ExecuteAsync(null);
            await ViewModel.Profiles.RefreshCommand.ExecuteAsync(null);
        };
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

    private void OnGameLaunchToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyGameLaunchToggle(toggle.IsOn);
        }
    }

    /// <summary>FEAT-31：进程调度提示总开关的事件转发（回填与保存全部在 VM 内）。</summary>
    private void OnSchedulingHintsToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplySchedulingHintsToggle(toggle.IsOn);
        }
    }

    /// <summary>FEAT-31：反作弊子开关的事件转发（同一份机器级偏好的另一个字段）。</summary>
    private void OnAntiCheatSchedulingHintsToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyAntiCheatSchedulingHintsToggle(toggle.IsOn);
        }
    }

    /// <summary>FEAT-32：IFEO 漂移自愈开关的事件转发（回填与保存全部在 VM 内）。</summary>
    private void OnIfeoDriftRepairToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle)
        {
            ViewModel.ApplyIfeoDriftRepairToggle(toggle.IsOn);
        }
    }

    /// <summary>档位下拉选择转发（SelectedItem 单向绑定 + 事件，避免重建列表时回写造成循环）。</summary>
    private void OnProfileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: ScenarioProfileItem item })
        {
            ViewModel.Profiles.Select(item);
        }
    }

    /// <summary>删除档案前确认：删除只动 profiles.json，不改当前系统状态。</summary>
    private async void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Profiles.SelectedItem is not { } item || !ViewModel.Profiles.CanDeleteSelected)
        {
            return;
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "删除场景配置档",
            Content = $"确定删除“{item.Name}”？只删除档案，当前的系统优化状态不会被改动。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.Profiles.DeleteSelectedAsync();
        }
    }
}
