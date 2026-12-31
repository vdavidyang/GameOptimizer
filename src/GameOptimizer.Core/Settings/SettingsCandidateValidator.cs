using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 内存候选配置（导入预览 <c>Candidate</c> / 备份预览 <c>Settings</c>）在写盘前的复核：
/// 预览对象的属性公开可写，调用方可以绕过 <see cref="PreviewImport"/> / 文件映射直接构造，
/// 因此确认 / 恢复阶段必须重新校验。数值与字段口径对齐 games.json 的 <c>MapGame</c> / <c>MapAntiCheat</c>
/// 与 <see cref="GameSettingsValidator"/>、<see cref="ProcessTargetPolicy"/>、<see cref="ProcessIdentityPolicy"/>；
/// 纯内存判定，不产生任何磁盘或系统 I/O。
/// </summary>
internal static class SettingsCandidateValidator
{
    /// <summary>导入候选整份复核（含单段条目上限与 SEC-05 进程准入）；返回 null 表示通过。</summary>
    public static string? DescribeImportCandidateRejection(OptimizerSettings? candidate)
    {
        if (candidate?.Games is null || candidate.AntiCheat is null)
        {
            return "导入候选配置结构不完整（games / antiCheat 段为空引用）";
        }

        if (candidate.Games.Count > SettingsTransferService.MaxImportEntriesPerSegment)
        {
            return $"导入候选 games 段条目数（{candidate.Games.Count}）超过上限 {SettingsTransferService.MaxImportEntriesPerSegment}";
        }

        if (candidate.AntiCheat.Count > SettingsTransferService.MaxImportEntriesPerSegment)
        {
            return $"导入候选 antiCheat 段条目数（{candidate.AntiCheat.Count}）超过上限 {SettingsTransferService.MaxImportEntriesPerSegment}";
        }

        foreach (var game in candidate.Games)
        {
            if (ProcessTargetPolicy.DescribeRejection(game?.Process) is { } targetRejection)
            {
                return $"导入候选 games 段条目不得写入（{targetRejection}）";
            }

            if (DescribeGameValuesRejection(game) is { } valuesRejection)
            {
                return $"导入候选 games 段包含无效条目（{valuesRejection}）";
            }
        }

        foreach (var entry in candidate.AntiCheat)
        {
            if (ProcessTargetPolicy.DescribeRejection(entry?.Process) is { } targetRejection)
            {
                return $"导入候选 antiCheat 段条目不得写入（{targetRejection}）";
            }

            if (DescribeAntiCheatValuesRejection(entry) is { } valuesRejection)
            {
                return $"导入候选 antiCheat 段包含无效条目（{valuesRejection}）";
            }
        }

        return null;
    }

    /// <summary>
    /// 游戏条目的数值 / 字段校验（不含进程名 SEC-05 准入，调用方按需过滤或拒绝）：
    /// 与 <c>MapGame</c> 的有效字段集合一致（GameSettingsValidator + InstallRoot + FEAT-19 枚举已定义）。
    /// </summary>
    public static string? DescribeGameValuesRejection(GameDefinition? game)
    {
        if (game is null)
        {
            return "游戏条目不得为 null";
        }

        if (!GameSettingsValidator.IsValidCpuPriority((int)game.Cpu))
        {
            return $"Cpu 优先级越界（{(int)game.Cpu}，合法范围 1-6）：{DisplayProcess(game.Process)}";
        }

        if (!GameSettingsValidator.IsValidIoPriority((int)game.Io))
        {
            return $"Io 优先级越界（{(int)game.Io}，合法范围 0-3）：{DisplayProcess(game.Process)}";
        }

        if (!GameSettingsValidator.IsValid(game))
        {
            return $"Name/Process 不得为空白或 ScenarioProfileId 不合法：{DisplayProcess(game.Process)}";
        }

        if (!Enum.IsDefined(game.AffinityPolicyOverride)
            || !Enum.IsDefined(game.ExitRestoreParticipation)
            || !Enum.IsDefined(game.LaunchActivationParticipation))
        {
            return $"策略覆盖或电源参与枚举值未定义：{DisplayProcess(game.Process)}";
        }

        if (!ProcessIdentityPolicy.IsValidInstallRoot(game.InstallRoot))
        {
            return ProcessIdentityPolicy.DescribeRejection(game.InstallRoot) ?? $"安装目录约束不合法：{DisplayProcess(game.Process)}";
        }

        return null;
    }

    /// <summary>反作弊条目的数值 / 字段校验（与 <c>MapAntiCheat</c> 的 Priority 范围及 InstallRoot 口径一致）。</summary>
    public static string? DescribeAntiCheatValuesRejection(AntiCheatDefinition? entry)
    {
        if (entry is null)
        {
            return "反作弊条目不得为 null";
        }

        if (entry.Priority is < AntiCheatPriority.Idle or > AntiCheatPriority.High)
        {
            return $"Priority 优先级越界（{(int)entry.Priority}，合法范围 0-4）：{DisplayProcess(entry.Process)}";
        }

        if (!GameSettingsValidator.IsValid(entry))
        {
            return $"Name/Process 不得为空白：{DisplayProcess(entry.Process)}";
        }

        if (!ProcessIdentityPolicy.IsValidInstallRoot(entry.InstallRoot))
        {
            return ProcessIdentityPolicy.DescribeRejection(entry.InstallRoot) ?? $"安装目录约束不合法：{DisplayProcess(entry.Process)}";
        }

        return null;
    }

    private static string DisplayProcess(string? process) =>
        string.IsNullOrWhiteSpace(process) ? "(空进程名)" : process.Trim();
}
