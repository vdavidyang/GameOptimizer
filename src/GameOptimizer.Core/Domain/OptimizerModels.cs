namespace GameOptimizer.Core.Domain;

/// <summary>
/// 每游戏亲和性策略覆盖（FEAT-19）：缺省 <see cref="Inherit"/> = 跟随全局策略选择
/// （状态页的亲和性策略卡），行为与 FEAT-19 之前逐字节一致；覆盖值只能选择**既有**的策略
/// （现行冻结规则 / 混合架构感知），不新增任何掩码构造算法，也不绕过 >64 拒绝与 FEAT-15 回退规则。
/// </summary>
public enum GameAffinityPolicyOverride
{
    /// <summary>继承全局策略（默认）：使用状态页选择的全局亲和性策略。</summary>
    Inherit = 0,

    /// <summary>覆盖为现行冻结规则：无论全局选择如何，本条目按冻结规则执行（游戏清 bit 0）。</summary>
    Standard = 1,

    /// <summary>覆盖为混合架构感知：无论全局选择如何，本条目按 FEAT-15 混合策略执行（限至性能核；不适用时按既有规则回退）。</summary>
    HybridAware = 2,
}

/// <summary>
/// 每游戏电源自动化参与（FEAT-19）：缺省 <see cref="Inherit"/> = 跟随全局开关（订阅开启即参与）；
/// <see cref="Exclude"/> = 本条目绝不参与对应的电源自动化（不进该订阅的 WQL、退出还原判定也不等待它）。
/// 只支持"关闭个别游戏"，不支持"全局关闭但个别强制开启"——订阅本身仍是全局开关（FEAT-08 / FEAT-13 边界）。
/// </summary>
public enum GamePowerPlanParticipation
{
    /// <summary>跟随全局开关（默认）：对应订阅开启时本条目参与。</summary>
    Inherit = 0,

    /// <summary>排除：本条目不参与对应的电源自动化。</summary>
    Exclude = 1,
}

/// <summary>FEAT-19 参与规则的唯一判定点：WQL 目标生成与退出还原的"全部游戏已退出"判定共用，不可能漂移。</summary>
public static class GamePowerPlanParticipationPolicy
{
    /// <summary>条目是否参与游戏退出还原（FEAT-08 订阅）。</summary>
    public static bool ParticipatesInExitRestore(GameDefinition game) =>
        game.ExitRestoreParticipation != GamePowerPlanParticipation.Exclude;

    /// <summary>条目是否参与游戏启动自动激活（FEAT-13 订阅）。</summary>
    public static bool ParticipatesInLaunchActivation(GameDefinition game) =>
        game.LaunchActivationParticipation != GamePowerPlanParticipation.Exclude;
}

/// <summary>游戏定义（名称、进程名、IFEO 目标 CPU/IO 优先级）。
/// <see cref="InstallRoot"/> 是可选的进程身份约束（FEAT-18，缺省 = 仅按进程名匹配）；
/// FEAT-19 的三个覆盖字段缺省 = 跟随全局，旧配置读取后的有效行为与之前逐字节一致。</summary>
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

    /// <summary>亲和性策略覆盖（FEAT-19）：缺省继承全局；只能选择既有策略，不新增掩码算法。</summary>
    public GameAffinityPolicyOverride AffinityPolicyOverride { get; init; } = GameAffinityPolicyOverride.Inherit;

    /// <summary>游戏退出还原参与（FEAT-19）：缺省跟随全局开关；Exclude 的条目不进退出订阅的 WQL，也不阻塞还原判定。</summary>
    public GamePowerPlanParticipation ExitRestoreParticipation { get; init; } = GamePowerPlanParticipation.Inherit;

    /// <summary>游戏启动自动激活参与（FEAT-19）：缺省跟随全局开关；Exclude 的条目不进启动订阅的 WQL。</summary>
    public GamePowerPlanParticipation LaunchActivationParticipation { get; init; } = GamePowerPlanParticipation.Inherit;

    /// <summary>FEAT-45：可选的自动场景配置档标识。缺失时游戏沿用全局启动 / 退出电源计划语义。</summary>
    public string? ScenarioProfileId { get; init; }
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
