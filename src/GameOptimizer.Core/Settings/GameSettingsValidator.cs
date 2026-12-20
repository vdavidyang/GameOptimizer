using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 配置项校验规则（全入口共享的唯一实现，对齐旧版实现的逐项校验语义）：
/// Name/Process 不得为空白；Cpu ∈ 1..6（IFEO 语义）；Io ∈ 0..3；反作弊 Priority 必须是合法枚举。
/// </summary>
public static class GameSettingsValidator
{
    /// <summary>
    /// CPU 优先级的合法数值范围（IFEO 语义 1..6）：配置校验与快照读取层共用这一份判定（SNAP-01），
    /// 不让快照写入面出现比配置更宽的取值范围。
    /// </summary>
    public static bool IsValidCpuPriority(int value) =>
        (CpuPriority)value is >= CpuPriority.Idle and <= CpuPriority.AboveNormal;

    /// <summary>I/O 优先级的合法数值范围（IFEO 语义 0..3），与 <see cref="IsValid(GameDefinition)"/> 同源。</summary>
    public static bool IsValidIoPriority(int value) =>
        (IoPriority)value is >= IoPriority.VeryLow and <= IoPriority.High;

    public static bool IsValid(GameDefinition game) =>
        !string.IsNullOrWhiteSpace(game.Name)
        && !string.IsNullOrWhiteSpace(game.Process)
        && IsValidCpuPriority((int)game.Cpu)
        && IsValidIoPriority((int)game.Io)
        && ScenarioProfileReferencePolicy.IsValid(game.ScenarioProfileId);

    public static bool IsValid(AntiCheatDefinition antiCheat) =>
        !string.IsNullOrWhiteSpace(antiCheat.Name)
        && !string.IsNullOrWhiteSpace(antiCheat.Process)
        && antiCheat.Priority is >= AntiCheatPriority.Idle and <= AntiCheatPriority.High;
}
