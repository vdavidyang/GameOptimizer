using System.Text.Encodings.Web;
using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.IO;
using GameOptimizer.Core.Settings;

namespace GameOptimizer.Core.Profiles;

/// <summary>
/// 基于 <c>profiles.json</c> 的场景配置档目录（schemaVersion=1）。
/// <para>档案是 <c>games.json</c> 之上的薄层：根对象只保存"当前档标记 + 档案列表"，每个档案记住
/// 四个开关与一份配置快照。快照的**字段与条目映射与 <c>games.json</c> 完全同形**
/// （写出用 <see cref="JsonGameSettingsStore.Serialize"/>、读取用同一份
/// <see cref="JsonGameSettingsStore.MapGame"/> / <see cref="JsonGameSettingsStore.MapAntiCheat"/>），
/// 因此不存在第二套游戏列表 schema，也不存在第二个校验器。</para>
/// <para>容错口径与机器级配置一致：文件不存在按 <see cref="SettingsLoadOutcome.Missing"/>（合法的空目录）；
/// 读取失败先重试再按 <see cref="SettingsLoadOutcome.Transient"/>、语法损坏 / 根节点不受支持 /
/// 非当前 schemaVersion 按 <see cref="SettingsLoadOutcome.Corrupt"/> 并如实说明原因，绝不按空目录
/// 覆盖原文件；逐项无效条目不整份拒绝，跳过并记警告。写入是先写临时文件再原子替换。</para>
/// </summary>
public sealed class JsonScenarioProfileStore : IScenarioProfileStore
{
    /// <summary>读取尝试次数（与 <see cref="JsonGameSettingsStore"/> 同口径：跨过杀软扫描 / 瞬时占用窗口）。</summary>
    private const int ReadAttempts = 3;

    /// <summary>原子替换的重试次数（与 games.json / 导出写入同一有界冲突口径）。</summary>
    private const int ReplaceAttempts = 10;

    /// <summary>原子替换的重试间隔；只等待共享 / 锁定冲突。</summary>
    private static readonly TimeSpan ReplaceRetryDelay = TimeSpan.FromMilliseconds(50);

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _filePath;
    private readonly TimeSpan _readRetryDelay;

    public JsonScenarioProfileStore(string filePath)
        : this(filePath, TimeSpan.FromMilliseconds(40))
    {
    }

    /// <summary>测试接缝：可把重试间隔压到零，避免用例为注入的读取失败等待。</summary>
    internal JsonScenarioProfileStore(string filePath, TimeSpan readRetryDelay)
    {
        _filePath = filePath;
        _readRetryDelay = readRetryDelay;
    }

    public ScenarioProfileLoadResult Load()
    {
        if (!File.Exists(_filePath))
        {
            return Missing();
        }

        var sizeError = DescribeOversizeFile();
        if (sizeError is not null)
        {
            return Corrupt(sizeError);
        }

        var (raw, readError) = ReadWithRetry();
        if (raw is null)
        {
            // 文件在重试期间被删除：非"读不到"，按缺失处理（空目录是合法基线）。
            return File.Exists(_filePath)
                ? new ScenarioProfileLoadResult
                {
                    Catalog = ScenarioProfileCatalog.Empty,
                    Outcome = SettingsLoadOutcome.Transient,
                    FallbackReason = $"读取 profiles.json 失败：{readError}",
                }
                : Missing();
        }

        try
        {
            using var document = JsonDocument.Parse(raw, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });

            return document.RootElement.ValueKind == JsonValueKind.Object
                ? ParseRootObject(document.RootElement)
                : Corrupt("profiles.json 根节点不是对象，已拒绝按当前格式解析");
        }
        catch (JsonException ex)
        {
            return Corrupt($"profiles.json 解析失败：{ex.Message}");
        }
    }

    public ScenarioProfileSaveResult Save(ScenarioProfileCatalog catalog)
    {
        var directory = Path.GetDirectoryName(_filePath);
        // SET-04：临时文件用唯一名（<路径>.<进程 ID>-<GUID>.tmp，与 SET-03 / FILE-01 / 快照存储同一口径），
        // 不再共用固定名 profiles.json.tmp —— 两个进程并发保存或旧版残留不再互相踩踏，
        // 固定旧名被独占持有也不影响本次写入；本次自有临时文件无论成败都清理。
        var tempPath = $"{_filePath}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
        try
        {
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // SET-05：临时文件以 WriteThrough 创建、替换前显式落盘（writer.Dispose 把缓冲推入流，
            // FlushToDisk 再把流缓冲与文件数据推到磁盘）——断电不再留下零字节 / 截断的"新档案"。
            using (var stream = DurableFile.CreateTempWriteStream(tempPath))
            {
                using (var writer = new Utf8JsonWriter(stream, WriterOptions))
                {
                    WriteJson(writer, catalog);
                }

                DurableFile.FlushToDisk(stream);
            }

            // SET-03 / MAINT-07：替换只对共享 / 锁定冲突做有界重试；权限、磁盘满等确定性失败立即返回。
            RetryableFile.MoveWithRetry(tempPath, _filePath, ReplaceAttempts, ReplaceRetryDelay);
            return ScenarioProfileSaveResult.Ok;
        }
        catch (Exception ex)
        {
            return ScenarioProfileSaveResult.Fail($"保存 profiles.json 失败：{ex.Message}");
        }
        finally
        {
            // 清理本次写入自己的临时文件（SET-04 / MAINT-07：共享实现，唯一命名不阻塞下一次写入）。
            RetryableFile.DeleteOwnTempFile(tempPath);
        }
    }

    /// <summary>整份目录的根对象（小驼峰）；内嵌配置快照与 <c>games.json</c> 共用同一份序列化实现。</summary>
    private static void WriteJson(Utf8JsonWriter writer, ScenarioProfileCatalog catalog)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", ScenarioProfileCatalog.CurrentSchemaVersion);

        if (catalog.ActiveProfileId is { } active)
        {
            writer.WriteString("activeProfileId", active);
        }
        else
        {
            writer.WriteNull("activeProfileId");
        }

        if (catalog.PendingProfileId is { } pending)
        {
            writer.WriteString("pendingProfileId", pending);
        }
        else
        {
            writer.WriteNull("pendingProfileId");
        }

        writer.WritePropertyName("profiles");
        writer.WriteStartArray();
        foreach (var profile in catalog.Profiles)
        {
            writer.WriteStartObject();
            writer.WriteString("id", profile.Id);
            writer.WriteString("name", profile.Name);

            writer.WritePropertyName("switches");
            writer.WriteStartObject();
            writer.WriteBoolean("antiCheatSubscription", profile.Switches.AntiCheatSubscription);
            writer.WriteBoolean("gameAffinitySubscription", profile.Switches.GameAffinitySubscription);
            writer.WriteBoolean("gameExitSubscription", profile.Switches.GameExitSubscription);
            writer.WriteBoolean("gameLaunchSubscription", profile.Switches.GameLaunchSubscription);
            writer.WriteBoolean("powerPlan", profile.Switches.PowerPlan);
            writer.WriteEndObject();

            // 紧凑排版：内嵌对象的缩进若沿用缩进写法会与外层缩进错位（仍是同一份 schema 与写入器）。
            writer.WritePropertyName("settings");
            writer.WriteRawValue(JsonGameSettingsStore.Serialize(profile.Settings, indented: false), skipInputValidation: true);

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static ScenarioProfileLoadResult ParseRootObject(JsonElement root)
    {
        var version = JsonGameSettingsStore.ReadSchemaVersion(root);
        if (version != ScenarioProfileCatalog.CurrentSchemaVersion)
        {
            return Corrupt(version == 0
                ? $"profiles.json 缺少有效的 schemaVersion（当前支持版本 {ScenarioProfileCatalog.CurrentSchemaVersion}），已拒绝读取"
                : $"profiles.json 的 schemaVersion={version} 不是当前支持的版本 {ScenarioProfileCatalog.CurrentSchemaVersion}，已拒绝读取");
        }

        if (!root.TryGetProperty("profiles", out var profilesElement) || profilesElement.ValueKind != JsonValueKind.Array)
        {
            return Corrupt("profiles.json 缺少 profiles 数组，已拒绝按当前格式解析");
        }

        var warnings = new List<string>();
        var profiles = new List<ScenarioProfile>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var element in profilesElement.EnumerateArray())
        {
            index++;
            var profile = ReadProfile(element, index, warnings);
            if (profile is null)
            {
                continue;
            }

            if (!seenIds.Add(profile.Id))
            {
                warnings.Add($"profiles 第 {index} 项的标识 {profile.Id} 与前面的档案重复，已跳过（保留首次出现的档案）");
                continue;
            }

            profiles.Add(profile);
        }

        var activeProfileId = root.TryGetProperty("activeProfileId", out var activeElement)
            && activeElement.ValueKind == JsonValueKind.String
                ? activeElement.GetString()
                : null;
        var pendingProfileId = root.TryGetProperty("pendingProfileId", out var pendingElement)
            && pendingElement.ValueKind == JsonValueKind.String
                ? pendingElement.GetString()
                : null;

        if (!string.IsNullOrEmpty(activeProfileId)
            && profiles.All(p => !string.Equals(p.Id, activeProfileId, StringComparison.Ordinal)))
        {
            // 不静默改写文件：只记警告并按"没有当前档"处理（下次切换 / 保存时才重写标记）。
            warnings.Add($"当前档标记指向不存在的档案（{activeProfileId}），已忽略该标记");
            activeProfileId = null;
        }

        if (!string.IsNullOrEmpty(pendingProfileId)
            && profiles.All(p => !string.Equals(p.Id, pendingProfileId, StringComparison.Ordinal)))
        {
            warnings.Add($"未完成切换标记指向不存在的档案（{pendingProfileId}），已忽略该标记");
            pendingProfileId = null;
        }

        return new ScenarioProfileLoadResult
        {
            Catalog = new ScenarioProfileCatalog
            {
                SchemaVersion = ScenarioProfileCatalog.CurrentSchemaVersion,
                ActiveProfileId = activeProfileId,
                PendingProfileId = pendingProfileId,
                Profiles = profiles,
            },
            Outcome = SettingsLoadOutcome.Ok,
            Warnings = warnings,
        };
    }

    /// <summary>
    /// 单个档案：标识与名称必须是非空字符串、内嵌配置必须是与 <c>games.json</c> 同版本的根对象；
    /// 任一不满足即跳过该档案（其余档案照常可用）。内嵌配置里无效的条目逐条跳过并警告——
    /// 与 <c>games.json</c> 的条目容错同一口径。
    /// </summary>
    private static ScenarioProfile? ReadProfile(JsonElement element, int index, List<string> warnings)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            warnings.Add($"profiles 第 {index} 项不是对象，已跳过");
            return null;
        }

        var id = ReadString(element, "id");
        var name = ReadString(element, "name");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name))
        {
            warnings.Add($"profiles 第 {index} 项缺少有效的 id / name，已跳过");
            return null;
        }

        var trimmedName = name.Trim();
        if (!element.TryGetProperty("settings", out var settingsElement) || settingsElement.ValueKind != JsonValueKind.Object)
        {
            warnings.Add($"档案 {trimmedName} 缺少内嵌配置对象（settings），已跳过");
            return null;
        }

        var settingsVersion = JsonGameSettingsStore.ReadSchemaVersion(settingsElement);
        if (settingsVersion != OptimizerSettings.CurrentSchemaVersion)
        {
            warnings.Add(
                $"档案 {trimmedName} 的内嵌配置 schemaVersion={settingsVersion} 不是当前版本 {OptimizerSettings.CurrentSchemaVersion}，已跳过（请用生成该档案的版本读取）");
            return null;
        }

        var warningCount = warnings.Count;
        var games = ReadGames(settingsElement, trimmedName, warnings);
        var antiCheat = ReadAntiCheat(settingsElement, trimmedName, warnings);
        if (games.Count == 0 && antiCheat.Count == 0 && warnings.Count > warningCount)
        {
            warnings.Add($"档案 {trimmedName} 的内嵌配置全部无效，已跳过（不作为空配置应用）");
            return null;
        }

        return new ScenarioProfile
        {
            Id = id,
            Name = trimmedName,
            Switches = ReadSwitches(element),
            Settings = new OptimizerSettings
            {
                SchemaVersion = OptimizerSettings.CurrentSchemaVersion,
                Games = games,
                AntiCheat = antiCheat,
            },
        };
    }

    /// <summary>各开关：缺失 / 非布尔一律按关（与"默认关"的既有语义一致），不做猜测。</summary>
    private static ScenarioProfileSwitches ReadSwitches(JsonElement profileElement)
    {
        if (!profileElement.TryGetProperty("switches", out var switches) || switches.ValueKind != JsonValueKind.Object)
        {
            return new ScenarioProfileSwitches();
        }

        return new ScenarioProfileSwitches
        {
            AntiCheatSubscription = ReadBoolean(switches, "antiCheatSubscription"),
            GameAffinitySubscription = ReadBoolean(switches, "gameAffinitySubscription"),
            GameExitSubscription = ReadBoolean(switches, "gameExitSubscription"),
            GameLaunchSubscription = ReadBoolean(switches, "gameLaunchSubscription"),
            PowerPlan = ReadBoolean(switches, "powerPlan"),
        };
    }

    /// <summary>games 段：条目映射与校验复用 <see cref="JsonGameSettingsStore.MapGame"/>（唯一实现）。</summary>
    private static List<GameDefinition> ReadGames(JsonElement settingsElement, string profileName, List<string> warnings)
    {
        var games = new List<GameDefinition>();
        if (!settingsElement.TryGetProperty("games", out var gamesElement) || gamesElement.ValueKind != JsonValueKind.Array)
        {
            return games;
        }

        foreach (var item in gamesElement.EnumerateArray())
        {
            if (JsonGameSettingsStore.MapGame(item) is { } game)
            {
                games.Add(game);
            }
            else
            {
                warnings.Add($"档案 {profileName} 的 games 段存在无效条目，已跳过（Name/Process 为空或优先级越界）");
            }
        }

        return games;
    }

    /// <summary>antiCheat 段：条目映射与校验复用 <see cref="JsonGameSettingsStore.MapAntiCheat"/>（唯一实现）。</summary>
    private static List<AntiCheatDefinition> ReadAntiCheat(JsonElement settingsElement, string profileName, List<string> warnings)
    {
        var antiCheat = new List<AntiCheatDefinition>();
        if (!settingsElement.TryGetProperty("antiCheat", out var antiCheatElement) || antiCheatElement.ValueKind != JsonValueKind.Array)
        {
            return antiCheat;
        }

        foreach (var item in antiCheatElement.EnumerateArray())
        {
            if (JsonGameSettingsStore.MapAntiCheat(item) is { } entry)
            {
                antiCheat.Add(entry);
            }
            else
            {
                warnings.Add($"档案 {profileName} 的 antiCheat 段存在无效条目，已跳过（Name/Process 为空或优先级越界）");
            }
        }

        return antiCheat;
    }

    private static string? ReadString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool ReadBoolean(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>文件大小闸：整份目录要读进内存，超限即拒绝（避免一份异常文件把界面与切换拖死）。</summary>
    private string? DescribeOversizeFile()
    {
        try
        {
            return new FileInfo(_filePath).Length > ScenarioProfileCatalog.MaxFileBytes
                ? $"profiles.json 大小超过上限（{ScenarioProfileCatalog.MaxFileBytes / 1024} KB），已拒绝读取"
                : null;
        }
        catch (Exception)
        {
            // 拿不到大小不阻断读取：真正的读取会给出更准确的原因。
            return null;
        }
    }

    /// <summary>读取文件并做有限重试（MAINT-07：共享实现见 <see cref="RetryableFile.ReadTextWithRetry"/>）；
    /// 文件在重试期间消失由调用方按缺失处理。</summary>
    private (string? Text, string? Error) ReadWithRetry()
    {
        var (text, error) = RetryableFile.ReadTextWithRetry(_filePath, ReadAttempts, _readRetryDelay);
        return (text, error?.Message);
    }

    private static ScenarioProfileLoadResult Missing() => new()
    {
        Catalog = ScenarioProfileCatalog.Empty,
        Outcome = SettingsLoadOutcome.Missing,
        FallbackReason = "profiles.json 不存在（尚未保存任何场景配置档）",
    };

    private static ScenarioProfileLoadResult Corrupt(string reason) => new()
    {
        Catalog = ScenarioProfileCatalog.Empty,
        Outcome = SettingsLoadOutcome.Corrupt,
        FallbackReason = reason,
    };
}
