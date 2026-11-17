namespace GameOptimizer.Core.Domain;

/// <summary>游戏定义（名称、进程名、IFEO 目标 CPU/IO 优先级）。
/// <see cref="InstallRoot"/> 是可选的进程身份约束（FEAT-18，缺省 = 仅按进程名匹配）。</summary>
public sealed class GameDefinition
{
    public string Name { get; init; } = string.Empty;
    public string Process { get; init; } = string.Empty;
    public CpuPriority Cpu { get; init; } = CpuPriority.High;
    public IoPriority Io { get; init; } = IoPriority.High;

    /// <summary>
    /// 可选身份约束（FEAT-18）：进程映像路径必须位于该安装目录内（含子目录）才会被运行时优化；
    /// null / 空 = 无约束（与 FEAT-18 之前的行为逐字节一致）。IFEO 写入不受它约束
    /// （IFEO 按映像名生效，见 ProcessIdentityPolicy 的边界说明）。
    /// </summary>
    public string? InstallRoot { get; init; }
}

/// <summary>反作弊进程定义（名称、进程名、运行时优先级）。
/// <see cref="InstallRoot"/> 是可选的进程身份约束（FEAT-18，缺省 = 仅按进程名匹配）。</summary>
public sealed class AntiCheatDefinition
{
    public string Name { get; init; } = string.Empty;
    public string Process { get; init; } = string.Empty;
    public AntiCheatPriority Priority { get; init; } = AntiCheatPriority.Idle;

    /// <summary>可选身份约束（FEAT-18），语义与 <see cref="GameDefinition.InstallRoot"/> 一致。</summary>
    public string? InstallRoot { get; init; }
}

/// <summary>优化配置根模型，与 games.json 的带版本根对象格式一一对应（P1 定稿的 schemaVersion=1）。</summary>
public sealed class OptimizerSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<GameDefinition> Games { get; set; } = [];
    public List<AntiCheatDefinition> AntiCheat { get; set; } = [];
}
