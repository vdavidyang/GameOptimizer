using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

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
}
