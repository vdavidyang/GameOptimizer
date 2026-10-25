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
/// 保存为先写临时文件再原子替换，UTF-8 无 BOM；非 ASCII 字符不转义（与既有 games.json 一致，便于用户手编）。
/// 加载结果带结局分档（CFG-01）：读取失败做有限重试，仍失败时可用本进程内上次成功的配置（last-known-good）
/// 兜底展示，但只有"读取成功"与"文件不存在"两种结局允许调用方把结果写进系统。
/// </summary>
public sealed class JsonGameSettingsStore : IGameSettingsStore
{
    /// <summary>读取尝试次数（瞬时共享冲突 / 杀软扫描窗口通常在一次重试内结束）。</summary>
    private const int ReadAttempts = 3;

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

    /// <summary>本进程内上一次成功读取的配置（只在读取失败时投递，不参与任何写盘）。</summary>
    private OptimizerSettings? _lastKnownGood;

    public JsonGameSettingsStore(string filePath)
        : this(filePath, TimeSpan.FromMilliseconds(40))
    {
    }

    /// <summary>测试接缝：可把重试间隔压到零，避免用例为注入的读取失败等待。</summary>
    internal JsonGameSettingsStore(string filePath, TimeSpan readRetryDelay)
    {
        _filePath = filePath;
        _readRetryDelay = readRetryDelay;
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

    public SettingsSaveResult Save(OptimizerSettings settings)
    {
        var directory = Path.GetDirectoryName(_filePath);
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = _filePath + ".tmp";
            using (var stream = File.Create(tempPath))
            using (var writer = new Utf8JsonWriter(stream, WriterOptions))
            {
                WriteJson(writer, settings);
            }

            File.Move(tempPath, _filePath, overwrite: true);
            return SettingsSaveResult.Ok;
        }
        catch (Exception ex)
        {
            return SettingsSaveResult.Fail($"保存 games.json 失败：{ex.Message}");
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

        // 迁移：备份原文件（尽力而为）后原子写入新格式；写入失败仅警告，本次解析结果仍然生效。
        var backup = BackupFile("Legacy");
        if (backup is null)
        {
            warnings.Add("迁移前备份 games.json 失败");
        }

        var migrated = new OptimizerSettings
        {
            SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
            Games = games,
            AntiCheat = antiCheat,
        };
        var save = Save(migrated);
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

        var game = new GameDefinition { Name = name, Process = process, Cpu = cpu.Value, Io = io.Value };
        return GameSettingsValidator.IsValid(game) ? game : null;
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

        var entry = new AntiCheatDefinition { Name = name, Process = process, Priority = priority.Value };
        return GameSettingsValidator.IsValid(entry) ? entry : null;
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
