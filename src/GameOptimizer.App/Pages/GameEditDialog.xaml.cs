using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>下拉框选项（枚举值 + 展示名）。</summary>
public sealed record PriorityOption(int Value, string Name);

/// <summary>
/// 游戏条目输入对话框（P5）：客户端校验空值与优先级选择范围；服务端校验（重名进程、越界等）
/// 经 <see cref="SubmitValidator"/> 执行，返回错误时对话框保持打开并展示原因。
/// </summary>
public sealed partial class GameEditDialog : ContentDialog
{
    /// <summary>服务端校验委托：返回错误消息（null = 通过）；在保存点击后、对话框关闭前执行。</summary>
    public Func<GameDefinition, Task<string?>>? SubmitValidator { get; set; }

    /// <summary>编辑模式下的原进程名（用于服务端按原条目更新；新增为空）。</summary>
    public string OriginalProcess { get; set; } = string.Empty;

    public IReadOnlyList<PriorityOption> CpuOptions { get; } =
    [
        new((int)CpuPriority.Idle, PriorityNames.Cpu(CpuPriority.Idle)),
        new((int)CpuPriority.Normal, PriorityNames.Cpu(CpuPriority.Normal)),
        new((int)CpuPriority.High, PriorityNames.Cpu(CpuPriority.High)),
        new((int)CpuPriority.Realtime, PriorityNames.Cpu(CpuPriority.Realtime)),
        new((int)CpuPriority.BelowNormal, PriorityNames.Cpu(CpuPriority.BelowNormal)),
        new((int)CpuPriority.AboveNormal, PriorityNames.Cpu(CpuPriority.AboveNormal)),
    ];

    public IReadOnlyList<PriorityOption> IoOptions { get; } =
    [
        new((int)IoPriority.VeryLow, PriorityNames.Io(IoPriority.VeryLow)),
        new((int)IoPriority.Low, PriorityNames.Io(IoPriority.Low)),
        new((int)IoPriority.Normal, PriorityNames.Io(IoPriority.Normal)),
        new((int)IoPriority.High, PriorityNames.Io(IoPriority.High)),
    ];

    public GameEditDialog()
    {
        InitializeComponent();
        PrimaryButtonClick += OnPrimaryButtonClick;
    }

    /// <summary>用既有条目初始化（编辑模式）。</summary>
    public void Load(GameDefinition game)
    {
        NameBox.Text = game.Name;
        ProcessBox.Text = game.Process;
        CpuBox.SelectedValue = (int)game.Cpu;
        IoBox.SelectedValue = (int)game.Io;
        InstallRootBox.Text = game.InstallRoot ?? string.Empty;
    }

    /// <summary>收集当前输入为领域对象（校验通过后由调用方使用）。</summary>
    public GameDefinition BuildDefinition() => new()
    {
        Name = NameBox.Text.Trim(),
        Process = ProcessBox.Text.Trim(),
        Cpu = (CpuPriority)Convert.ToInt32(CpuBox.SelectedValue),
        Io = (IoPriority)Convert.ToInt32(IoBox.SelectedValue),
        InstallRoot = NormalizeInstallRoot(InstallRootBox.Text),
    };

    /// <summary>安装目录约束：空白折算为 null（无约束），其余去两端空白（FEAT-18）。</summary>
    private static string? NormalizeInstallRoot(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // 客户端校验：空值与优先级选择范围（正常经下拉框选择不会越界，防御性保留）。
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            ShowError("游戏名称不得为空");
            args.Cancel = true;
            return;
        }

        if (string.IsNullOrWhiteSpace(ProcessBox.Text))
        {
            ShowError("进程名不得为空");
            args.Cancel = true;
            return;
        }

        if (CpuBox.SelectedValue is null || IoBox.SelectedValue is null
            || !Enum.IsDefined((CpuPriority)Convert.ToInt32(CpuBox.SelectedValue))
            || !Enum.IsDefined((IoPriority)Convert.ToInt32(IoBox.SelectedValue)))
        {
            ShowError("CPU 优先级须为 1-6，I/O 优先级须为 0-3");
            args.Cancel = true;
            return;
        }

        // FEAT-18：安装目录约束的客户端形态校验（服务端 GameSettingsService 保存入口还有同一套校验）。
        if (ProcessIdentityPolicy.DescribeRejection(NormalizeInstallRoot(InstallRootBox.Text)) is { } identityError)
        {
            ShowError(identityError);
            args.Cancel = true;
            return;
        }

        var definition = BuildDefinition();

        // 服务端校验（重名进程 / 保存失败）：有错误时保持对话框打开并展示。
        if (SubmitValidator is not null)
        {
            var deferral = args.GetDeferral();
            try
            {
                var error = await SubmitValidator(definition);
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
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
