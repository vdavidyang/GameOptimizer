using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>
/// FEAT-49 signed rule package preview / import. Parsing and diffing are pure Core work. The only write
/// is the existing games.json write unit, entered through <see cref="SettingsWriteGate"/> after a fresh
/// configuration load and a preview fingerprint check.
/// </summary>
public sealed class RulePackageService
{
    public const int CurrentSchemaVersion = 1;
    public const string CurrentPackageVersion = "1.0";
    public const int MaxPackageBytes = 5 * 1024 * 1024;
    public const int MaxEntriesPerSection = 1000;

    private readonly IGameSettingsStore _store;
    private readonly IRulePackageSignatureVerifier _signatureVerifier;
    private readonly ConcurrentDictionary<Guid, RulePackagePreview> _verifiedPreviews = new();

    public RulePackageService(IGameSettingsStore store, IRulePackageSignatureVerifier signatureVerifier)
    {
        _store = store;
        _signatureVerifier = signatureVerifier;
    }

    /// <summary>Builds a zero-write preview from JSON text.</summary>
    public RulePackagePreview Preview(string packageJson)
    {
        if (string.IsNullOrWhiteSpace(packageJson))
        {
            return Invalid(RulePackageCodes.InvalidPackage, "empty-package", "规则包内容为空");
        }

        if (Encoding.UTF8.GetByteCount(packageJson) > MaxPackageBytes)
        {
            return Invalid(RulePackageCodes.InvalidPackage, "package-too-large", $"规则包超过 {MaxPackageBytes / (1024 * 1024)} MB 上限");
        }

        try
        {
            using var document = JsonDocument.Parse(packageJson, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Disallow,
                AllowTrailingCommas = false,
            });

            var parsed = Parse(document.RootElement);
            if (parsed.FailurePreview is not null)
            {
                return parsed.FailurePreview;
            }

            var signatureVerification = VerifySignatureWithAdapter(document.RootElement, parsed.Signature);
            var signatureIssues = signatureVerification.IsValid
                ? Array.Empty<RulePackageIssue>()
                : new[] { new RulePackageIssue(RulePackageCodes.SignatureFailed, "signature", signatureVerification.ReasonCode ?? signatureVerification.OutcomeCode) };
            var load = _store.Load();
            if (!load.CanApplyToSystem)
            {
                return new RulePackagePreview
                {
                    OutcomeCode = RulePackageCodes.ConfigurationUnavailable,
                    ReasonCode = "configuration-unavailable",
                    PackageVersion = parsed.PackageVersion,
                    AffinityPolicy = parsed.AffinityPolicy,
                    Invalid = parsed.Invalid,
                    Duplicates = parsed.Duplicates,
                    ProtectedProcesses = parsed.ProtectedProcesses,
                    Unsupported = parsed.Unsupported,
                    SignatureFailures = signatureIssues,
                    UnsafePaths = parsed.UnsafePaths,
                };
            }

            if (signatureIssues.Length > 0 || parsed.HasBlockingIssues)
            {
                return new RulePackagePreview
                {
                    OutcomeCode = DetermineBlockingCode(parsed, signatureIssues),
                    ReasonCode = DetermineReasonCode(parsed, signatureIssues),
                    PackageVersion = parsed.PackageVersion,
                    AffinityPolicy = parsed.AffinityPolicy,
                    CurrentSettingsHash = ComputeSettingsHash(load.Settings),
                    Invalid = parsed.Invalid,
                    Duplicates = parsed.Duplicates,
                    ProtectedProcesses = parsed.ProtectedProcesses,
                    Unsupported = parsed.Unsupported,
                    SignatureFailures = signatureIssues,
                    UnsafePaths = parsed.UnsafePaths,
                };
            }

            var merged = Merge(load.Settings, parsed, out var changes);
            var preview = new RulePackagePreview
            {
                OutcomeCode = changes.Added.Count > 0 || changes.Overwritten.Count > 0 || changes.Deleted.Count > 0
                    ? RulePackageCodes.PreviewReady
                    : RulePackageCodes.NoChanges,
                PackageVersion = parsed.PackageVersion,
                AffinityPolicy = parsed.AffinityPolicy,
                CurrentSettingsHash = ComputeSettingsHash(load.Settings),
                MergedSettings = merged,
                Added = changes.Added,
                Overwritten = changes.Overwritten,
                Deleted = changes.Deleted,
                Unchanged = changes.Unchanged,
            };
            if (preview.CanImport)
            {
                preview = preview with { ValidationId = Guid.NewGuid() };
                _verifiedPreviews[preview.ValidationId] = preview with
                {
                    MergedSettings = CloneSettings(merged),
                };
                while (_verifiedPreviews.Count > 8)
                {
                    var staleId = _verifiedPreviews.Keys.FirstOrDefault(id => id != preview.ValidationId);
                    if (staleId == Guid.Empty)
                    {
                        break;
                    }

                    _verifiedPreviews.TryRemove(staleId, out _);
                }
            }

            return preview;
        }
        catch (JsonException ex)
        {
            return Invalid(RulePackageCodes.InvalidPackage, "json-invalid", $"规则包 JSON 无效：{ex.Message}");
        }
        catch (FormatException ex)
        {
            return Invalid(RulePackageCodes.InvalidPackage, "format-invalid", ex.Message);
        }
    }

    /// <summary>
    /// Applies only an unchanged, confirmed preview. The current file is loaded again before the write.
    /// </summary>
    public RulePackageImportResult Import(RulePackagePreview preview, bool confirmed)
    {
        if (!confirmed)
        {
            return new RulePackageImportResult(RulePackageCodes.NotConfirmed, "confirmation-required", "规则包尚未确认，未写入配置");
        }

        if (preview.ValidationId == Guid.Empty
            || !_verifiedPreviews.TryRemove(preview.ValidationId, out var validated)
            || validated.MergedSettings is null
            || validated.CurrentSettingsHash is null)
        {
            return new RulePackageImportResult(
                RulePackageCodes.InvalidPackage,
                "preview-invalid",
                "规则包预览无效或已使用，请重新生成预览");
        }

        var current = _store.Load();
        if (!current.CanApplyToSystem)
        {
            return new RulePackageImportResult(
                RulePackageCodes.ConfigurationUnavailable,
                "configuration-unavailable",
                current.DescribeUnavailable());
        }

        var currentHash = ComputeSettingsHash(current.Settings);
        if (!string.Equals(currentHash, validated.CurrentSettingsHash, StringComparison.OrdinalIgnoreCase))
        {
            return new RulePackageImportResult(
                RulePackageCodes.CurrentConfigurationChanged,
                "preview-stale",
                "当前配置在预览后发生变化，请重新生成规则包预览");
        }

        var save = SettingsWriteGate.SaveAfterLoad(
            _store,
            current,
            validated.MergedSettings,
            new SettingsWriteOptions { BackupReason = SettingsBackupReasons.RulePackage });
        if (!save.Succeeded)
        {
            return new RulePackageImportResult(
                save.BackupFailed ? RulePackageCodes.BackupFailed : RulePackageCodes.WriteFailed,
                save.BackupFailed ? "backup-failed" : "write-failed",
                save.Error,
                save.BackupPath);
        }

        return new RulePackageImportResult(RulePackageCodes.Imported, "success", BackupPath: save.BackupPath);
    }

    /// <summary>Returns the SHA-256 used by the package signature over the package without its signature property.</summary>
    public static string ComputeUnsignedContentHash(string packageJson)
    {
        using var document = JsonDocument.Parse(packageJson);
        var bytes = CanonicalizeWithoutSignature(document.RootElement);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    private ParsedPackage Parse(JsonElement root)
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

    private static OptimizerSettings Merge(OptimizerSettings current, ParsedPackage package, out Changes changes)
    {
        var merged = new OptimizerSettings { SchemaVersion = OptimizerSettings.CurrentSchemaVersion };
        merged.Games.AddRange(current.Games);
        merged.AntiCheat.AddRange(current.AntiCheat);
        changes = new Changes();

        RemoveEntries(merged.Games, package.RemoveGames, "games", changes.Deleted);
        RemoveEntries(merged.AntiCheat, package.RemoveAntiCheat, "antiCheat", changes.Deleted);
        AddOrReplaceGames(merged.Games, package.Games, changes);
        AddOrReplaceAntiCheat(merged.AntiCheat, package.AntiCheat, changes);
        return merged;
    }

    private static OptimizerSettings CloneSettings(OptimizerSettings settings) => new()
    {
        SchemaVersion = settings.SchemaVersion,
        Games = settings.Games.Select(game => new GameDefinition
        {
            Name = game.Name,
            Process = game.Process,
            Cpu = game.Cpu,
            Io = game.Io,
            InstallRoot = game.InstallRoot,
            AffinityPolicyOverride = game.AffinityPolicyOverride,
            ExitRestoreParticipation = game.ExitRestoreParticipation,
            LaunchActivationParticipation = game.LaunchActivationParticipation,
            ScenarioProfileId = game.ScenarioProfileId,
        }).ToList(),
        AntiCheat = settings.AntiCheat.Select(entry => new AntiCheatDefinition
        {
            Name = entry.Name,
            Process = entry.Process,
            Priority = entry.Priority,
            InstallRoot = entry.InstallRoot,
        }).ToList(),
    };

    private static void RemoveEntries<T>(List<T> current, IReadOnlyList<string> removals, string section, List<RulePackageEntryChange> deleted)
    {
        foreach (var process in removals)
        {
            var index = current.FindIndex(entry => GameSettingsSemantics.SameProcess(ProcessOf(entry), process));
            if (index >= 0)
            {
                var entry = current[index];
                current.RemoveAt(index);
                deleted.Add(new RulePackageEntryChange(section, process, NameOf(entry), RulePackageCodes.Deleted));
            }
        }
    }

    private static void AddOrReplaceGames(List<GameDefinition> current, IReadOnlyList<GameDefinition> incoming, Changes changes)
    {
        foreach (var game in incoming)
        {
            var index = current.FindIndex(existing => GameSettingsSemantics.SameProcess(existing.Process, game.Process));
            if (index < 0)
            {
                current.Add(game);
                changes.Added.Add(new RulePackageEntryChange("games", game.Process, game.Name, RulePackageCodes.Added));
            }
            else if (GameSettingsSemantics.SameGame(current[index], game))
            {
                changes.Unchanged.Add(new RulePackageEntryChange("games", game.Process, game.Name, RulePackageCodes.Unchanged));
            }
            else
            {
                current[index] = game;
                changes.Overwritten.Add(new RulePackageEntryChange("games", game.Process, game.Name, RulePackageCodes.Overwritten));
            }
        }
    }

    private static void AddOrReplaceAntiCheat(List<AntiCheatDefinition> current, IReadOnlyList<AntiCheatDefinition> incoming, Changes changes)
    {
        foreach (var entry in incoming)
        {
            var index = current.FindIndex(existing => GameSettingsSemantics.SameProcess(existing.Process, entry.Process));
            if (index < 0)
            {
                current.Add(entry);
                changes.Added.Add(new RulePackageEntryChange("antiCheat", entry.Process, entry.Name, RulePackageCodes.Added));
            }
            else if (GameSettingsSemantics.SameAntiCheat(current[index], entry))
            {
                changes.Unchanged.Add(new RulePackageEntryChange("antiCheat", entry.Process, entry.Name, RulePackageCodes.Unchanged));
            }
            else
            {
                current[index] = entry;
                changes.Overwritten.Add(new RulePackageEntryChange("antiCheat", entry.Process, entry.Name, RulePackageCodes.Overwritten));
            }
        }
    }

    private static string ProcessOf<T>(T entry) => entry switch
    {
        GameDefinition game => game.Process,
        AntiCheatDefinition antiCheat => antiCheat.Process,
        _ => throw new InvalidOperationException("Unsupported rule package entry type"),
    };

    private static string NameOf<T>(T entry) => entry switch
    {
        GameDefinition game => game.Name,
        AntiCheatDefinition antiCheat => antiCheat.Name,
        _ => throw new InvalidOperationException("Unsupported rule package entry type"),
    };

    private RulePackageSignatureVerification VerifySignatureWithAdapter(JsonElement root, RulePackageSignatureMetadata signature)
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

    private static string ComputeSettingsHash(OptimizerSettings settings) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(GameSettingsJsonCodec.Serialize(settings, indented: false))));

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

    /// <summary>Reads a rule package after checking its file size before allocating the full text.</summary>
    public RulePackagePreview PreviewFile(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return Invalid(RulePackageCodes.InvalidPackage, "empty-path", "规则包文件路径为空");
        }

        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists)
            {
                return Invalid(RulePackageCodes.InvalidPackage, "file-missing", "规则包文件不存在");
            }

            if (info.Length > MaxPackageBytes)
            {
                return Invalid(RulePackageCodes.InvalidPackage, "package-too-large", $"规则包超过 {MaxPackageBytes / (1024 * 1024)} MB 上限");
            }

            using var stream = new FileStream(
                sourcePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.SequentialScan);
            if (stream.Length > MaxPackageBytes)
            {
                return Invalid(RulePackageCodes.InvalidPackage, "package-too-large", $"规则包超过 {MaxPackageBytes / (1024 * 1024)} MB 上限");
            }

            using var contents = new MemoryStream((int)stream.Length);
            var buffer = new byte[64 * 1024];
            while (true)
            {
                var read = stream.Read(buffer, 0, buffer.Length);
                if (read == 0)
                {
                    break;
                }

                if (contents.Length + read > MaxPackageBytes)
                {
                    return Invalid(RulePackageCodes.InvalidPackage, "package-too-large", $"规则包超过 {MaxPackageBytes / (1024 * 1024)} MB 上限");
                }

                contents.Write(buffer, 0, read);
            }

            return Preview(Encoding.UTF8.GetString(contents.GetBuffer(), 0, (int)contents.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Invalid(RulePackageCodes.InvalidPackage, "read-failed", $"读取规则包失败：{ex.Message}");
        }
    }

    private static RulePackagePreview Invalid(string outcomeCode, string reasonCode, string error) => new()
    {
        OutcomeCode = outcomeCode,
        ReasonCode = reasonCode,
        Invalid = [new RulePackageIssue(RulePackageCodes.InvalidEntry, "package", error)],
    };

    private static string DetermineBlockingCode(ParsedPackage parsed, IReadOnlyList<RulePackageIssue> signatureIssues) =>
        signatureIssues.Count > 0 ? RulePackageCodes.SignatureFailed
        : parsed.Unsupported.Count > 0 ? RulePackageCodes.UnsupportedPolicy
        : parsed.UnsafePaths.Count > 0 ? RulePackageCodes.UnsafePath
        : parsed.ProtectedProcesses.Count > 0 ? RulePackageCodes.ProtectedProcess
        : parsed.Duplicates.Count > 0 ? RulePackageCodes.DuplicateEntry
        : RulePackageCodes.InvalidEntry;

    private static string DetermineReasonCode(ParsedPackage parsed, IReadOnlyList<RulePackageIssue> signatureIssues) =>
        (signatureIssues.Count == 0 ? null : signatureIssues[0].Detail)
        ?? (parsed.Unsupported.Count == 0 ? null : parsed.Unsupported[0].Code)
        ?? (parsed.UnsafePaths.Count == 0 ? null : parsed.UnsafePaths[0].Code)
        ?? (parsed.ProtectedProcesses.Count == 0 ? null : parsed.ProtectedProcesses[0].Code)
        ?? (parsed.Duplicates.Count == 0 ? null : parsed.Duplicates[0].Code)
        ?? (parsed.Invalid.Count == 0 ? null : parsed.Invalid[0].Code)
        ?? RulePackageCodes.InvalidPackage;

    private sealed class Changes
    {
        public List<RulePackageEntryChange> Added { get; } = [];
        public List<RulePackageEntryChange> Overwritten { get; } = [];
        public List<RulePackageEntryChange> Deleted { get; } = [];
        public List<RulePackageEntryChange> Unchanged { get; } = [];
    }

    private sealed record ParsedPackage(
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
