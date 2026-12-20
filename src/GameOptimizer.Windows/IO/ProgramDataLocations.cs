using GameOptimizer.Core.IO;

namespace GameOptimizer.Windows.IO;

/// <summary>
/// 机器级数据目录（%ProgramData%\GameOptimizer）的路径解析。
/// 机器级配置与日志按计划 §3 P2 从用户目录迁到 ProgramData，供后台 Worker（SYSTEM）与 GUI（管理员）共用。
/// </summary>
public sealed class ProgramDataLocations : IGameDataLocations
{
    public ProgramDataLocations()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GameOptimizer"))
    {
    }

    /// <summary>测试或特殊部署可显式指定根目录。</summary>
    public ProgramDataLocations(string dataDirectory)
    {
        DataDirectory = dataDirectory;
        GamesJsonPath = Path.Combine(dataDirectory, "games.json");
        ProfilesJsonPath = Path.Combine(dataDirectory, "profiles.json");
        ScenarioStatePath = Path.Combine(dataDirectory, "scenario-state.json");
        LogsDirectory = Path.Combine(dataDirectory, "logs");
        GuiLogPath = Path.Combine(LogsDirectory, "gui.log");
        WorkerLogPath = Path.Combine(LogsDirectory, "worker.log");
        OptimizationEventsPath = Path.Combine(LogsDirectory, "optimize-events.jsonl");
    }

    public string DataDirectory { get; }
    public string GamesJsonPath { get; }
    public string ProfilesJsonPath { get; }
    public string ScenarioStatePath { get; }
    public string LogsDirectory { get; }
    public string GuiLogPath { get; }
    public string WorkerLogPath { get; }
    public string OptimizationEventsPath { get; }
}
