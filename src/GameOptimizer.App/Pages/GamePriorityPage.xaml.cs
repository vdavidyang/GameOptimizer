using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>游戏优先级页：输入对话框收集字段（客户端 + 服务端校验错误即时展示）、
/// 预设库勾选批量添加、删除需确认；开关事件转发 ViewModel（回填由比对忽略）。
/// 代码后置不触碰系统 API。</summary>
public sealed partial class GamePriorityPage : Page
{
    private readonly ILogger<GamePriorityPage> _logger;

    public GamePriorityViewModel ViewModel { get; }

    public GamePriorityPage(GamePriorityViewModel viewModel, ILogger<GamePriorityPage> logger)
    {
        InitializeComponent();
        ViewModel = viewModel;
        _logger = logger;
        ((FrameworkElement)Content).Loaded += (_, _) => ViewModel.ReloadCommand.Execute(null);
    }

    private async void OnAddGameClick(object sender, RoutedEventArgs e)
    {
        var dialog = new GameEditDialog { Title = "新增游戏" };
        dialog.SubmitValidator = game => ViewModel.AddGameAsync(game);
        await ShowDialogAsync(dialog);
    }

    private async void OnAddPresetClick(object sender, RoutedEventArgs e)
    {
        var dialog = new GamePresetDialog();
        dialog.SubmitValidator = (games, antiCheat) => ViewModel.AddPresetsAsync(games, antiCheat);
        await ShowDialogAsync(dialog);
    }

    private async void OnEditItemClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GamePriorityItem item)
        {
            return;
        }

        var dialog = new GameEditDialog { Title = "编辑游戏", OriginalProcess = item.Process };
        dialog.Load(item.Definition);
        dialog.SubmitValidator = game => ViewModel.UpdateGameAsync(item.Process, game);
        await ShowDialogAsync(dialog);
    }

    private async void OnDeleteItemClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not GamePriorityItem item)
        {
            return;
        }

        var confirm = new ContentDialog
        {
            Title = "删除游戏",
            Content = $"确定从游戏列表中删除“{item.DisplayName}”（{item.Process}）吗？删除仅移除配置条目，不修改已写入的 IFEO 优先级；如需恢复注册表，请使用“全部恢复”。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
        {
            return;
        }

        var error = await ViewModel.RemoveGameAsync(item.Process);
        if (error is not null)
        {
            _logger.LogWarning("删除游戏 {Process} 失败：{Error}", item.Process, error);
        }
    }

    private void OnItemToggled(object sender, RoutedEventArgs e)
    {
        if ((sender as ToggleSwitch)?.DataContext is GamePriorityItem item)
        {
            ViewModel.ApplyItemToggle(item, ((ToggleSwitch)sender!).IsOn);
        }
    }

    private async Task ShowDialogAsync(ContentDialog dialog)
    {
        dialog.XamlRoot = XamlRoot;
        await dialog.ShowAsync();
    }
}
