using GameOptimizer.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace GameOptimizer.App;

/// <summary>其他工具页：系统操作全部经由 ToolsViewModel → Core 用例。</summary>
public sealed partial class ToolsPage : Page
{
    public ToolsViewModel ViewModel { get; }

    private bool _autoRefreshed;

    public ToolsPage(ToolsViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;

        // 窗口无 Loaded 事件，挂内容控件：首次加载时读取一次快照列表（只读），切回本页不重复读。
        ((FrameworkElement)Content).Loaded += (_, _) =>
        {
            if (_autoRefreshed)
            {
                return;
            }

            _autoRefreshed = true;
            if (ViewModel.Snapshots.RefreshCommand.CanExecute(null))
            {
                ViewModel.Snapshots.RefreshCommand.Execute(null);
            }
        };
    }

    /// <summary>列表选择单向转发给区块 ViewModel（列表重建时由 OneWay 绑定回写选中项）。</summary>
    private void SnapshotList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView list)
        {
            ViewModel.Snapshots.Select(list.SelectedItem as SnapshotFileItem);
        }
    }

    private bool HasMessage(string message) =>
        !string.IsNullOrEmpty(message);

    private Visibility ToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// 把报告复制到剪贴板（FEAT-04）：纯呈现层动作 —— 诊断用例全程只读，
    /// 报告不落盘，本处理器只搬运 ViewModel 已渲染的文本。剪贴板被占用等失败只提示，不抛出。
    /// </summary>
    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.ReportText))
        {
            return;
        }

        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(ViewModel.ReportText);
            Clipboard.SetContent(package);
            ViewModel.LastMessage = "诊断报告已复制到剪贴板";
        }
        catch (Exception ex)
        {
            ViewModel.LastMessage = $"复制到剪贴板失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 把报告保存为文本文件（FEAT-17）：文件位置选择器留在呈现层（提升权限下
    /// Windows.Storage.Pickers 不可用，与游戏优先级页的配置导出同一选择器），写入经
    /// ViewModel → Core 导出用例（UTF-8 无 BOM）。取消选择 = 零写入，提示与留痕在
    /// <see cref="ToolsViewModel.SaveReportAsync"/> 单点处理。
    /// </summary>
    private async void SaveReport_Click(object sender, RoutedEventArgs e)
    {
        var targetPath = await PickSavePathAsync();
        await ViewModel.SaveReportAsync(targetPath);
    }

    /// <summary>本页所在窗口的 WindowId（选择器以此定位父窗口）。</summary>
    private WindowId PickerWindowId => XamlRoot.ContentIslandEnvironment.AppWindowId;

    private async Task<string?> PickSavePathAsync()
    {
        try
        {
            var picker = new FileSavePicker(PickerWindowId)
            {
                SuggestedFileName = $"diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = ".txt",
            };
            picker.FileTypeChoices.Add("文本文档", [".txt"]);
            var result = await picker.PickSaveFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            // 选择器打不开等于用户放弃选择：提示即可，不写任何文件（留痕 = 提示条文案）。
            ViewModel.LastMessage = $"打开保存位置选择器失败：{ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// 打开预填标题 / 正文的 GitHub Issue 页（FEAT-17 / PRIV-01）：先经确认对话框说明
    /// "打开页面即发送查询串"（浏览器导航时标题与正文已随 URL 发送给 GitHub，无需等到
    /// 用户在页面上点提交），默认以脱敏文本预填；页面当前为未脱敏渲染时才额外提供
    /// "以未脱敏文本打开"的显式选项。取消或过期选择经 <see cref="ToolsViewModel.PrepareFeedbackOutbound"/>
    /// 折算为 null —— 零外发（不启动浏览器、不写剪贴板）。跳转失败只提示，不重试。
    /// </summary>
    private async void OpenFeedback_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.ReportText))
        {
            return;
        }

        var choice = await ShowFeedbackOutboundDialogAsync();
        var plan = ViewModel.PrepareFeedbackOutbound(choice);
        if (plan is null)
        {
            ViewModel.LastMessage = "已取消：未打开反馈页面，未发送任何内容";
            return;
        }

        try
        {
            var version = typeof(ToolsPage).Assembly.GetName().Version?.ToString(3) ?? "未知";
            var url = DiagnosticsFeedbackLink.BuildIssueUrl(plan.ReportText, version);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            ViewModel.LastMessage = plan.Masked
                ? "已在浏览器打开 GitHub 反馈页面：查询串（脱敏文本）已在打开时发送给 GitHub，请确认预填内容后再提交"
                : "已在浏览器打开 GitHub 反馈页面：查询串（未脱敏文本，你已显式确认）已在打开时发送给 GitHub，请确认预填内容后再提交";
        }
        catch (Exception ex)
        {
            ViewModel.LastMessage = $"打开反馈页面失败：{ex.Message}";
        }
    }

    /// <summary>
    /// 外发确认对话框（PRIV-01）：主按钮永远是脱敏文本（默认推荐），未脱敏渲染时才出现
    /// "以未脱敏文本打开"的次按钮（显式选择，不设为默认），关闭 = 取消 = 零外发。
    /// </summary>
    private async Task<FeedbackOutboundChoice> ShowFeedbackOutboundDialogAsync()
    {
        var dialog = new ContentDialog
        {
            Title = "打开 GitHub 反馈页面",
            Content = BuildFeedbackOutboundDialogText(),
            PrimaryButtonText = "打开（发送脱敏文本）",
            SecondaryButtonText = ViewModel.MaskSensitiveInfo ? string.Empty : "以未脱敏文本打开",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => FeedbackOutboundChoice.OpenMasked,
            ContentDialogResult.Secondary => FeedbackOutboundChoice.OpenUnmasked,
            _ => FeedbackOutboundChoice.Cancel,
        };
    }

    private string BuildFeedbackOutboundDialogText() =>
        DiagnosticsFeedbackLink.OutboundNotice + (ViewModel.MaskSensitiveInfo
            ? "\n\n当前报告已脱敏（用户名与绝对路径已隐藏），将以脱敏文本预填标题与正文。"
            : "\n\n当前报告未脱敏，可能包含用户名与绝对路径。默认以脱敏文本预填；"
            + "如确需按当前文本预填，请显式选择“以未脱敏文本打开”。");
}
