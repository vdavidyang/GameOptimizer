namespace GameOptimizer.Core.IO;

/// <summary>
/// 机器级数据目录布局（%ProgramData%\GameOptimizer）：后台 Worker 与 GUI 共用。
/// 路径解析属于平台细节，接口定义在 Core，实现位于 GameOptimizer.Windows。
/// </summary>
public interface IGameDataLocations
{
    /// <summary>机器级数据目录根（配置、日志）。</summary>
    string DataDirectory { get; }

    /// <summary>games.json 完整路径。</summary>
    string GamesJsonPath { get; }

    /// <summary>profiles.json 完整路径（FEAT-11 场景配置档：games.json 之上的薄层，只由 App 读写）。</summary>
    string ProfilesJsonPath { get; }

    /// <summary>日志目录。</summary>
    string LogsDirectory { get; }

    /// <summary>GUI 日志文件完整路径。</summary>
    string GuiLogPath { get; }

    /// <summary>Worker 日志文件完整路径。</summary>
    string WorkerLogPath { get; }

    /// <summary>优化事件记录文件完整路径（FEAT-01：Worker 回调追加、App 面板只读）。</summary>
    string OptimizationEventsPath { get; }
}
