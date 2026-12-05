namespace GameOptimizer.Core.Compatibility;

/// <summary>
/// Versioned, shipped compatibility knowledge. Entries contain stable IDs and matching intent;
/// App maps them to localized text. No network refresh or automatic remediation is permitted.
/// </summary>
public sealed record CompatibilityKnowledgeEntry(
    string Id,
    string FactArea,
    string DescriptionKey,
    string GuidanceKey);

public static class CompatibilityKnowledgeBase
{
    public const int CurrentSchemaVersion = 1;

    public static IReadOnlyList<CompatibilityKnowledgeEntry> Entries { get; } =
    [
        new("diagnostics", "diagnostics", "diagnostics", "diagnostics-guidance"),
        new("system-capacity", "system", "system-capacity", "system-capacity-guidance"),
        new("processor-topology", "hardware", "processor-topology", "processor-topology-guidance"),
        new("power-supply", "hardware", "power-supply", "power-supply-guidance"),
        new("wmi-anticheat", "wmi", "wmi-anticheat", "wmi-guidance"),
        new("wmi-game-affinity", "wmi", "wmi-game-affinity", "wmi-guidance"),
        new("wmi-game-exit", "wmi", "wmi-game-exit", "wmi-guidance"),
        new("wmi-game-launch", "wmi", "wmi-game-launch", "wmi-guidance"),
        new("power-plan", "power", "power-plan", "power-plan-guidance"),
        new("ifeo-ownership", "ifeo", "ifeo-ownership", "ifeo-guidance"),
        new("worker-deployment", "deployment", "worker-deployment", "worker-guidance"),
        new("data-directory-acl", "security", "data-directory-acl", "acl-guidance"),
        new("configuration", "configuration", "configuration", "configuration-guidance"),
        new("system-health", "system-health", "system-health", "system-health-guidance"),
    ];

    public static bool Contains(string id) => Entries.Any(entry => entry.Id == id);
}
