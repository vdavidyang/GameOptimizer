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
    /// 打开预填标题 / 正文的 GitHub Issue 页（FEAT-17）：仅启动浏览器跳转，正文是页面当前
    /// 渲染的报告（脱敏状态与页面一致）；是否提交、提交前如何修改都由用户在浏览器内完成，
    /// 工具本身不发任何请求。跳转失败只提示，不重试。
    /// </summary>
    private void OpenFeedback_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.ReportText))
        {
            return;
        }

        try
        {
            var version = typeof(ToolsPage).Assembly.GetName().Version?.ToString(3) ?? "未知";
            var url = DiagnosticsFeedbackLink.BuildIssueUrl(ViewModel.ReportText, version);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            ViewModel.LastMessage = "已在浏览器打开 GitHub 反馈页面：请确认预填内容后再提交（工具不会自动发送）";
        }
        catch (Exception ex)
        {
            ViewModel.LastMessage = $"打开反馈页面失败：{ex.Message}";
        }
    }
}
