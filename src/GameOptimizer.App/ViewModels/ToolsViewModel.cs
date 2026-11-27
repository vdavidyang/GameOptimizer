using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Snapshot;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 其他工具页 ViewModel（P5）：Cross 清理（自动探测 / 手动路径 / 进程占用阻断后经用户明确
/// 确认再忽略重试 / 删除前预览条目数与大小并要求确认）、一键自检诊断报告（FEAT-04，
/// 只读聚合用例 → 可复制文本，FEAT-17 另可保存到文件 / 打开预填 Issue 页）与健康中心
/// 一键修复（FEAT-05：诊断 → 修复计划 → 逐项勾选确认 → 执行 → 自动复检的闭环；
/// 不自动修复，无法自动修复的问题只给手工处置建议）。
/// 失败项与占用进程如实展示，不谎报成功。
/// </summary>
/// <remarks>
/// Cross 清理是两阶段的（CROSS-01）：两个清理命令都只跑预览（目标校验 + 统计，零删除），
/// 只有"确认清理"才带 <see cref="CrossCleanRequest.Confirmed"/> 调用 Core 用例真正删除；
/// 手动路径一改，待确认的预览立即作废（预览显示的条目数不能再代表另一个目录）。
/// 修复计划同样两阶段：生成计划只读，"执行所选修复"只执行用户勾选的条目，执行后自动复检。
/// </remarks>
public partial class ToolsViewModel : ObservableObject
{
    private readonly CrossCacheService _crossCleaner;
    private readonly IDiagnosticsService _diagnostics;
    private readonly DiagnosticsReportExporter _reportExport;
    private readonly HealthRepairService _healthRepair;
    private readonly SystemHealthCheckService _systemHealth;
    private readonly DeploymentCheckService _deploymentCheck;
    private readonly CallbackDrillService _callbackDrill;
    private readonly IDeploymentWizardPreferences _wizardPreferences;
    private readonly WorkerInstallation _workerInstallation;
    private readonly ILogger<ToolsViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;
    private readonly string _maskDataDirectory;
    private readonly string _maskUserName;
    private DiagnosticsReport? _lastReport;
    private SystemChangePlan? _pendingPlan;
    private CrossCleanRequest? _pendingCrossRequest;
    private SystemHealthReport? _lastHealthReport;
    private DeploymentCheckReport? _lastDeploymentReport;
    private CallbackDrillResult? _lastDrillResult;

    public ToolsViewModel(
        CrossCacheService crossCleaner,
        IDiagnosticsService diagnostics,
        DiagnosticsReportExporter reportExport,
        HealthRepairService healthRepair,
        SystemHealthCheckService systemHealth,
        StateSnapshotLibraryService snapshots,
        IGameDataLocations locations,
        UiBusyTracker tracker,
        ILogger<ToolsViewModel> logger,
        DeploymentCheckService deploymentCheck,
        CallbackDrillService callbackDrill,
        IDeploymentWizardPreferences wizardPreferences,
        WorkerInstallation workerInstallation)
    {
        _crossCleaner = crossCleaner;
        _diagnostics = diagnostics;
        _reportExport = reportExport;
        _healthRepair = healthRepair;
        _systemHealth = systemHealth;
        _deploymentCheck = deploymentCheck;
        _callbackDrill = callbackDrill;
        _wizardPreferences = wizardPreferences;
        _workerInstallation = workerInstallation;
        _logger = logger;
        // FEAT-29：体检卡片的自由文本（读取失败原因）与诊断报告同一脱敏口径 —— 数据目录 / 用户名
        // 与诊断报告的生成字段同源（掩码口径见 DiagnosticsReportText.MaskFreeText）。
        _maskDataDirectory = locations.DataDirectory;
        _maskUserName = Environment.UserName;
        // FEAT-33：首次部署提示默认展示（"不再提示"是机器级偏好；读取失败按仍要提示折算）。
        ShowDeploymentPrompt = !wizardPreferences.GetPromptDismissed();
        _runner = new ExclusiveOperationRunner(tracker, logger, () => IsBusy, value => IsBusy = value, message => LastMessage = message);
        // FEAT-12：快照区块与清理 / 诊断 / 健康修复共用页面的忙碌门控（不新增第二套并发入口）。
        Snapshots = new SnapshotPanelViewModel(
            snapshots,
            (operationName, operation) => _runner.RunAsync(
                operationName,
                async () =>
                {
                    await operation();
                    return null;
                },
                NotifyCommands),
            () => IsBusy,
            logger);
    }

    /// <summary>状态快照与回滚区块（FEAT-12）：创建 / 列表 / 详情 / 核对 / 预览 / 确认恢复 / 删除。</summary>
    public SnapshotPanelViewModel Snapshots { get; }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>手动指定的英雄联盟安装目录（留空 = 自动探测）。</summary>
    [ObservableProperty]
    public partial string ManualPathInput { get; set; } = string.Empty;

    /// <summary>最近一次操作的用户可读结果。</summary>
    [ObservableProperty]
    public partial string LastMessage { get; set; } = string.Empty;

    /// <summary>上次清理被进程占用阻断时置位，提供"忽略占用并重试"入口（用户明确确认后执行）。</summary>
    [ObservableProperty]
    public partial bool CanIgnoreRunning { get; set; }

    /// <summary>已有预览结果待确认（"确认清理"按钮可见）；确认前不会删除任何文件。</summary>
    [ObservableProperty]
    public partial bool CanConfirmClean { get; set; }

    /// <summary>诊断报告文本（生成后可复制；尚未生成为空字符串）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport))]
    public partial string ReportText { get; set; } = string.Empty;

    /// <summary>报告区是否可见（已生成过报告）。</summary>
    public bool HasReport => !string.IsNullOrEmpty(ReportText);

    /// <summary>脱敏开关：隐藏运行用户名与绝对路径。只按已生成的报告重画，不重新查询。</summary>
    [ObservableProperty]
    public partial bool MaskSensitiveInfo { get; set; }

    /// <summary>反馈外发计划（PRIV-01）：确认后实际要随 URL 查询串发送的报告文本及其脱敏状态。</summary>
    public sealed record FeedbackOutboundPlan(string ReportText, bool Masked);

    /// <summary>
    /// 反馈页外发门（PRIV-01）：把确认对话框的用户选择折算成实际要发送的报告文本。
    /// 取消 / 无报告 / 与当前脱敏状态矛盾的过期选择一律返回 null —— 页面对 null 的契约是
    /// "零外发"（不启动浏览器、不写剪贴板）。默认路径是脱敏文本：即使页面开关当前关闭，
    /// <see cref="FeedbackOutboundChoice.OpenMasked"/> 也发送按最后一份报告重画的脱敏文本；
    /// 只有页面当前渲染为未脱敏时对话框才提供 <see cref="FeedbackOutboundChoice.OpenUnmasked"/>，
    /// 开关变化后到达的过期未脱敏选择同样折算为取消（绝不把脱敏文本标成"未脱敏"发送，
    /// 也绝不静默发送未脱敏文本）。
    /// </summary>
    public FeedbackOutboundPlan? PrepareFeedbackOutbound(FeedbackOutboundChoice choice)
    {
        if (_lastReport is null || ReportText.Length == 0)
        {
            return null;
        }

        return choice switch
        {
            FeedbackOutboundChoice.OpenMasked =>
                new(DiagnosticsReportText.Build(_lastReport, mask: true), Masked: true),
            FeedbackOutboundChoice.OpenUnmasked when !MaskSensitiveInfo =>
                new(ReportText, Masked: false),
            _ => null,
        };
    }

    /// <summary>修复计划里可勾选的修复项（FEAT-05）；没有待确认计划时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepairPlan))]
    public partial IReadOnlyList<RepairItemRow> RepairItems { get; set; } = [];

    /// <summary>有待确认的修复项（"执行所选修复"按钮可见）；确认前不会写任何系统状态。</summary>
    public bool HasRepairPlan => RepairItems.Count > 0;

    /// <summary>无法自动修复的问题与手工处置建议（无待确认计划时为空字符串）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepairFindings))]
    public partial string RepairFindingsText { get; set; } = string.Empty;

    public bool HasRepairFindings => RepairFindingsText.Length > 0;

    /// <summary>最近一次修复执行的结果（逐项结局 + 复检说明；无结果时为空字符串）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRepairResult))]
    public partial string RepairResultText { get; set; } = string.Empty;

    public bool HasRepairResult => RepairResultText.Length > 0;

    /// <summary>系统体检逐行文本（FEAT-29）；内容随体检整批重建，脱敏开关切换时按最后一次报告重画。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHealthReport))]
    public partial IReadOnlyList<string> HealthLines { get; set; } = [];

    /// <summary>体检结果区是否可见（已执行过体检）。</summary>
    public bool HasHealthReport => HealthLines.Count > 0;

    /// <summary>是否可以执行修复：有待确认计划且至少勾选了一项（不自动修复），且当前空闲。</summary>
    public bool CanExecuteRepair => RepairItems.Any(r => r.IsSelected) && !IsBusy;

    /// <summary>切换脱敏不重新查询，只按最后一次生成的报告与计划重画。</summary>
    partial void OnMaskSensitiveInfoChanged(bool value)
    {
        RenderReport();
        RenderRepairPlanTexts();
        RenderHealthLines();
        RenderDeploymentLines();
        RenderDrillLines();
    }

    /// <summary>手动路径改了，之前的预览（目标 / 条目数 / 大小）不再代表要删的东西。</summary>
    partial void OnManualPathInputChanged(string value)
    {
        if (_pendingCrossRequest is null)
        {
            return;
        }

        ClearPendingConfirmation();
        LastMessage = "手动路径已修改，请重新预览后再确认清理";
    }

    /// <summary>Cross 清理预览（自动探测或使用手动路径）：只统计，不删除。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: false);

    /// <summary>忽略运行中的 League 进程并重新预览（仅在用户点击该按钮时置位 IgnoreRunningProcesses）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossIgnoreRunningAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: true);

    /// <summary>确认执行删除：只有这里会把 Confirmed 置位，Core 用例因而会真正删除文件。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task ConfirmCleanAsync() =>
        _runner.RunAsync(
            "确认清理英雄联盟 Cross 文件夹",
            async () =>
            {
                if (_pendingCrossRequest is null)
                {
                    LastMessage = "没有待确认的清理操作，请先点击“自动探测并清理”预览目标";
                    return null;
                }

                var request = _pendingCrossRequest with { Confirmed = true };
                var result = await Task.Run(() => _crossCleaner.Clean(request));
                ApplyCrossResult(result, request);
                return null;
            },
            NotifyCommands);

    /// <summary>生成自检诊断报告（FEAT-04）：只读聚合用例 → 可复制文本；不写盘、不改任何系统状态。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task GenerateDiagnosticsAsync() =>
        await _runner.RunAsync(
            "生成自检诊断报告",
            async () =>
            {
                _lastReport = await Task.Run(_diagnostics.GetReport);
                RenderReport();
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"生成诊断报告失败：{message}");

    /// <summary>
    /// 系统体检（FEAT-29）：只读探针 → 逐项归类 → 文本行；零系统写入，任何单项读取失败
    /// 在该项内折算为"无法确认"，整体失败经独占执行模板折算为页面提示，页面照常可用。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task RunHealthCheckAsync() =>
        await _runner.RunAsync(
            "系统体检",
            async () =>
            {
                _lastHealthReport = await Task.Run(_systemHealth.Probe);
                RenderHealthLines();
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"系统体检失败：{message}");

    /// <summary>体检文本按最后一次报告重画（脱敏开关切换只重画不重查）。</summary>
    private void RenderHealthLines()
    {
        if (_lastHealthReport is null)
        {
            return;
        }

        HealthLines = SystemHealthText.BuildLines(_lastHealthReport, BuildHealthMask());
    }

    /// <summary>体检卡片的自由文本脱敏委托（DIAG-01 同一实现，数据目录 / 用户名与诊断报告同源）。</summary>
    private Func<string?, string?> BuildHealthMask() => MaskSensitiveInfo
        ? raw => DiagnosticsReportText.MaskFreeText(raw, _maskDataDirectory, _maskUserName)
        : static raw => raw;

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
            NotifyCommands,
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
                LastMessage = _lastDrillResult.DrillSucceeded
                    ? (_lastDrillResult.CleanupStep.Succeeded
                        ? "演练完成：WMI 接受生产同型订阅、Worker 试运行退出码 0、临时对象零残留"
                        : "演练链路通过，但临时订阅清理失败 —— 结果区有对象名与处理指引，可重跑演练重试清理")
                    : "演练未全部通过：结果区标注了失败步骤与原因（清理仍会执行）";
                return null;
            },
            NotifyCommands,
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
                    LastMessage = "关闭首次提示失败（需要管理员权限），提示条保留，可稍后重试";
                }

                return null;
            },
            NotifyCommands,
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
            DeploymentLines = DeploymentCheckText.BuildLines(_lastDeploymentReport, BuildHealthMask());
        }
    }

    /// <summary>演练文本重画（错误文本可能携带 Worker 路径，与部署体检同一脱敏口径）。</summary>
    private void RenderDrillLines()
    {
        if (_lastDrillResult is not null)
        {
            DrillLines = DeploymentCheckText.BuildDrillLines(_lastDrillResult, BuildHealthMask());
        }
    }

    /// <summary>
    /// 保存诊断报告到文件（FEAT-17）：写入用户选定路径，内容与页面所见逐字一致
    /// （脱敏状态跟随页面开关），编码为 UTF-8 无 BOM（Core 导出用例）。取消（未选位置）
    /// 零写入并如实提示；写入失败经独占执行模板折算为页面提示，打开失败即无文件。
    /// 返回值仅供页面日志（null = 已写入）。
    /// </summary>
    public async Task<string?> SaveReportAsync(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            LastMessage = "未选择保存位置，未写入任何文件";
            _logger.LogInformation("诊断报告导出取消：未选择保存位置（未写入任何文件）");
            return "取消";
        }

        var error = await _runner.RunAsync(
            "保存诊断报告到文件",
            async () =>
            {
                var text = ReportText;
                if (text.Length == 0)
                {
                    LastMessage = "还没有可保存的诊断报告，请先点击“生成报告”";
                    return "无报告";
                }

                await Task.Run(() => _reportExport.Save(targetPath, text));
                LastMessage = $"诊断报告已保存：{targetPath}";
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"保存诊断报告失败：{message}");

        _logger.LogInformation("诊断报告导出 {Target}：{Message}", targetPath, LastMessage);
        return error;
    }

    /// <summary>
    /// 诊断并生成修复计划（FEAT-05 第一步）：重新生成诊断报告（不沿用旧报告，避免按过期现场出计划），
    /// 再由只读的 <see cref="HealthRepairService.BuildPlan"/> 推导计划 —— 本步零系统写入，
    /// 修复项处于待勾选状态，"执行所选修复"才是唯一的写入口。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task DiagnoseAndPlanAsync() =>
        await _runner.RunAsync(
            "诊断并生成修复计划",
            async () =>
            {
                var (report, plan) = await Task.Run(() =>
                {
                    var freshReport = _diagnostics.GetReport();
                    return (freshReport, _healthRepair.BuildPlan(freshReport));
                });
                _lastReport = report;
                RenderReport();
                ApplyPlan(plan);
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"生成修复计划失败：{message}");

    /// <summary>
    /// 执行所选修复（FEAT-05 第二步，唯一的写入口）：只执行用户勾选的条目（逐项确认），
    /// 结束后立即重新生成诊断报告完成复检，并消费掉待确认计划（计划已过期，重试请重新生成）。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanExecuteRepair))]
    private Task ExecuteRepairAsync() =>
        _runner.RunAsync(
            "执行所选修复",
            async () =>
            {
                if (_pendingPlan is null)
                {
                    LastMessage = "没有待执行的修复计划，请先点击“诊断并生成修复计划”";
                    return null;
                }

                var selectedIds = RepairItems.Where(r => r.IsSelected).Select(r => r.Source.Id).ToList();
                var result = await Task.Run(() => _healthRepair.Execute(_pendingPlan, selectedIds));

                // 复检（闭环最后一步）：上方报告区立即反映修复后的真实状态，失败项不会被报告掩盖。
                _lastReport = await Task.Run(_diagnostics.GetReport);
                RenderReport();

                RepairResultText = RepairPlanText.BuildResultSummary(result, BuildMask());
                ClearPendingPlan();
                LastMessage = result.HasFailures
                    ? "部分修复失败：失败项的目标保持原样，可重新生成修复计划后重试"
                    : "所选修复已执行完成，已自动复检";
                _logger.LogInformation(
                    "健康中心修复执行完成：成功 {Succeeded} 项，失败 {Failed} 项",
                    result.Items.Count(i => i.Succeeded), result.Items.Count(i => !i.Succeeded));
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"执行修复失败：{message}");

    private bool CanRun() => !IsBusy;

    private bool CanConfirm() => CanConfirmClean && !IsBusy;

    /// <summary>两个清理命令只差"是否忽略占用"这一项用户确认；两者都只预览，删除需另行确认。</summary>
    private Task CleanCrossCoreAsync(bool ignoreRunningProcesses) =>
        _runner.RunAsync(
            ignoreRunningProcesses ? "清理 Cross（忽略占用重试）" : "清理英雄联盟 Cross 文件夹",
            async () =>
            {
                var manual = string.IsNullOrWhiteSpace(ManualPathInput) ? null : ManualPathInput.Trim();
                var request = new CrossCleanRequest
                {
                    ManualInstallPath = manual,
                    IgnoreRunningProcesses = ignoreRunningProcesses,
                };
                var result = await Task.Run(() => _crossCleaner.Clean(request));
                ApplyCrossResult(result, request);
                return null;
            },
            NotifyCommands);

    private void NotifyCommands()
    {
        CleanCrossCommand.NotifyCanExecuteChanged();
        CleanCrossIgnoreRunningCommand.NotifyCanExecuteChanged();
        ConfirmCleanCommand.NotifyCanExecuteChanged();
        GenerateDiagnosticsCommand.NotifyCanExecuteChanged();
        RunHealthCheckCommand.NotifyCanExecuteChanged();
        DiagnoseAndPlanCommand.NotifyCanExecuteChanged();
        ExecuteRepairCommand.NotifyCanExecuteChanged();
        RunDeploymentCheckCommand.NotifyCanExecuteChanged();
        RunCallbackDrillCommand.NotifyCanExecuteChanged();
        DismissDeploymentPromptCommand.NotifyCanExecuteChanged();
        Snapshots?.NotifyCommands();
    }

    partial void OnIsBusyChanged(bool value) => Snapshots?.NotifyBusyChanged(value);

    private void RenderReport() =>
        ReportText = _lastReport is null ? string.Empty : DiagnosticsReportText.Build(_lastReport, MaskSensitiveInfo);

    /// <summary>计划落地为可勾选行（默认全部未勾选 —— 不自动修复）；旧执行结果随新计划过期。</summary>
    private void ApplyPlan(SystemChangePlan plan)
    {
        _pendingPlan = plan;
        RepairItems = plan.Items
            .Select(item => new RepairItemRow(
                item,
                RepairPlanText.DescribeItem(item, BuildMask()),
                () => ExecuteRepairCommand.NotifyCanExecuteChanged()))
            .ToList();
        RepairFindingsText = plan.Findings.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, plan.Findings.Select(f => "• " + RepairPlanText.DescribeFinding(f, BuildMask())));
        RepairResultText = string.Empty;
        LastMessage = RepairPlanText.BuildPlanSummary(plan);
        _logger.LogInformation(
            "健康中心生成修复计划：可自动修复 {Items} 项，需手工处置 {Findings} 项",
            plan.Items.Count, plan.Findings.Count);
    }

    /// <summary>计划已消费（执行完成）：清空待确认状态，执行结果保留在结果区。</summary>
    private void ClearPendingPlan()
    {
        _pendingPlan = null;
        RepairItems = [];
        RepairFindingsText = string.Empty;
    }

    /// <summary>脱敏开关只影响呈现：按最后一次的计划重画各行与建议，不重新查询。</summary>
    private void RenderRepairPlanTexts()
    {
        if (_pendingPlan is null)
        {
            return;
        }

        foreach (var row in RepairItems)
        {
            row.RenderText(RepairPlanText.DescribeItem(row.Source, BuildMask()));
        }

        RepairFindingsText = _pendingPlan.Findings.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, _pendingPlan.Findings.Select(f => "• " + RepairPlanText.DescribeFinding(f, BuildMask())));
    }

    /// <summary>自由文本脱敏委托（DIAG-01 同一实现）：开 = 替换数据目录 / 路径 / 用户名，关 = 恒等。</summary>
    private Func<string?, string?> BuildMask() => MaskSensitiveInfo
        ? raw => DiagnosticsReportText.MaskFreeText(
            raw,
            _lastReport?.DataDirectory ?? string.Empty,
            _lastReport?.UserName ?? string.Empty)
        : static raw => raw;

    private void ApplyCrossResult(CrossCleanResult result, CrossCleanRequest request)
    {
        if (result.RequiresConfirmation)
        {
            _pendingCrossRequest = request;
            CanConfirmClean = true;
            CanIgnoreRunning = false;
            LastMessage = DescribePreview(result);
        }
        else if (result.Succeeded)
        {
            ClearPendingConfirmation();
            CanIgnoreRunning = false;
            LastMessage = DescribeSuccess(result);
        }
        else if (result.RunningProcesses.Count > 0)
        {
            ClearPendingConfirmation();
            LastMessage = $"检测到英雄联盟相关进程正在运行，已取消清理：{string.Join("、", result.RunningProcesses)}。"
                + "请先关闭游戏/客户端，或点击“忽略占用并重试”。";
            CanIgnoreRunning = true;
        }
        else
        {
            ClearPendingConfirmation();
            LastMessage = $"清理失败：{result.Error}";
            if (result.FailedItems.Count > 0)
            {
                LastMessage += $"（失败项示例：{string.Join("；", result.FailedItems.Take(3))}…）";
            }

            CanIgnoreRunning = false;
        }

        _logger.LogInformation("Cross 清理完成：{Message}", LastMessage);
    }

    private void ClearPendingConfirmation()
    {
        _pendingCrossRequest = null;
        CanConfirmClean = false;
    }

    /// <summary>预览文案：目标 / 条目数 / 大小 + 会被跳过的链接，并说明尚未删除。</summary>
    private static string DescribePreview(CrossCleanResult result)
    {
        var message = $"准备清理：{result.CrossPath}（共 {result.EntryCount} 项，约 {FormatSize(result.TotalBytes)}）";
        if (SkippedSummary(result) is { } skipped)
        {
            message += $"；另有 {skipped}会被跳过";
        }

        return message + "。删除不可恢复，请点击“确认清理”继续。";
    }

    private static string DescribeSuccess(CrossCleanResult result)
    {
        if (result.WasEmpty)
        {
            return $"Cross 目录已是空的，无需清理（{result.CrossPath}）";
        }

        if (result.DeletedCount == 0)
        {
            return $"Cross 目录没有可删除的项目：{result.CrossPath}（{SkippedSummary(result) ?? "无可删内容"}）";
        }

        var message = $"Cross 目录已清理完成：{result.CrossPath}";
        if (SkippedSummary(result) is { } skipped)
        {
            message += $"（已删除 {result.DeletedCount} 项，另跳过 {skipped}）";
        }

        return message;
    }

    /// <summary>被跳过内容的摘要（链接 / 属性不可读），没有跳过项时返回 null。</summary>
    private static string? SkippedSummary(CrossCleanResult result)
    {
        var parts = new List<string>();
        if (result.SkippedReparsePoints.Count > 0)
        {
            parts.Add($"{result.SkippedReparsePoints.Count} 个链接");
        }

        if (result.UnreadableItems.Count > 0)
        {
            parts.Add($"{result.UnreadableItems.Count} 项无法读取属性");
        }

        return parts.Count == 0 ? null : string.Join("、", parts);
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.#} GB",
    };
}
