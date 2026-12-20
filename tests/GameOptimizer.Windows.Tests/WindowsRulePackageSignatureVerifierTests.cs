using System.Security.Cryptography;
using System.Text;
using GameOptimizer.Core.Settings;
using GameOptimizer.Windows.IO;
using Xunit;

namespace GameOptimizer.Windows.Tests;

public sealed class WindowsRulePackageSignatureVerifierTests
{
    [Fact]
    public void UnsupportedAlgorithmIsRejectedBeforeTrustAnchorLookup()
    {
        var verifier = new WindowsRulePackageSignatureVerifier();

        var result = verifier.Verify(
            ReadOnlyMemory<byte>.Empty,
            new RulePackageSignatureMetadata("ECDSA-SHA256", "key", "hash", "value"));

        Assert.Equal(RulePackageCodes.SignatureInvalid, result.OutcomeCode);
        Assert.Equal(RulePackageCodes.UnsupportedAlgorithm, result.ReasonCode);
    }

    [Fact]
    public void MissingMachineTrustAnchorReturnsUnknownKey()
    {
        var verifier = new WindowsRulePackageSignatureVerifier();

        var result = verifier.Verify(
            new byte[] { 1, 2, 3 },
            new RulePackageSignatureMetadata("RSA-SHA256", "missing-test-key", "hash", "value"));

        Assert.Equal(RulePackageCodes.UnknownKey, result.OutcomeCode);
    }

    [Fact]
    public void RsaSha256SignatureIsVerifiedAgainstTheConfiguredPublicKey()
    {
        using var rsa = RSA.Create(2048);
        var content = Encoding.UTF8.GetBytes("signed package content");
        var signatureBytes = rsa.SignData(content, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var signature = new RulePackageSignatureMetadata(
            "RSA-SHA256",
            "test-key",
            Convert.ToHexString(SHA256.HashData(content)),
            Convert.ToBase64String(signatureBytes));
        var publicKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());

        var result = WindowsRulePackageSignatureVerifier.VerifyWithTrustAnchor(content, signature, "test-key", publicKey);

        Assert.Equal(RulePackageCodes.SignatureValid, result.OutcomeCode);
    }

    [Fact]
    public void RsaSignatureTamperingAndKeyIdMismatchAreRejected()
    {
        using var rsa = RSA.Create(2048);
        var content = Encoding.UTF8.GetBytes("signed package content");
        var signatureBytes = rsa.SignData(content, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        signatureBytes[0] ^= 0xFF;
        var signature = new RulePackageSignatureMetadata(
            "RSA-SHA256",
            "test-key",
            Convert.ToHexString(SHA256.HashData(content)),
            Convert.ToBase64String(signatureBytes));
        var publicKey = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());

        var tampered = WindowsRulePackageSignatureVerifier.VerifyWithTrustAnchor(content, signature, "test-key", publicKey);
        var wrongKey = WindowsRulePackageSignatureVerifier.VerifyWithTrustAnchor(content, signature, "other-key", publicKey);

        Assert.Equal(RulePackageCodes.SignatureInvalid, tampered.OutcomeCode);
        Assert.Equal(RulePackageCodes.UnknownKey, wrongKey.OutcomeCode);
    }
}
