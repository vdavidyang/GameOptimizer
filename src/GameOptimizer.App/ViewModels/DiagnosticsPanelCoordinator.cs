using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Health;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Repair;
using GameOptimizer.Core.Support;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// Tools 页诊断 / 体检 / 修复 / 支持包区块的编排状态（MAINT-27）。
///
/// The page ViewModel keeps the public binding surface and the shared busy gate;
/// this coordinator owns the diagnostic facts, render transforms, and repair-plan
/// state.  It has no second system-access path and never performs a write itself.
/// </summary>
internal sealed class DiagnosticsPanelCoordinator
{
    private readonly IDiagnosticsService _diagnostics;
    private readonly DiagnosticsReportExporter _reportExport;
    private readonly HealthRepairService _healthRepair;
    private readonly SystemHealthCheckService _systemHealth;
    private readonly SupportPackageService _supportPackage;
    private readonly string _dataDirectory;
    private readonly string _userName;
    private readonly ILogger _logger;

    public DiagnosticsPanelCoordinator(
        IDiagnosticsService diagnostics,
        DiagnosticsReportExporter reportExport,
        HealthRepairService healthRepair,
        SystemHealthCheckService systemHealth,
        SupportPackageService supportPackage,
        IGameDataLocations locations,
        ILogger logger)
    {
        _diagnostics = diagnostics;
        _reportExport = reportExport;
        _healthRepair = healthRepair;
        _systemHealth = systemHealth;
        _supportPackage = supportPackage;
        _dataDirectory = locations.DataDirectory;
        _userName = Environment.UserName;
        _logger = logger;
    }

    public DiagnosticsReport? LastReport { get; private set; }

    public SystemChangePlan? PendingPlan { get; private set; }

    public SupportPackagePreview? PendingSupportPreview { get; private set; }

    public DiagnosticsReport GetReport()
    {
        LastReport = _diagnostics.GetReport();
        return LastReport;
    }

    public (DiagnosticsReport Report, SystemChangePlan Plan) DiagnoseAndBuildPlan()
    {
        var report = GetReport();
        var plan = _healthRepair.BuildPlan(report);
        PendingPlan = plan;
        return (report, plan);
    }

    public SupportPackagePreview PreviewSupportPackage()
    {
        PendingSupportPreview = _supportPackage.Preview();
        return PendingSupportPreview;
    }

    public SupportPackageExportResult ExportSupportPackage(string targetPath, SupportPackagePreview preview) =>
        _supportPackage.Export(targetPath, preview);

    public SystemHealthReport ProbeHealth() => _systemHealth.Probe();

    public string RenderReport(bool mask) => LastReport is null
        ? string.Empty
        : DiagnosticsReportText.Build(LastReport, mask);

    public IReadOnlyList<string> RenderHealthLines(bool mask)
    {
        if (LastHealthReport is null)
        {
            return [];
        }

        return SystemHealthText.BuildLines(LastHealthReport, BuildHealthMask(mask));
    }

    public SystemHealthReport? LastHealthReport { get; private set; }

    public void SetHealthReport(SystemHealthReport report) => LastHealthReport = report;

    public Func<string?, string?> BuildHealthMask(bool mask) => mask
        ? raw => DiagnosticsReportText.MaskFreeText(raw, _dataDirectory, _userName)
        : static raw => raw;

    public Func<string?, string?> BuildMask(bool mask) => mask
        ? raw => DiagnosticsReportText.MaskFreeText(
            raw,
            LastReport?.DataDirectory ?? _dataDirectory,
            LastReport?.UserName ?? _userName)
        : static raw => raw;

    public IReadOnlyList<RepairItemRow> BuildRepairRows(
        SystemChangePlan plan,
        bool mask,
        Action notifyCanExecuteChanged)
    {
        PendingPlan = plan;
        return plan.Items
            .Select(item => new RepairItemRow(
                item,
                RepairPlanText.DescribeItem(item, BuildMask(mask)),
                notifyCanExecuteChanged))
            .ToList();
    }

    public string RenderRepairFindings(SystemChangePlan plan, bool mask) => plan.Findings.Count == 0
        ? string.Empty
        : string.Join(Environment.NewLine, plan.Findings.Select(f => "• " + RepairPlanText.DescribeFinding(f, BuildMask(mask))));

    public void RerenderRepairRows(IReadOnlyList<RepairItemRow> rows, bool mask)
    {
        if (PendingPlan is null)
        {
            return;
        }

        foreach (var row in rows)
        {
            row.RenderText(RepairPlanText.DescribeItem(row.Source, BuildMask(mask)));
        }
    }

    public SystemRepairExecutionResult ExecuteRepair(IReadOnlyList<string> selectedIds)
    {
        if (PendingPlan is null)
        {
            return new SystemRepairExecutionResult([]);
        }

        var result = _healthRepair.Execute(PendingPlan, selectedIds);
        PendingPlan = null;
        return result;
    }

    public string BuildRepairResultSummary(SystemRepairExecutionResult result, bool mask) =>
        RepairPlanText.BuildResultSummary(result, BuildMask(mask));

    public string BuildPlanSummary(SystemChangePlan plan) => RepairPlanText.BuildPlanSummary(plan);

    public void ClearPendingPlan() => PendingPlan = null;

    public DiagnosticsReportExporter ReportExport => _reportExport;

    public void LogPlan(SystemChangePlan plan) => _logger.LogInformation(
        "健康中心生成修复计划：可自动修复 {Items} 项，需手工处置 {Findings} 项",
        plan.Items.Count, plan.Findings.Count);

    public void LogRepair(SystemRepairExecutionResult result) => _logger.LogInformation(
        "健康中心修复执行完成：成功 {Succeeded} 项，失败 {Failed} 项",
        result.Items.Count(i => i.Succeeded), result.Items.Count(i => !i.Succeeded));
}
