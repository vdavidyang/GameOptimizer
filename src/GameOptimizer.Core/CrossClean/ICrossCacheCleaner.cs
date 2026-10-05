namespace GameOptimizer.Core.CrossClean;

/// <summary>Cross 清理请求。</summary>
public sealed record CrossCleanRequest
{
    /// <summary>手动指定的英雄联盟安装目录（自动探测失败时由 UI 提供并重试）。</summary>
    public string? ManualInstallPath { get; init; }

    /// <summary>检测到 League 客户端进程运行时是否仍继续（UI 明确确认后才置 true）。</summary>
    public bool IgnoreRunningProcesses { get; init; }
}

/// <summary>
/// Cross 清理结果：失败/被阻断时 <see cref="Succeeded"/>=false 并说明原因；
/// 部分删除失败时 <see cref="FailedItems"/> 逐项列出（不谎报成功）。
/// </summary>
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

    public static CrossCleanResult Fail(string error) => new() { Succeeded = false, Error = error };
}

/// <summary>英雄联盟 Cross 缓存清理（P3-5）。路径探测（适配器）与删除（本用例）分离。</summary>
public interface ICrossCacheCleaner
{
    CrossCleanResult Clean(CrossCleanRequest request);
}
