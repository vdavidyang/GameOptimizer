namespace GameOptimizer.Core.CrossClean;

/// <summary>Cross 清理请求。</summary>
public sealed record CrossCleanRequest
{
    /// <summary>手动指定的英雄联盟安装目录（自动探测失败时由 UI 提供并重试）。</summary>
    public string? ManualInstallPath { get; init; }

    /// <summary>确认时必须仍解析到该预览目标；为空时保留 CLI / 旧调用方的原有行为。</summary>
    public string? ExpectedCrossPath { get; init; }

    /// <summary>检测到 League 客户端进程运行时是否仍继续（UI 明确确认后才置 true）。</summary>
    public bool IgnoreRunningProcesses { get; init; }

    /// <summary>
    /// 用户已看过预览（目标 / 条目数 / 大小）并确认删除。
    /// 为 <c>false</c> 时是 dry-run：解析并校验目标、统计待删内容，但**不删除任何文件**；
    /// 结果以 <see cref="CrossCleanResult.RequiresConfirmation"/> 标记"等待确认"。
    /// </summary>
    public bool Confirmed { get; init; }
}

/// <summary>
/// Cross 清理结果：失败/被阻断时 <see cref="Succeeded"/>=false 并说明原因；
/// 部分删除失败时 <see cref="FailedItems"/> 逐项列出（不谎报成功）。
/// </summary>
/// <remarks>
/// 三种成功形态必须分开读：<see cref="WasEmpty"/>（没有条目，未删除任何东西）、
/// <see cref="RequiresConfirmation"/>（预览完成，**尚未删除**，等待用户确认）、
/// 其余成功（已按计划删除，<see cref="DeletedCount"/> 为实际删除的条目数（文件与空目录逐项计数，含深层项））。
/// </remarks>
public sealed record CrossCleanResult
{
    public bool Succeeded { get; init; }

    /// <summary>失败/被阻断原因（Succeeded=false 时非空）。</summary>
    public string? Error { get; init; }

    /// <summary>实际清理的 Cross 目录（未到删除步骤时为 null）。</summary>
    public string? CrossPath { get; init; }

    /// <summary>检测到正在运行的英雄联盟相关进程（阻断时列出，供 UI 呈现）。</summary>
    public IReadOnlyList<string> RunningProcesses { get; init; } = [];

    /// <summary>Cross 目录本身为空（无需清理）。</summary>
    public bool WasEmpty { get; init; }

    /// <summary>删除失败的项目完整路径。</summary>
    public IReadOnlyList<string> FailedItems { get; init; } = [];

    /// <summary>预览（dry-run）结果：目标已校验、待删内容已统计，**未删除任何文件**，等待用户确认。</summary>
    public bool RequiresConfirmation { get; init; }

    /// <summary>待删除 / 已删除的条目数（文件与空目录逐项计数，含深层项）。</summary>
    public int EntryCount { get; init; }

    /// <summary>待删除内容的字节数（递归求和；不跟随 reparse point，不可读项不计入）。</summary>
    public long TotalBytes { get; init; }

    /// <summary>被跳过的链接（reparse point）条目：不跟随、不删除。</summary>
    public IReadOnlyList<string> SkippedReparsePoints { get; init; } = [];

    /// <summary>无法读取属性、枚举或测量的条目：不删除，父目录同样保留。</summary>
    public IReadOnlyList<string> UnreadableItems { get; init; } = [];

    /// <summary>确认后实际删除的条目数（文件与空目录逐项计数，含深层项）。</summary>
    public int DeletedCount { get; init; }

    public static CrossCleanResult Fail(string error) => new() { Succeeded = false, Error = error };
}

/// <summary>英雄联盟 Cross 缓存清理（P3-5）。路径探测（适配器）与删除（本用例）分离。</summary>
public interface ICrossCacheCleaner
{
    /// <summary>
    /// 校验目标并清理：<see cref="CrossCleanRequest.Confirmed"/> 为 <c>false</c> 时只返回预览，
    /// 为 <c>true</c> 时才真正删除（确认与删除之间会重新解析并重新校验目标）。
    /// </summary>
    CrossCleanResult Clean(CrossCleanRequest request);
}
