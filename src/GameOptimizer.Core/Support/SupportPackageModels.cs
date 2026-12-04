using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Support;

/// <summary>支持包包含的脱敏规则，供预览和最终文件共同展示。</summary>
public enum SupportPackageRedactionRule
{
    UserName,
    AbsolutePath,
    ProcessId,
    InstallRoot,
    WorkerPath,
    MachineIdentifier,
    Token,
}

/// <summary>支持包预览。Content 是确认后写出的完整文本，确认前只保存在内存。</summary>
public sealed record SupportPackagePreview(
    bool Succeeded,
    string? Error,
    string Content,
    DateTimeOffset GeneratedAt,
    string Version,
    int SchemaVersion,
    IReadOnlyList<string> Sections,
    int LogLineCount,
    int EventCount,
    int GameCount,
    int AntiCheatCount,
    IReadOnlyList<SupportPackageRedactionRule> RedactionRules)
{
    /// <summary>事件尾部的最早时间；没有事件或事件读取失败时为空。</summary>
    public DateTimeOffset? EventStartAt { get; init; }

    /// <summary>事件尾部的最晚时间；没有事件或事件读取失败时为空。</summary>
    public DateTimeOffset? EventEndAt { get; init; }

    public static SupportPackagePreview Failed(string error, DateTimeOffset generatedAt, string version) =>
        new(false, error, string.Empty, generatedAt, version, SupportPackageService.CurrentSchemaVersion,
            [], 0, 0, 0, 0, SupportPackageService.DefaultRedactionRules);
}

/// <summary>支持包确认写入结果。</summary>
public sealed record SupportPackageExportResult(bool Succeeded, string? Path = null, string? Error = null)
{
    public static SupportPackageExportResult Ok(string path) => new(true, path);

    public static SupportPackageExportResult Fail(string error) => new(false, Error: error);
}
