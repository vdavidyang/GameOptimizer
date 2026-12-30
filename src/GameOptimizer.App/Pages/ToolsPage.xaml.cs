using GameOptimizer.App.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace GameOptimizer.App;

/// <summary>其他工具页：系统操作全部经由 ToolsViewModel → Core 用例。</summary>
public partial class ToolsPage : AppPageBase
{
    public ToolsViewModel ViewModel { get; }

    private bool _autoRefreshed;
    private readonly ToolsPageSection _section;

    public ToolsPage(ToolsViewModel viewModel)
        : this(viewModel, ToolsPageSection.Checks)
    {
    }

    protected ToolsPage(ToolsViewModel viewModel, ToolsPageSection section)
    {
        _section = section;
        InitializeComponent();
        ViewModel = viewModel;
        ToolsPageTitleText.Text = section switch
        {
            ToolsPageSection.Checks => "检查",
            ToolsPageSection.Reports => "报告",
            ToolsPageSection.Recovery => "恢复",
            ToolsPageSection.Cleanup => "清理",
            _ => "其他工具",
        };
        ApplyToolsSection();

        // 窗口无 Loaded 事件，挂内容控件：首次加载时读取一次快照与备份列表（均只读），切回本页不重复读。
        ((FrameworkElement)Content).Loaded += async (_, _) =>
        {
            if (_autoRefreshed)
            {
                return;
            }

            _autoRefreshed = true;
            if (ViewModel.Snapshots.RefreshCommand.CanExecute(null))
            {
                await ViewModel.Snapshots.RefreshCommand.ExecuteAsync(null);
            }

            if (ViewModel.Backups.RefreshCommand.CanExecute(null))
            {
                await ViewModel.Backups.RefreshCommand.ExecuteAsync(null);
            }
        };
    }

    private void ApplyToolsSection()
    {
        ToolsCompatibilityCard.Visibility = _section == ToolsPageSection.Checks ? Visibility.Visible : Visibility.Collapsed;
        ToolsHealthCheckCard.Visibility = _section == ToolsPageSection.Checks ? Visibility.Visible : Visibility.Collapsed;
        ToolsDeploymentCard.Visibility = _section == ToolsPageSection.Checks ? Visibility.Visible : Visibility.Collapsed;
        ToolsSupportPackageCard.Visibility = _section == ToolsPageSection.Reports ? Visibility.Visible : Visibility.Collapsed;
        ToolsDiagnosticsCard.Visibility = _section == ToolsPageSection.Reports ? Visibility.Visible : Visibility.Collapsed;
        ToolsRecoveryCard.Visibility = _section == ToolsPageSection.Recovery ? Visibility.Visible : Visibility.Collapsed;
        ToolsRepairCard.Visibility = _section == ToolsPageSection.Recovery ? Visibility.Visible : Visibility.Collapsed;
        ToolsSnapshotCard.Visibility = _section == ToolsPageSection.Recovery ? Visibility.Visible : Visibility.Collapsed;
        ToolsBackupCard.Visibility = _section == ToolsPageSection.Recovery ? Visibility.Visible : Visibility.Collapsed;
        ToolsCrossCard.Visibility = _section == ToolsPageSection.Cleanup ? Visibility.Visible : Visibility.Collapsed;
        ToolsPageScroll.ChangeView(null, 0, null);
    }

    /// <summary>列表选择单向转发给区块 ViewModel（列表重建时由 OneWay 绑定回写选中项）。</summary>
    private void SnapshotList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView list)
        {
            ViewModel.Snapshots.Select(list.SelectedItem as SnapshotFileItem);
        }
    }

    /// <summary>备份列表的选择同样单向转发（FEAT-35）。</summary>
    private void BackupList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListView list)
        {
            ViewModel.Backups.Select(list.SelectedItem as BackupFileItem);
        }
    }

    private bool HasMessage(string message) =>
        !string.IsNullOrEmpty(message);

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

    private async void SaveSupportPackage_Click(object sender, RoutedEventArgs e)
    {
        var targetPath = await PickSupportPackagePathAsync();
        await ViewModel.SaveSupportPackageAsync(targetPath);
    }

    private async void SaveCompatibility_Click(object sender, RoutedEventArgs e)
    {
        var targetPath = await PickCompatibilityPathAsync();
        await ViewModel.Compatibility.SaveAsync(targetPath);
    }

    private async Task<string?> PickCompatibilityPathAsync()
    {
        try
        {
            var picker = new FileSavePicker(PickerWindowId)
            {
                SuggestedFileName = $"gameoptimizer-compatibility-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = ".txt",
            };
            picker.FileTypeChoices.Add("文本报告", [".txt"]);
            var result = await picker.PickSaveFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            ViewModel.Compatibility.StatusText = $"打开保存位置选择器失败：{ex.Message}";
            return null;
        }
    }

    private async Task<string?> PickSupportPackagePathAsync()
    {
        try
        {
            var picker = new FileSavePicker(PickerWindowId)
            {
                SuggestedFileName = $"gameoptimizer-support-{DateTime.Now:yyyyMMdd-HHmmss}",
                DefaultFileExtension = ".txt",
            };
            picker.FileTypeChoices.Add("文本支持包", [".txt"]);
            var result = await picker.PickSaveFileAsync();
            return result?.Path;
        }
        catch (Exception ex)
        {
            ViewModel.SupportPackageStatusText = $"打开支持包保存位置选择器失败：{ex.Message}";
            return null;
        }
    }

    private async void PauseRecovery_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "确认暂停全部自动化",
            Content = "这会移除四条 GameOptimizer WMI 订阅（filter、consumer、binding）。暂停不会删除配置；确认后会逐项执行并重新检查现场。",
            PrimaryButtonText = "暂停并复检",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ConfirmPauseAllAsync();
        }
    }

    private async void RebuildRecovery_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "确认按当前配置重建订阅",
            Content = "这会按当前可用的 games.json 配置逐项收敛四条 WMI 订阅。配置损坏或不可读时会保持现状；Foreign 订阅的手工修复会旁路只报告策略。确认后会逐项执行并重新检查现场。",
            PrimaryButtonText = "重建并复检",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.ConfirmRebuildAsync();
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
            var version = Core.ProductVersion.ResolveFor(typeof(ToolsPage).Assembly); // MAINT-16：单源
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

    /// <summary>
    /// 自检演练入口（FEAT-33）：演练涉及 WMI 临时订阅与一次真实 Worker 进程启动 —— **必须显式确认**；
    /// 对话框如实说明演练会做什么（创建临时订阅 → 验证 → 试运行 → 自动清理，不优化任何真实进程），
    /// 取消 = 零操作。确认后才执行演练命令（共用页面独占忙碌门控）。
    /// </summary>
    private async void RunDeploymentDrill_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "确认运行自检演练",
            Content = "演练将依次执行四步：\n\n"
                + "1. 在临时命名下创建一条订阅（内容与生产订阅同型，但监控一个不存在的合成进程名，永不触发）；\n"
                + "2. 回读并验证三要素完整；\n"
                + "3. 真实启动一次 Worker（只读命令，要求退出码 0）；\n"
                + "4. 按精确名删除临时订阅并核实零残留。\n\n"
                + "演练不优化任何真实进程、不修改游戏配置；失败也会自动清理，清理失败时结果区会给出对象名与处理指引。",
            PrimaryButtonText = "开始演练",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.Deployment.RunCallbackDrillCommand.Execute(null);
        }
    }
}
