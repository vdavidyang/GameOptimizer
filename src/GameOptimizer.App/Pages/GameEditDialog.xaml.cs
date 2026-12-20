using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Microsoft.UI.Xaml.Controls;

namespace GameOptimizer.App;

/// <summary>下拉框选项（枚举值 + 展示名）。</summary>
public sealed record PriorityOption(int Value, string Name);

/// <summary>
/// 游戏条目输入对话框（P5）：客户端校验空值与优先级选择范围；服务端校验（重名进程、越界等）
/// 经 <see cref="SubmitValidator"/> 执行，返回错误时对话框保持打开并展示原因。
/// </summary>
public sealed partial class GameEditDialog : AppDialogBase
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

    /// <summary>FEAT-19：亲和性策略覆盖选项（默认继承全局；覆盖只选择既有策略）。</summary>
    public IReadOnlyList<PriorityOption> AffinityPolicyOptions { get; } =
    [
        new((int)GameAffinityPolicyOverride.Inherit, "跟随全局策略"),
        new((int)GameAffinityPolicyOverride.Standard, "现行冻结规则"),
        new((int)GameAffinityPolicyOverride.HybridAware, "混合架构感知"),
    ];

    /// <summary>FEAT-19：电源自动化参与选项（默认跟随全局开关；排除 = 不参与）。</summary>
    public IReadOnlyList<PriorityOption> ParticipationOptions { get; } =
    [
        new((int)GamePowerPlanParticipation.Inherit, "跟随全局开关"),
        new((int)GamePowerPlanParticipation.Exclude, "不参与"),
    ];

    public GameEditDialog()
    {
        InitializeComponent();
        AttachErrorText(ErrorText);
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
        ScenarioProfileIdBox.Text = game.ScenarioProfileId ?? string.Empty;
        AffinityPolicyBox.SelectedValue = (int)game.AffinityPolicyOverride;
        LaunchActivationBox.SelectedValue = (int)game.LaunchActivationParticipation;
        ExitRestoreBox.SelectedValue = (int)game.ExitRestoreParticipation;
    }

    /// <summary>收集当前输入为领域对象（校验通过后由调用方使用）。</summary>
    public GameDefinition BuildDefinition() => new()
    {
        Name = NameBox.Text.Trim(),
        Process = ProcessBox.Text.Trim(),
        Cpu = (CpuPriority)Convert.ToInt32(CpuBox.SelectedValue),
        Io = (IoPriority)Convert.ToInt32(IoBox.SelectedValue),
        InstallRoot = NormalizeInstallRoot(InstallRootBox.Text),
        ScenarioProfileId = NormalizeScenarioProfileId(ScenarioProfileIdBox.Text),
        AffinityPolicyOverride = SelectedEnum<GameAffinityPolicyOverride>(AffinityPolicyBox.SelectedValue),
        LaunchActivationParticipation = SelectedEnum<GamePowerPlanParticipation>(LaunchActivationBox.SelectedValue),
        ExitRestoreParticipation = SelectedEnum<GamePowerPlanParticipation>(ExitRestoreBox.SelectedValue),
    };

    /// <summary>FEAT-19：下拉框整数值折算为枚举（客户端校验保证已定义，防御性兜底为继承全局）。</summary>
    private static T SelectedEnum<T>(object? selectedValue)
        where T : struct, Enum
    {
        var value = Convert.ToInt32(selectedValue);
        return Enum.IsDefined(typeof(T), value) ? (T)Enum.ToObject(typeof(T), value) : default;
    }

    /// <summary>FEAT-19：下拉框当前值是否为已定义的枚举值（保存前的防御性校验）。</summary>
    private static bool IsDefinedSelection<T>(object? selectedValue)
        where T : struct, Enum =>
        selectedValue is not null && Enum.IsDefined(typeof(T), Convert.ToInt32(selectedValue));

    /// <summary>安装目录约束：空白折算为 null（无约束），其余去两端空白（FEAT-18）。</summary>
    private static string? NormalizeInstallRoot(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string? NormalizeScenarioProfileId(string text)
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

        // FEAT-19：策略覆盖下拉框的防御性范围校验（正常经下拉框选择不会越界，与 CPU / I/O 检查同一取向）。
        if (!IsDefinedSelection<GameAffinityPolicyOverride>(AffinityPolicyBox.SelectedValue)
            || !IsDefinedSelection<GamePowerPlanParticipation>(LaunchActivationBox.SelectedValue)
            || !IsDefinedSelection<GamePowerPlanParticipation>(ExitRestoreBox.SelectedValue))
        {
            ShowError("策略覆盖选项无效");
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

        if (!ScenarioProfileReferencePolicy.IsValid(NormalizeScenarioProfileId(ScenarioProfileIdBox.Text)))
        {
            ShowError($"场景配置档 ID 不合法，长度不得超过 {ScenarioProfileReferencePolicy.MaxLength}，且不能包含路径分隔符");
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
}
