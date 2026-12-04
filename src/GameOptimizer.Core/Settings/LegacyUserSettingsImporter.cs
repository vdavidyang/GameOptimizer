using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 旧版配置来源（SEC-02 信任边界）。当前用户与旧安装目录属于可信来源，可自动导入；
/// 其他本地用户的配置文件是**不可信**来源 —— 普通用户可以在管理员首次运行前放置一份副本。
/// </summary>
public enum LegacySettingsSource
{
    /// <summary>来源未声明（非探测产生的旧调用形态）：按不可自动导入处理（fail-closed）。</summary>
    Unknown = 0,

    /// <summary>当前运行用户的 <c>%LocalAppData%\GameOptimizer\games.json</c>。</summary>
    CurrentUser,

    /// <summary>旧版安装目录中随包分发的 <c>games.json</c> 副本（由安装布局拥有）。</summary>
    InstallDirectory,

    /// <summary>其他本地用户配置文件下的副本：内容不可信，导入需显式确认。</summary>
    OtherUserProfile,
}

/// <summary>旧版用户级配置候选（WPF 版的 %LocalAppData%&lt;用户&gt;\GameOptimizer\games.json，每用户一份）。</summary>
public sealed record LegacySettingsCandidate(
    string FilePath,
    string Owner,
    DateTimeOffset LastWriteTime,
    LegacySettingsSource Source);

/// <summary>
/// 已发现但未导入的来源（跨用户导入需显式确认）。只含路径 / 属主 / 时间等元数据 ——
/// 未确认前连文件内容都不会读取。
/// </summary>
public sealed record LegacySettingsPendingSource(
    string FilePath,
    string Owner,
    DateTimeOffset LastWriteTime,
    LegacySettingsSource Source);

/// <summary>并入机器级配置的单个条目的来源（事后追溯：谁配置了哪个进程）。</summary>
public sealed record LegacySettingsEntryOrigin(string Kind, string Process, string Owner, LegacySettingsSource Source);

/// <summary>
/// 旧版用户配置导入结果。未执行时 <see cref="Reason"/> 说明原因（机器级配置已存在 / 未发现候选 /
/// 仅有其他用户来源待确认 / 没有可用条目）；<see cref="Notes"/> 记录合并冲突、被跳过的候选与被拒绝的条目；
/// <see cref="Backups"/> 列出改名保留的原文件。
/// </summary>
public sealed record LegacySettingsImportResult(
    bool Performed,
    string? Reason,
    int GamesImported,
    int AntiCheatImported,
    IReadOnlyList<string> Notes,
    IReadOnlyList<string> Backups)
{
    /// <summary>发现但未导入的其他用户来源（跨用户导入需显式确认，内容未被读取）。</summary>
    public IReadOnlyList<LegacySettingsPendingSource> PendingOtherUserProfiles { get; init; } = [];

    /// <summary>每个并入机器级配置的条目的来源（逐条记录，供日志与后续界面展示）。</summary>
    public IReadOnlyList<LegacySettingsEntryOrigin> Origins { get; init; } = [];

    /// <summary>因属于关键系统进程被拒绝的进程名（按出现顺序去重）。</summary>
    public IReadOnlyList<string> RejectedProcesses { get; init; } = [];

    public static LegacySettingsImportResult Skipped(string reason) => new(false, reason, 0, 0, [], []);
}

/// <summary>
/// 旧版（PowerShell / WPF）用户级 games.json → 机器级配置目录的一次性导入（P6；计划 §1"保证升级时
/// 迁移旧配置"，合并策略按 P0 报告 §8.3）。语义：
/// 1. 仅在机器级 games.json 尚不存在时执行（幂等；机器级配置是唯一权威，绝不覆盖已有配置）；
/// 2. **信任边界（SEC-02）**：只有当前用户与旧安装目录可以自动导入；其他用户配置文件下的副本
///    在 <c>allowOtherUserProfiles=false</c>（默认）时既不读取内容也不合并，只作为"待确认来源"
///    返回并记入 <see cref="LegacySettingsImportResult.PendingOtherUserProfiles"/>；
/// 3. 多份用户副本按 Process 名合并去重，条目冲突以文件修改时间较新者为准，冲突逐条记入 Notes 供人工复核；
/// 4. 关键系统进程（<see cref="LegacySettingsImportPolicy.IsProtectedProcess"/>）与不合法进程名 /
///    无效条目逐条拒绝并记录来源，绝不因为它们而少写"安全"的条目；
/// 5. 每个并入条目记录来源（<see cref="LegacySettingsImportResult.Origins"/>）；
/// 6. 被合并的原文件改名备份（games.json.migrated-&lt;用户&gt;-&lt;时间戳&gt;.bak）保留在用户目录，不删除；
/// 7. 任一候选解析失败只跳过该候选项并记录；写入失败不覆盖也不移动任何原文件，如实报告。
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

    /// <param name="allowOtherUserProfiles">
    /// 不可信来源的显式确认开关。默认 false：其他用户配置文件下的副本与未声明来源的候选都不参与合并
    /// （见 <see cref="LegacySettingsImportPolicy.RequiresExplicitConfirmation"/>）。为 true 时调用方
    /// 已对这些来源的内容负责 —— 条目仍逐条走准入（关键进程 / 进程名形状 / 校验）并记录来源。
    /// </param>
    public LegacySettingsImportResult Import(
        IEnumerable<LegacySettingsCandidate> candidates,
        bool allowOtherUserProfiles = false)
    {
        if (File.Exists(_targetFilePath))
        {
            return LegacySettingsImportResult.Skipped($"机器级配置已存在（{_targetFilePath}），跳过旧配置导入");
        }

        // 发现：只收实际存在的候选，修改时间最新者优先（"先者胜出"的合并规则依赖该顺序）。
        var discovered = candidates
            .Where(c => File.Exists(c.FilePath))
            .OrderByDescending(c => c.LastWriteTime)
            .ToList();

        // 分流：跨用户来源需要显式确认（SEC-02）——只记元数据、不读内容，其余进入合并。
        var (importable, pending) = SplitByTrust(discovered, allowOtherUserProfiles);

        var notes = new List<string>();
        var pendingSources = CollectPendingSources(pending, notes);

        if (importable.Count == 0)
        {
            if (pendingSources.Count > 0)
            {
                return new LegacySettingsImportResult(
                    false,
                    "仅发现其他用户的旧配置（跨用户导入需显式确认，未导入任何条目）",
                    0, 0, notes, [])
                {
                    PendingOtherUserProfiles = pendingSources,
                };
            }

            return LegacySettingsImportResult.Skipped("未发现旧版用户配置，使用内置默认列表");
        }

        // 合并：逐候选加载（CFG-01：只收 Ok）并按 Process 名去重（SEC-02：逐条准入）。
        var (merged, consumed, origins, rejected) = MergeCandidates(importable, notes);

        if (merged.Games.Count == 0 && merged.AntiCheat.Count == 0)
        {
            var reason = rejected.Count > 0
                ? "旧版用户配置没有可导入的条目（关键系统进程 / 无效条目已拒绝，原文件保持原样，使用内置默认列表）"
                : "旧版用户配置均不可用（原文件保持原样，使用内置默认列表）";
            return new LegacySettingsImportResult(false, reason, 0, 0, notes, [])
            {
                PendingOtherUserProfiles = pendingSources,
                RejectedProcesses = rejected,
            };
        }

        // 写盘：经配置写入工作单元（SET-03）；失败如实折算（旧文件保持原样）。
        // Migration is a normal first-write path: the target was confirmed absent above, so the
        // missing-file baseline is the only admitted input. Keep this call through the shared gate
        // to make the admission visible to review tooling and future callers.
        var targetLoad = _targetStore.Load();
        var save = SettingsWriteGate.SaveAfterLoad(_targetStore, targetLoad, merged);
        if (!save.Succeeded)
        {
            return new LegacySettingsImportResult(
                false, $"写入机器级配置失败：{save.Error}（旧文件保持原样）", 0, 0, notes, [])
            {
                PendingOtherUserProfiles = pendingSources,
                Origins = origins,
                RejectedProcesses = rejected,
            };
        }

        // 备份：已消费候选改名留档；失败逐条记警告，文件保留在原位。
        var backups = BackupConsumed(consumed, notes);

        return new LegacySettingsImportResult(
            true, null, merged.Games.Count, merged.AntiCheat.Count, notes, backups)
        {
            PendingOtherUserProfiles = pendingSources,
            Origins = origins,
            RejectedProcesses = rejected,
        };
    }

    /// <summary>分流（SEC-02）：需要显式确认的来源进 pending（只收集元数据），其余进 importable；输入顺序保持不变。</summary>
    private static (List<LegacySettingsCandidate> Importable, List<LegacySettingsCandidate> Pending) SplitByTrust(
        List<LegacySettingsCandidate> discovered,
        bool allowOtherUserProfiles)
    {
        var importable = new List<LegacySettingsCandidate>();
        var pending = new List<LegacySettingsCandidate>();
        foreach (var candidate in discovered)
        {
            if (!allowOtherUserProfiles
                && LegacySettingsImportPolicy.RequiresExplicitConfirmation(candidate.Source))
            {
                pending.Add(candidate);
            }
            else
            {
                importable.Add(candidate);
            }
        }

        return (importable, pending);
    }

    /// <summary>pending 候选只记元数据（内容未读取），并按原顺序写"跳过跨用户来源"的说明。</summary>
    private static List<LegacySettingsPendingSource> CollectPendingSources(
        List<LegacySettingsCandidate> pending,
        List<string> notes)
    {
        var pendingSources = pending
            .Select(c => new LegacySettingsPendingSource(c.FilePath, c.Owner, c.LastWriteTime, c.Source))
            .ToList();
        foreach (var candidate in pending)
        {
            notes.Add(
                $"跳过{candidate.Owner}的旧配置（{LegacySettingsImportPolicy.Describe(candidate.Source)}，"
                + $"跨用户来源需显式确认，内容未读取）：{candidate.FilePath}");
        }

        return pendingSources;
    }

    /// <summary>
    /// 合并阶段：逐候选加载并按 Process 名去重合并。consumed 是内容真正被采用的候选（供改名备份）；
    /// gameOwners / antiCheatOwners 去重表只在合并期间使用。
    /// </summary>
    private static (
        OptimizerSettings Merged,
        List<LegacySettingsCandidate> Consumed,
        List<LegacySettingsEntryOrigin> Origins,
        List<string> Rejected) MergeCandidates(
        List<LegacySettingsCandidate> importable,
        List<string> notes)
    {
        var merged = new OptimizerSettings();
        var gameOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var antiCheatOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var consumed = new List<LegacySettingsCandidate>();
        var origins = new List<LegacySettingsEntryOrigin>();
        var rejected = new List<string>();

        foreach (var candidate in importable)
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
                merged.Games.Add, notes, origins, rejected, "游戏", GameSettingsValidator.IsValid);
            Merge(load.Settings.AntiCheat.Select(a => (a.Process, a)), antiCheatOwners, candidate,
                merged.AntiCheat.Add, notes, origins, rejected, "反作弊", GameSettingsValidator.IsValid);
            consumed.Add(candidate);
        }

        return (merged, consumed, origins, rejected);
    }

    /// <summary>备份阶段：已消费候选改名为 <c>.migrated-&lt;owner&gt;-&lt;时间戳&gt;.bak</c>；失败逐条记警告（文件保留在原位）。</summary>
    private static List<string> BackupConsumed(
        List<LegacySettingsCandidate> consumed,
        List<string> notes)
    {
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

        return backups;
    }

    /// <summary>
    /// 按 Process 名合并去重：首个（修改时间最新的候选）出现的条目胜出，冲突逐条记录。
    /// 每个条目先过准入（SEC-02）：进程名形状 → 关键进程 → 条目自身校验；被拒条目逐条记录来源，
    /// 不会阻断同一文件里其余合法条目。
    /// </summary>
    private static void Merge<T>(
        IEnumerable<(string Process, T Item)> items,
        Dictionary<string, string> owners,
        LegacySettingsCandidate candidate,
        Action<T> add,
        List<string> notes,
        List<LegacySettingsEntryOrigin> origins,
        List<string> rejected,
        string kind,
        Func<T, bool> isValid)
        where T : class
    {
        foreach (var (process, item) in items)
        {
            var name = process?.Trim() ?? string.Empty;

            if (!LegacySettingsImportPolicy.IsValidProcessName(name))
            {
                notes.Add($"跳过无效{kind}条目：进程名不合法（{DescribeProcess(name)}，来源 {candidate.Owner}）");
                continue;
            }

            if (LegacySettingsImportPolicy.IsProtectedProcess(name))
            {
                if (!rejected.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    rejected.Add(name);
                }

                notes.Add($"拒绝关键系统进程：{name}（{kind}，来源 {candidate.Owner}）——"
                    + "不得给会话 / 鉴权 / 服务控制等系统进程设置优先级或亲和性");
                continue;
            }

            if (!isValid(item))
            {
                notes.Add($"跳过无效{kind}条目：{name}（Name/Process 为空或优先级越界，来源 {candidate.Owner}）");
                continue;
            }

            if (owners.TryGetValue(name, out var winner))
            {
                notes.Add($"条目冲突：{kind} {name} 采用 {winner} 的配置（文件较新），忽略 {candidate.Owner} 的同名项");
                continue;
            }

            owners[name] = candidate.Owner;
            add(item);
            origins.Add(new LegacySettingsEntryOrigin(kind, name, candidate.Owner, candidate.Source));
        }
    }

    /// <summary>被拒条目的定位文本：空名如实说明，避免备注里出现连续空白。</summary>
    private static string DescribeProcess(string name) =>
        string.IsNullOrWhiteSpace(name) ? "进程名为空" : name;
}
