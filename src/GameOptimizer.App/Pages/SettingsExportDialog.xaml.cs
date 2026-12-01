using GameOptimizer.App.ViewModels;
using GameOptimizer.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 配置导出预览对话框（FEAT-03）：展示即将写入的完整内容（不写盘，关闭即放弃），
/// 用户在"保存到文件"上确认后由页面代码后置弹出 WinUI 保存位置选择器。
/// UI-06：内容来源不是已保存的配置文件时显示来源警告（内置默认列表 / 上次成功读取的配置）。
/// </summary>
public sealed partial class SettingsExportDialog : AppDialogBase
{
    public SettingsExportDialog(SettingsExportContent content)
    {
        InitializeComponent();
        SummaryText.Text = $"游戏 {content.GamesExported} 项，反作弊 {content.AntiCheatExported} 项。";
        var warning = ViewModelText.ExportSourceWarning(content.Source);
        if (warning.Length > 0)
        {
            SourceWarningText.Text = warning;
            SourceWarningText.Visibility = Visibility.Visible;
        }

        ContentBox.Text = content.Text;
    }
}
