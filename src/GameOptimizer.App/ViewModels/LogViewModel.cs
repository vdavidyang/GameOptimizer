using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Logging;
using Microsoft.Extensions.Logging;

namespace GameOptimizer.App.ViewModels;

/// <summary>
/// 日志页 ViewModel（P5）：展示 gui.log / worker.log 尾部内容，支持刷新与打开日志目录。
/// FEAT-26：级别 / 关键字过滤是**纯客户端重画** —— 过滤发生在已读尾部上（Core 纯函数
/// <see cref="LogLineFilter"/>），切换过滤不重新读文件，日志文件格式与读取路径零改动。
/// </summary>
public partial class LogViewModel : ObservableObject
{
    /// <summary>一次展示的最大行数（日志文件可能很大，只取尾部）。</summary>
    public const int MaxLines = 400;

    private readonly IGameDataLocations _locations;
    private readonly ILogger<LogViewModel> _logger;
    private readonly ExclusiveOperationRunner _runner;
    private readonly Func<string, int, IReadOnlyList<string>> _tailReader;
    private IReadOnlyList<string> _rawLines = [];
    private int _requestedVersion;

    public LogViewModel(
        IGameDataLocations locations,
        UiBusyTracker tracker,
        ILogger<LogViewModel> logger,
        Func<string, int, IReadOnlyList<string>>? tailReader = null)
    {
        _locations = locations;
        _logger = logger;
        _tailReader = tailReader ?? ReadTail;
        _runner = new ExclusiveOperationRunner(tracker, logger, () => IsBusy, value => IsBusy = value, _ => { });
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

    /// <summary>级别筛选（FEAT-26）：0 = 全部级别，1 = [INFO] 及以上，2 = [WARN] 及以上，3 = [ERROR] 及以上。</summary>
    [ObservableProperty]
    public partial int SelectedLevelIndex { get; set; }

    /// <summary>关键字筛选（FEAT-26）：大小写不敏感的整行包含匹配。</summary>
    [ObservableProperty]
    public partial string KeywordFilter { get; set; } = string.Empty;

    /// <summary>筛选状态行（FEAT-26）：已显示行数与当前条件；复制反馈也在此呈现（工具页 LastMessage 同型）。</summary>
    [ObservableProperty]
    public partial string FilterSummaryText { get; set; } = string.Empty;

    partial void OnSelectedLogIndexChanged(int value) => _ = LoadSelectedAsync();

    partial void OnSelectedLevelIndexChanged(int value) => ApplyFilters();

    partial void OnKeywordFilterChanged(string value) => ApplyFilters();

    [RelayCommand]
    private async Task LoadSelectedAsync()
    {
        if (SelectedLogIndex < 0)
        {
            return;
        }

        var index = SelectedLogIndex;
        var version = ++_requestedVersion;
        var path = index == 1 ? _locations.WorkerLogPath : _locations.GuiLogPath;

        // 请求序号 + 最新选中源双重核对：快速切换 A→B 时，A 晚到的读取结果或失败文案不得覆盖 B 的
        // 路径与内容；若 B 因 A 在途被忙碌门拒绝，A 结束后由下方尾调用补读最新选中源。
        await _runner.RunAsync($"读取日志（{path}）", async () =>
        {
            try
            {
                var lines = await Task.Run(() => _tailReader(path, MaxLines));
                if (version != Volatile.Read(ref _requestedVersion) || SelectedLogIndex != index)
                {
                    return null;
                }

                LogPathText = path;
                _rawLines = lines;
                ApplyFilters();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取日志失败：{Path}", path);
                if (version == Volatile.Read(ref _requestedVersion) && SelectedLogIndex == index)
                {
                    _rawLines = [];
                    FilterSummaryText = string.Empty;
                    LogPathText = path;
                    LogContent = $"读取日志失败：{ex.Message}";
                }
            }

            return null;
        });

        if (version != Volatile.Read(ref _requestedVersion))
        {
            await LoadSelectedAsync();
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

    /// <summary>
    /// 按当前筛选条件重画（FEAT-26）：不重新读文件。"日志文件尚不存在 / 为空"的哨兵单行
    /// 不是日志行，不过滤直接呈现；筛选后的行数与条件在 <see cref="FilterSummaryText"/> 如实标注。
    /// </summary>
    private void ApplyFilters()
    {
        if (_rawLines.Count == 0)
        {
            return;
        }

        var sentinelOnly = _rawLines.Count == 1
            && _rawLines[0] is "日志文件尚不存在" or "日志文件为空";
        var criteria = SelectedLevelIndex switch
        {
            1 => new LogLineFilterCriteria { MinimumLevel = LogLevel.Information, Keyword = KeywordFilter },
            2 => new LogLineFilterCriteria { MinimumLevel = LogLevel.Warning, Keyword = KeywordFilter },
            3 => new LogLineFilterCriteria { MinimumLevel = LogLevel.Error, Keyword = KeywordFilter },
            _ => new LogLineFilterCriteria { MinimumLevel = LogLevel.Trace, Keyword = KeywordFilter },
        };
        var filtered = sentinelOnly ? _rawLines : LogLineFilter.Apply(_rawLines, criteria);
        LogContent = string.Join(Environment.NewLine, filtered);
        FilterSummaryText = DescribeFilterSummary(filtered.Count);
    }

    /// <summary>筛选状态文案：显示行数（筛选时 N / M）与当前条件；无条件时说明"显示全部"。</summary>
    private string DescribeFilterSummary(int shownCount)
    {
        if (_rawLines.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(2)
        {
            SelectedLevelIndex switch
            {
                1 => "[INFO] 及以上",
                2 => "[WARN] 及以上",
                3 => "[ERROR] 及以上",
                _ => string.Empty,
            },
        };
        if (!string.IsNullOrEmpty(KeywordFilter))
        {
            parts.Add($"关键字 \"{KeywordFilter}\"");
        }

        parts.RemoveAll(string.IsNullOrEmpty);
        var condition = parts.Count == 0 ? "显示全部" : string.Join(" · ", parts);
        return SelectedLevelIndex == 0 && string.IsNullOrEmpty(KeywordFilter)
            ? $"已加载 {shownCount} / {MaxLines} 行（{condition}）"
            : $"已显示 {shownCount} / {_rawLines.Count} 行（{condition}）";
    }

    /// <summary>
    /// 从文件末尾分块回溯读取尾部（FileShare.ReadWrite 允许与文件日志的并发写入），
    /// 不把大日志从字节 0 全量扫一遍；跨块边界截断的首个不完整行丢弃，避免中文多字节字符乱码。
    /// </summary>
    private static IReadOnlyList<string> ReadTail(string path, int maxLines)
    {
        if (!File.Exists(path))
        {
            return ["日志文件尚不存在"];
        }

        const long initialWindow = 256 * 1024;
        const long maxWindow = 8 * 1024 * 1024;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        if (length == 0)
        {
            return ["日志文件为空"];
        }

        var window = Math.Min(length, initialWindow);
        string tailText;
        while (true)
        {
            var start = length - window;
            var toRead = (int)window;
            stream.Seek(start, SeekOrigin.Begin);
            var buffer = new byte[toRead];
            var read = 0;
            while (read < toRead)
            {
                var n = stream.Read(buffer, read, toRead - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            tailText = Encoding.UTF8.GetString(buffer, 0, read);
            if (start > 0)
            {
                var firstNewline = tailText.IndexOf('\n');
                tailText = firstNewline >= 0 ? tailText[(firstNewline + 1)..] : string.Empty;
            }
            else if (tailText.Length > 0 && tailText[0] == '\uFEFF')
            {
                tailText = tailText[1..];
            }

            var newlineCount = tailText.Count(ch => ch == '\n');
            if (start == 0 || window >= maxWindow || newlineCount > maxLines)
            {
                break;
            }

            window = Math.Min(length, window * 2);
        }

        var allLines = tailText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var lineCount = allLines.Length > 0 && allLines[^1].Length == 0 ? allLines.Length - 1 : allLines.Length;
        var skip = Math.Max(0, lineCount - maxLines);
        var tail = new List<string>(Math.Max(0, lineCount - skip));
        for (var i = skip; i < lineCount; i++)
        {
            tail.Add(allLines[i]);
        }

        return tail.Count == 0 ? ["日志文件为空"] : tail;
    }
}
