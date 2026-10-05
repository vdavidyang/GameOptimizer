using System.Text.Json;
using System.Text.Json.Serialization;
using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// 基于 games.json（带版本根对象格式，schemaVersion=1）的配置存储。
/// 解析失败/格式不受支持时回退内置默认并在结果中说明原因，不静默覆盖用户数据。
/// 旧数组格式的自动迁移（备份原文件 + 报告）按计划在 P3 落地；当前版本会明确报告“旧格式”。
/// </summary>
public sealed class JsonGameSettingsStore : IGameSettingsStore
{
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
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                return Defaults("games.json 为旧数组格式（迁移功能将在 P3 提供，已回退内置默认列表）");
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                return Defaults("games.json 根节点不是对象（已回退内置默认列表）");
            }

            var warnings = new List<string>();

            int schemaVersion = root.TryGetProperty("schemaVersion", out var versionElement)
                && versionElement.TryGetInt32(out var parsedVersion)
                ? parsedVersion
                : 0;
            if (schemaVersion != OptimizerSettings.CurrentSchemaVersion)
            {
                warnings.Add($"schemaVersion={schemaVersion} 非当前版本 {OptimizerSettings.CurrentSchemaVersion}，按当前规则解析");
            }

            var games = new List<GameDefinition>();
            if (root.TryGetProperty("games", out var gamesElement) && gamesElement.ValueKind == JsonValueKind.Array)
            {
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
            }

            var antiCheat = new List<AntiCheatDefinition>();
            if (root.TryGetProperty("antiCheat", out var antiCheatElement) && antiCheatElement.ValueKind == JsonValueKind.Array)
            {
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
            }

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
        catch (JsonException ex)
        {
            return Defaults($"games.json 解析失败：{ex.Message}（已回退内置默认列表）");
        }
    }

    private static SettingsLoadResult Defaults(string reason, IReadOnlyList<string>? warnings = null) => new()
    {
        Settings = DefaultSettings.Create(),
        Source = SettingsSource.Defaults,
        FallbackReason = reason,
        Warnings = warnings ?? [],
    };

    private static GameDefinition? MapGame(JsonElement item)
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

    private static AntiCheatDefinition? MapAntiCheat(JsonElement item)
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

    private static T? MapEnum<T>(int value, T min, T max, Func<int, T> cast) where T : struct, Enum
    {
        var converted = cast(value);
        return Comparer<T>.Default.Compare(converted, min) >= 0 && Comparer<T>.Default.Compare(converted, max) <= 0
            ? converted
            : null;
    }
}
