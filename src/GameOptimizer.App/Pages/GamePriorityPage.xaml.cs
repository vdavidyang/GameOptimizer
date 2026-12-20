using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Microsoft.UI;

namespace GameOptimizer.App;

/// <summary>游戏优先级页：输入对话框收集字段（客户端 + 服务端校验错误即时展示）、
/// 预设库勾选批量添加、扫描本机游戏勾选批量添加（FEAT-16）、配置导出 / 导入（FEAT-03；文件位置选择由本页的 WinUI 选择器完成）、
/// 删除需确认；开关事件转发 ViewModel（回填由比对忽略）。
/// 代码后置不触碰系统 API —— 导出内容与导入写入全部经 Core 用例。</summary>
public sealed partial class GamePriorityPage : AppPageBase
{
    /// <summary>FEAT-03 的导出 / 导入文件类型（与 games.json 同 schema）。</summary>
    private const string ConfigFileExtension = ".json";

    private readonly ILogger<GamePriorityPage> _logger;

    public GamePriorityViewModel ViewModel { get; }

    public GamePriorityPage(GamePriorityViewModel viewModel, ILogger<GamePriorityPage> logger)
    {
        InitializeComponent();
        ViewModel = viewModel;
        var importLabel = LocalizedText.Get("RulePackage.ImportButton");
        ImportRulePackageButton.Content = importLabel;
        AutomationProperties.SetName(ImportRulePackageButton, importLabel);
        _logger = logger;
        // 刻意不用状态页 / 工具页的"仅首次加载刷新"守卫（UI-04 定案）：本页每次导航都全量重查 ——
        // IFEO 优先级 / 订阅 / 电源计划都可被外部（游戏自身、其他工具、用户手动）改变，
        // 回到本页必须看到现网事实，外部漂移正是该页要反映的对象；
        // 重查经 ViewModel 的独占执行器串行，与页面内操作的忙碌门控共用一套（无并发风险）。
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

    /// <summary>
    /// 扫描本机游戏（FEAT-16）：先扫描折算（只读，结果在页面提示条汇总），
    /// 有可加入的候选时才弹出勾选对话框——确认前不修改任何配置。
    /// </summary>
    private async void OnScanGamesClick(object sender, RoutedEventArgs e)
    {
        var result = await ViewModel.ScanLocalGamesAsync();
        if (result is not { Succeeded: true, Addable.Count: > 0 })
        {
            // 无候选 / 失败：提示条已由 ViewModel 更新，无内容可确认。
            return;
        }

        var dialog = new GameScanDialog(result.Addable);
        dialog.SubmitValidator = games => ViewModel.AddDiscoveredGamesAsync(games);
        await ShowDialogAsync(dialog);
    }

    /// <summary>导出：先生成预览（不写盘），确认后才询问保存位置并写入。</summary>
    private async void OnExportSettingsClick(object sender, RoutedEventArgs e)
    {
        var content = await ViewModel.PrepareExportAsync();
        if (content is null)
        {
            return;
        }

        var preview = new SettingsExportDialog(content) { XamlRoot = XamlRoot };
        if (await preview.ShowAsync() != ContentDialogResult.Primary)
        {
            _logger.LogInformation("配置导出已取消（未写入任何文件）");
            return;
        }

        var targetPath = await PickExportPathAsync();
        if (targetPath is null)
        {
            _logger.LogInformation("配置导出已取消（未选择保存位置）");
            return;
        }

        await ViewModel.WriteExportAsync(targetPath, content);
    }

    /// <summary>导入：先选文件并算差异预览（不写盘），确认后才写入（Core 先备份现文件再合并）。</summary>
    private async void OnImportSettingsClick(object sender, RoutedEventArgs e)
    {
        var sourcePath = await PickImportPathAsync();
        if (sourcePath is null)
        {
            _logger.LogInformation("配置导入已取消（未选择文件）");
            return;
        }

        var preview = await ViewModel.PreviewImportAsync(sourcePath);
        if (preview is null || !preview.Succeeded)
        {
            // 预览不可用：原因已在页面提示条上（不存在 / 不可读 / 不是当前格式），无内容可确认。
            return;
        }

        var dialog = new SettingsImportDialog(preview) { XamlRoot = XamlRoot };
        dialog.SubmitValidator = () => ViewModel.ApplyImportAsync(preview);
        await dialog.ShowAsync();
    }

    private async void OnImportRulePackageClick(object sender, RoutedEventArgs e)
    {
        var sourcePath = await PickRulePackagePathAsync();
        if (sourcePath is null)
        {
            _logger.LogInformation("签名规则包导入已取消（未选择文件）");
            return;
        }

        var preview = await ViewModel.PreviewRulePackageAsync(sourcePath);
        if (preview is null)
        {
            return;
        }

        var dialog = new RulePackageImportDialog(preview) { XamlRoot = XamlRoot };
        if (preview.CanImport)
        {
            dialog.SubmitValidator = () => ViewModel.ApplyRulePackageAsync(preview);
        }

        await dialog.ShowAsync();
    }

    /// <summary>
    /// 本页所在窗口的 WindowId（选择器以此定位父窗口）。页面没有 Window 引用，
    /// 故经 <c>XamlRoot.ContentIslandEnvironment.AppWindowId</c> 取（面板加载后非空）。
    /// </summary>
    private WindowId PickerWindowId => XamlRoot.ContentIslandEnvironment.AppWindowId;

    private async Task<string?> PickExportPathAsync()
    {
        try
        {
            // WinUI 保存位置选择器（Microsoft.Windows.Storage.Pickers）：桌面 + 提升权限下可用
            // （Windows.Storage.Pickers 在管理员模式不可用，本应用是 requireAdministrator）。
            var picker = new FileSavePicker(PickerWindowId)
            {
                SuggestedFileName = $"GameOptimizer-config-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = ConfigFileExtension,
            };
            picker.FileTypeChoices.Add("GameOptimizer 配置", [ConfigFileExtension]);
            var result = await picker.PickSaveFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开保存位置选择器失败");
            return null;
        }
    }

    private async Task<string?> PickImportPathAsync()
    {
        try
        {
            var picker = new FileOpenPicker(PickerWindowId);
            picker.FileTypeFilter.Add(ConfigFileExtension);
            var result = await picker.PickSingleFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开文件选择器失败");
            return null;
        }
    }

    private async Task<string?> PickRulePackagePathAsync()
    {
        try
        {
            var picker = new FileOpenPicker(PickerWindowId);
            picker.FileTypeFilter.Add(".json");
            var result = await picker.PickSingleFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开规则包选择器失败");
            return null;
        }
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
