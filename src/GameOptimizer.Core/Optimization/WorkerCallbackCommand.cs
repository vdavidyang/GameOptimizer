namespace GameOptimizer.Core.Optimization;

/// <summary>
/// WMI CommandLineEventConsumer 的回调命令行与工作目录（P4）：
/// 使用 Worker 绝对路径（引号包裹，兼容 "Program Files" 空格路径）与明确的工作目录，
/// 不依赖 PATH 或用户环境变量（计划 §3 P4）。
/// </summary>
public sealed record WorkerCallbackCommand
{
    public required string CommandLine { get; init; }

    /// <summary>消费者工作目录（Worker 所在目录；写入 CommandLineEventConsumer 的 WorkingDirectory 属性）。</summary>
    public string? WorkingDirectory { get; init; }

    public static WorkerCallbackCommand Create(string workerExePath, string command)
    {
        if (string.IsNullOrWhiteSpace(workerExePath))
        {
            throw new ArgumentException("Worker 可执行文件路径不得为空", nameof(workerExePath));
        }

        if (string.IsNullOrWhiteSpace(command))
        {
            throw new ArgumentException("回调命令不得为空", nameof(command));
        }

        var fullPath = Path.GetFullPath(workerExePath);
        return new WorkerCallbackCommand
        {
            CommandLine = $"\"{fullPath}\" {command}",
            WorkingDirectory = Path.GetDirectoryName(fullPath),
        };
    }
}

/// <summary>Worker 可执行文件的安装位置（WMI 订阅回调与旧订阅迁移的共同指向目标）。</summary>
public sealed record WorkerInstallation(string ExePath)
{
    /// <summary>App 安装布局下的 Worker 路径：&lt;App 目录&gt;\Worker\GameOptimizer.Worker.exe（与 NSIS 安装布局一致）。</summary>
    public static WorkerInstallation FromAppBase() =>
        new(Path.Combine(AppContext.BaseDirectory, "Worker", "GameOptimizer.Worker.exe"));
}
