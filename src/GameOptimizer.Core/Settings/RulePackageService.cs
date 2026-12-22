using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    private readonly RulePackageParser _parser;
    private readonly ConcurrentDictionary<Guid, RulePackagePreview> _verifiedPreviews = new();

    public RulePackageService(IGameSettingsStore store, IRulePackageSignatureVerifier signatureVerifier)
    {
        _store = store;
        _parser = new RulePackageParser(signatureVerifier);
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

            var parsed = _parser.Parse(document.RootElement);
            if (parsed.FailurePreview is not null)
            {
                return parsed.FailurePreview;
            }

            var signatureVerification = _parser.VerifySignature(document.RootElement, parsed.Signature);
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
    public static string ComputeUnsignedContentHash(string packageJson) =>
        RulePackageParser.ComputeUnsignedContentHash(packageJson);

    private static OptimizerSettings Merge(OptimizerSettings current, RulePackageParser.ParsedPackage package, out Changes changes)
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


    private static string ComputeSettingsHash(OptimizerSettings settings) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(GameSettingsJsonCodec.Serialize(settings, indented: false))));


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

    private static string DetermineBlockingCode(RulePackageParser.ParsedPackage parsed, IReadOnlyList<RulePackageIssue> signatureIssues) =>
        signatureIssues.Count > 0 ? RulePackageCodes.SignatureFailed
        : parsed.Unsupported.Count > 0 ? RulePackageCodes.UnsupportedPolicy
        : parsed.UnsafePaths.Count > 0 ? RulePackageCodes.UnsafePath
        : parsed.ProtectedProcesses.Count > 0 ? RulePackageCodes.ProtectedProcess
        : parsed.Duplicates.Count > 0 ? RulePackageCodes.DuplicateEntry
        : RulePackageCodes.InvalidEntry;

    private static string DetermineReasonCode(RulePackageParser.ParsedPackage parsed, IReadOnlyList<RulePackageIssue> signatureIssues) =>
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

}
