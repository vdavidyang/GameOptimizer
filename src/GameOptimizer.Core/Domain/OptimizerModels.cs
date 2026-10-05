namespace GameOptimizer.Core.Domain;

/// <summary>游戏定义（名称、进程名、IFEO 目标 CPU/IO 优先级）。</summary>
public sealed class GameDefinition
{
    public string Name { get; init; } = string.Empty;
    public string Process { get; init; } = string.Empty;
    public CpuPriority Cpu { get; init; } = CpuPriority.High;
    public IoPriority Io { get; init; } = IoPriority.High;
}

/// <summary>反作弊进程定义（名称、进程名、运行时优先级）。</summary>
public sealed class AntiCheatDefinition
{
    public string Name { get; init; } = string.Empty;
    public string Process { get; init; } = string.Empty;
    public AntiCheatPriority Priority { get; init; } = AntiCheatPriority.Idle;
}

/// <summary>优化配置根模型，与 games.json 的带版本根对象格式一一对应（P1 定稿的 schemaVersion=1）。</summary>
public sealed class OptimizerSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<GameDefinition> Games { get; set; } = [];
    public List<AntiCheatDefinition> AntiCheat { get; set; } = [];
}
