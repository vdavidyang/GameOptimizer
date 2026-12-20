using System.Text.Json;
using GameOptimizer.Core.Backup;
using GameOptimizer.Core.Domain;
using GameOptimizer.Core.Settings;
using Xunit;

namespace GameOptimizer.Core.Tests;

public sealed class RulePackageServiceTests
{
    [Fact]
    public void PreviewListsAddsOverridesAndDeletesWithoutWriting()
    {
        var current = new OptimizerSettings
        {
            Games =
            [
                new GameDefinition { Name = "Old", Process = "old.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
                new GameDefinition { Name = "Keep", Process = "keep.exe", Cpu = CpuPriority.High, Io = IoPriority.High },
            ],
        };
        var store = new FakeStore(current);
        var service = new RulePackageService(store, new AlwaysValidVerifier());

        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            installRootConstraint = @"C:\Games\Demo",
            affinityPolicy = "HybridAware",
            games = new object[]
            {
                new { Name = "New", Process = "new.exe", Cpu = 6, Io = 3 },
            },
            antiCheat = Array.Empty<object>(),
            removeGames = new[] { "old.exe" },
            removeAntiCheat = Array.Empty<string>(),
        }));

        Assert.Equal(RulePackageCodes.PreviewReady, preview.OutcomeCode);
        Assert.Single(preview.Added);
        Assert.Single(preview.Deleted);
        Assert.Empty(preview.Overwritten);
        Assert.True(preview.CanImport);
        Assert.Equal(GameAffinityPolicyOverride.HybridAware, Assert.Single(preview.MergedSettings!.Games, game => game.Process == "new.exe").AffinityPolicyOverride);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void EntryAffinityOverrideTakesPrecedenceOverPackageDefault()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            affinityPolicy = "HybridAware",
            games = new object[]
            {
                new { Name = "Default policy", Process = "default.exe", Cpu = 6, Io = 3 },
                new { Name = "Explicit policy", Process = "explicit.exe", Cpu = 6, Io = 3, AffinityPolicyOverride = "Standard" },
            },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        Assert.Equal(RulePackageCodes.PreviewReady, preview.OutcomeCode);
        Assert.Equal(GameAffinityPolicyOverride.HybridAware, preview.MergedSettings!.Games.Single(game => game.Process == "default.exe").AffinityPolicyOverride);
        Assert.Equal(GameAffinityPolicyOverride.Standard, preview.MergedSettings.Games.Single(game => game.Process == "explicit.exe").AffinityPolicyOverride);
    }

    [Fact]
    public void EmptyPackageReturnsNoChangesAndCannotBeImported()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = Array.Empty<object>(),
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        Assert.Equal(RulePackageCodes.NoChanges, preview.OutcomeCode);
        Assert.False(preview.CanImport);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void UnsupportedSchemaAndPackageVersionsAreRejectedBeforeImport()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var unsupportedSchema = service.Preview(CreatePackage(new
        {
            schemaVersion = 2,
            packageVersion = "1.0",
            games = Array.Empty<object>(),
            antiCheat = Array.Empty<object>(),
        }));
        var oldPackageVersion = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "0.9",
            games = Array.Empty<object>(),
            antiCheat = Array.Empty<object>(),
        }));
        var futurePackageVersion = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "2.0",
            games = Array.Empty<object>(),
            antiCheat = Array.Empty<object>(),
        }));

        Assert.Equal(RulePackageCodes.UnsupportedSchema, unsupportedSchema.OutcomeCode);
        Assert.Equal(RulePackageCodes.UnsupportedPackageVersion, oldPackageVersion.OutcomeCode);
        Assert.Equal(RulePackageCodes.UnsupportedPackageVersion, futurePackageVersion.OutcomeCode);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void TooManyEntriesAreRejectedBeforeImport()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var games = Enumerable.Range(0, RulePackageService.MaxEntriesPerSection + 1)
            .Select(index => new { Name = $"Game {index}", Process = $"game{index}.exe", Cpu = 6, Io = 3 })
            .ToArray();
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games,
            antiCheat = Array.Empty<object>(),
        }));

        Assert.Equal(RulePackageCodes.InvalidEntry, preview.OutcomeCode);
        Assert.NotEmpty(preview.Invalid);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void ConfirmationRequiredAndCurrentChangeInvalidatesPreview()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new[] { new { Name = "Game", Process = "game.exe", Cpu = 6, Io = 3 } },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        var notConfirmed = service.Import(preview, confirmed: false);
        Assert.Equal(RulePackageCodes.NotConfirmed, notConfirmed.OutcomeCode);
        Assert.Equal(0, store.SaveCount);

        store.Current = new OptimizerSettings
        {
            Games = [new GameDefinition { Name = "Changed", Process = "changed.exe" }],
        };
        var stale = service.Import(preview, confirmed: true);
        Assert.Equal(RulePackageCodes.CurrentConfigurationChanged, stale.OutcomeCode);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void InvalidProtectedDuplicateAndUnsafeEntriesAreStructuredAndWriteNothing()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            installRootConstraint = @"relative\path",
            games = new object[]
            {
                new { Name = "System", Process = "lsass.exe", Cpu = 6, Io = 3 },
                new { Name = "Duplicate", Process = "game.exe", Cpu = 6, Io = 3 },
                new { Name = "Duplicate 2", Process = "game.exe", Cpu = 6, Io = 3 },
                new { Name = "Broken", Process = "", Cpu = 6, Io = 3 },
            },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        Assert.Equal(RulePackageCodes.UnsafePath, preview.OutcomeCode);
        Assert.NotEmpty(preview.UnsafePaths);
        Assert.NotEmpty(preview.ProtectedProcesses);
        Assert.NotEmpty(preview.Duplicates);
        Assert.NotEmpty(preview.Invalid);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void NonStringPackagePolicyAndInstallConstraintAreRejected()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            installRootConstraint = 42,
            affinityPolicy = 2,
            games = Array.Empty<object>(),
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        Assert.Equal(RulePackageCodes.UnsupportedPolicy, preview.OutcomeCode);
        Assert.NotEmpty(preview.UnsafePaths);
        Assert.Contains(preview.Unsupported, issue => issue.Code == "unsupported-policy");
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void NonStringEntryInstallRootAndDuplicateRemovalAreRejectedStructurally()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new object[]
            {
                new { Name = "Game", Process = "game.exe", Cpu = 6, Io = 3, InstallRoot = 42 },
            },
            antiCheat = Array.Empty<object>(),
            removeGames = new[] { "old.exe", "old.exe" },
            removeAntiCheat = Array.Empty<string>(),
        }));

        Assert.Equal(RulePackageCodes.UnsafePath, preview.OutcomeCode);
        Assert.Contains(preview.UnsafePaths, issue => issue.Detail == "InstallRoot 必须是字符串或 null");
        Assert.Contains(preview.Duplicates, issue => issue.Target == "old.exe");
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void ChangedPackageContentFailsTheSignedContentHashBeforeImport()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var package = CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new[] { new { Name = "Signed name", Process = "game.exe", Cpu = 6, Io = 3 } },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        });
        var changed = package.Replace("Signed name", "Changed name", StringComparison.Ordinal);

        var preview = service.Preview(changed);

        Assert.Equal(RulePackageCodes.SignatureFailed, preview.OutcomeCode);
        Assert.Equal(RulePackageCodes.ContentHashMismatch, preview.ReasonCode);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public void SuccessfulImportUsesRulePackageBackupReason()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new[] { new { Name = "Game", Process = "game.exe", Cpu = 6, Io = 3 } },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        var result = service.Import(preview, confirmed: true);

        Assert.True(result.Succeeded);
        Assert.Equal(1, store.SaveCount);
        Assert.Equal(SettingsBackupReasons.RulePackage, store.LastOptions?.BackupReason);
    }

    [Fact]
    public void BackupFailureCancelsTheConfigurationWrite()
    {
        var store = new FakeStore(new OptimizerSettings())
        {
            SaveResult = SettingsSaveResult.Fail("backup unavailable") with { BackupFailed = true },
        };
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new[] { new { Name = "Game", Process = "game.exe", Cpu = 6, Io = 3 } },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));

        var result = service.Import(preview, confirmed: true);

        Assert.Equal(RulePackageCodes.BackupFailed, result.OutcomeCode);
        Assert.Empty(store.Current.Games);
        Assert.Equal(1, store.SaveCount);
    }

    [Fact]
    public void ChangingReturnedPreviewDoesNotChangeTheValidatedImport()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var preview = service.Preview(CreatePackage(new
        {
            schemaVersion = 1,
            packageVersion = "1.0",
            games = new[] { new { Name = "Game", Process = "game.exe", Cpu = 6, Io = 3 } },
            antiCheat = Array.Empty<object>(),
            removeGames = Array.Empty<string>(),
            removeAntiCheat = Array.Empty<string>(),
        }));
        preview.MergedSettings!.Games.Clear();

        var result = service.Import(preview, confirmed: true);

        Assert.True(result.Succeeded);
        Assert.Equal("game.exe", Assert.Single(store.Current.Games).Process);
    }

    [Fact]
    public void PreviewFileRejectsPackagesLargerThanTheConfiguredLimit()
    {
        var store = new FakeStore(new OptimizerSettings());
        var service = new RulePackageService(store, new AlwaysValidVerifier());
        var path = Path.Combine(Path.GetTempPath(), $"gameoptimizer-rule-package-{Guid.NewGuid():N}.json");

        try
        {
            File.WriteAllBytes(path, new byte[RulePackageService.MaxPackageBytes + 1]);

            var preview = service.PreviewFile(path);

            Assert.Equal(RulePackageCodes.InvalidPackage, preview.OutcomeCode);
            Assert.Equal("package-too-large", preview.ReasonCode);
            Assert.Equal(0, store.SaveCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string CreatePackage(object unsigned)
    {
        var options = new JsonSerializerOptions { WriteIndented = false };
        var unsignedJson = JsonSerializer.Serialize(unsigned, options);
        var hash = RulePackageService.ComputeUnsignedContentHash(unsignedJson);
        using var document = JsonDocument.Parse(unsignedJson);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                property.WriteTo(writer);
            }

            writer.WritePropertyName("signature");
            writer.WriteStartObject();
            writer.WriteString("algorithm", "RSA-SHA256");
            writer.WriteString("keyId", "test-key");
            writer.WriteString("contentSha256", hash);
            writer.WriteString("value", "test-signature");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private sealed class AlwaysValidVerifier : IRulePackageSignatureVerifier
    {
        public RulePackageSignatureVerification Verify(ReadOnlyMemory<byte> unsignedContent, RulePackageSignatureMetadata signature) =>
            new(RulePackageCodes.SignatureValid);
    }

    private sealed class FakeStore(OptimizerSettings initial) : IGameSettingsStore
    {
        public OptimizerSettings Current { get; set; } = initial;
        public int SaveCount { get; private set; }
        public SettingsWriteOptions? LastOptions { get; private set; }
        public SettingsSaveResult? SaveResult { get; set; }

        public SettingsLoadResult Load() => new()
        {
            Settings = Current,
            Source = SettingsSource.File,
            Outcome = SettingsLoadOutcome.Ok,
        };

        public SettingsSaveResult Save(OptimizerSettings settings) => Save(settings, SettingsWriteOptions.None);

        public SettingsSaveResult Save(OptimizerSettings settings, SettingsWriteOptions options)
        {
            SaveCount++;
            if (SaveResult is not null)
            {
                return SaveResult;
            }

            Current = settings;
            LastOptions = options;
            return SettingsSaveResult.Ok with { BackupPath = "games.json.RulePackage-test.bak" };
        }
    }
}
