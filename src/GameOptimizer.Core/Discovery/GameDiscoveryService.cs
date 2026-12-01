using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Discovery;

/// <summary>
/// 游戏扫描折算结果（FEAT-16）：<see cref="Succeeded"/> 为 false 时只有 <see cref="Error"/>
/// 有意义（配置当前不可用，无法与现有列表比对，调用方按失败如实呈现）；成功时三组互斥——
/// <see cref="Addable"/> 可加入的候选、<see cref="AlreadyListed"/> 已在当前列表的候选、
/// <see cref="Rejected"/> 被准入策略拒绝的进程名（原始文本，供提示回显）。
/// </summary>
public sealed record GameDiscoveryResult(
    bool Succeeded,
    string? Error,
    IReadOnlyList<GameInstallCandidate> Addable,
    IReadOnlyList<GameInstallCandidate> AlreadyListed,
    IReadOnlyList<string> Rejected,
    IReadOnlyList<string> SourceWarnings)
{
    public static GameDiscoveryResult Ok(
        IReadOnlyList<GameInstallCandidate> addable,
        IReadOnlyList<GameInstallCandidate> alreadyListed,
        IReadOnlyList<string> rejected,
        IReadOnlyList<string>? sourceWarnings = null) =>
        new(true, null, addable, alreadyListed, rejected, sourceWarnings ?? []);

    public static GameDiscoveryResult Failed(string error) =>
        new(false, error, [], [], [], []);
}

/// <summary>
/// 游戏自动发现用例（FEAT-16）：只读扫描 → <see cref="ProcessTargetPolicy"/> 准入过滤 →
/// 按进程名去重（大小写不敏感，保留首次出现）→ 排除已在当前游戏 / 反作弊列表中的进程名。
/// 本用例零系统写入；加入列表仍由调用方经 <see cref="GameSettingsService.AddGamesAndAntiCheats"/>
/// 的既有批量入口（统一校验 + 去重 + SET-03 原子落盘）完成，扫描结果只是候选。
/// 配置不可用（<see cref="SettingsLoadOutcome.Corrupt"/> / <see cref="SettingsLoadOutcome.Transient"/>）
/// 时不把内置回退列表当作"现有列表"比对（CFG-01），整次折算按失败返回。
/// </summary>
public sealed class GameDiscoveryService
{
    private readonly IGameInstallationScanner _scanner;
    private readonly IGameSettingsStore _store;

    public GameDiscoveryService(IGameInstallationScanner scanner, IGameSettingsStore store)
    {
        _scanner = scanner;
        _store = store;
    }

    public GameDiscoveryResult Discover()
    {
        var loaded = _store.Load();
        if (!loaded.CanApplyToSystem)
        {
            return GameDiscoveryResult.Failed(
                $"当前配置不可用（{loaded.FallbackReason ?? loaded.Outcome.ToString()}），无法与现有列表比对；请先修复配置再扫描");
        }

        // SET-07：与新增 / 编辑去重同一口径（归一化进程名，缺省 .exe）—— 配置里的 "game"
        // 与扫描器报告的 "game.exe" 指向同一映像，不能重复列入候选。
        var existing = loaded.Settings.Games.Select(game => GameSettingsSemantics.ProcessKey(game.Process))
            .Concat(loaded.Settings.AntiCheat.Select(entry => GameSettingsSemantics.ProcessKey(entry.Process)))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var addable = new List<GameInstallCandidate>();
        var alreadyListed = new List<GameInstallCandidate>();
        var seenProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rejected = new List<string>();

        var scan = _scanner.Scan();
        // SCAN-01：来源级失败不吞掉 —— 随结果透传给调用方，与"未发现"分开呈现。
        foreach (var candidate in scan.Candidates)
        {
            if (!ProcessTargetPolicy.IsEligibleTarget(candidate.Process))
            {
                if (!rejected.Contains(candidate.Process, StringComparer.OrdinalIgnoreCase))
                {
                    rejected.Add(candidate.Process);
                }

                continue;
            }

            // 按归一化进程名去重：同一可执行文件可能同时出现在启动器目录与卸载注册表，保留首现（源顺序即优先级）。
            var processKey = GameSettingsSemantics.ProcessKey(candidate.Process);
            if (!seenProcesses.Add(processKey))
            {
                continue;
            }

            if (existing.Contains(processKey))
            {
                alreadyListed.Add(candidate);
                continue;
            }

            addable.Add(candidate);
        }

        return GameDiscoveryResult.Ok(addable, alreadyListed, rejected, scan.SourceErrors);
    }
}
