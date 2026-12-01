using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Optimization;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 游戏优先级页的“运行中进程核对”区块（FEAT-36）：按当前配置枚举运行中的游戏 / 反作弊进程，
/// 读取实时优先级、亲和性、内存优先级与电源节流状态，与配置期望逐项对照后呈现。
/// <para>只读：本区块没有任何写入路径，也不轮询 —— 只有用户点击刷新时才查询一次；
/// 结果文本可选中复制，隐藏 PID 只影响呈现，不改变查询。</para>
/// <para>忙碌门控复用页面的 <see cref="ExclusiveOperationRunner"/>（宿主注入执行委托），
/// 与优先级保存 / 订阅核对等系统操作互斥。</para>
/// </summary>
public partial class RuntimeVerificationPanelViewModel : ObservableObject
{
    private readonly RuntimeVerificationService _service;
    private readonly Func<string, Func<Task>, Task<string?>> _runExclusive;
    private readonly ILogger _logger;
    private RuntimeVerificationReport? _report;

    public RuntimeVerificationPanelViewModel(
        RuntimeVerificationService service,
        Func<string, Func<Task>, Task<string?>> runExclusive,
        ILogger logger)
    {
        _service = service;
        _runExclusive = runExclusive;
        _logger = logger;
    }

    /// <summary>核对按钮文案（页面 XAML 直接绑定，避免文案散落在两个文件）。</summary>
    public string RefreshButtonText => "刷新运行态核对";

    /// <summary>尚未核对时的说明；刷新后替换为本次结果摘要。</summary>
    [ObservableProperty]
    public partial string StatusMessage { get; set; } = "尚未核对。点击刷新读取当前运行态（只读，不修改任何设置）。";

    /// <summary>报告文本（汇总 + 逐进程核对行）；未核对时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial string ReportText { get; set; } = string.Empty;

    public bool HasReport => ReportText.Length > 0;

    /// <summary>隐藏 PID（只影响呈现；默认显示，便于用户在任务管理器中定位）。</summary>
    [ObservableProperty]
    public partial bool MaskPids { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRefresh))]
    public partial bool IsBusy { get; set; }

    public bool CanRefresh => !IsBusy;

    /// <summary>宿主忙碌状态变化时通知本区块（由 <see cref="GamePriorityViewModel"/> 转发）。</summary>
    public void NotifyBusyChanged(bool isBusy)
    {
        IsBusy = isBusy;
        NotifyCommandStates();
    }

    /// <summary>宿主命令刷新时一并通知本区块。</summary>
    public void NotifyCommands() => NotifyCommandStates();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        await _runExclusive("核对运行中进程", async () =>
        {
            var report = await Task.Run(_service.Inspect);
            _report = report;
            RenderReport();
            StatusMessage = report.Items.Count == 0
                ? report.Note ?? "当前配置为空：没有可核对的游戏 / 反作弊进程。"
                : $"已核对 {report.Items.Count} 项运行中进程（只读，未修改任何设置）。";
            _logger.LogInformation(
                "运行态核对完成：{Count} 项，已生效 {Applied}，未生效 {NotApplied}，读取失败 {ReadFailed}",
                report.Items.Count, report.AppliedCount, report.NotAppliedCount, report.ReadFailedCount);
        });
    }

    private void RenderReport()
    {
        ReportText = _report is null ? string.Empty : RuntimeVerificationText.Build(_report, MaskPids);
        NotifyCommandStates();
    }

    private void NotifyCommandStates()
    {
        CommandRefresh.Notify(RefreshCommand);
        OnPropertyChanged(nameof(CanRefresh));
    }

    partial void OnIsBusyChanged(bool value) => NotifyCommandStates();

    partial void OnMaskPidsChanged(bool value) => RenderReport();
}
