using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Optimization;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Backup;

/// <summary>
/// 配置急救与备份管理用例（FEAT-35）：列出 <c>%ProgramData%\GameOptimizer</c> 里由本工具生成的
/// <c>games.json.&lt;原因&gt;-&lt;时间戳&gt;.bak</c> 备份，预览备份内容与当前配置的差异，经既有配置写入工作单元
/// 恢复（锁内先备份当前文件 → 原子替换），并在恢复后按新配置核对订阅；另提供按原因保留 N 份与手动清理。
/// <para>边界：只做 <c>%ProgramData%</c> 内的文件操作，零系统写入；<c>profiles.json</c> 由设计不产生
/// <c>.bak</c>（可回退性由“上一档”槽与 <c>games.json</c> 的写前备份承担，见 data-and-migrations），
/// 因此清单只覆盖 <c>games.json</c> 的备份族。快照目录不在此列（FEAT-12 的既有能力）。
/// 备份内容用只读解析器读取 —— 绝不调用 <see cref="JsonGameSettingsStore.Load"/> 指向备份文件
/// （那会对旧数组格式就地迁移、对损坏内容生成 <c>.Invalid</c> 备份，都是写副作用）。</para>
/// <para>恢复只接受通过 <see cref="Preview"/> 的预览对象（两阶段）：恢复的是用户确认过的同一份内容；
/// 当前配置损坏 / 暂不可读不是恢复的前置阻断（恢复正是修复路径），但当前文件仍会在写入前被备份，
/// 恢复动作本身也可回退。恢复后的订阅核对把游戏与反作弊两段都交给协调器 —— 整份替换可能清空任一段，
/// 空目标列表必须让对应订阅禁用（WMI-02）。</para>
/// </summary>
public sealed class SettingsBackupService
{
    /// <summary>备份文件读取上限（与配置导入同一口径：预览要把整个文件读进内存）。</summary>
    public const long MaxBackupFileBytes = 5 * 1024 * 1024;

    /// <summary>按原因保留的默认份数（同类保留 N 份；基线 / 当前文件永不在清理范围）。</summary>
    public const int DefaultKeepPerReason = 10;

    private static readonly Regex FileNamePattern = new(
        @"^(?<reason>[A-Za-z][A-Za-z0-9_-]*)-(?<stamp>\d{8}-\d{6}(?:-\d{3})?)(?:-[0-9a-fA-F]{32})?\.bak$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly IGameDataLocations _locations;
    private readonly IGameSettingsStore _store;
    private readonly SubscriptionReconciliationCoordinator _reconciler;

    public SettingsBackupService(
        IGameDataLocations locations,
        IGameSettingsStore store,
        SubscriptionReconciliationCoordinator reconciler)
    {
        _locations = locations;
        _store = store;
        _reconciler = reconciler;
    }

    /// <summary>备份所在的目录（games.json 的同目录）。</summary>
    public string DirectoryPath => Path.GetDirectoryName(_locations.GamesJsonPath) ?? _locations.DataDirectory;

    /// <summary>
    /// 列出全部 <c>&lt;games.json&gt;.*.bak</c> 备份（按时间倒序；无法识别命名的文件也列出）。
    /// 目录不存在视为空清单（全新安装没有备份）；枚举失败如实返回原因（“读不到”不等于“没有备份”）。
    /// </summary>
    public SettingsBackupListResult List()
    {
        try
        {
            var directory = DirectoryPath;
            if (!Directory.Exists(directory))
            {
                return new SettingsBackupListResult([]);
            }

            var liveName = Path.GetFileName(_locations.GamesJsonPath);
            var entries = new List<SettingsBackupEntry>();
            foreach (var path in Directory.EnumerateFiles(directory, liveName + ".*.bak"))
            {
                var info = new FileInfo(path);
                var parsed = ParseFileName(info.Name, liveName);
                entries.Add(new SettingsBackupEntry(
                    info.FullName,
                    info.Name,
                    parsed.Reason,
                    parsed.Timestamp ?? new DateTimeOffset(info.LastWriteTime),
                    info.Length,
                    parsed.Recognized));
            }

            return new SettingsBackupListResult(entries
                .OrderByDescending(entry => entry.Timestamp)
                .ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList());
        }
        catch (Exception ex)
        {
            return new SettingsBackupListResult([], $"枚举备份目录失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 只读预览一份备份：解析内容（当前根对象格式或旧数组格式）、计算与当前配置的条目差异。
    /// 当前配置不可读（Corrupt / Transient）时不做差异（对兜底列表的差异会误导），只如实说明。
    /// 预览零系统写入，也不修改备份文件。
    /// </summary>
    public SettingsBackupPreview Preview(string backupPath)
    {
        if (!TryDescribeBackup(backupPath, out var entry, out var rejection))
        {
            return new SettingsBackupPreview
            {
                Path = backupPath ?? string.Empty,
                FileName = Path.GetFileName(backupPath ?? string.Empty),
                Outcome = SettingsBackupPreviewOutcome.Rejected,
                Error = rejection,
            };
        }

        if (entry.SizeBytes > MaxBackupFileBytes)
        {
            return Reject(entry, SettingsBackupPreviewOutcome.TooLarge,
                $"备份文件大小超过上限（{MaxBackupFileBytes / (1024 * 1024)} MB），已拒绝读取");
        }

        string raw;
        try
        {
            raw = File.ReadAllText(entry.Path);
        }
        catch (Exception ex)
        {
            return Reject(entry, SettingsBackupPreviewOutcome.Corrupt, $"读取备份文件失败：{ex.Message}");
        }

        var (settings, error, warnings, outcome) = ParseBackupContent(raw);
        if (settings is null)
        {
            return Reject(entry, outcome, error ?? "备份内容不是有效的配置");
        }

        var current = _store.LoadReadOnly();
        var currentReadable = current.CanApplyToSystem;
        return new SettingsBackupPreview
        {
            Path = entry.Path,
            FileName = entry.FileName,
            Outcome = SettingsBackupPreviewOutcome.Ok,
            Settings = settings,
            GamesInBackup = settings.Games.Count,
            AntiCheatInBackup = settings.AntiCheat.Count,
            CurrentReadable = currentReadable,
            Games = currentReadable ? DiffGames(settings.Games, current.Settings.Games) : SettingsBackupDiff.Empty,
            AntiCheat = currentReadable
                ? DiffAntiCheat(settings.AntiCheat, current.Settings.AntiCheat)
                : SettingsBackupDiff.Empty,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// 应用已确认的恢复（两阶段：只有通过 <see cref="Preview"/> 的预览对象可恢复）：经 SEC-05 准入过滤与
    /// 条目数值 / 枚举范围复核（非法即整份拒绝、零写入）→ 配置写入工作单元（锁内备份当前文件 + 原子替换）→
    /// 按新配置核对游戏与反作弊两段订阅。
    /// 恢复成功但订阅核对未完成时，配置已写入且不回滚（下次启动的既有核对继续收敛），失败只进备注。
    /// </summary>
    public SettingsBackupRestoreResult Restore(SettingsBackupPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (!preview.CanRestore || preview.Settings is null)
        {
            return new SettingsBackupRestoreResult(
                false,
                preview.Error ?? $"备份不可恢复（{DescribeOutcome(preview.Outcome)}）");
        }

        if (preview.Settings.Games is null || preview.Settings.AntiCheat is null)
        {
            return new SettingsBackupRestoreResult(
                false,
                "备份配置段不完整（games / antiCheat 为空引用），未恢复（当前配置保持不变）");
        }

        // SEC-05：与快照恢复 / 配置档切换同一份准入过滤 —— 手工编辑过的备份不能经恢复写回受保护进程。
        var (filtered, rejected) = ProcessTargetPolicy.FilterSettings(preview.Settings);
        if (rejected.Count > 0 && filtered.Games.Count == 0 && filtered.AntiCheat.Count == 0)
        {
            return new SettingsBackupRestoreResult(
                false,
                $"备份中的条目全部不得写入（{string.Join("、", rejected)}），未恢复（当前配置保持不变）");
        }

        // 预览属性公开可写，进入写单元前复核过滤后条目的数值 / 枚举 / 字段范围（与 MapGame / MapAntiCheat 同口径）；
        // 任一剩余条目非法即整份拒绝，零写盘、零订阅写入。
        var invalidEntry = filtered.Games
            .Select(SettingsCandidateValidator.DescribeGameValuesRejection)
            .FirstOrDefault(rejection => rejection is not null)
            ?? filtered.AntiCheat
                .Select(SettingsCandidateValidator.DescribeAntiCheatValuesRejection)
                .FirstOrDefault(rejection => rejection is not null);
        if (invalidEntry is not null)
        {
            return new SettingsBackupRestoreResult(
                false,
                $"备份包含无效条目（{invalidEntry}），未恢复（当前配置保持不变）");
        }

        // Explicit recovery path: the confirmed backup preview is the repair source even when the
        // current file is Corrupt / Transient; the store still performs its lock, backup and atomic replace.
        var save = SettingsWriteGate.SaveRecovery(
            _store,
            filtered,
            new SettingsWriteOptions { BackupReason = SettingsBackupReasons.FirstAid });
        if (!save.Succeeded)
        {
            return new SettingsBackupRestoreResult(
                false,
                save.BackupFailed
                    ? $"恢复前备份当前配置失败，已取消恢复（当前配置未修改）：{save.Error}"
                    : $"恢复配置失败（当前配置未修改）：{save.Error}",
                save.BackupPath);
        }

        var result = new SettingsBackupRestoreResult(
            true,
            null,
            save.BackupPath,
            filtered.Games.Count,
            filtered.AntiCheat.Count);

        var notes = new List<string>();
        if (rejected.Count > 0)
        {
            notes.Add($"{rejected.Count} 个不得写入的条目已过滤：{string.Join("、", rejected)}");
        }

        notes.AddRange(ReconcileAfterRestore(filtered));
        return result with { Notes = notes };
    }

    /// <summary>
    /// 删除指定的备份文件（手动清理）：只接受本目录内、文件名符合 <c>&lt;live&gt;.*.bak</c> 的文件，
    /// 现网 <c>games.json</c> 与任何非备份文件一律拒绝。逐文件失败不阻断其余文件。
    /// </summary>
    public SettingsBackupCleanupResult Delete(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var deletedNames = new List<string>();
        var failures = new List<string>();
        foreach (var path in paths)
        {
            if (!TryDescribeBackup(path, out var entry, out var rejection))
            {
                failures.Add($"{Path.GetFileName(path ?? string.Empty)}：{rejection}");
                continue;
            }

            try
            {
                File.Delete(entry.Path);
                deletedNames.Add(entry.FileName);
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.FileName}：{ex.Message}");
            }
        }

        return new SettingsBackupCleanupResult(deletedNames.Count, deletedNames, failures);
    }

    /// <summary>
    /// 按命名原因保留最近 <paramref name="keepPerReason"/> 份（未知原因与无法识别命名的文件按同一组处理），
    /// 删除更旧的多余备份。只删备份，不触碰现网配置；单文件失败如实进入 <see cref="SettingsBackupCleanupResult.Failures"/>。
    /// </summary>
    public SettingsBackupCleanupResult Prune(int keepPerReason = DefaultKeepPerReason)
    {
        if (keepPerReason < 0)
        {
            return new SettingsBackupCleanupResult(0, [], ["保留份数不得为负数"]);
        }

        var listed = List();
        if (!listed.Succeeded)
        {
            return new SettingsBackupCleanupResult(0, [], [listed.Error ?? "读取备份清单失败"]);
        }

        var toDelete = listed.Backups
            .GroupBy(entry => entry.Reason.Length == 0 ? "(unknown)" : entry.Reason, StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group
                .OrderByDescending(entry => entry.Timestamp)
                .ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                .Skip(keepPerReason))
            .Select(entry => entry.Path)
            .ToList();
        return Delete(toDelete);
    }

    /// <summary>
    /// 解析备份内容（纯读）：当前根对象格式要求 schemaVersion 为当前版本；旧数组格式按既有迁移解析器读取
    /// （输出标注为“旧格式，恢复时按当前格式写出”）。两段都为空只在显式空数组（CFG-05）或旧数组解析成功时
    /// 合法；根节点不受支持 / 条目全部无效按损坏处理。
    /// </summary>
    private static (OptimizerSettings? Settings, string? Error, IReadOnlyList<string> Warnings, SettingsBackupPreviewOutcome Outcome)
        ParseBackupContent(string raw)
    {
        var warnings = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            return (null, $"备份内容不是有效的 JSON：{ex.Message}", warnings, SettingsBackupPreviewOutcome.Corrupt);
        }

        using (document)
        {
            var root = document.RootElement;
            switch (root.ValueKind)
            {
                case JsonValueKind.Object:
                {
                    var schemaVersion = GameSettingsJsonCodec.ReadSchemaVersion(root);
                    if (schemaVersion != OptimizerSettings.CurrentSchemaVersion)
                    {
                        return (null,
                            $"备份的 schemaVersion={schemaVersion} 不是当前支持的版本 {OptimizerSettings.CurrentSchemaVersion}，未猜旧格式",
                            warnings,
                            SettingsBackupPreviewOutcome.UnsupportedFormat);
                    }

                    var games = GameSettingsJsonCodec.ReadGames(root, warnings);
                    var antiCheat = GameSettingsJsonCodec.ReadAntiCheat(root, warnings);
                    if (games.Count == 0 && antiCheat.Count == 0
                        && !(IsExplicitlyEmptyArray(root, "games") && IsExplicitlyEmptyArray(root, "antiCheat")))
                    {
                        return (null, "备份解析后没有有效条目（段缺失或条目全部无效）", warnings,
                            SettingsBackupPreviewOutcome.Corrupt);
                    }

                    return (new OptimizerSettings
                    {
                        SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                        Games = games,
                        AntiCheat = antiCheat,
                    }, null, warnings, SettingsBackupPreviewOutcome.Ok);
                }

                case JsonValueKind.Array:
                {
                    // 旧数组格式（迁移前的 games.json）备份：用既有迁移解析器读取，恢复时按当前格式写出。
                    var (games, antiCheat) = GameSettingsJsonCodec.ReadLegacyArrayEntries(root, warnings);
                    if (games.Count == 0 && antiCheat.Count == 0)
                    {
                        return (null, "备份为旧数组格式且解析后没有有效条目", warnings,
                            SettingsBackupPreviewOutcome.Corrupt);
                    }

                    warnings.Add("备份为旧数组格式；恢复后按当前根对象格式写出");
                    return (new OptimizerSettings
                    {
                        SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                        Games = games,
                        AntiCheat = antiCheat,
                    }, null, warnings, SettingsBackupPreviewOutcome.Ok);
                }

                default:
                    return (null, "备份根节点不是对象或数组（无法识别为 games.json 备份）", warnings,
                        SettingsBackupPreviewOutcome.Corrupt);
            }
        }
    }

    /// <summary>段存在、是数组且长度为 0（CFG-05 的“合法空配置”判定，与读取端同一口径）。</summary>
    private static bool IsExplicitlyEmptyArray(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var element)
        && element.ValueKind == JsonValueKind.Array
        && element.GetArrayLength() == 0;

    /// <summary>游戏差异：按归一化进程名配对（SET-07），同名按全部生效字段判相同 / 不同。</summary>
    private static SettingsBackupDiff DiffGames(IReadOnlyList<GameDefinition> backup, IReadOnlyList<GameDefinition> current)
    {
        var added = 0;
        var changed = 0;
        var unchanged = 0;
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in backup)
        {
            var existing = current.FirstOrDefault(candidate => GameSettingsSemantics.SameProcess(candidate.Process, entry.Process));
            if (existing is null)
            {
                added++;
                continue;
            }

            matched.Add(GameSettingsSemantics.ProcessKey(existing.Process));
            if (GameSettingsSemantics.SameGame(existing, entry))
            {
                unchanged++;
            }
            else
            {
                changed++;
            }
        }

        var removed = current.Count(candidate => !matched.Contains(GameSettingsSemantics.ProcessKey(candidate.Process)));
        return new SettingsBackupDiff(added, removed, changed, unchanged);
    }

    /// <summary>反作弊差异：口径与 <see cref="DiffGames"/> 相同（各自按自己的进程名配对）。</summary>
    private static SettingsBackupDiff DiffAntiCheat(
        IReadOnlyList<AntiCheatDefinition> backup, IReadOnlyList<AntiCheatDefinition> current)
    {
        var added = 0;
        var changed = 0;
        var unchanged = 0;
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in backup)
        {
            var existing = current.FirstOrDefault(candidate => GameSettingsSemantics.SameProcess(candidate.Process, entry.Process));
            if (existing is null)
            {
                added++;
                continue;
            }

            matched.Add(GameSettingsSemantics.ProcessKey(existing.Process));
            if (GameSettingsSemantics.SameAntiCheat(existing, entry))
            {
                unchanged++;
            }
            else
            {
                changed++;
            }
        }

        var removed = current.Count(candidate => !matched.Contains(GameSettingsSemantics.ProcessKey(candidate.Process)));
        return new SettingsBackupDiff(added, removed, changed, unchanged);
    }

    /// <summary>
    /// 恢复后的订阅核对（整份替换 → 两段都核对；空目标列表 → 订阅禁用，WMI-02）。
    /// 核对失败只记备注、不回滚已写入的配置（下次启动的既有核对继续收敛）。
    /// </summary>
    private IEnumerable<string> ReconcileAfterRestore(OptimizerSettings settings)
    {
        var notes = new List<string>();
        try
        {
            var reconciliation = _reconciler.ReconcileAfterSettingsChange(
                settings, SettingsChangeSections.Games | SettingsChangeSections.AntiCheat);
            foreach (var note in reconciliation.FailureNotes())
            {
                notes.Add($"恢复后{note}");
            }

            foreach (var item in reconciliation.Items)
            {
                if (item.Result.Outcome == WmiSubscriptionRefreshOutcome.Disabled)
                {
                    notes.Add($"恢复后{item.Result.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            notes.Add($"恢复后订阅核对未执行：{ex.Message}（下次启动会再次核对）");
        }

        return notes;
    }

    /// <summary>
    /// 把路径解析为“本目录内的一份 games.json 备份”；不是备份（现网文件、目录外路径、临时文件、
    /// 其它扩展名）时返回 false 并给出原因。
    /// </summary>
    private bool TryDescribeBackup(string? path, out SettingsBackupEntry entry, out string? rejection)
    {
        entry = null!;
        rejection = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            rejection = "备份路径为空";
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex)
        {
            rejection = $"备份路径无效：{ex.Message}";
            return false;
        }

        var directory = Path.GetFullPath(DirectoryPath);
        var parent = Path.GetDirectoryName(fullPath);
        if (!string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase))
        {
            rejection = "只允许处理数据目录中的 games.json 备份";
            return false;
        }

        var liveName = Path.GetFileName(_locations.GamesJsonPath);
        var fileName = Path.GetFileName(fullPath);
        if (!fileName.StartsWith(liveName + ".", StringComparison.OrdinalIgnoreCase)
            || !fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase)
            || fileName.Length <= (liveName + "..bak").Length)
        {
            rejection = "不是 games.json 的备份文件";
            return false;
        }

        if (!File.Exists(fullPath))
        {
            rejection = "备份文件不存在";
            return false;
        }

        var info = new FileInfo(fullPath);
        var parsed = ParseFileName(info.Name, liveName);
        entry = new SettingsBackupEntry(
            info.FullName,
            info.Name,
            parsed.Reason,
            parsed.Timestamp ?? new DateTimeOffset(info.LastWriteTime),
            info.Length,
            parsed.Recognized);
        return true;
    }

    /// <summary>
    /// 从 <c>&lt;live&gt;.&lt;reason&gt;-&lt;yyyyMMdd-HHmmss&gt;.bak</c> 里解析原因与时间戳；
    /// 不符合该命名（用户手工复制的 <c>games.json.my-backup.bak</c> 等）时返回空原因与
    /// <c>Recognized=false</c>，时间戳留给文件最后写入时间兜底。
    /// </summary>
    private static (string Reason, DateTimeOffset? Timestamp, bool Recognized) ParseFileName(string fileName, string liveName)
    {
        var remainder = fileName.Length > liveName.Length + 1 ? fileName[(liveName.Length + 1)..] : string.Empty;
        var match = FileNamePattern.Match(remainder);
        if (!match.Success)
        {
            return (string.Empty, null, false);
        }

        var reason = match.Groups["reason"].Value;
        var stamp = match.Groups["stamp"].Value;
        var formats = stamp.Length == 19
            ? new[] { "yyyyMMdd-HHmmss-fff" }
            : new[] { "yyyyMMdd-HHmmss" };
        return DateTime.TryParseExact(
            stamp, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var timestamp)
            ? (reason, new DateTimeOffset(timestamp), true)
            : (reason, null, true);
    }

    private static SettingsBackupPreview Reject(
        SettingsBackupEntry entry, SettingsBackupPreviewOutcome outcome, string error) => new()
    {
        Path = entry.Path,
        FileName = entry.FileName,
        Outcome = outcome,
        Error = error,
    };

    private static string DescribeOutcome(SettingsBackupPreviewOutcome outcome) => outcome switch
    {
        SettingsBackupPreviewOutcome.Ok => "可恢复",
        SettingsBackupPreviewOutcome.Rejected => "不是本工具生成的配置备份",
        SettingsBackupPreviewOutcome.TooLarge => "备份文件过大",
        SettingsBackupPreviewOutcome.Corrupt => "备份内容损坏",
        SettingsBackupPreviewOutcome.UnsupportedFormat => "备份格式版本不受支持",
        _ => outcome.ToString(),
    };
}
