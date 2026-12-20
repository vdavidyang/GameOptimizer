using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// games.json 格式的纯编解码单元（MAINT-08 自 <see cref="JsonGameSettingsStore"/> 拆出）：
/// schemaVersion 读取、根对象 / 旧数组段的条目映射与校验、当前格式序列化。
/// 无文件 I/O、无锁、无加载结局折算 —— 存储侧（读取重试 / SET-03 写入工作单元 / 迁移 /
/// last-known-good）仍在 <see cref="JsonGameSettingsStore"/>。本类是 FEAT-03（配置导出 / 导入）、
/// FEAT-11（profiles.json 内嵌配置）与 FEAT-12（快照内容序列化 / 解析）共用的唯一编解码面，
/// "Load 时的条目校验"与"导入 / 恢复时的条目校验"经同一实现不可能漂移。
/// 格式契约单点维护：根小写、条目 PascalCase、schemaVersion=1、FEAT-18 / FEAT-19 可选字段缺省不写出。
/// 拆分是纯移动 + 必要的可见性调整，方法体逐字未动（调用方经
/// <see cref="JsonGameSettingsStore"/> 的同名转发保持引用面不变）。
/// </summary>
internal static class GameSettingsJsonCodec
{
    internal static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>紧凑排版（内嵌进 <c>profiles.json</c> 的场景配置档快照用）：编码器与缩进口径同上。</summary>
    internal static readonly JsonWriterOptions CompactWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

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

    /// <summary>
    /// 当前 games.json 根对象的两个必需配置段都存在且确实是数组。
    /// 缺段与非数组不能折算为空列表，否则不完整的文件会驱动系统写入。
    /// </summary>
    internal static bool HasRequiredSegments(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object
        && root.TryGetProperty("games", out var games)
        && games.ValueKind == JsonValueKind.Array
        && root.TryGetProperty("antiCheat", out var antiCheat)
        && antiCheat.ValueKind == JsonValueKind.Array;

    /// <summary>games 段映射：缺失或非数组返回空列表，无效条目跳过并逐条警告。</summary>
    internal static List<GameDefinition> ReadGames(JsonElement root, List<string> warnings)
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
    internal static List<AntiCheatDefinition> ReadAntiCheat(JsonElement root, List<string> warnings)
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

    /// <summary>
    /// 按当前 games.json 格式序列化为文本（FEAT-03 配置导出复用同一写入器：导出格式与存储格式
    /// 共用一份实现，不可能各自漂移）。写入器与 <see cref="JsonGameSettingsStore.Save"/> 完全同源。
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
    internal static void WriteJson(Utf8JsonWriter writer, OptimizerSettings settings)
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

            if (!string.IsNullOrWhiteSpace(game.ScenarioProfileId))
            {
                writer.WriteString("ScenarioProfileId", game.ScenarioProfileId);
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

    /// <summary>
    /// 旧数组格式解析（只解析、不写盘）：非对象条目与无效游戏 / AntiCheat 条目逐条跳过并警告，
    /// 混合数组里末位的 AntiCheat 容器同样读入（旧版实现 Get-ValidAntiCheatEntries 语义）。
    /// </summary>
    internal static (List<GameDefinition> Games, List<AntiCheatDefinition> AntiCheat) ReadLegacyArrayEntries(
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
    /// 单条游戏条目映射 + 校验（含数值枚举范围判定）。FEAT-03 的导入差异预览复用本方法，
    /// 使"导入时的条目校验"与"Load 时的条目校验"是同一份实现。
    /// </summary>
    internal static GameDefinition? MapGame(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? name = item.TryGetProperty("Name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String
            ? nameElement.GetString()
            : null;
        string? process = item.TryGetProperty("Process", out var processElement) && processElement.ValueKind == JsonValueKind.String
            ? processElement.GetString()
            : null;
        CpuPriority? cpu = item.TryGetProperty("Cpu", out var cpuElement) && cpuElement.ValueKind == JsonValueKind.Number && cpuElement.TryGetInt32(out var cpuValue)
            ? MapEnum(cpuValue, CpuPriority.Idle, CpuPriority.AboveNormal, v => (CpuPriority)v)
            : null;
        IoPriority? io = item.TryGetProperty("Io", out var ioElement) && ioElement.ValueKind == JsonValueKind.Number && ioElement.TryGetInt32(out var ioValue)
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
        var (scenarioProfileId, scenarioProfileIdValid) = ReadScenarioProfileId(item);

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
            ScenarioProfileId = scenarioProfileId,
        };
        return installRootValid && affinityOverrideValid && exitRestoreValid && launchActivationValid && scenarioProfileIdValid
            && GameSettingsValidator.IsValid(game) ? game : null;
    }

    private static (string? Value, bool Valid) ReadScenarioProfileId(JsonElement item)
    {
        if (!item.TryGetProperty("ScenarioProfileId", out var element))
        {
            return (null, true);
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return (null, false);
        }

        var value = element.GetString();
        return ScenarioProfileReferencePolicy.IsValid(value) ? (value, true) : (null, false);
    }

    /// <summary>
    /// 读取可选的枚举字段（FEAT-19）：缺失 = 默认值（值, true）；
    /// 存在时必须是字符串且为已定义的枚举名（大小写不敏感）= 枚举值（值, true）；其余 = (默认值, false) ——
    /// 调用方把整个条目视为无效（与 <see cref="ReadInstallRoot"/> 同一 fail-closed 口径）。
    /// 只接受名称字符串，不接受数字 —— 新字段没有历史数字形态需要兼容。
    /// </summary>
    private static (TEnum Value, bool Valid) ReadOptionalEnum<TEnum>(JsonElement item, string property, TEnum defaultValue)
        where TEnum : struct, Enum
    {
        if (!item.TryGetProperty(property, out var element))
        {
            return (defaultValue, true);
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return (defaultValue, false);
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
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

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
                : priorityElement.ValueKind == JsonValueKind.Number && priorityElement.TryGetInt32(out var priorityValue)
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
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? process = item.TryGetProperty("Process", out var processElement) && processElement.ValueKind == JsonValueKind.String
            ? processElement.GetString()
            : null;
        AntiCheatPriority? priority = null;
        if (item.TryGetProperty("Priority", out var priorityElement))
        {
            priority = priorityElement.ValueKind == JsonValueKind.String
                ? Enum.TryParse(priorityElement.GetString(), ignoreCase: true, out AntiCheatPriority parsedName) ? parsedName : null
                : priorityElement.ValueKind == JsonValueKind.Number && priorityElement.TryGetInt32(out var priorityValue)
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
