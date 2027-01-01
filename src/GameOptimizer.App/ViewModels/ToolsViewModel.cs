using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Compatibility;
using GameOptimizer.Core.CrossClean;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Maintenance;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Snapshot;
using GameOptimizer.Core.Support;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 其他工具页宿主 ViewModel（P5 / MAINT-27）：Cross 清理（自动探测 / 手动路径 / 进程占用阻断后经用户明确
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
/// 诊断 / 体检 / 修复 / 支持包的状态和编排由 <see cref="DiagnosticsPanelCoordinator"/> 持有；
/// 本类保留页面绑定兼容层和唯一页面级忙碌门。
/// </remarks>
public partial class ToolsViewModel : ObservableObject, IOperationHost
{
    private readonly CrossCacheService _crossCleaner;
    private readonly DiagnosticsPanelCoordinator _diagnosticsPanel;
    private readonly ILogger<ToolsViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;
    private CrossCleanRequest? _pendingCrossRequest;
    private long _crossRequestVersion;
    private long _activeCrossPreviewVersion;

    public ToolsViewModel(
        CrossCacheService crossCleaner,
        IDiagnosticsService diagnostics,
        DiagnosticsReportExporter reportExport,
        HealthRepairService healthRepair,
        SystemHealthCheckService systemHealth,
        StateSnapshotLibraryService snapshots,
        SettingsBackupService backups,
        IGameDataLocations locations,
        UiBusyTracker tracker,
        ILogger<ToolsViewModel> logger,
        DeploymentCheckService deploymentCheck,
        CallbackDrillService callbackDrill,
        IDeploymentWizardPreferences wizardPreferences,
        WorkerInstallation workerInstallation,
        WmiRecoveryCenterService recovery,
        SupportPackageService supportPackage,
        ICompatibilityReportService? compatibility = null,
        SystemWriteCoordinator? writeCoordinator = null)
    {
        _crossCleaner = crossCleaner;
        _logger = logger;
        _diagnosticsPanel = new DiagnosticsPanelCoordinator(
            diagnostics, reportExport, healthRepair, systemHealth, supportPackage, locations, logger);
        _runner = new ExclusiveOperationRunner(tracker, logger, this, writeCoordinator);
        Recovery = new RecoveryPanelViewModel(
            recovery, _runner, () => IsBusy, NotifyCommands, BuildMask, logger);
        Deployment = new DeploymentPanelViewModel(
            deploymentCheck, callbackDrill, wizardPreferences, workerInstallation,
            _runner, () => IsBusy, NotifyCommands, message => LastMessage = message, BuildHealthMask, logger);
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
                NotifyCommands,
                isSystemWrite: true),
            () => IsBusy,
            logger);
        // FEAT-35：配置急救与备份管理（只读列出 / 预览，确认后才恢复或删除；与上方区块共用页面忙碌门控）。
        Backups = new BackupPanelViewModel(
            backups,
            (operationName, operation) => _runner.RunAsync(
                operationName,
                async () =>
                {
                    await operation();
                    return null;
                },
                NotifyCommands,
                isSystemWrite: true),
            () => IsBusy,
            logger);
        Compatibility = new CompatibilityPanelViewModel(
            compatibility ?? new CompatibilityReportService(diagnostics),
            reportExport,
            _runner,
            () => IsBusy,
            NotifyCommands,
            () => MaskSensitiveInfo,
            locations.DataDirectory,
            Environment.UserName,
            logger);
    }

    /// <summary>配置急救与备份管理区块（FEAT-35）：列出 / 预览 / 确认恢复 / 删除 / 按原因清理。</summary>
    public BackupPanelViewModel Backups { get; }

    /// <summary>状态快照与回滚区块（FEAT-12）：创建 / 列表 / 详情 / 核对 / 预览 / 确认恢复 / 删除。</summary>
    public SnapshotPanelViewModel Snapshots { get; }

    /// <summary>部署体检与受控演练；生命周期与工具页一致，共用页面独占门。</summary>
    public DeploymentPanelViewModel Deployment { get; }

    /// <summary>WMI / Worker 恢复中心（FEAT-38）：只读现场、预览后确认暂停或按配置重建。</summary>
    public RecoveryPanelViewModel Recovery { get; }

    /// <summary>只读兼容性与诊断知识库（FEAT-40）：预览后导出，零系统写入。</summary>
    public CompatibilityPanelViewModel Compatibility { get; }

    /// <summary>脱敏支持包预览（FEAT-39）：预览与确认写入共享同一份文本。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSupportPreview))]
    public partial string SupportPreviewText { get; set; } = string.Empty;

    public bool HasSupportPreview => SupportPreviewText.Length > 0;

    [ObservableProperty]
    public partial string SupportPackageStatusText { get; set; } = string.Empty;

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
    [NotifyCanExecuteChangedFor(nameof(ConfirmCleanCommand))]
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
        if (_diagnosticsPanel.LastReport is null || ReportText.Length == 0)
        {
            return null;
        }

        return choice switch
        {
            FeedbackOutboundChoice.OpenMasked =>
                new(_diagnosticsPanel.RenderReport(mask: true), Masked: true),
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
        Deployment.Render();
        Compatibility.InvalidatePreview();
    }

    /// <summary>手动路径改了，之前的预览（目标 / 条目数 / 大小）不再代表要删的东西。</summary>
    partial void OnManualPathInputChanged(string value)
    {
        Interlocked.Increment(ref _crossRequestVersion);
        if (_pendingCrossRequest is not null)
        {
            ClearPendingConfirmation();
            LastMessage = "手动路径已修改，请重新预览后再确认清理";
        }
        else if (Volatile.Read(ref _activeCrossPreviewVersion) != 0)
        {
            LastMessage = "手动路径已修改，正在进行的预览已作废，请重新预览";
        }
    }

    /// <summary>Cross 清理预览（自动探测或使用手动路径）：只统计，不删除。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: false);

    /// <summary>忽略运行中的 League 进程并重新预览（仅在用户点击该按钮时置位 IgnoreRunningProcesses）。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CleanCrossIgnoreRunningAsync() => await CleanCrossCoreAsync(ignoreRunningProcesses: true);

    /// <summary>确认执行删除：只有这里会把 Confirmed 置位，Core 用例因而会真正删除文件。</summary>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private Task ConfirmCleanAsync()
    {
        if (_pendingCrossRequest is not { } pendingRequest)
        {
            LastMessage = "没有待确认的清理操作，请先点击“自动探测并清理”预览目标";
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            "确认清理英雄联盟 Cross 文件夹",
            async () =>
            {
                if (!ReferenceEquals(_pendingCrossRequest, pendingRequest))
                {
                    LastMessage = "清理预览已失效，请重新预览后再确认";
                    return null;
                }

                ClearPendingConfirmation();
                var request = pendingRequest with { Confirmed = true };
                var result = await Task.Run(() => _crossCleaner.Clean(request));
                ApplyCrossResult(result, request);
                return null;
            },
            NotifyCommands,
            isSystemWrite: true);
    }

    /// <summary>生成自检诊断报告（FEAT-04）：只读聚合用例 → 可复制文本；不写盘、不改任何系统状态。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task GenerateDiagnosticsAsync() =>
        await _runner.RunAsync(
            "生成自检诊断报告",
            async () =>
            {
                await Task.Run(_diagnosticsPanel.GetReport);
                RenderReport();
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"生成诊断报告失败：{message}");

    /// <summary>页面确认后暂停全部自动化；未先检查现场时拒绝写入。</summary>
    public Task<string?> ConfirmPauseAllAsync() => Recovery.ConfirmPauseAllAsync();

    /// <summary>页面确认后按当前配置重建订阅；手工修复显式旁路 Foreign 只报告策略。</summary>
    public Task<string?> ConfirmRebuildAsync() => Recovery.ConfirmRebuildAsync();

    /// <summary>支持包预览：失败时不保留可确认文本，配置 / 日志不可用时零写入。</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task PreviewSupportPackageAsync() =>
        await _runner.RunAsync(
            "预览脱敏支持包",
            async () =>
            {
                var preview = await Task.Run(_diagnosticsPanel.PreviewSupportPackage);
                SupportPreviewText = preview.Succeeded ? preview.Content : string.Empty;
                SupportPackageStatusText = preview.Succeeded
                    ? $"预览完成：{preview.LogLineCount} 行日志、{preview.EventCount} 条事件、配置游戏 {preview.GameCount} 项、反作弊 {preview.AntiCheatCount} 项。确认后才写入文件。"
                    : $"预览失败：{preview.Error}";
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"预览支持包失败：{message}");

    /// <summary>写入用户指定路径；只写之前一次预览的脱敏文本，取消与失败均零写入。</summary>
    public async Task<string?> SaveSupportPackageAsync(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            SupportPackageStatusText = "未选择保存位置，未写入任何文件";
            return "取消";
        }

        return await _runner.RunAsync(
            "保存脱敏支持包",
            async () =>
            {
                if (_diagnosticsPanel.PendingSupportPreview is not { Succeeded: true } preview)
                {
                    SupportPackageStatusText = "还没有可保存的支持包预览，请先点击“预览支持包”";
                    return "无预览";
                }

                var result = await Task.Run(() => _diagnosticsPanel.ExportSupportPackage(targetPath, preview));
                SupportPackageStatusText = result.Succeeded
                    ? $"脱敏支持包已保存：{targetPath}"
                    : $"保存支持包失败：{result.Error}";
                return result.Succeeded ? null : result.Error;
            },
            NotifyCommands,
            failureMessage: message => $"保存支持包失败：{message}");
    }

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
                _diagnosticsPanel.SetHealthReport(await Task.Run(_diagnosticsPanel.ProbeHealth));
                RenderHealthLines();
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"系统体检失败：{message}");

    /// <summary>体检文本按最后一次报告重画（脱敏开关切换只重画不重查）。</summary>
    private void RenderHealthLines()
    {
        HealthLines = _diagnosticsPanel.RenderHealthLines(MaskSensitiveInfo);
    }

    /// <summary>体检卡片的自由文本脱敏委托（DIAG-01 同一实现，数据目录 / 用户名与诊断报告同源）。</summary>
    private Func<string?, string?> BuildHealthMask() => _diagnosticsPanel.BuildHealthMask(MaskSensitiveInfo);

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

                await Task.Run(() => _diagnosticsPanel.ReportExport.Save(targetPath, text));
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
                var (_, plan) = await Task.Run(_diagnosticsPanel.DiagnoseAndBuildPlan);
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
                if (_diagnosticsPanel.PendingPlan is null)
                {
                    LastMessage = "没有待执行的修复计划，请先点击“诊断并生成修复计划”";
                    return null;
                }

                var selectedIds = RepairItems.Where(r => r.IsSelected).Select(r => r.Source.Id).ToList();
                var result = await Task.Run(() => _diagnosticsPanel.ExecuteRepair(selectedIds));

                // 复检（闭环最后一步）：上方报告区立即反映修复后的真实状态，失败项不会被报告掩盖。
                await Task.Run(_diagnosticsPanel.GetReport);
                RenderReport();

                RepairResultText = _diagnosticsPanel.BuildRepairResultSummary(result, MaskSensitiveInfo);
                ClearPendingPlan();
                LastMessage = result.HasFailures
                    ? "部分修复失败：失败项的目标保持原样，可重新生成修复计划后重试"
                    : "所选修复已执行完成，已自动复检";
                _diagnosticsPanel.LogRepair(result);
                return null;
            },
            NotifyCommands,
            failureMessage: message => $"执行修复失败：{message}",
            isSystemWrite: true);

    private bool CanRun() => !IsBusy;

    private bool CanConfirm() => CanConfirmClean && !IsBusy;

    /// <summary>两个清理命令只差"是否忽略占用"这一项用户确认；两者都只预览，删除需另行确认。</summary>
    private async Task CleanCrossCoreAsync(bool ignoreRunningProcesses)
    {
        var requestVersion = Interlocked.Increment(ref _crossRequestVersion);
        Volatile.Write(ref _activeCrossPreviewVersion, requestVersion);
        var manual = string.IsNullOrWhiteSpace(ManualPathInput) ? null : ManualPathInput.Trim();
        ClearPendingConfirmation();
        CanIgnoreRunning = false;

        try
        {
            await _runner.RunAsync(
                ignoreRunningProcesses ? "清理 Cross（忽略占用重试）" : "清理英雄联盟 Cross 文件夹",
                async () =>
                {
                    if (requestVersion != Volatile.Read(ref _crossRequestVersion))
                    {
                        return null;
                    }

                    var request = new CrossCleanRequest
                    {
                        ManualInstallPath = manual,
                        IgnoreRunningProcesses = ignoreRunningProcesses,
                    };
                    var result = await Task.Run(() => _crossCleaner.Clean(request));
                    if (requestVersion != Volatile.Read(ref _crossRequestVersion))
                    {
                        return null;
                    }

                    ApplyCrossResult(result, request);
                    return null;
                },
                NotifyCommands,
                isSystemWrite: true);
        }
        finally
        {
            Interlocked.CompareExchange(ref _activeCrossPreviewVersion, 0, requestVersion);
        }
    }

    private void NotifyCommands()
    {
        CommandRefresh.Notify(
            CleanCrossCommand,
            CleanCrossIgnoreRunningCommand,
            ConfirmCleanCommand,
            GenerateDiagnosticsCommand,
            Recovery.InspectRecoveryCommand,
            PreviewSupportPackageCommand,
            RunHealthCheckCommand,
            DiagnoseAndPlanCommand,
            ExecuteRepairCommand);
        Deployment.NotifyCommands();
        Compatibility.NotifyCommands();
        Snapshots?.NotifyCommands();
        Backups?.NotifyCommands();
    }

    partial void OnIsBusyChanged(bool value)
    {
        Snapshots?.NotifyBusyChanged(value);
        Backups?.NotifyBusyChanged(value);
    }

    private void RenderReport() => ReportText = _diagnosticsPanel.RenderReport(MaskSensitiveInfo);

    /// <summary>计划落地为可勾选行（默认全部未勾选 —— 不自动修复）；旧执行结果随新计划过期。</summary>
    private void ApplyPlan(SystemChangePlan plan)
    {
        RepairItems = _diagnosticsPanel.BuildRepairRows(
            plan, MaskSensitiveInfo, () => ExecuteRepairCommand.NotifyCanExecuteChanged());
        RepairFindingsText = _diagnosticsPanel.RenderRepairFindings(plan, MaskSensitiveInfo);
        RepairResultText = string.Empty;
        LastMessage = _diagnosticsPanel.BuildPlanSummary(plan);
        _diagnosticsPanel.LogPlan(plan);
    }

    /// <summary>计划已消费（执行完成）：清空待确认状态，执行结果保留在结果区。</summary>
    private void ClearPendingPlan()
    {
        _diagnosticsPanel.ClearPendingPlan();
        RepairItems = [];
        RepairFindingsText = string.Empty;
    }

    /// <summary>脱敏开关只影响呈现：按最后一次的计划重画各行与建议，不重新查询。</summary>
    private void RenderRepairPlanTexts()
    {
        if (_diagnosticsPanel.PendingPlan is null)
        {
            return;
        }

        foreach (var row in RepairItems)
        {
            row.RenderText(RepairPlanText.DescribeItem(row.Source, BuildMask()));
        }

        RepairFindingsText = _diagnosticsPanel.RenderRepairFindings(_diagnosticsPanel.PendingPlan, MaskSensitiveInfo);
    }

    /// <summary>自由文本脱敏委托（DIAG-01 同一实现）：开 = 替换数据目录 / 路径 / 用户名，关 = 恒等。</summary>
    private Func<string?, string?> BuildMask() => _diagnosticsPanel.BuildMask(MaskSensitiveInfo);

    private void ApplyCrossResult(CrossCleanResult result, CrossCleanRequest request)
    {
        if (result.RequiresConfirmation)
        {
            _pendingCrossRequest = request with { ExpectedCrossPath = result.CrossPath };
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
            parts.Add($"{result.UnreadableItems.Count} 项无法读取");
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
