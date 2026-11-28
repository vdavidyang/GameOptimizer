using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>工具页部署面板（MAINT-17）：持有部署结果与提示偏好，操作共用宿主页的独占执行器。</summary>
public partial class DeploymentPanelViewModel : ObservableObject
{
    private readonly DeploymentCheckService _deploymentCheck;
    private readonly CallbackDrillService _callbackDrill;
    private readonly IDeploymentWizardPreferences _wizardPreferences;
    private readonly WorkerInstallation _workerInstallation;
    private readonly ExclusiveOperationRunner _runner;
    private readonly Func<bool> _isPageBusy;
    private readonly Action _notifyPageCommands;
    private readonly Action<string> _setMessage;
    private readonly Func<Func<string?, string?>> _buildMask;
    private readonly ILogger _logger;
    private DeploymentCheckReport? _lastDeploymentReport;
    private CallbackDrillResult? _lastDrillResult;

    internal DeploymentPanelViewModel(
        DeploymentCheckService deploymentCheck,
        CallbackDrillService callbackDrill,
        IDeploymentWizardPreferences wizardPreferences,
        WorkerInstallation workerInstallation,
        ExclusiveOperationRunner runner,
        Func<bool> isPageBusy,
        Action notifyPageCommands,
        Action<string> setMessage,
        Func<Func<string?, string?>> buildMask,
        ILogger logger)
    {
        _deploymentCheck = deploymentCheck;
        _callbackDrill = callbackDrill;
        _wizardPreferences = wizardPreferences;
        _workerInstallation = workerInstallation;
        _runner = runner;
        _isPageBusy = isPageBusy;
        _notifyPageCommands = notifyPageCommands;
        _setMessage = setMessage;
        _buildMask = buildMask;
        _logger = logger;
        ShowDeploymentPrompt = !wizardPreferences.GetPromptDismissed();
    }

    private bool CanRun() => !_isPageBusy();

    internal void NotifyCommands()
    {
        RunDeploymentCheckCommand.NotifyCanExecuteChanged();
        RunCallbackDrillCommand.NotifyCanExecuteChanged();
        DismissDeploymentPromptCommand.NotifyCanExecuteChanged();
    }

    internal void Render()
    {
        RenderDeploymentLines();
        RenderDrillLines();
    }

    // —— 部署体检向导（FEAT-33）：只读检查 + 受控自检演练 + 首次运行提示 ———

    /// <summary>首次部署提示条是否展示（运行体检或点击"不再提示"后关闭；机器级偏好持久化后者）。</summary>
    [ObservableProperty]
    public partial bool ShowDeploymentPrompt { get; set; }

    /// <summary>部署体检结果行（按面分组：结论 + 事实 + 处理说明；尚未运行为空）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDeploymentReport))]
    public partial IReadOnlyList<string> DeploymentLines { get; set; } = [];

    /// <summary>部署体检结果区是否可见（已运行过体检）。</summary>
    public bool HasDeploymentReport => DeploymentLines.Count > 0;

    /// <summary>自检演练结果行（逐步：创建 / 验证 / 试运行 / 清理；尚未运行为空）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDrillReport))]
    public partial IReadOnlyList<string> DrillLines { get; set; } = [];

    /// <summary>演练结果区是否可见（已运行过演练）。</summary>
    public bool HasDrillReport => DrillLines.Count > 0;

    /// <summary>
    /// 部署体检（FEAT-33 只读面）：复用只读诊断聚合折算部署视角逐面结论；零写入、不自动修复。
    /// 运行后关闭首次提示（提示的持久化 best-effort：写偏好失败不吞 —— 提示条下次启动会再出现）。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunDeploymentCheckAsync() =>
        await _runner.RunAsync(
            "部署体检",
            async () =>
            {
                _lastDeploymentReport = await Task.Run(_deploymentCheck.Run);
                RenderDeploymentLines();
                // 提示条只在偏好保存成功后才隐藏（保存失败保留提示条 —— 下次启动还会出现）。
                await SavePromptDismissedQuietlyAsync();
                return null;
            },
            _notifyPageCommands,
            failureMessage: message => $"部署体检失败：{message}");

    /// <summary>
    /// 受控自检演练（FEAT-33，页面确认对话框之后才进入）：临时订阅经既有 WMI-01 事务与全局互斥
    /// 创建（WQL 匹配永不触发的合成进程名）、回读验证三要素、真实启动一次 Worker 要求退出码 0、
    /// 按精确名清理并核实零残留。不等待真实事件、不优化任何真实进程、不写 games.json。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunCallbackDrillAsync() =>
        await _runner.RunAsync(
            "自检演练（临时订阅 + Worker 试运行）",
            async () =>
            {
                // 演练回调命令行与生产订阅同源：真实 Worker 安装路径 + 真实回调命令（WMI-01 同型）。
                var productionCallback = WorkerCallbackCommand.Create(
                    _workerInstallation.ExePath, KnownIdentifiers.WorkerCommandOptimizeAntiCheat);
                _lastDrillResult = await Task.Run(() => _callbackDrill.Run(productionCallback, _workerInstallation));
                RenderDrillLines();
                _setMessage(_lastDrillResult.DrillSucceeded
                    ? (_lastDrillResult.CleanupStep.Succeeded
                        ? "演练完成：WMI 接受生产同型订阅、Worker 试运行退出码 0、临时对象零残留"
                        : "演练链路通过，但临时订阅清理失败 —— 结果区有对象名与处理指引，可重跑演练重试清理")
                    : "演练未全部通过：结果区标注了失败步骤与原因（清理仍会执行）");
                return null;
            },
            _notifyPageCommands,
            failureMessage: message => $"自检演练失败：{message}");

    /// <summary>"不再提示"命令：记录机器级偏好；失败如实说明并保留提示条（下次启动还会出现）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task DismissDeploymentPromptAsync() =>
        await _runner.RunAsync(
            "关闭部署体检首次提示",
            async () =>
            {
                await SavePromptDismissedQuietlyAsync();
                if (ShowDeploymentPrompt)
                {
                    _setMessage("关闭首次提示失败（需要管理员权限），提示条保留，可稍后重试");
                }

                return null;
            },
            _notifyPageCommands,
            failureMessage: message => $"关闭首次提示失败：{message}");

    /// <summary>提示偏好的持久化：成功才折算 ShowDeploymentPrompt=false；失败保留提示条并写日志。</summary>
    private async Task SavePromptDismissedQuietlyAsync()
    {
        try
        {
            await Task.Run(_wizardPreferences.SavePromptDismissed);
            ShowDeploymentPrompt = false;
        }
        catch (Exception ex)
        {
            // 信息性偏好的保存失败不阻塞体检 / 演练结果：提示条保留（下次启动再出现），留痕不吞。
            _logger.LogWarning(ex, "部署体检首次提示的关闭偏好保存失败");
        }
    }

    /// <summary>部署体检 / 演练文本按最后一次结果重画（脱敏开关切换只重画不重查）。</summary>
    private void RenderDeploymentLines()
    {
        if (_lastDeploymentReport is not null)
        {
            DeploymentLines = DeploymentCheckText.BuildLines(_lastDeploymentReport, _buildMask());
        }
    }

    /// <summary>演练文本重画（错误文本可能携带 Worker 路径，与部署体检同一脱敏口径）。</summary>
    private void RenderDrillLines()
    {
        if (_lastDrillResult is not null)
        {
            DrillLines = DeploymentCheckText.BuildDrillLines(_lastDrillResult, _buildMask());
        }
    }

}
