using GameOptimizer.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>日志页：读取与展示经 LogViewModel（机器级数据目录）。</summary>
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
}
