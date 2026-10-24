namespace GameOptimizer.Worker;

/// <summary>Worker 日志行共用的文本格式（命令路由与快照命令渲染器共用，保证同形细节后缀）。</summary>
internal static class WorkerLogFormat
{
    /// <summary>把可选细节渲染为日志行后缀；空细节不产生后缀。</summary>
    public static string Detail(string? detail) =>
        string.IsNullOrEmpty(detail) ? string.Empty : $" —— {detail}";
}
