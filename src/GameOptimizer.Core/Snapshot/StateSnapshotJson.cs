using System.Text.Json;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using GameOptimizer.Core.Status;

namespace GameOptimizer.Core.Snapshot;

/// <summary>快照文件结构不符合 v1 格式（与 JsonException 区分：这是"读对了但内容不合规格"）。</summary>
public sealed class StateSnapshotFormatException(string message) : Exception(message);

/// <summary>
/// 状态快照 v1 格式的序列化与解析（手写读写，与 <c>JsonGameSettingsStore</c> 同一风格）。
/// settings.content 以 games.json 同形 JSON 对象内嵌（写入时来自存储自己的序列化器，不新增第二份配置格式）。
/// </summary>
internal static class StateSnapshotJson
{
    public static void Write(Utf8JsonWriter writer, StateSnapshot snapshot)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", StateSnapshot.CurrentSchemaVersion);
        writer.WriteString("createdAt", snapshot.CreatedAt);
        writer.WriteString("toolVersion", snapshot.ToolVersion);

        writer.WritePropertyName("settings");
        writer.WriteStartObject();
        writer.WriteString("outcome", snapshot.Settings.Outcome.ToString());
        if (snapshot.Settings.Content is { } content)
        {
            writer.WritePropertyName("content");
            writer.WriteRawValue(content);
        }
        else
        {
            writer.WriteNull("content");
        }

        writer.WriteString("fallbackReason", snapshot.Settings.FallbackReason);
        writer.WriteEndObject();

        writer.WritePropertyName("ifeo");
        writer.WriteStartArray();
        foreach (var entry in snapshot.Ifeo)
        {
            writer.WriteStartObject();
            writer.WriteString("process", entry.Process);
            writer.WriteBoolean("querySucceeded", entry.QuerySucceeded);
            WriteStringOrNull(writer, "error", entry.Error);
            writer.WriteBoolean("cpuPresent", entry.CpuPresent);
            WriteInt32OrNull(writer, "cpuValue", entry.CpuValue);
            writer.WriteBoolean("ioPresent", entry.IoPresent);
            WriteInt32OrNull(writer, "ioValue", entry.IoValue);
            writer.WriteBoolean("ownedBackup", entry.OwnedBackup);
            WriteStringOrNull(writer, "ownership", entry.Ownership?.ToString());
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WritePropertyName("wmiSubscriptions");
        writer.WriteStartArray();
        foreach (var sub in snapshot.WmiSubscriptions)
        {
            writer.WriteStartObject();
            writer.WriteString("filterName", sub.FilterName);
            writer.WriteString("consumerName", sub.ConsumerName);
            writer.WriteBoolean("querySucceeded", sub.QuerySucceeded);
            WriteStringOrNull(writer, "error", sub.Error);
            writer.WriteBoolean("filterExists", sub.FilterExists);
            writer.WriteBoolean("consumerExists", sub.ConsumerExists);
            writer.WriteBoolean("bindingExists", sub.BindingExists);
            WriteStringOrNull(writer, "filterQuery", sub.FilterQuery);
            WriteStringOrNull(writer, "consumerCommandLine", sub.ConsumerCommandLine);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();

        writer.WritePropertyName("powerPlan");
        writer.WriteStartObject();
        writer.WriteBoolean("querySucceeded", snapshot.PowerPlan.QuerySucceeded);
        WriteStringOrNull(writer, "error", snapshot.PowerPlan.Error);
        writer.WriteBoolean("exists", snapshot.PowerPlan.Exists);
        WriteStringOrNull(writer, "name", snapshot.PowerPlan.Name);
        WriteBooleanOrNull(writer, "isActive", snapshot.PowerPlan.IsActive);
        WriteStringOrNull(writer, "activeSchemeGuid", snapshot.PowerPlan.ActiveSchemeGuid);
        writer.WriteEndObject();

        writer.WriteEndObject();
    }

    /// <summary>从快照根对象解析（schemaVersion 由调用方先行判定）。结构不合规格抛 <see cref="StateSnapshotFormatException"/>。</summary>
    public static StateSnapshot Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new StateSnapshotFormatException("快照根节点不是对象");
        }

        return new StateSnapshot
        {
            CreatedAt = ParseCreatedAt(RequiredProperty(root, "createdAt")),
            ToolVersion = RequiredString(root, "toolVersion"),
            Settings = ParseSettings(RequiredProperty(root, "settings")),
            Ifeo = ParseIfeo(RequiredArray(root, "ifeo")),
            WmiSubscriptions = ParseWmi(RequiredArray(root, "wmiSubscriptions")),
            PowerPlan = ParsePowerPlan(RequiredProperty(root, "powerPlan")),
        };
    }

    private static DateTimeOffset ParseCreatedAt(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.String)
        {
            throw new StateSnapshotFormatException("createdAt 不是字符串");
        }

        try
        {
            return element.GetDateTimeOffset();
        }
        catch (FormatException ex)
        {
            throw new StateSnapshotFormatException($"createdAt 不是可解析的时间：{ex.Message}");
        }
    }

    private static SnapshotSettingsSection ParseSettings(JsonElement element)
    {
        var outcomeText = RequiredString(element, "outcome");
        if (!Enum.TryParse<SettingsLoadOutcome>(outcomeText, ignoreCase: false, out var outcome)
            || !Enum.IsDefined(outcome))
        {
            // SNAP-01：Enum.TryParse 也接受数字字符串（如 "99"），必须再以 IsDefined 闭合。
            throw new StateSnapshotFormatException($"settings.outcome 不是合法的加载结局：{outcomeText}");
        }

        string? content = null;
        if (element.TryGetProperty("content", out var contentElement) && contentElement.ValueKind is not JsonValueKind.Null)
        {
            if (contentElement.ValueKind != JsonValueKind.Object)
            {
                throw new StateSnapshotFormatException("settings.content 不是 JSON 对象");
            }

            content = contentElement.GetRawText();
        }

        return new SnapshotSettingsSection
        {
            Outcome = outcome,
            Content = content,
            FallbackReason = OptionalString(element, "fallbackReason"),
        };
    }

    private static List<SnapshotIfeoEntry> ParseIfeo(JsonElement array)
    {
        var entries = new List<SnapshotIfeoEntry>();
        foreach (var element in array.EnumerateArray())
        {
            var cpuValue = OptionalInt32(element, "cpuValue");
            var ioValue = OptionalInt32(element, "ioValue");
            entries.Add(new SnapshotIfeoEntry
            {
                Process = RequiredString(element, "process"),
                QuerySucceeded = RequiredBoolean(element, "querySucceeded"),
                Error = OptionalString(element, "error"),
                CpuPresent = RequiredBoolean(element, "cpuPresent"),
                CpuValue = cpuValue,
                IoPresent = RequiredBoolean(element, "ioPresent"),
                IoValue = ioValue,
                OwnedBackup = RequiredBoolean(element, "ownedBackup"),
                Ownership = ParseOwnership(element),
                ValidationError = DescribeIfeoValidationError(cpuValue, ioValue),
            });
        }

        return entries;
    }

    /// <summary>
    /// SNAP-01：快照读取层使用与配置校验同一份 IFEO 范围判定（<see cref="GameSettingsValidator"/>）——
    /// 手工编辑 / 旧格式带来的越界值不进入恢复写入面，也不参与核对的一致性判定。
    /// </summary>
    private static string? DescribeIfeoValidationError(int? cpuValue, int? ioValue)
    {
        if (cpuValue is { } cpu && !GameSettingsValidator.IsValidCpuPriority(cpu))
        {
            return $"CpuPriorityClass 快照值超出合法范围（{cpu}，允许 {(int)CpuPriority.Idle}–{(int)CpuPriority.AboveNormal}）";
        }

        if (ioValue is { } io && !GameSettingsValidator.IsValidIoPriority(io))
        {
            return $"IoPriority 快照值超出合法范围（{io}，允许 {(int)IoPriority.VeryLow}–{(int)IoPriority.High}）";
        }

        return null;
    }

    private static IfeoPriorityOwnership? ParseOwnership(JsonElement element)
    {
        if (!element.TryGetProperty("ownership", out var ownershipElement) || ownershipElement.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (ownershipElement.ValueKind != JsonValueKind.String
            || !Enum.TryParse<IfeoPriorityOwnership>(ownershipElement.GetString(), ignoreCase: false, out var ownership)
            || !Enum.IsDefined(ownership))
        {
            // SNAP-01：同样闭合数字字符串（Enum.TryParse 对 "99" 返回 true）。
            throw new StateSnapshotFormatException("ifeo.ownership 不是合法的归属分类");
        }

        return ownership;
    }

    private static List<SnapshotWmiSubscription> ParseWmi(JsonElement array)
    {
        var subscriptions = new List<SnapshotWmiSubscription>();
        foreach (var element in array.EnumerateArray())
        {
            subscriptions.Add(new SnapshotWmiSubscription
            {
                FilterName = RequiredString(element, "filterName"),
                ConsumerName = RequiredString(element, "consumerName"),
                QuerySucceeded = RequiredBoolean(element, "querySucceeded"),
                Error = OptionalString(element, "error"),
                FilterExists = RequiredBoolean(element, "filterExists"),
                ConsumerExists = RequiredBoolean(element, "consumerExists"),
                BindingExists = RequiredBoolean(element, "bindingExists"),
                FilterQuery = OptionalString(element, "filterQuery"),
                ConsumerCommandLine = OptionalString(element, "consumerCommandLine"),
            });
        }

        return subscriptions;
    }

    private static SnapshotPowerPlan ParsePowerPlan(JsonElement element) => new()
    {
        QuerySucceeded = RequiredBoolean(element, "querySucceeded"),
        Error = OptionalString(element, "error"),
        Exists = RequiredBoolean(element, "exists"),
        Name = OptionalString(element, "name"),
        IsActive = OptionalBoolean(element, "isActive"),
        ActiveSchemeGuid = OptionalString(element, "activeSchemeGuid"),
    };

    private static JsonElement RequiredProperty(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            throw new StateSnapshotFormatException($"缺少必需属性 {name}");
        }

        return value;
    }

    private static JsonElement RequiredArray(JsonElement element, string name)
    {
        var value = RequiredProperty(element, name);
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new StateSnapshotFormatException($"{name} 不是数组");
        }

        return value;
    }

    private static string RequiredString(JsonElement element, string name)
    {
        var value = RequiredProperty(element, name);
        if (value.ValueKind != JsonValueKind.String)
        {
            throw new StateSnapshotFormatException($"{name} 不是字符串");
        }

        return value.GetString()!;
    }

    private static string? OptionalString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool RequiredBoolean(JsonElement element, string name)
    {
        var value = RequiredProperty(element, name);
        if (value.ValueKind != JsonValueKind.True && value.ValueKind != JsonValueKind.False)
        {
            throw new StateSnapshotFormatException($"{name} 不是布尔值");
        }

        return value.GetBoolean();
    }

    private static bool? OptionalBoolean(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : null;

    private static int? OptionalInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number
            : null;

    private static void WriteStringOrNull(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteString(name, value);
        }
    }

    private static void WriteInt32OrNull(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteNumber(name, value.Value);
        }
    }

    private static void WriteBooleanOrNull(Utf8JsonWriter writer, string name, bool? value)
    {
        if (value is null)
        {
            writer.WriteNull(name);
        }
        else
        {
            writer.WriteBoolean(name, value.Value);
        }
    }
}
