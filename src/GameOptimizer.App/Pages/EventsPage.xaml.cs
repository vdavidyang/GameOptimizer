using GameOptimizer.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace GameOptimizer.App;

/// <summary>
/// 优化事件页（FEAT-01）：读取与脱敏呈现全部经 <see cref="EventsViewModel"/>，
/// 代码后置只负责"页面可见即刷新一次"，不触碰文件系统与系统状态。
/// FEAT-25：新会话通知开关的切换经事件转发给 ViewModel（回填与保存全部在 VM 内）。
/// FEAT-30：会话报告导出的文件位置选择器留在呈现层（提升权限下 Windows.Storage.Pickers
/// 不可用，与诊断报告 / 配置导出同一选择器），写入经 ViewModel → Core 导出用例。
/// </summary>
public sealed partial class EventsPage : AppPageBase
{
    public EventsViewModel ViewModel { get; }

    public EventsPage(EventsViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        // 本页刷新 = 页面可见时读一次 + 手动「刷新」；不引入定时器（无人值守回调写在机器级事件记录里，
        // 面板只在用户查看时读取）。
        ((FrameworkElement)Content).Loaded += (_, _) => ViewModel.RefreshCommand.Execute(null);
    }

    private void OnEventNotificationToggled(object sender, RoutedEventArgs e) =>
        ViewModel.ApplyEventNotificationToggle(((ToggleSwitch)sender).IsOn);

    /// <summary>导出会话报告为 Markdown（FEAT-30）：取消选择 = 零写入，提示与留痕在 ViewModel 单点处理。</summary>
    private async void OnExportMarkdownClicked(object sender, RoutedEventArgs e) =>
        await ViewModel.SaveSessionReportAsync(await PickSessionReportPathAsync(markdown: true), asMarkdown: true);

    /// <summary>导出会话报告为 CSV（FEAT-30）：取消选择 = 零写入，提示与留痕在 ViewModel 单点处理。</summary>
    private async void OnExportCsvClicked(object sender, RoutedEventArgs e) =>
        await ViewModel.SaveSessionReportAsync(await PickSessionReportPathAsync(markdown: false), asMarkdown: false);

    /// <summary>本页所在窗口的 WindowId（选择器以此定位父窗口）。</summary>
    private WindowId PickerWindowId => XamlRoot.ContentIslandEnvironment.AppWindowId;

    private async Task<string?> PickSessionReportPathAsync(bool markdown)
    {
        try
        {
            var picker = new FileSavePicker(PickerWindowId)
            {
                SuggestedFileName = $"game-sessions-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = markdown ? ".md" : ".csv",
            };
            picker.FileTypeChoices.Add(markdown ? "Markdown 文档" : "CSV 文档", [markdown ? ".md" : ".csv"]);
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
}
