using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
}
