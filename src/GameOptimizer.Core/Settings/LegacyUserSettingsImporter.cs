using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>旧版用户级配置候选（WPF 版的 %LocalAppData%&lt;用户&gt;\GameOptimizer\games.json，每用户一份）。</summary>
public sealed record LegacySettingsCandidate(string FilePath, string Owner, DateTimeOffset LastWriteTime);

/// <summary>
/// 旧版用户配置导入结果。未执行时 <see cref="Reason"/> 说明原因（机器级配置已存在 / 未发现候选）；
/// <see cref="Notes"/> 记录合并冲突与被跳过的候选；<see cref="Backups"/> 列出改名保留的原文件。
/// </summary>
public sealed record LegacySettingsImportResult(
    bool Performed,
    string? Reason,
    int GamesImported,
    int AntiCheatImported,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Backups)
{
    public static LegacySettingsImportResult Skipped(string reason) => new(false, reason, 0, 0, [], []);
}

/// <summary>
/// 旧版（PowerShell / WPF）用户级 games.json → 机器级配置目录的一次性导入（P6；计划 §1"保证升级时
/// 迁移旧配置"，合并策略按 P0 报告 §8.3）。语义：
/// 1. 仅在机器级 games.json 尚不存在时执行（幂等；机器级配置是唯一权威，绝不覆盖已有配置）；
/// 2. 多份用户副本按 Process 名合并去重，条目冲突以文件修改时间较新者为准，冲突逐条记入 Notes 供人工复核；
/// 3. 被合并的原文件改名备份（games.json.migrated-&lt;用户&gt;-&lt;时间戳&gt;.bak）保留在用户目录，不删除；
/// 4. 任一候选解析失败只跳过该候选项并记录；写入失败不覆盖也不移动任何原文件，如实报告。
/// </summary>
public sealed class LegacyUserSettingsImporter
{
    private readonly string _targetFilePath;
    private readonly IGameSettingsStore _targetStore;

    public LegacyUserSettingsImporter(string targetFilePath, IGameSettingsStore targetStore)
    {
        _targetFilePath = targetFilePath;
        _targetStore = targetStore;
    }

    public LegacySettingsImportResult Import(IEnumerable<LegacySettingsCandidate> candidates)
    {
        if (File.Exists(_targetFilePath))
        {
            return LegacySettingsImportResult.Skipped($"机器级配置已存在（{_targetFilePath}），跳过旧配置导入");
        }

        var ordered = candidates
            .Where(c => File.Exists(c.FilePath))
            .OrderByDescending(c => c.LastWriteTime)
            .ToList();
        if (ordered.Count == 0)
        {
            return LegacySettingsImportResult.Skipped("未发现旧版用户配置，使用内置默认列表");
        }

        var notes = new List<string>();
        var merged = new OptimizerSettings();
        var gameOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var antiCheatOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var consumed = new List<LegacySettingsCandidate>();

        foreach (var candidate in ordered)
        {
            // 加载即迁移（P3 语义）：旧数组格式在此转为新格式；解析失败时 Load 会备份为 .Invalid 并回退默认。
            // CFG-01：只有真正读到文件内容（Ok）才可用作导入来源，损坏 / 读取失败的候选一律跳过。
            var load = new JsonGameSettingsStore(candidate.FilePath).Load();
            if (load.Outcome != SettingsLoadOutcome.Ok)
            {
                notes.Add($"跳过旧配置 {candidate.FilePath}（{load.Outcome.Describe()}）：{load.FallbackReason}");
                continue;
            }

            Merge(load.Settings.Games.Select(g => (g.Process, g)), gameOwners, candidate,
                merged.Games.Add, notes, "游戏");
            Merge(load.Settings.AntiCheat.Select(a => (a.Process, a)), antiCheatOwners, candidate,
                merged.AntiCheat.Add, notes, "反作弊");
            consumed.Add(candidate);
        }

        if (merged.Games.Count == 0 && merged.AntiCheat.Count == 0)
        {
            return new LegacySettingsImportResult(
                false, "旧版用户配置均不可用（原文件保持原样，使用内置默认列表）", 0, 0, notes, []);
        }

        var save = _targetStore.Save(merged);
        if (!save.Succeeded)
        {
            return new LegacySettingsImportResult(
                false, $"写入机器级配置失败：{save.Error}（旧文件保持原样）", 0, 0, notes, []);
        }

        var backups = new List<string>();
        foreach (var candidate in consumed)
        {
            try
            {
                var backup = $"{candidate.FilePath}.migrated-{candidate.Owner}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                File.Move(candidate.FilePath, backup);
                backups.Add(backup);
            }
            catch (Exception ex)
            {
                notes.Add($"原文件备份改名失败（文件保留在原位）：{candidate.FilePath} —— {ex.Message}");
            }
        }

        return new LegacySettingsImportResult(
            true, null, merged.Games.Count, merged.AntiCheat.Count, notes, backups);
    }

    /// <summary>按 Process 名合并去重：首个（修改时间最新的候选）出现的条目胜出，冲突逐条记录。</summary>
    private static void Merge<T>(
        IEnumerable<(string Process, T Item)> items,
        Dictionary<string, string> owners,
        LegacySettingsCandidate candidate,
        Action<T> add,
        List<string> notes,
        string kind)
    {
        foreach (var (process, item) in items)
        {
            if (owners.TryGetValue(process, out var winner))
            {
                notes.Add($"条目冲突：{kind} {process} 采用 {winner} 的配置（文件较新），忽略 {candidate.Owner} 的同名项");
                continue;
            }

            owners[process] = candidate.Owner;
            add(item);
        }
    }
}
