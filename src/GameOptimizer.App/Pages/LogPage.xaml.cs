using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace GameOptimizer.App;

/// <summary>日志页：读取与展示经 LogViewModel（机器级数据目录）。
/// FEAT-26：关键字输入与"复制筛选结果"是页面事件转发 / 纯呈现层动作（工具页"复制报告"同型）。</summary>
public sealed partial class LogPage : AppPageBase
{
    public LogViewModel ViewModel { get; }

    public LogPage(LogViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        // 默认展示 GUI 日志；SelectedLogIndex 变更即触发加载。
        ViewModel.SelectedLogIndex = 0;
    }

    /// <summary>关键字逐字符转发给 ViewModel（过滤是已读尾部上的纯重画，无 IO）。</summary>
    private void OnKeywordTextChanged(object sender, TextChangedEventArgs e) =>
        ViewModel.KeywordFilter = ((TextBox)sender).Text;

    /// <summary>
    /// 把筛选结果复制到剪贴板（FEAT-26）：纯呈现层动作 —— 只搬运 ViewModel 已渲染的筛选后文本，
    /// 不重读文件；剪贴板被占用等失败只提示，不抛出。
    /// </summary>
    private void OnCopyFilteredClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ViewModel.LogContent)
            || ViewModel.LogContent == "选择日志来源后加载…")
        {
            return;
        }

        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(ViewModel.LogContent);
            Clipboard.SetContent(package);
            ViewModel.FilterSummaryText = "筛选结果已复制到剪贴板";
        }
        catch (Exception ex)
        {
            ViewModel.FilterSummaryText = $"复制到剪贴板失败：{ex.Message}";
        }
    }
}
