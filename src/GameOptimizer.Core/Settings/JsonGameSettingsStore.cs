using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 基于 games.json（带版本根对象格式，schemaVersion=1）的配置存储。
/// 解析失败/格式不受支持时回退内置默认并在结果中说明原因，不静默覆盖用户数据。
/// 旧数组格式在加载时自动迁移（P3）：备份原文件（*.Legacy-时间戳.bak）后原子写入新格式；
/// 解析失败时备份为 *.Invalid-时间戳.bak 并保持原文件不动，回退内置默认。
/// <para>写入是配置写入工作单元（SET-03）：跨进程文件锁串行（同目录 <c>games.json.lock</c>，有界等待）→
/// 写前备份（可选，锁内完成，失败即取消写回）→ 唯一临时文件（进程 ID + GUID，不再共用 <c>games.json.tmp</c>）→
/// 原子替换（只对共享 / 锁定冲突做有界重试）。失败时清理自己的临时文件，原文件与备份保持可恢复。
/// UTF-8 无 BOM；非 ASCII 字符不转义（与既有 games.json 一致，便于用户手编）。</para>
/// <para>锁只覆盖一次配置写入：从不与 WMI 的 <c>Global\GameOptimizer.SystemState</c> 或其他跨进程锁嵌套持有
/// （配置写入返回后，调用方才继续订阅 / 电源计划等系统写入），因此不存在反向锁序。</para>
/// 加载结果带结局分档（CFG-01）：读取失败做有限重试，仍失败时可用本进程内上次成功的配置（last-known-good）
/// 兜底展示，但只有"读取成功"与"文件不存在"两种结局允许调用方把结果写进系统。
/// </summary>
public sealed class JsonGameSettingsStore : IGameSettingsStore
{
    /// <summary>读取尝试次数（瞬时共享冲突 / 杀软扫描窗口通常在一次重试内结束）。</summary>
    private const int ReadAttempts = 3;

    /// <summary>原子替换的重试次数（仅共享 / 锁定冲突；10 × 50 ms 覆盖一次扫描窗口）。</summary>
    private const int ReplaceAttempts = 10;

    /// <summary>旧数组迁移前备份的命名原因（<c>games.json.Legacy-&lt;时间戳&gt;.bak</c>）。</summary>
    private const string LegacyBackupReason = "Legacy";

    /// <summary>配置写入锁的默认等待上限（SET-03）：单次写入是毫秒级，等不到即如实失败，绝不无限等待。</summary>
    private static readonly TimeSpan DefaultWriteLockTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>紧凑排版（内嵌进 <c>profiles.json</c> 的场景配置档快照用）：编码器与缩进口径同上。</summary>
    private static readonly JsonWriterOptions CompactWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _filePath;
    private readonly TimeSpan _readRetryDelay;
    private readonly TimeSpan _writeLockTimeout;
    private readonly TimeSpan _writeRetryDelay;

    /// <summary>本进程内上一次成功读取的配置（只在读取失败时投递，不参与任何写盘）。</summary>
    private OptimizerSettings? _lastKnownGood;

    public JsonGameSettingsStore(string filePath)
        : this(filePath, TimeSpan.FromMilliseconds(40), DefaultWriteLockTimeout, TimeSpan.FromMilliseconds(50))
    {
    }

    /// <summary>测试接缝：可把重试间隔压到零，避免用例为注入的读取失败等待。</summary>
    internal JsonGameSettingsStore(string filePath, TimeSpan readRetryDelay)
        : this(filePath, readRetryDelay, DefaultWriteLockTimeout, TimeSpan.FromMilliseconds(50))
    {
    }

    /// <summary>测试接缝：写锁等待与替换重试间隔可压到毫秒级，用例不必为"有界失败"等满默认窗口。</summary>
    internal JsonGameSettingsStore(string filePath, TimeSpan readRetryDelay, TimeSpan writeLockTimeout, TimeSpan writeRetryDelay)
    {
        _filePath = filePath;
        _readRetryDelay = readRetryDelay;
        _writeLockTimeout = writeLockTimeout;
        _writeRetryDelay = writeRetryDelay;
    }

    public SettingsLoadResult Load()
    {
        if (!File.Exists(_filePath))
        {
            return Defaults("games.json 不存在（已回退内置默认列表）", SettingsLoadOutcome.Missing);
        }

        var (raw, readError) = ReadWithRetry();
        if (raw is null)
        {
            // 文件在重试期间被删除：非"读不到"，按缺失处理（默认列表是合法基线）。
            if (!File.Exists(_filePath))
            {
                return Defaults("games.json 不存在（已回退内置默认列表）", SettingsLoadOutcome.Missing);
            }

            return Unreadable($"读取 games.json 失败：{readError}");
        }

        SettingsLoadResult result;
        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            result = document.RootElement.ValueKind switch
            {
                // 旧数组格式：解析并就地迁移（备份原文件后原子写入新格式）。
                JsonValueKind.Array => LoadLegacyArray(document.RootElement),
                // 当前根对象格式。
                JsonValueKind.Object => ParseRootObject(document.RootElement),
                // 其它根节点不受支持：如实回退，不进入对象解析（对象读取 API 对非对象节点会抛异常）。
                _ => Defaults("games.json 根节点不是对象（已回退内置默认列表）", SettingsLoadOutcome.Corrupt),
            };
        }
        catch (JsonException ex)
        {
            return LoadCorruptFile(ex);
        }

        if (result.Outcome == SettingsLoadOutcome.Ok)
        {
            _lastKnownGood = result.Settings;
        }

        return result;
    }

    /// <summary>
    /// 读取文件并做有限重试：杀软扫描、并发原子替换、临时锁都可能让一次读取瞬时失败，
    /// 重试能跨过这些窗口而不必把结果降级成"不可用"。文件在重试期间消失由调用方按缺失处理。
    /// </summary>
    private (string? Text, string? Error) ReadWithRetry()
    {
        string? lastError = null;
        for (var attempt = 1; attempt <= ReadAttempts; attempt++)
        {
            try
            {
                return (File.ReadAllText(_filePath), null);
            }
            catch (Exception ex) when (IsRetryable(ex))
            {
                lastError = ex.Message;
                if (attempt < ReadAttempts && _readRetryDelay > TimeSpan.Zero)
                {
                    Thread.Sleep(_readRetryDelay);
                }
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
                break;
            }
        }

        return (null, lastError);
    }

    /// <summary>可重试的读取异常：共享冲突 / 文件系统抖动 / 瞬时权限（其余异常直接定性为读取失败）。</summary>
    private static bool IsRetryable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    /// <summary>
    /// 根对象格式解析：schemaVersion 兼容性警告 + games / antiCheat 两段逐条映射（无效条目跳过并警告），
    /// 两段皆无有效条目时回退内置默认并记为"内容不可用"（文件在，但按它不是用户配置）。
    /// </summary>
    private SettingsLoadResult ParseRootObject(JsonElement root)
    {
        var warnings = new List<string>();

        var schemaVersion = ReadSchemaVersion(root);
        if (schemaVersion != OptimizerSettings.CurrentSchemaVersion)
        {
            warnings.Add($"schemaVersion={schemaVersion} 非当前版本 {OptimizerSettings.CurrentSchemaVersion}，按当前规则解析");
        }

        var games = ReadGames(root, warnings);
        var antiCheat = ReadAntiCheat(root, warnings);

        if (games.Count == 0 && antiCheat.Count == 0)
        {
            return Defaults("games.json 解析后无有效条目（已回退内置默认列表）", SettingsLoadOutcome.Corrupt, warnings);
        }

        return new SettingsLoadResult
        {
            Settings = new OptimizerSettings
            {
                SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                Games = games,
                AntiCheat = antiCheat,
            },
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// 读取 schemaVersion；属性缺失或不是整数时记为 0（即触发非当前版本警告）。
    /// FEAT-03 导入候选文件的结构闸复用同一读取（SET-02），两处对"什么算有效 schemaVersion"不可能漂移。
    /// </summary>
    internal static int ReadSchemaVersion(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("schemaVersion", out var versionElement)
        // 明确的 Number 判定：手写成字符串的 "schemaVersion": "1" 按缺失处理，
        // 而不是让 TryGetInt32 在非数字节点上抛异常把"可如实报告损坏"变成"调用方崩溃"。
        && versionElement.ValueKind == JsonValueKind.Number
        && versionElement.TryGetInt32(out var parsedVersion)
            ? parsedVersion
            : 0;

    /// <summary>games 段映射：缺失或非数组返回空列表，无效条目跳过并逐条警告。</summary>
    private static List<GameDefinition> ReadGames(JsonElement root, List<string> warnings)
    {
        var games = new List<GameDefinition>();
        if (!root.TryGetProperty("games", out var gamesElement) || gamesElement.ValueKind != JsonValueKind.Array)
        {
            return games;
        }

        foreach (var item in gamesElement.EnumerateArray())
        {
            if (MapGame(item) is { } game)
            {
                games.Add(game);
            }
            else
            {
                warnings.Add("games 段存在无效条目，已跳过（Name/Process 为空或优先级越界）");
            }
        }

        return games;
    }

    /// <summary>antiCheat 段映射：缺失或非数组返回空列表，无效条目跳过并逐条警告。</summary>
    private static List<AntiCheatDefinition> ReadAntiCheat(JsonElement root, List<string> warnings)
    {
        var antiCheat = new List<AntiCheatDefinition>();
        if (!root.TryGetProperty("antiCheat", out var antiCheatElement) || antiCheatElement.ValueKind != JsonValueKind.Array)
        {
            return antiCheat;
        }

        foreach (var item in antiCheatElement.EnumerateArray())
        {
            if (MapAntiCheat(item) is { } entry)
            {
                antiCheat.Add(entry);
            }
            else
            {
                warnings.Add("antiCheat 段存在无效条目，已跳过（Name/Process 为空或优先级越界）");
            }
        }

        return antiCheat;
    }

    public SettingsSaveResult Save(OptimizerSettings settings) => Save(settings, SettingsWriteOptions.None);

    /// <summary>
    /// 配置写入工作单元（SET-03）：先取跨进程写锁，再在锁内完成"写前备份 → 唯一临时文件 → 原子替换"。
    /// 锁等不到 / 备份失败 / 替换失败都返回明确失败，且不修改原文件；自己的临时文件无论成败都会清理。
    /// </summary>
    public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);

        using var writeLock = TryAcquireWriteLock(out var lockError);
        return writeLock is null
            ? SettingsSaveResult.Fail(lockError!)
            : WriteUnderLock(settings, options);
    }

    /// <summary>写锁文件路径（与 games.json 同目录；文件本身长期保留，持有句柄即持有锁）。</summary>
    private string WriteLockPath => _filePath + ".lock";

    /// <summary>
    /// 打开（或创建）写锁文件并独占持有：<see cref="FileShare.None"/> 让 App 与 Worker（Session 0）的
    /// 独立存储实例在同一临界区串行。仅共享冲突走有界重试，等不到即返回带原因的失败（调用方放弃写入）。
    /// </summary>
    private FileStream? TryAcquireWriteLock(out string? error)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                error = $"保存 games.json 失败：无法创建数据目录 {directory}：{ex.Message}";
                return null;
            }
        }

        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                error = null;
                return new FileStream(WriteLockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex)
            {
                var remaining = _writeLockTimeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    error = $"等待配置写入锁超时（{_writeLockTimeout.TotalSeconds:0.#} 秒）：另一进程正在写入 games.json，"
                        + $"本次未做任何修改（{ex.Message}）";
                    return null;
                }

                Thread.Sleep(_writeRetryDelay > TimeSpan.Zero && _writeRetryDelay < remaining ? _writeRetryDelay : remaining);
            }
            catch (Exception ex)
            {
                error = $"无法打开配置写入锁 {WriteLockPath}：{ex.Message}（本次未修改 games.json）";
                return null;
            }
        }
    }

    /// <summary>锁内的写入本体：备份（可选）→ 唯一临时文件 → 原子替换；失败清理自己的临时文件。</summary>
    private SettingsSaveResult WriteUnderLock(OptimizerSettings settings, SettingsWriteOptions options)
    {
        string? backupPath = null;
        if (!string.IsNullOrEmpty(options.BackupReason) && File.Exists(_filePath))
        {
            try
            {
                backupPath = $"{_filePath}.{options.BackupReason}-{DateTime.Now:yyyyMMdd-HHmmss}.bak";
                File.Copy(_filePath, backupPath, overwrite: true);
            }
            catch (Exception ex)
            {
                return SettingsSaveResult.Fail($"备份 games.json 失败：{ex.Message}") with { BackupFailed = true };
            }
        }

        var tempPath = $"{_filePath}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = File.Create(tempPath))
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                WriteJson(writer, settings);
            }

            ReplaceWithRetry(tempPath);
            return SettingsSaveResult.Ok with { BackupPath = backupPath };
        }
        catch (Exception ex)
        {
            // 替换失败时备份可能已写成：如实返回备份路径，供调用方提示"原配置仍可回退"。
            return SettingsSaveResult.Fail($"保存 games.json 失败：{ex.Message}") with { BackupPath = backupPath };
        }
        finally
        {
            DeleteOwnTempFile(tempPath);
        }
    }

    /// <summary>
    /// 原子替换：只对共享 / 锁定冲突做有界重试（读者以 FileShare.Read 打开目标时替换会被拒，瞬时窗口通常
    /// 在一次重试内结束）；磁盘满、权限拒绝等确定性失败立即向上抛出，不反复等待。
    /// </summary>
    private void ReplaceWithRetry(string tempPath)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, _filePath, overwrite: true);
                return;
            }
            catch (IOException ex) when (IsSharingConflict(ex) && attempt < ReplaceAttempts)
            {
                if (_writeRetryDelay > TimeSpan.Zero)
                {
                    Thread.Sleep(_writeRetryDelay);
                }
            }
        }
    }

    /// <summary>共享冲突（ERROR_SHARING_VIOLATION = 32）/ 锁定冲突（ERROR_LOCK_VIOLATION = 33）。</summary>
    private static bool IsSharingConflict(IOException ex) => (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>清理本次写入自己的临时文件；清理失败只留下一个唯一命名文件，不改变本次写入的结局。</summary>
    private static void DeleteOwnTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (Exception)
        {
            // 唯一命名（进程 ID + GUID）不会阻塞下一次写入；清理失败不覆盖主流程结果。
        }
    }

    /// <summary>旧数组格式的迁移路径：解析 → 无有效条目回退默认；否则备份原文件并原子写入新根对象格式（写入失败仅警告，本次内存生效）。</summary>
    private SettingsLoadResult LoadLegacyArray(JsonElement root)
    {
        var warnings = new List<string> { "games.json 为旧数组格式，已自动迁移为新格式（原文件已备份）" };
        var (games, antiCheat) = ReadLegacyArrayEntries(root, warnings);

        if (games.Count == 0 && antiCheat.Count == 0)
        {
            return Defaults("games.json 为旧数组格式且解析后无有效条目（已回退内置默认列表）", SettingsLoadOutcome.Corrupt, warnings);
        }

        // 迁移：经配置写入工作单元（锁内备份 + 唯一临时文件 + 原子替换）写新格式；
        // 备份失败即取消迁移写入（旧格式原文件保持不动，下次加载重试），写入失败仅警告、本次解析结果仍生效。
        var migrated = new OptimizerSettings
        {
            SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
            Games = games,
            AntiCheat = antiCheat,
        };
        var save = Save(migrated, new SettingsWriteOptions { BackupReason = LegacyBackupReason });
        if (save.BackupFailed)
        {
            warnings.Add("迁移前备份 games.json 失败");
        }

        if (!save.Succeeded)
        {
            warnings.Add($"迁移后的 games.json 写入失败（保留原文件，本次仅内存生效）：{save.Error}");
        }

        return new SettingsLoadResult
        {
            Settings = migrated,
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// 旧数组格式解析（只解析、不写盘）：非对象条目与无效游戏 / AntiCheat 条目逐条跳过并警告，
    /// 混合数组里末位的 AntiCheat 容器同样读入（旧版实现 Get-ValidAntiCheatEntries 语义）。
    /// </summary>
    private static (List<GameDefinition> Games, List<AntiCheatDefinition> AntiCheat) ReadLegacyArrayEntries(
        JsonElement root,
        List<string> warnings)
    {
        var games = new List<GameDefinition>();
        var antiCheat = new List<AntiCheatDefinition>();

        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                warnings.Add("旧格式数组存在非对象条目，已跳过");
                continue;
            }

            if (item.TryGetProperty("AntiCheat", out var legacyAntiCheat) && legacyAntiCheat.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in legacyAntiCheat.EnumerateArray())
                {
                    if (MapLegacyAntiCheat(entry) is { } antiCheatEntry)
                    {
                        antiCheat.Add(antiCheatEntry);
                    }
                    else
                    {
                        warnings.Add("旧格式 AntiCheat 段存在无效条目，已跳过（Process 为空或优先级非法）");
                    }
                }

                continue;
            }

            if (MapGame(item) is { } game)
            {
                games.Add(game);
            }
            else
            {
                warnings.Add("旧格式数组存在无效游戏条目，已跳过（Name/Process 为空或优先级越界）");
            }
        }

        return (games, antiCheat);
    }

    /// <summary>
    /// 解析失败：备份为 .Invalid 并保持原文件逐字节不动，回退内置默认（不静默覆盖）。
    /// SET-02：备份走"同一份损坏内容只写一次"，Worker 回调以秒级频率反复触发 Load 时不再按秒累积 .bak。
    /// </summary>
    private SettingsLoadResult LoadCorruptFile(JsonException ex)
    {
        var warnings = new List<string>();
        if (!BackupCorruptFileOnce())
        {
            warnings.Add("备份损坏的 games.json 失败");
        }

        return Defaults(
            $"games.json 解析失败：{ex.Message}（已备份原文件并回退内置默认列表）",
            SettingsLoadOutcome.Corrupt,
            warnings);
    }

    /// <summary>
    /// 损坏文件的"只备份一次"（SET-02）：已有内容相同的 <c>.Invalid-*.bak</c> 时不再复制——同一份损坏内容
    /// 在反复 Load 下不产生新备份；内容不同（新一轮损坏）时清掉旧备份，目录里始终只保留当前这份损坏内容的
    /// 备份。返回 false 表示备份未写成（调用方照旧记警告，不影响主流程）。
    /// </summary>
    private bool BackupCorruptFileOnce()
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                var existing = Directory.GetFiles(directory, $"{Path.GetFileName(_filePath)}.Invalid-*.bak");
                if (existing.Any(HasSameContentAsCurrent))
                {
                    return true;
                }

                foreach (var stale in existing)
                {
                    File.Delete(stale);
                }
            }
        }
        catch (Exception)
        {
            // 枚举 / 清理旧备份失败不阻断本次备份：下面仍会尝试写一份新备份。
        }

        return BackupFile("Invalid") is not null;
    }

    /// <summary>损坏文件与既有备份逐字节一致（长度不同即不等）；任一文件读不到时按"不同"处理（走重新备份）。</summary>
    private bool HasSameContentAsCurrent(string backupPath)
    {
        try
        {
            return File.ReadAllBytes(_filePath).AsSpan().SequenceEqual(File.ReadAllBytes(backupPath));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 文件存在但本次读不到（CFG-01）：优先用本进程内上次成功读取的配置兜底展示，
    /// 没有缓存时回退内置默认；两种情形都标记为 <see cref="SettingsLoadOutcome.Transient"/>，
    /// 调用方据此跳过一切系统写入。
    /// </summary>
    private SettingsLoadResult Unreadable(string reason)
    {
        var lastKnownGood = _lastKnownGood;
        if (lastKnownGood is not null)
        {
            return new SettingsLoadResult
            {
                Settings = lastKnownGood,
                Source = SettingsSource.LastKnownGood,
                Outcome = SettingsLoadOutcome.Transient,
                FallbackReason = $"{reason}（本次使用本进程内上次读取成功的配置；未按配置执行任何系统写入）",
            };
        }

        return Defaults(
            $"{reason}（未按配置执行任何系统写入）",
            SettingsLoadOutcome.Transient);
    }

    /// <summary>备份原文件为 games.json.&lt;reason&gt;-时间戳.bak；失败返回 null（不影响主流程）。</summary>
    private string? BackupFile(string reason)
    {
        try
        {
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var backupPath = $"{_filePath}.{reason}-{stamp}.bak";
            File.Copy(_filePath, backupPath, overwrite: true);
            return backupPath;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 按当前 games.json 格式序列化为文本（FEAT-03 配置导出复用同一写入器：导出格式与存储格式
    /// 共用一份实现，不可能各自漂移）。写入器与 <see cref="Save"/> 完全同源。
    /// <paramref name="indented"/> 只影响排版（场景配置档把这份文本作为内嵌对象写入 <c>profiles.json</c>，
    /// 用紧凑排版避免嵌套缩进错位）；字段名与取值不受影响。
    /// </summary>
    internal static string Serialize(OptimizerSettings settings, bool indented = true)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, indented ? WriterOptions : CompactWriterOptions))
        {
            WriteJson(writer, settings);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>以当前格式序列化（属性名与既有 games.json 完全一致：根小写、条目 PascalCase）。</summary>
    private static void WriteJson(Utf8JsonWriter writer, OptimizerSettings settings)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", OptimizerSettings.CurrentSchemaVersion);

        writer.WritePropertyName("games");
        writer.WriteStartArray();
        foreach (var game in settings.Games)
        {
            writer.WriteStartObject();
            writer.WriteString("Name", game.Name);
            writer.WriteString("Process", game.Process);
            writer.WriteNumber("Cpu", (int)game.Cpu);
            writer.WriteNumber("Io", (int)game.Io);
            // FEAT-18 可选字段：无约束时不写出（旧文件往返逐字节不变）。
            if (!string.IsNullOrWhiteSpace(game.InstallRoot))
            {
                writer.WriteString("InstallRoot", game.InstallRoot);
            }

            // FEAT-19 可选字段：缺省（继承全局）不写出（旧文件往返逐字节不变）。
            if (game.AffinityPolicyOverride != GameAffinityPolicyOverride.Inherit)
            {
                writer.WriteString("AffinityPolicyOverride", game.AffinityPolicyOverride.ToString());
            }

            if (game.ExitRestoreParticipation != GamePowerPlanParticipation.Inherit)
            {
                writer.WriteString("ExitRestoreParticipation", game.ExitRestoreParticipation.ToString());
            }

            if (game.LaunchActivationParticipation != GamePowerPlanParticipation.Inherit)
            {
                writer.WriteString("LaunchActivationParticipation", game.LaunchActivationParticipation.ToString());
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WritePropertyName("antiCheat");
        writer.WriteStartArray();
        foreach (var entry in settings.AntiCheat)
        {
            writer.WriteStartObject();
            writer.WriteString("Name", entry.Name);
            writer.WriteString("Process", entry.Process);
            writer.WriteString("Priority", entry.Priority.ToString());
            // FEAT-18 可选字段：无约束时不写出（旧文件往返逐字节不变）。
            if (!string.IsNullOrWhiteSpace(entry.InstallRoot))
            {
                writer.WriteString("InstallRoot", entry.InstallRoot);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static SettingsLoadResult Defaults(
        string reason,
        SettingsLoadOutcome outcome,
        IReadOnlyList<string>? warnings = null) => new()
    {
        Settings = DefaultSettings.Create(),
        Source = SettingsSource.Defaults,
        Outcome = outcome,
        FallbackReason = reason,
        Warnings = warnings ?? [],
    };

    /// <summary>
    /// 单条游戏条目映射 + 校验（含数值枚举范围判定）。FEAT-03 的导入差异预览复用本方法，
    /// 使"导入时的条目校验"与"Load 时的条目校验"是同一份实现。
    /// </summary>
    internal static GameDefinition? MapGame(JsonElement item)
    {
        string? name = item.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        string? process = item.TryGetProperty("Process", out var processElement) && processElement.ValueKind == JsonValueKind.String
            ? processElement.GetString()
            : null;
        CpuPriority? cpu = item.TryGetProperty("Cpu", out var cpuElement) && cpuElement.TryGetInt32(out var cpuValue)
            ? MapEnum(cpuValue, CpuPriority.Idle, CpuPriority.AboveNormal, v => (CpuPriority)v)
            : null;
        IoPriority? io = item.TryGetProperty("Io", out var ioElement) && ioElement.TryGetInt32(out var ioValue)
            ? MapEnum(ioValue, IoPriority.VeryLow, IoPriority.High, v => (IoPriority)v)
            : null;

        if (name is null || process is null || cpu is null || io is null)
        {
            return null;
        }

        // FEAT-18 可选字段：缺失 = 无约束；存在但非法（非绝对路径 / 含非法字符）→ 条目无效（跳过并警告），
        // 绝不让"约束写错"的条目按进程名静默优化。
        var (installRoot, installRootValid) = ReadInstallRoot(item);

        // FEAT-19 可选字段：缺失 = 继承全局；存在但非法（未知策略 / 参与值）→ 条目无效（同一 fail-closed 口径），
        // 绝不让"覆盖写错"的条目按继承全局静默执行。
        var (affinityOverride, affinityOverrideValid) = ReadOptionalEnum(item, "AffinityPolicyOverride", GameAffinityPolicyOverride.Inherit);
        var (exitRestore, exitRestoreValid) = ReadOptionalEnum(item, "ExitRestoreParticipation", GamePowerPlanParticipation.Inherit);
        var (launchActivation, launchActivationValid) = ReadOptionalEnum(item, "LaunchActivationParticipation", GamePowerPlanParticipation.Inherit);

        var game = new GameDefinition
        {
            Name = name,
            Process = process,
            Cpu = cpu.Value,
            Io = io.Value,
            InstallRoot = installRoot,
            AffinityPolicyOverride = affinityOverride,
            ExitRestoreParticipation = exitRestore,
            LaunchActivationParticipation = launchActivation,
        };
        return installRootValid && affinityOverrideValid && exitRestoreValid && launchActivationValid
            && GameSettingsValidator.IsValid(game) ? game : null;
    }

    /// <summary>
    /// 读取可选的枚举字段（FEAT-19）：缺失 / 非字符串 = 默认值（值, true）；
    /// 字符串且是已定义的枚举名（大小写不敏感）= 枚举值（值, true）；其余 = (默认值, false) ——
    /// 调用方把整个条目视为无效（与 <see cref="ReadInstallRoot"/> 同一 fail-closed 口径）。
    /// 只接受名称字符串，不接受数字 —— 新字段没有历史数字形态需要兼容。
    /// </summary>
    private static (TEnum Value, bool Valid) ReadOptionalEnum<TEnum>(JsonElement item, string property, TEnum defaultValue)
        where TEnum : struct, Enum
    {
        if (!item.TryGetProperty(property, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return (defaultValue, true);
        }

        var value = element.GetString();
        return Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? (parsed, true)
            : (defaultValue, false);
    }

    /// <summary>
    /// 读取可选的 InstallRoot 身份约束（FEAT-18）：缺失 / 非字符串 = 无约束（null, true）；
    /// 字符串且合法 = 约束值（值, true）；字符串但非法 = (null, false) —— 调用方把整个条目视为无效。
    /// </summary>
    private static (string? Value, bool Valid) ReadInstallRoot(JsonElement item)
    {
        if (!item.TryGetProperty("InstallRoot", out var rootElement) || rootElement.ValueKind != JsonValueKind.String)
        {
            return (null, true);
        }

        var value = rootElement.GetString();
        return ProcessIdentityPolicy.IsValidInstallRoot(value) ? (value, true) : (null, false);
    }

    /// <summary>
    /// 单条反作弊条目映射 + 校验（Priority 名称字符串，兼容数字）。FEAT-03 的导入差异预览复用本方法，
    /// 使"导入时的条目校验"与"Load 时的条目校验"是同一份实现。
    /// </summary>
    internal static AntiCheatDefinition? MapAntiCheat(JsonElement item)
    {
        string? name = item.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        string? process = item.TryGetProperty("Process", out var processElement) && processElement.ValueKind == JsonValueKind.String
            ? processElement.GetString()
            : null;
        // games.json 的 antiCheat.Priority 是 ProcessPriorityClass 名称字符串（如 "Idle"）；同时兼容数字。
        AntiCheatPriority? priority = null;
        if (item.TryGetProperty("Priority", out var priorityElement))
        {
            priority = priorityElement.ValueKind == JsonValueKind.String
                ? Enum.TryParse(priorityElement.GetString(), ignoreCase: true, out AntiCheatPriority parsedName) ? parsedName : null
                : priorityElement.TryGetInt32(out var priorityValue)
                    ? MapEnum(priorityValue, AntiCheatPriority.Idle, AntiCheatPriority.High, v => (AntiCheatPriority)v)
                    : null;
        }

        if (name is null || process is null || priority is null)
        {
            return null;
        }

        // FEAT-18：InstallRoot 存在但非法 → 条目整体无效（与游戏条目同一口径）。
        var (installRoot, installRootValid) = ReadInstallRoot(item);
        var entry = new AntiCheatDefinition { Name = name, Process = process, Priority = priority.Value, InstallRoot = installRoot };
        return installRootValid && GameSettingsValidator.IsValid(entry) ? entry : null;
    }

    /// <summary>
    /// 旧格式 AntiCheat 条目：仅要求 Process 与合法 Priority（旧版实现 Get-ValidAntiCheatEntries 语义）；
    /// Name 缺失时以 Process 兜底，避免迁移丢项。
    /// </summary>
    private static AntiCheatDefinition? MapLegacyAntiCheat(JsonElement item)
    {
        string? process = item.TryGetProperty("Process", out var processElement) && processElement.ValueKind == JsonValueKind.String
            ? processElement.GetString()
            : null;
        AntiCheatPriority? priority = null;
        if (item.TryGetProperty("Priority", out var priorityElement))
        {
            priority = priorityElement.ValueKind == JsonValueKind.String
                ? Enum.TryParse(priorityElement.GetString(), ignoreCase: true, out AntiCheatPriority parsedName) ? parsedName : null
                : priorityElement.TryGetInt32(out var priorityValue)
                    ? MapEnum(priorityValue, AntiCheatPriority.Idle, AntiCheatPriority.High, v => (AntiCheatPriority)v)
                    : null;
        }

        if (string.IsNullOrWhiteSpace(process) || priority is null)
        {
            return null;
        }

        var name = item.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        var entry = new AntiCheatDefinition
        {
            Name = string.IsNullOrWhiteSpace(name) ? process : name!,
            Process = process,
            Priority = priority.Value,
        };
        return GameSettingsValidator.IsValid(entry) ? entry : null;
    }

    private static T? MapEnum<T>(int value, T min, T max, Func<int, T> cast) where T : struct, Enum
    {
        var converted = cast(value);
        return Comparer<T>.Default.Compare(converted, min) >= 0 && Comparer<T>.Default.Compare(converted, max) <= 0
            ? converted
            : null;
    }
}
