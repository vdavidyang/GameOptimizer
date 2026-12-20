using GameOptimizer.Core.Domain;

namespace GameOptimizer.Core.Settings;

/// <summary>稳定的规则包结局码。显示文字由 App 资源层生成。</summary>
public static class RulePackageCodes
{
    public const string PreviewReady = "preview-ready";
    public const string Imported = "imported";
    public const string NotConfirmed = "not-confirmed";
    public const string ConfigurationUnavailable = "configuration-unavailable";
    public const string InvalidPackage = "invalid-package";
    public const string SignatureFailed = "signature-failed";
    public const string UnsupportedSchema = "unsupported-schema";
    public const string UnsupportedPackageVersion = "unsupported-package-version";
    public const string UnsupportedPolicy = "unsupported-policy";
    public const string UnsafePath = "unsafe-path";
    public const string InvalidEntry = "invalid-entry";
    public const string DuplicateEntry = "duplicate-entry";
    public const string ProtectedProcess = "protected-process";
    public const string CurrentConfigurationChanged = "current-configuration-changed";
    public const string BackupFailed = "backup-failed";
    public const string WriteFailed = "write-failed";
    public const string NoChanges = "no-changes";

    public const string Added = "added";
    public const string Overwritten = "overwritten";
    public const string Deleted = "deleted";
    public const string Unchanged = "unchanged";

    public const string SignatureValid = "valid";
    public const string SignatureMissing = "signature-missing";
    public const string SignatureInvalid = "signature-invalid";
    public const string UnknownKey = "unknown-key";
    public const string UnsupportedAlgorithm = "unsupported-algorithm";
    public const string ContentHashMismatch = "content-hash-mismatch";
}

/// <summary>签名元数据 stored in a rule package.</summary>
public sealed record RulePackageSignatureMetadata(
    string Algorithm,
    string KeyId,
    string ContentSha256,
    string Value);

/// <summary>Signature verification is a Windows adapter concern. Core only receives stable facts.</summary>
public sealed record RulePackageSignatureVerification(
    string OutcomeCode,
    string? ReasonCode = null,
    IReadOnlyDictionary<string, string?>? Parameters = null)
{
    public bool IsValid => string.Equals(OutcomeCode, RulePackageCodes.SignatureValid, StringComparison.Ordinal);
}

public interface IRulePackageSignatureVerifier
{
    RulePackageSignatureVerification Verify(
        ReadOnlyMemory<byte> unsignedContent,
        RulePackageSignatureMetadata signature);
}

public sealed record RulePackageEntryChange(
    string Section,
    string Process,
    string Name,
    string ChangeCode,
    string? Detail = null);

public sealed record RulePackageIssue(
    string Code,
    string Target,
    string? Detail = null);

/// <summary>
/// Read-only rule package preview. It contains the exact merged settings that confirmation would write.
/// </summary>
public sealed record RulePackagePreview
{
    public string OutcomeCode { get; init; } = RulePackageCodes.InvalidPackage;

    public string? ReasonCode { get; init; }

    public string? PackageVersion { get; init; }

    public string? AffinityPolicy { get; init; }

    /// <summary>Opaque one-time proof that this preview passed signature and package validation in the owning service.</summary>
    internal Guid ValidationId { get; init; }

    public string? CurrentSettingsHash { get; init; }

    public OptimizerSettings? MergedSettings { get; init; }

    public IReadOnlyList<RulePackageEntryChange> Added { get; init; } = [];

    public IReadOnlyList<RulePackageEntryChange> Overwritten { get; init; } = [];

    public IReadOnlyList<RulePackageEntryChange> Deleted { get; init; } = [];

    public IReadOnlyList<RulePackageEntryChange> Unchanged { get; init; } = [];

    public IReadOnlyList<RulePackageIssue> Invalid { get; init; } = [];

    public IReadOnlyList<RulePackageIssue> Duplicates { get; init; } = [];

    public IReadOnlyList<RulePackageIssue> ProtectedProcesses { get; init; } = [];

    public IReadOnlyList<RulePackageIssue> Unsupported { get; init; } = [];

    public IReadOnlyList<RulePackageIssue> SignatureFailures { get; init; } = [];

    public IReadOnlyList<RulePackageIssue> UnsafePaths { get; init; } = [];

    public bool HasChanges => Added.Count > 0 || Overwritten.Count > 0 || Deleted.Count > 0;

    public bool CanImport => string.Equals(OutcomeCode, RulePackageCodes.PreviewReady, StringComparison.Ordinal)
        && MergedSettings is not null
        && HasChanges;
}

public sealed record RulePackageImportResult(
    string OutcomeCode,
    string? ReasonCode = null,
    string? Error = null,
    string? BackupPath = null)
{
    public bool Succeeded => string.Equals(OutcomeCode, RulePackageCodes.Imported, StringComparison.Ordinal);

    public IReadOnlyDictionary<string, string?> Parameters { get; init; } =
        new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["backupPath"] = BackupPath,
        };
}
