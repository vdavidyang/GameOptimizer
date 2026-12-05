using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using GameOptimizer.Core.Diagnostics;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Events;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Operations;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Support;

/// <summary>
/// 脱敏支持包导出（FEAT-39）。预览和确认写入共享同一份内存文本，避免用户审阅的内容与最终文件
/// 不一致；系统状态只读，目标文件通过 <see cref="AtomicTextFileWriter"/> 原子替换。
/// </summary>
public sealed class SupportPackageService
{
    public const int CurrentSchemaVersion = 1;
    public const int MaxLogLinesPerFile = 200;
    public const int MaxEvents = 500;

    public static IReadOnlyList<SupportPackageRedactionRule> DefaultRedactionRules { get; } =
    [
        SupportPackageRedactionRule.UserName,
        SupportPackageRedactionRule.AbsolutePath,
        SupportPackageRedactionRule.ProcessId,
        SupportPackageRedactionRule.InstallRoot,
        SupportPackageRedactionRule.WorkerPath,
        SupportPackageRedactionRule.MachineIdentifier,
        SupportPackageRedactionRule.Token,
    ];

    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static readonly Regex AbsolutePathPattern = new(
        @"(?i)(?<![A-Za-z0-9])(?:[A-Za-z]:\\|\\\\)[^\r\n""'*?<>|：，。；、！？（）]+",
        RegexOptions.Compiled);
    private static readonly Regex PidPattern = new(
        @"(?i)(?<key>\b(?:pid|processid|process_id)\b)(?<separator>\s*[:=]?\s*)[0-9]+\b",
        RegexOptions.Compiled);
    private static readonly Regex TokenPattern = new(
        @"(?i)(?<key>\b(?:token|apikey|api_key|secret|password|passwd)\b)(?<separator>\s*[:=]\s*)(?:""[^""\r\n]*""|'[^'\r\n]*'|[^\s,;}]*)",
        RegexOptions.Compiled);

    private readonly IDiagnosticsService _diagnostics;
    private readonly IGameSettingsStore _settingsStore;
    private readonly IGameDataLocations _locations;
    private readonly IOptimizationEventLog? _eventLog;
    private readonly AtomicTextFileWriter _writer;
    private readonly string _userName;
    private readonly string _machineName;

    public SupportPackageService(
        IDiagnosticsService diagnostics,
        IGameSettingsStore settingsStore,
        IGameDataLocations locations,
        IOptimizationEventLog? eventLog = null)
        : this(diagnostics, settingsStore, locations, eventLog, new AtomicTextFileWriter())
    {
    }

    internal SupportPackageService(
        IDiagnosticsService diagnostics,
        IGameSettingsStore settingsStore,
        IGameDataLocations locations,
        IOptimizationEventLog? eventLog,
        AtomicTextFileWriter writer)
    {
        _diagnostics = diagnostics;
        _settingsStore = settingsStore;
        _locations = locations;
        _eventLog = eventLog;
        _writer = writer;
        _userName = Environment.UserName;
        _machineName = Environment.MachineName;
    }

    /// <summary>
    /// 读取诊断、配置、日志尾部和事件尾部并生成预览。配置不可用或日志不可读时不返回可确认文本，
    /// 因而调用方不可能把展示回退值误分享成支持包。
    /// </summary>
    public SupportPackagePreview Preview()
    {
        var generatedAt = DateTimeOffset.Now;
        var version = ProductVersion.Resolve();

        SettingsLoadResult settings;
        try
        {
            settings = _settingsStore.Load();
        }
        catch (Exception ex)
        {
            return SupportPackagePreview.Failed($"配置读取失败：{ex.Message}", generatedAt, version, SettingsLoadReasonCode.ReadFailed);
        }

        if (!settings.CanApplyToSystem)
        {
            return SupportPackagePreview.Failed(
                $"配置不可作为支持包依据（{settings.Outcome.Describe()}：{settings.FallbackReason}）",
                generatedAt,
                version,
                settings.EffectiveReasonCode);
        }

        DiagnosticsReport report;
        try
        {
            report = _diagnostics.GetReport();
        }
        catch (Exception ex)
        {
            return SupportPackagePreview.Failed($"诊断报告读取失败：{ex.Message}", generatedAt, version);
        }

        IReadOnlyList<string> guiLines;
        IReadOnlyList<string> workerLines;
        try
        {
            guiLines = ReadLogTail(_locations.GuiLogPath, MaxLogLinesPerFile);
            workerLines = ReadLogTail(_locations.WorkerLogPath, MaxLogLinesPerFile);
        }
        catch (Exception ex)
        {
            return SupportPackagePreview.Failed($"日志读取失败：{ex.Message}", generatedAt, version);
        }

        IReadOnlyList<OptimizationEvent> events;
        try
        {
            events = _eventLog?.ReadRecent(MaxEvents) ?? [];
        }
        catch (Exception ex)
        {
            return SupportPackagePreview.Failed($"优化事件读取失败：{ex.Message}", generatedAt, version);
        }

        var redactor = new Redactor(_locations.DataDirectory, _userName, _machineName, report.Worker.Value?.ExePath);
        var content = BuildContent(report, settings, guiLines, workerLines, events, redactor, generatedAt);
        return new SupportPackagePreview(
            true,
            null,
            content,
            generatedAt,
            version,
            CurrentSchemaVersion,
            ["metadata", "configuration-summary", "diagnostics", "subscriptions", "worker-callbacks", "logs", "optimization-events"],
            guiLines.Count + workerLines.Count,
            events.Count,
            settings.Settings.Games.Count,
            settings.Settings.AntiCheat.Count,
            DefaultRedactionRules)
        {
            EventStartAt = events.Count == 0 ? null : events.Min(item => item.Timestamp),
            EventEndAt = events.Count == 0 ? null : events.Max(item => item.Timestamp),
        };
    }

    /// <summary>只接受成功且未修改的预览文本；写失败由原子写入器清理临时文件并保留旧目标。</summary>
    public SupportPackageExportResult Export(string targetPath, SupportPackagePreview preview)
    {
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return SupportPackageExportResult.Fail("未选择支持包保存位置", SupportPackageExportReasonCode.InvalidTarget);
        }

        if (!preview.Succeeded || string.IsNullOrEmpty(preview.Content))
        {
            return SupportPackageExportResult.Fail(preview.Error ?? "支持包预览不可用，未写入文件", SupportPackageExportReasonCode.PreviewUnavailable);
        }

        try
        {
            _writer.Write(targetPath, preview.Content, Utf8NoBom);
            return SupportPackageExportResult.Ok(targetPath);
        }
        catch (Exception ex)
        {
            return SupportPackageExportResult.Fail(ex.Message);
        }
    }

    private string BuildContent(
        DiagnosticsReport report,
        SettingsLoadResult settings,
        IReadOnlyList<string> guiLines,
        IReadOnlyList<string> workerLines,
        IReadOnlyList<OptimizationEvent> events,
        Redactor redactor,
        DateTimeOffset generatedAt)
    {
        var builder = new StringBuilder();
        builder.AppendLine("GameOptimizer 脱敏支持包");
        builder.AppendLine($"schemaVersion: {CurrentSchemaVersion}");
        builder.AppendLine($"version: {redactor.Mask(report.Version)}");
        builder.AppendLine($"generatedAt: {generatedAt.ToUniversalTime():O}");
        builder.AppendLine("privacy: 本地生成；未联网、未上传、未修改系统状态");
        builder.AppendLine("redactionRules: username, absolute-path, pid, install-root, worker-path, machine-id, token");

        Section(builder, "metadata");
        builder.AppendLine($"reportUser: {SupportPackageRedactor.MaskedText}");
        builder.AppendLine($"elevated: {report.IsElevated}");
        builder.AppendLine($"dataDirectory: {SupportPackageRedactor.MaskedText}");

        Section(builder, "configuration-summary");
        builder.AppendLine($"outcome: {settings.Outcome}");
        builder.AppendLine($"reasonCode: {settings.EffectiveReasonCode}");
        if (!string.IsNullOrWhiteSpace(settings.FallbackReason))
        {
            builder.AppendLine($"fallbackReason: {redactor.Mask(settings.FallbackReason)}");
        }
        foreach (var warning in settings.Warnings)
        {
            builder.AppendLine($"warning: {redactor.Mask(warning)}");
        }
        builder.AppendLine($"games: {settings.Settings.Games.Count}");
        builder.AppendLine($"antiCheat: {settings.Settings.AntiCheat.Count}");
        builder.AppendLine("gameKeys: " + string.Join(", ", settings.Settings.Games.Select(game => redactor.Mask(game.Process))));
        builder.AppendLine("antiCheatKeys: " + string.Join(", ", settings.Settings.AntiCheat.Select(item => redactor.Mask(item.Process))));

        Section(builder, "diagnostics");
        builder.AppendLine($"system: {DescribeSection(report.System, redactor)}");
        builder.AppendLine($"powerSupply: {DescribeSection(report.PowerSupply, redactor)}");
        builder.AppendLine($"processorTopology: {DescribeSection(report.ProcessorTopology, redactor)}");
        builder.AppendLine($"powerPlan: {DescribePowerPlan(report.PowerPlan, redactor)}");
        builder.AppendLine($"worker: {DescribeWorker(report.Worker, redactor)}");
        builder.AppendLine($"dataDirectoryAcl: {report.DataDirectoryAcl.Hardened}");
        builder.AppendLine($"settings: {DescribeSection(report.Settings, redactor)}; code={report.Settings.ReasonCode}");

        Section(builder, "subscriptions");
        AppendSubscription(builder, "antiCheat", report.AntiCheatWmi, redactor);
        AppendSubscription(builder, "gameAffinity", report.GameAffinityWmi, redactor);
        AppendSubscription(builder, "gameExit", report.GameExitWmi, redactor);
        AppendSubscription(builder, "gameLaunch", report.GameLaunchWmi, redactor);

        Section(builder, "worker-callbacks");
        if (_eventLog is null)
        {
            builder.AppendLine("status: unavailable (event source not configured)");
        }
        else
        {
            builder.AppendLine($"eventsRead: {events.Count}");
            builder.AppendLine(events.Count == 0
                ? "eventRange: none"
                : $"eventRange: {events.Min(item => item.Timestamp).ToUniversalTime():O} - {events.Max(item => item.Timestamp).ToUniversalTime():O}");
            foreach (var group in events.GroupBy(item => item.Operation, StringComparer.Ordinal))
            {
                builder.AppendLine($"{redactor.Mask(group.Key)}: events={group.Count()}, succeeded={group.Count(item => item.Status == OperationStatus.Succeeded)}");
            }
        }

        Section(builder, "logs");
        AppendLog(builder, "gui.log", guiLines, redactor);
        AppendLog(builder, "worker.log", workerLines, redactor);

        Section(builder, "optimization-events");
        if (events.Count == 0)
        {
            builder.AppendLine("(no readable events in the selected tail)");
        }
        else
        {
            foreach (var entry in events)
            {
                builder.AppendLine(string.Join(" | ",
                    entry.Timestamp.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                    redactor.Mask(entry.Operation),
                    redactor.Mask(entry.Target),
                    "pid=" + SupportPackageRedactor.MaskedText,
                    entry.Status.ToString(),
                    entry.Explanation?.Reason.ToString() ?? "unknown"));
            }
        }

        return builder.ToString().TrimEnd() + Environment.NewLine;
    }

    private static void Section(StringBuilder builder, string name)
    {
        builder.AppendLine();
        builder.AppendLine($"[{name}]");
    }

    private static void AppendSubscription(StringBuilder builder, string name, WmiSubscriptionState state, Redactor redactor)
    {
        builder.AppendLine($"{name}: querySucceeded={state.QuerySucceeded}, completeness={state.ContentCompleteness ?? state.Completeness}, parts={state.DescribeParts()}");
        if (!state.QuerySucceeded)
        {
            builder.AppendLine($"{name}.error: {redactor.Mask(state.Error ?? "unknown")}");
        }
    }

    private static void AppendLog(StringBuilder builder, string name, IReadOnlyList<string> lines, Redactor redactor)
    {
        builder.AppendLine($"{name}: {lines.Count} lines");
        foreach (var line in lines)
        {
            builder.AppendLine(redactor.Mask(line));
        }
    }

    private static string DescribeSection<T>(DiagnosticsSection<T> section, Redactor redactor) where T : class =>
        section.QuerySucceeded ? "ok" : $"unavailable: {redactor.Mask(section.Error ?? "unknown")}";

    private static string DescribePowerPlan(PowerPlanStatus plan, Redactor redactor) =>
        !plan.QuerySucceeded ? $"unavailable: {redactor.Mask(plan.Error ?? "unknown")}" : plan.Exists ? $"exists, active={plan.IsActive}" : "absent";

    private static string DescribeWorker(DiagnosticsSection<WorkerDiagnostics> section, Redactor redactor) =>
        !section.QuerySucceeded ? $"unavailable: {redactor.Mask(section.Error ?? "unknown")}" : section.Value?.Exists == true ? "present" : "missing";

    private static IReadOnlyList<string> ReadLogTail(string path, int maxLines)
    {
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }

        using var streamLease = stream;
        using var reader = new StreamReader(stream);
        var lines = new Queue<string>(maxLines);
        while (reader.ReadLine() is { } line)
        {
            if (lines.Count == maxLines)
            {
                lines.Dequeue();
            }

            lines.Enqueue(line);
        }

        return lines.ToArray();
    }

    private sealed class Redactor
    {
        private readonly string _dataDirectory;
        private readonly string _userName;
        private readonly string _machineName;
        private readonly string? _workerPath;

        public Redactor(string dataDirectory, string userName, string machineName, string? workerPath) =>
            (_dataDirectory, _userName, _machineName, _workerPath) = (dataDirectory, userName, machineName, workerPath);

        public string Mask(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return value ?? string.Empty;
            }

            var masked = value;
            foreach (var known in new[] { _dataDirectory, _workerPath, _userName, _machineName })
            {
                if (!string.IsNullOrEmpty(known))
                {
                    masked = masked.Replace(known, SupportPackageRedactor.MaskedText, StringComparison.OrdinalIgnoreCase);
                }
            }

            masked = AbsolutePathPattern.Replace(masked, SupportPackageRedactor.MaskedText);
            masked = PidPattern.Replace(masked, match =>
                match.Groups["key"].Value + match.Groups["separator"].Value + SupportPackageRedactor.MaskedText);
            return TokenPattern.Replace(masked, match =>
                match.Groups["key"].Value + match.Groups["separator"].Value + SupportPackageRedactor.MaskedText);
        }
    }
}

/// <summary>支持包脱敏文本的单一占位符。</summary>
public static class SupportPackageRedactor
{
    public const string MaskedText = "（已隐藏）";
}
