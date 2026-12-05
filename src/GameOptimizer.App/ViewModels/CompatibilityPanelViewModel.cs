using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.Compatibility;
using GameOptimizer.Core.Diagnostics;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>Read-only FEAT-40 panel; preview and export share the same rendered text.</summary>
public partial class CompatibilityPanelViewModel : ObservableObject
{
    private readonly ICompatibilityReportService _service;
    private readonly DiagnosticsReportExporter _exporter;
    private readonly ExclusiveOperationRunner _runner;
    private readonly Func<bool> _isPageBusy;
    private readonly Action _notifyPageCommands;
    private readonly Func<bool> _isMasked;
    private readonly string _dataDirectory;
    private readonly string _userName;
    private readonly ILogger _logger;
    private CompatibilityReport? _report;
    private string? _previewContext;

    internal CompatibilityPanelViewModel(
        ICompatibilityReportService service,
        DiagnosticsReportExporter exporter,
        ExclusiveOperationRunner runner,
        Func<bool> isPageBusy,
        Action notifyPageCommands,
        Func<bool> isMasked,
        string dataDirectory,
        string userName,
        ILogger logger)
    {
        _service = service;
        _exporter = exporter;
        _runner = runner;
        _isPageBusy = isPageBusy;
        _notifyPageCommands = notifyPageCommands;
        _isMasked = isMasked;
        _dataDirectory = dataDirectory;
        _userName = userName;
        _logger = logger;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    public partial string PreviewText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public bool HasPreview => PreviewText.Length > 0;

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task PreviewAsync() =>
        await _runner.RunAsync(
            "预览兼容性报告",
            async () =>
            {
                _report = await Task.Run(_service.Generate);
                Render();
                StatusText = _report.DiagnosticsAvailable
                    ? $"预览完成：{_report.Findings.Count} 个兼容性条目；确认前不会写入文件。"
                    : $"预览完成，但诊断不可用：{_report.DiagnosticsError}";
                return null;
            },
            _notifyPageCommands,
            failureMessage: message => $"预览兼容性报告失败：{message}");

    public async Task<string?> SaveAsync(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            StatusText = "未选择保存位置，未写入任何文件";
            return "取消";
        }

        return await _runner.RunAsync(
            "保存兼容性报告",
            async () =>
            {
                if (_report is null || PreviewText.Length == 0 || _previewContext != ContextKey())
                {
                    StatusText = "还没有当前设置下的兼容性报告预览，请先重新预览";
                    return "无预览";
                }

                await Task.Run(() => _exporter.Save(targetPath, PreviewText));
                StatusText = $"兼容性报告已保存：{targetPath}";
                return null;
            },
            _notifyPageCommands,
            failureMessage: message => $"保存兼容性报告失败：{message}");
    }

    internal void InvalidatePreview()
    {
        if (_report is null && PreviewText.Length == 0)
        {
            return;
        }

        PreviewText = string.Empty;
        _previewContext = null;
        StatusText = "脱敏设置已改变，请重新预览兼容性报告";
        _notifyPageCommands();
    }

    internal void NotifyCommands() => CommandRefresh.Notify(PreviewCommand);

    private bool CanRun() => !_isPageBusy();

    private void Render()
    {
        if (_report is null)
        {
            PreviewText = string.Empty;
            _previewContext = null;
            return;
        }

        PreviewText = CompatibilityReportText.Build(_report, _isMasked(), _dataDirectory, _userName);
        _previewContext = ContextKey();
        _logger.LogInformation("兼容性报告预览完成：{Findings} 个条目", _report.Findings.Count);
    }

    private string ContextKey() => _isMasked() ? "masked" : "plain";
}
