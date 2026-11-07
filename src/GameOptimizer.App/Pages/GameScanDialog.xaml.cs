using CommunityToolkit.Mvvm.ComponentModel;
using GameOptimizer.Core.Discovery;
using GameOptimizer.Core.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>
/// 扫描结果添加对话框（FEAT-16）：列出打开对话框前的只读扫描折算结果供勾选；
/// 客户端校验"至少勾选一项"；服务端（用例层）逐条校验与去重，失败 / 跳过原因经
/// <see cref="SubmitValidator"/> 回传——有失败时对话框保持打开并展示原因，便于调整后重试。
/// 候选展示模型复用 <see cref="PresetItem"/>（勾选 + 待提交的领域定义，与预设库对话框同形）。
/// </summary>
public sealed partial class GameScanDialog : ContentDialog
{
    /// <summary>服务端提交委托：返回错误消息（null = 已添加，可关闭）；在保存点击后、对话框关闭前执行。</summary>
    public Func<IReadOnlyList<GameDefinition>, Task<string?>>? SubmitValidator { get; set; }

    public IReadOnlyList<PresetItem> Candidates { get; }

    public GameScanDialog(IReadOnlyList<GameInstallCandidate> candidates)
    {
        Candidates = [.. candidates.Select(candidate => new PresetItem
        {
            Name = candidate.Name,
            Process = candidate.Process,
            Detail = $"{candidate.Source}，{candidate.InstallLocation ?? "位置未知"}",
            Game = new GameDefinition
            {
                Name = candidate.Name,
                Process = candidate.Process,
                Cpu = CpuPriority.High,
                Io = IoPriority.High,
            },
        })];

        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var games = Candidates.Where(item => item.IsSelected && item.Game is not null).Select(item => item.Game!).ToList();

        if (games.Count == 0)
        {
            ShowError("请至少勾选一个候选条目");
            args.Cancel = true;
            return;
        }

        if (SubmitValidator is null)
        {
            return;
        }

        // 服务端校验（重复进程名跳过 / 无效条目 / 保存失败）：有失败时保持对话框打开并展示原因。
        var deferral = args.GetDeferral();
        try
        {
            var error = await SubmitValidator(games);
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

    private void OnToggleAllClick(object sender, RoutedEventArgs e)
    {
        // 还有未勾选的 → 全选；已全部勾选 → 全部清除（一键在两个方向间切换）。
        var selectAll = Candidates.Any(item => !item.IsSelected);
        foreach (var item in Candidates)
        {
            item.IsSelected = selectAll;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
