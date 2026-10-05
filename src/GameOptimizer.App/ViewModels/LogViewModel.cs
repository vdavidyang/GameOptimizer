using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.IO;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>日志页 ViewModel（P5）：展示 gui.log / worker.log 尾部内容，支持刷新与打开日志目录。</summary>
public partial class LogViewModel : ObservableObject
{
    /// <summary>一次展示的最大行数（日志文件可能很大，只取尾部）。</summary>
    public const int MaxLines = 400;

    private readonly IGameDataLocations _locations;
    private readonly UiBusyTracker _tracker;
    private readonly ILogger<LogViewModel> _logger;

    public LogViewModel(IGameDataLocations locations, UiBusyTracker tracker, ILogger<LogViewModel> logger)
    {
        _locations = locations;
        _tracker = tracker;
        _logger = logger;
    }

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>0 = GUI 日志，1 = Worker 日志。</summary>
    [ObservableProperty]
    public partial int SelectedLogIndex { get; set; } = -1;

    [ObservableProperty]
    public partial string LogPathText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string LogContent { get; set; } = "选择日志来源后加载…";

    partial void OnSelectedLogIndexChanged(int value) => _ = LoadSelectedAsync();

    [RelayCommand]
    private async Task LoadSelectedAsync()
    {
        if (SelectedLogIndex < 0)
        {
            return;
        }

        var path = SelectedLogIndex == 1 ? _locations.WorkerLogPath : _locations.GuiLogPath;
        LogPathText = path;

        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        using (_tracker.Begin())
        {
            try
            {
                LogContent = await Task.Run(() => ReadTail(path, MaxLines));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "读取日志失败：{Path}", path);
                LogContent = $"读取日志失败：{ex.Message}";
            }
            finally
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>打开日志所在目录（资源管理器）。</summary>
    [RelayCommand]
    private void OpenLogDirectory()
    {
        try
        {
            Directory.CreateDirectory(_locations.LogsDirectory);
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{_locations.LogsDirectory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "打开日志目录失败");
            LogContent = $"打开日志目录失败：{ex.Message}";
        }
    }

    /// <summary>读取日志尾部（FileShare.ReadWrite 允许与文件日志的并发写入）。</summary>
    private static string ReadTail(string path, int maxLines)
    {
        if (!File.Exists(path))
        {
            return "（日志文件尚不存在）";
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        var lines = new Queue<string>(maxLines + 1);
        while (reader.ReadLine() is { } line)
        {
            if (lines.Count >= maxLines)
            {
                lines.Dequeue();
            }

            lines.Enqueue(line);
        }

        return lines.Count == 0 ? "（日志文件为空）" : string.Join(Environment.NewLine, lines);
    }
}
