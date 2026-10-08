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
/// </summary>
public sealed class JsonGameSettingsStore : IGameSettingsStore
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly string _filePath;

    public JsonGameSettingsStore(string filePath) => _filePath = filePath;

    public SettingsLoadResult Load()
    {
        if (!File.Exists(_filePath))
        {
            return Defaults("games.json 不存在（已回退内置默认列表）");
        }

        string raw;
        try
        {
            raw = File.ReadAllText(_filePath);
        }
        catch (Exception ex)
        {
            return Defaults($"读取 games.json 失败：{ex.Message}");
        }

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            return document.RootElement.ValueKind switch
            {
                // 旧数组格式：解析并就地迁移（备份原文件后原子写入新格式）。
                JsonValueKind.Array => LoadLegacyArray(document.RootElement),
                // 当前根对象格式。
                JsonValueKind.Object => ParseRootObject(document.RootElement),
                // 其它根节点不受支持：如实回退，不进入对象解析（对象读取 API 对非对象节点会抛异常）。
                _ => Defaults("games.json 根节点不是对象（已回退内置默认列表）"),
            };
        }
        catch (JsonException ex)
        {
            return LoadCorruptFile(ex);
        }
    }

    /// <summary>
    /// 根对象格式解析：schemaVersion 兼容性警告 + games / antiCheat 两段逐条映射（无效条目跳过并警告），
    /// 两段皆无有效条目时回退内置默认。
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
            return Defaults("games.json 解析后无有效条目（已回退内置默认列表）", warnings);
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
            Warnings = warnings,
        };
    }

    /// <summary>读取 schemaVersion；属性缺失或不是整数时记为 0（即触发非当前版本警告）。</summary>
    private static int ReadSchemaVersion(JsonElement root) =>
        root.TryGetProperty("schemaVersion", out var versionElement)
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
            return Defaults("games.json 为旧数组格式且解析后无有效条目（已回退内置默认列表）", warnings);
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

    /// <summary>解析失败：备份为 .Invalid 并保持原文件逐字节不动，回退内置默认（不静默覆盖）。</summary>
    private SettingsLoadResult LoadCorruptFile(JsonException ex)
    {
        var warnings = new List<string>();
        if (BackupFile("Invalid") is null)
        {
            warnings.Add("备份损坏的 games.json 失败");
        }

        return Defaults(
            $"games.json 解析失败：{ex.Message}（已备份原文件并回退内置默认列表）",
            warnings);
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
    /// </summary>
    internal static string Serialize(OptimizerSettings settings)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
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

    private static SettingsLoadResult Defaults(string reason, IReadOnlyList<string>? warnings = null) => new()
    {
        Settings = DefaultSettings.Create(),
        Source = SettingsSource.Defaults,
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
