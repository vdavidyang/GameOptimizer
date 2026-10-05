using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 配置项校验规则（全入口共享的唯一实现，对齐 PowerShell 版 Import-GameList 的语义）：
/// Name/Process 不得为空白；Cpu ∈ 1..6（IFEO 语义）；Io ∈ 0..3；反作弊 Priority 必须是合法枚举。
/// </summary>
public static class GameSettingsValidator
{
    public static bool IsValid(GameDefinition game) =>
        !string.IsNullOrWhiteSpace(game.Name)
        && !string.IsNullOrWhiteSpace(game.Process)
        && game.Cpu is >= CpuPriority.Idle and <= CpuPriority.AboveNormal
        && game.Io is >= IoPriority.VeryLow and <= IoPriority.High;

    public static bool IsValid(AntiCheatDefinition antiCheat) =>
        !string.IsNullOrWhiteSpace(antiCheat.Name)
        && !string.IsNullOrWhiteSpace(antiCheat.Process)
        && antiCheat.Priority is >= AntiCheatPriority.Idle and <= AntiCheatPriority.High;
}
