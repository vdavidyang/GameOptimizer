using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>差异预览里的一行（全部是已折算好的呈现文本，行随对话框整批重建）。</summary>
public sealed record SettingsImportDiffItem(string Kind, string Target, string Detail);

/// <summary>
/// 配置导入的差异预览对话框（FEAT-03）：展示逐条差异（新增 / 覆盖 / 同值跳过 / 无效）与计数；
/// 确认按钮触发 <see cref="SubmitValidator"/>（真正的写入），失败时保持对话框打开并展示原因
/// —— 与 <see cref="GameEditDialog"/> / <see cref="GamePresetDialog"/> 同一形态。
/// </summary>
public sealed partial class SettingsImportDialog : ContentDialog
{
    /// <summary>确认后的提交委托：返回 null 表示已写入（可关闭），非 null 为未写入的原因。</summary>
    public Func<Task<string?>>? SubmitValidator { get; set; }

    public IReadOnlyList<SettingsImportDiffItem> Differences { get; }

    public SettingsImportDialog(SettingsImportPreview preview)
    {
        InitializeComponent();
        Differences = [.. preview.Items.Items.Select(ToItem)];
        DiffList.ItemsSource = Differences;
        SummaryText.Text = $"新增 {preview.AddedCount} 项，覆盖 {preview.OverwriteCount} 项，"
            + $"同名同值跳过 {preview.UnchangedCount} 项，无效 {preview.InvalidCount} 项。";
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (SubmitValidator is null)
        {
            return;
        }

        var deferral = args.GetDeferral();
        try
        {
            var error = await SubmitValidator();
            if (error is not null)
            {
                ShowError(error);
                args.Cancel = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static SettingsImportDiffItem ToItem(OperationItemResult item) => new(
        DescribeKind(item.Status),
        item.Target,
        item.Message ?? string.Empty);

    /// <summary>三态到预览分类文案；"跳过"在导入预览里的语义是同名条目（同值无需改动或按导入覆盖）。</summary>
    private static string DescribeKind(OperationStatus status) => status switch
    {
        OperationStatus.Succeeded => "新增",
        OperationStatus.Skipped => "同名",
        _ => "无效",
    };
}
