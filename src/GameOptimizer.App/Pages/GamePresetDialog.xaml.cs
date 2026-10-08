using CommunityToolkit.Mvvm.ComponentModel;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>预设条目（对话框勾选项：展示字段 + 选择状态 + 待提交的领域定义）。</summary>
public sealed partial class PresetItem : ObservableObject
{
    public required string Name { get; init; }

    public required string Process { get; init; }

    public required string Detail { get; init; }

    /// <summary>勾选状态（与复选框 TwoWay 绑定）。</summary>
    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    /// <summary>游戏条目定义（反作弊条目为 null）。</summary>
    public GameDefinition? Game { get; init; }

    /// <summary>反作弊条目定义（游戏条目为 null）。</summary>
    public AntiCheatDefinition? AntiCheat { get; init; }
}

/// <summary>
/// 预设库添加对话框（FEAT-02）：列出 Core 的 <see cref="GamePresetCatalog"/> 供勾选；
/// 客户端校验"至少勾选一项"；服务端（用例层）逐条校验与去重，失败/跳过原因经
/// <see cref="SubmitValidator"/> 回传——有失败时对话框保持打开并展示逐条原因，便于调整后重试。
/// </summary>
public sealed partial class GamePresetDialog : ContentDialog
{
    /// <summary>服务端提交委托：返回错误消息（null = 已添加，可关闭）；在保存点击后、对话框关闭前执行。</summary>
    public Func<IReadOnlyList<GameDefinition>, IReadOnlyList<AntiCheatDefinition>, Task<string?>>? SubmitValidator { get; set; }

    public IReadOnlyList<PresetItem> GamePresets { get; } = [.. GamePresetCatalog.Games.Select(game => new PresetItem
    {
        Name = game.Name,
        Process = game.Process,
        Detail = $"CPU {PriorityNames.Cpu(game.Cpu)}，I/O {PriorityNames.Io(game.Io)}",
        Game = game,
    })];

    public IReadOnlyList<PresetItem> AntiCheatPresets { get; } = [.. GamePresetCatalog.AntiCheat.Select(entry => new PresetItem
    {
        Name = entry.Name,
        Process = entry.Process,
        Detail = $"运行优先级 {PriorityNames.AntiCheat(entry.Priority)}",
        AntiCheat = entry,
    })];

    public GamePresetDialog()
    {
        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var games = GamePresets.Where(item => item.IsSelected && item.Game is not null).Select(item => item.Game!).ToList();
        var antiCheat = AntiCheatPresets.Where(item => item.IsSelected && item.AntiCheat is not null).Select(item => item.AntiCheat!).ToList();

        if (games.Count == 0 && antiCheat.Count == 0)
        {
            ShowError("请至少勾选一个预设条目");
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
            var error = await SubmitValidator(games, antiCheat);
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
}
