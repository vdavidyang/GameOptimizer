using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GameOptimizer.Core.Domain;
using static GameOptimizer.Core.Settings.RulePackageService;

namespace GameOptimizer.Core.Settings;

internal sealed class RulePackageParser
{
    private readonly IRulePackageSignatureVerifier _signatureVerifier;

    public RulePackageParser(IRulePackageSignatureVerifier signatureVerifier)
    {
        _signatureVerifier = signatureVerifier;
    }

    internal static string ComputeUnsignedContentHash(string packageJson)
    {
        using var document = JsonDocument.Parse(packageJson);
        var bytes = CanonicalizeWithoutSignature(document.RootElement);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal ParsedPackage Parse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return ParsedPackage.Failure(RulePackageCodes.InvalidPackage, "root-not-object", "规则包根节点必须是对象");
        }

        var schemaVersion = ReadInt(root, "schemaVersion");
        if (schemaVersion != CurrentSchemaVersion)
        {
            var code = schemaVersion > CurrentSchemaVersion
                ? RulePackageCodes.UnsupportedSchema
                : RulePackageCodes.InvalidPackage;
            return ParsedPackage.Failure(code, "schema-unsupported", $"规则包 schemaVersion={schemaVersion} 不受支持");
        }

        var packageVersion = ReadString(root, "packageVersion");
        if (packageVersion is null || !IsSupportedPackageVersion(packageVersion))
        {
            return ParsedPackage.Failure(
                RulePackageCodes.UnsupportedPackageVersion,
                "package-version-unsupported",
                $"规则包版本 {packageVersion ?? "(missing)"} 不受支持");
        }

        var signature = ParseSignature(root);
        if (signature is null)
        {
            return ParsedPackage.Failure(RulePackageCodes.SignatureFailed, RulePackageCodes.SignatureMissing, "规则包缺少签名元数据");
        }

        var invalid = new List<RulePackageIssue>();
        var duplicates = new List<RulePackageIssue>();
        var protectedProcesses = new List<RulePackageIssue>();
        var unsupported = new List<RulePackageIssue>();
        var unsafePaths = new List<RulePackageIssue>();
        var games = new List<GameDefinition>();
        var antiCheat = new List<AntiCheatDefinition>();

        var packageInstallRoot = ReadString(root, "installRootConstraint");
        var installRootHasInvalidType = root.TryGetProperty("installRootConstraint", out var installRootElement)
            && installRootElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null);
        if (installRootHasInvalidType || !ProcessIdentityPolicy.IsValidInstallRoot(packageInstallRoot))
        {
            unsafePaths.Add(new RulePackageIssue(
                RulePackageCodes.UnsafePath,
                "installRootConstraint",
                installRootHasInvalidType ? "安装目录约束必须是字符串或 null" : ProcessIdentityPolicy.DescribeRejection(packageInstallRoot)));
        }

        var affinityPolicy = ReadString(root, "affinityPolicy");
        GameAffinityPolicyOverride? packageAffinityPolicy = null;
        var affinityPolicyHasInvalidType = root.TryGetProperty("affinityPolicy", out var affinityPolicyElement)
            && affinityPolicyElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null);
        if (affinityPolicyHasInvalidType)
        {
            unsupported.Add(new RulePackageIssue("unsupported-policy", "affinityPolicy", "亲和性策略必须是字符串或 null"));
        }
        else if (affinityPolicy is not null)
        {
            if (Enum.TryParse<GameAffinityPolicyOverride>(affinityPolicy, ignoreCase: true, out var parsedPolicy)
                && parsedPolicy is GameAffinityPolicyOverride.Standard or GameAffinityPolicyOverride.HybridAware)
            {
                packageAffinityPolicy = parsedPolicy;
            }
            else
            {
                unsupported.Add(new RulePackageIssue("unsupported-policy", "affinityPolicy", affinityPolicy));
            }
        }

        ReadEntries(root, "games", packageInstallRoot, packageAffinityPolicy, games, antiCheat: null, invalid, duplicates, protectedProcesses, unsafePaths);
        ReadEntries(root, "antiCheat", packageInstallRoot, packageAffinityPolicy: null, games: null, antiCheat, invalid, duplicates, protectedProcesses, unsafePaths);

        var removeGames = ReadProcessList(root, "removeGames", invalid, duplicates, protectedProcesses);
        var removeAntiCheat = ReadProcessList(root, "removeAntiCheat", invalid, duplicates, protectedProcesses);
        var packageProcesses = games.Select(g => (Section: "games", Key: GameSettingsSemantics.ProcessKey(g.Process)))
            .Concat(antiCheat.Select(a => (Section: "antiCheat", Key: GameSettingsSemantics.ProcessKey(a.Process))))
            .ToHashSet();
        foreach (var (section, process) in removeGames.Select(process => (Section: "games", Process: process))
                     .Concat(removeAntiCheat.Select(process => (Section: "antiCheat", Process: process))))
        {
            if (packageProcesses.Contains((section, GameSettingsSemantics.ProcessKey(process))))
            {
                duplicates.Add(new RulePackageIssue(RulePackageCodes.DuplicateEntry, process, "同一进程同时出现在新增 / 覆盖列表和删除列表"));
            }
        }

        return new ParsedPackage(
            packageVersion,
            affinityPolicy,
            signature,
            games,
            antiCheat,
            removeGames,
            removeAntiCheat,
            invalid,
            duplicates,
            protectedProcesses,
            unsupported,
            unsafePaths);
    }

    private static void ReadEntries(
        JsonElement root,
        string propertyName,
        string? packageInstallRoot,
        GameAffinityPolicyOverride? packageAffinityPolicy,
        List<GameDefinition>? games,
        List<AntiCheatDefinition>? antiCheat,
        List<RulePackageIssue> invalid,
        List<RulePackageIssue> duplicates,
        List<RulePackageIssue> protectedProcesses,
        List<RulePackageIssue> unsafePaths)
    {
        if (!root.TryGetProperty(propertyName, out var array) || array.ValueKind != JsonValueKind.Array)
        {
            invalid.Add(new RulePackageIssue(RulePackageCodes.InvalidEntry, propertyName, "必须是数组"));
            return;
        }

        if (array.GetArrayLength() > MaxEntriesPerSection)
        {
            invalid.Add(new RulePackageIssue(RulePackageCodes.InvalidEntry, propertyName, $"条目数超过 {MaxEntriesPerSection} 上限"));
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var element in array.EnumerateArray())
        {
            index++;
            var target = IdentifyEntry(element, propertyName, index);
            var entryRoot = element.ValueKind == JsonValueKind.Object ? element : default;
            var installRootHasInvalidType = entryRoot.ValueKind == JsonValueKind.Object
                && entryRoot.TryGetProperty("InstallRoot", out var installRootElement)
                && installRootElement.ValueKind is not (JsonValueKind.String or JsonValueKind.Null);
            var installRoot = entryRoot.ValueKind == JsonValueKind.Object
                ? ReadString(entryRoot, "InstallRoot")
                : null;
            if (installRootHasInvalidType || !ProcessIdentityPolicy.IsValidInstallRoot(installRoot))
            {
                unsafePaths.Add(new RulePackageIssue(
                    RulePackageCodes.UnsafePath,
                    target,
                    installRootHasInvalidType ? "InstallRoot 必须是字符串或 null" : ProcessIdentityPolicy.DescribeRejection(installRoot)));
                continue;
            }

            var game = games is not null ? GameSettingsJsonCodec.MapGame(element) : null;
            var antiCheatEntry = antiCheat is not null ? GameSettingsJsonCodec.MapAntiCheat(element) : null;
            if (game is null && antiCheatEntry is null)
            {
                invalid.Add(new RulePackageIssue(RulePackageCodes.InvalidEntry, target, "条目字段无效"));
                continue;
            }

            var process = game?.Process ?? antiCheatEntry!.Process;
            if (!ProcessTargetPolicy.IsEligibleTarget(process))
            {
                protectedProcesses.Add(new RulePackageIssue(RulePackageCodes.ProtectedProcess, target, ProcessTargetPolicy.DescribeRejection(process)));
                continue;
            }

            var key = GameSettingsSemantics.ProcessKey(process);
            if (!seen.Add(key))
            {
                duplicates.Add(new RulePackageIssue(RulePackageCodes.DuplicateEntry, target, $"文件内重复进程名：{process}"));
                continue;
            }

            if (game is not null)
            {
                games!.Add(ApplyPackageDefaults(game, packageInstallRoot, packageAffinityPolicy));
            }
            else
            {
                antiCheat!.Add(ApplyPackageDefaults(antiCheatEntry!, packageInstallRoot));
            }
        }
    }

    private static GameDefinition ApplyPackageDefaults(
        GameDefinition game,
        string? packageInstallRoot,
        GameAffinityPolicyOverride? packageAffinityPolicy)
    {
        return new GameDefinition
        {
            Name = game.Name,
            Process = game.Process,
            Cpu = game.Cpu,
            Io = game.Io,
            InstallRoot = game.InstallRoot ?? packageInstallRoot,
            AffinityPolicyOverride = game.AffinityPolicyOverride == GameAffinityPolicyOverride.Inherit
                ? packageAffinityPolicy ?? GameAffinityPolicyOverride.Inherit
                : game.AffinityPolicyOverride,
            ExitRestoreParticipation = game.ExitRestoreParticipation,
            LaunchActivationParticipation = game.LaunchActivationParticipation,
            ScenarioProfileId = game.ScenarioProfileId,
        };
    }

    private static AntiCheatDefinition ApplyPackageDefaults(AntiCheatDefinition entry, string? packageInstallRoot) => new()
    {
        Name = entry.Name,
        Process = entry.Process,
        Priority = entry.Priority,
        InstallRoot = entry.InstallRoot ?? packageInstallRoot,
    };

    private static List<string> ReadProcessList(
        JsonElement root,
        string propertyName,
        List<RulePackageIssue> invalid,
        List<RulePackageIssue> duplicates,
        List<RulePackageIssue> protectedProcesses)
    {
        var result = new List<string>();
        if (!root.TryGetProperty(propertyName, out var array))
        {
            return result;
        }

        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > MaxEntriesPerSection)
        {
            invalid.Add(new RulePackageIssue(RulePackageCodes.InvalidEntry, propertyName, "删除列表必须是数组且不超过条目上限"));
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in array.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String)
            {
                invalid.Add(new RulePackageIssue(RulePackageCodes.InvalidEntry, propertyName, "删除列表只能包含字符串进程名"));
                continue;
            }

            var process = value.GetString();
            if (!ProcessTargetPolicy.IsEligibleTarget(process))
            {
                protectedProcesses.Add(new RulePackageIssue(RulePackageCodes.ProtectedProcess, process ?? "(empty)", ProcessTargetPolicy.DescribeRejection(process)));
                continue;
            }

            if (!seen.Add(GameSettingsSemantics.ProcessKey(process!)))
            {
                duplicates.Add(new RulePackageIssue(RulePackageCodes.DuplicateEntry, process!, "删除列表存在重复进程名"));
                continue;
            }

            result.Add(process!);
        }

        return result;
    }

    internal RulePackageSignatureVerification VerifySignature(JsonElement root, RulePackageSignatureMetadata signature)
    {
        var bytes = CanonicalizeWithoutSignature(root);
        var expectedHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(expectedHash, signature.ContentSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, RulePackageCodes.ContentHashMismatch);
        }

        return _signatureVerifier.Verify(bytes, signature);
    }

    private static RulePackageSignatureMetadata? ParseSignature(JsonElement root)
    {
        if (!root.TryGetProperty("signature", out var signature) || signature.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var algorithm = ReadString(signature, "algorithm");
        var keyId = ReadString(signature, "keyId");
        var contentSha256 = ReadString(signature, "contentSha256");
        var value = ReadString(signature, "value");
        return algorithm is null || keyId is null || contentSha256 is null || value is null
            ? null
            : new RulePackageSignatureMetadata(algorithm, keyId, contentSha256, value);
    }

    private static byte[] CanonicalizeWithoutSignature(JsonElement root)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            WriteWithoutSignature(writer, root);
        }

        return stream.ToArray();
    }

    private static void WriteWithoutSignature(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    if (string.Equals(property.Name, "signature", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    writer.WritePropertyName(property.Name);
                    WriteWithoutSignature(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    WriteWithoutSignature(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private static int ReadInt(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var result)
            ? result
            : 0;

    private static string? ReadString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string IdentifyEntry(JsonElement item, string section, int index)
    {
        if (item.ValueKind == JsonValueKind.Object)
        {
            foreach (var propertyName in new[] { "Name", "Process" })
            {
                var value = ReadString(item, propertyName);
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value!;
                }
            }
        }

        return $"{section}[{index}]";
    }

    private static bool IsSupportedPackageVersion(string value)
    {
        var normalized = value.TrimStart('v', 'V');
        return Version.TryParse(normalized, out var version) && version.Major == 1;
    }

    internal sealed record ParsedPackage(
        string PackageVersion,
        string? AffinityPolicy,
        RulePackageSignatureMetadata Signature,
        IReadOnlyList<GameDefinition> Games,
        IReadOnlyList<AntiCheatDefinition> AntiCheat,
        IReadOnlyList<string> RemoveGames,
        IReadOnlyList<string> RemoveAntiCheat,
        IReadOnlyList<RulePackageIssue> Invalid,
        IReadOnlyList<RulePackageIssue> Duplicates,
        IReadOnlyList<RulePackageIssue> ProtectedProcesses,
        IReadOnlyList<RulePackageIssue> Unsupported,
        IReadOnlyList<RulePackageIssue> UnsafePaths)
    {
        public RulePackagePreview? FailurePreview { get; init; }

        public bool HasBlockingIssues => Invalid.Count > 0
            || Duplicates.Count > 0
            || ProtectedProcesses.Count > 0
            || Unsupported.Count > 0
            || UnsafePaths.Count > 0;

        public static ParsedPackage Failure(string code, string reason, string detail) => new(
            CurrentPackageVersion,
            null,
            new RulePackageSignatureMetadata(string.Empty, string.Empty, string.Empty, string.Empty),
            [], [], [], [], [], [], [], [], [])
        {
            FailurePreview = new RulePackagePreview
            {
                OutcomeCode = code,
                ReasonCode = reason,
                Invalid = code is RulePackageCodes.UnsupportedSchema or RulePackageCodes.UnsupportedPackageVersion
                    ? []
                    : [new RulePackageIssue(RulePackageCodes.InvalidEntry, "package", detail)],
                Unsupported = code is RulePackageCodes.UnsupportedSchema or RulePackageCodes.UnsupportedPackageVersion
                    ? [new RulePackageIssue(code, "package", detail)]
                    : [],
                SignatureFailures = code == RulePackageCodes.SignatureFailed
                    ? [new RulePackageIssue(code, "signature", detail)]
                    : [],
            },
        };
    }
}
