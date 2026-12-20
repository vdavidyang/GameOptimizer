using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Optimization;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 配置条目的语义相等与进程名去重口径的唯一实现（SET-07）：导入预览 / 合并、新增与编辑去重、
/// 本地发现去重与快照核对共用，避免"只比较部分生效字段"与"原始进程名 / 归一化进程名两套口径"漂移。
/// </summary>
public static class GameSettingsSemantics
{
    /// <summary>
    /// 进程名去重键：复用 WMI 查询的归一化（缺省 <c>.exe</c> 后缀）——
    /// <c>game</c> 与 <c>game.exe</c> 指向同一映像，列表里只能存在一个条目。
    /// 放入哈希集合时配 <see cref="StringComparer.OrdinalIgnoreCase"/> 使用。
    /// </summary>
    public static string ProcessKey(string process) => WmiQueryBuilder.NormalizeProcessName(process);

    /// <summary>两个进程名是否指向同一映像（归一化后大小写不敏感）。</summary>
    public static bool SameProcess(string left, string right) =>
        string.Equals(ProcessKey(left), ProcessKey(right), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 游戏条目的语义相等：比较全部生效字段 —— 名称、进程名、CPU / IO 优先级、身份约束（FEAT-18）
    /// 与三个 FEAT-19 覆盖。导入预览据此区分"无需改动"与"将覆盖"，快照核对据此判断一致 / 差异。
    /// </summary>
    public static bool SameGame(GameDefinition left, GameDefinition right) =>
        string.Equals(left.Name, right.Name, StringComparison.Ordinal)
        && SameProcess(left.Process, right.Process)
        && left.Cpu == right.Cpu
        && left.Io == right.Io
        && ProcessIdentityPolicy.AreEquivalentRoots(left.InstallRoot, right.InstallRoot)
        && left.AffinityPolicyOverride == right.AffinityPolicyOverride
        && left.ExitRestoreParticipation == right.ExitRestoreParticipation
        && left.LaunchActivationParticipation == right.LaunchActivationParticipation
        && string.Equals(left.ScenarioProfileId, right.ScenarioProfileId, StringComparison.Ordinal);

    /// <summary>反作弊条目的语义相等：名称、进程名、运行时优先级与身份约束（FEAT-18）。</summary>
    public static bool SameAntiCheat(AntiCheatDefinition left, AntiCheatDefinition right) =>
        string.Equals(left.Name, right.Name, StringComparison.Ordinal)
        && SameProcess(left.Process, right.Process)
        && left.Priority == right.Priority
        && ProcessIdentityPolicy.AreEquivalentRoots(left.InstallRoot, right.InstallRoot);
}
