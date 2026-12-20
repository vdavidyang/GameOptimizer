using System.Security.Cryptography;
using GameOptimizer.Core.Settings;
using Microsoft.Win32;

namespace GameOptimizer.Windows.IO;

/// <summary>FEAT-49 machine trust anchor. The public RSA key and key id are controlled by HKLM.</summary>
public sealed class WindowsRulePackageSignatureVerifier : IRulePackageSignatureVerifier
{
    private const string RegistryPath = @"SOFTWARE\GameOptimizer\RulePackage";

    public RulePackageSignatureVerification Verify(
        ReadOnlyMemory<byte> unsignedContent,
        RulePackageSignatureMetadata signature)
    {
        if (!string.Equals(signature.Algorithm, "RSA-SHA256", StringComparison.OrdinalIgnoreCase))
        {
            return new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, RulePackageCodes.UnsupportedAlgorithm);
        }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(RegistryPath);
            var configuredKeyId = key?.GetValue("KeyId") as string;
            var publicKey = key?.GetValue("PublicKey") as string;
            return VerifyWithTrustAnchor(unsignedContent, signature, configuredKeyId, publicKey);
        }
        catch (CryptographicException ex)
        {
            return new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, "key-invalid",
                new Dictionary<string, string?> { ["errorType"] = ex.GetType().Name });
        }
        catch (Exception ex)
        {
            return new RulePackageSignatureVerification(RulePackageCodes.UnknownKey, "trust-anchor-unavailable",
                new Dictionary<string, string?> { ["errorType"] = ex.GetType().Name });
        }
    }

    internal static RulePackageSignatureVerification VerifyWithTrustAnchor(
        ReadOnlyMemory<byte> unsignedContent,
        RulePackageSignatureMetadata signature,
        string? configuredKeyId,
        string? publicKey)
    {
        if (!string.Equals(signature.Algorithm, "RSA-SHA256", StringComparison.OrdinalIgnoreCase))
        {
            return new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, RulePackageCodes.UnsupportedAlgorithm);
        }

        if (string.IsNullOrWhiteSpace(configuredKeyId) || string.IsNullOrWhiteSpace(publicKey))
        {
            return new RulePackageSignatureVerification(RulePackageCodes.UnknownKey, RulePackageCodes.UnknownKey);
        }

        if (!string.Equals(configuredKeyId, signature.KeyId, StringComparison.Ordinal))
        {
            return new RulePackageSignatureVerification(RulePackageCodes.UnknownKey, "key-id-mismatch");
        }

        byte[] signatureBytes;
        try
        {
            signatureBytes = Convert.FromBase64String(signature.Value);
        }
        catch (FormatException)
        {
            return new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, "signature-not-base64");
        }

        try
        {
            using var rsa = RSA.Create();
            if (publicKey.Contains("BEGIN", StringComparison.Ordinal))
            {
                rsa.ImportFromPem(publicKey);
            }
            else
            {
                rsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            }

            var valid = rsa.VerifyData(unsignedContent.ToArray(), signatureBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            return valid
                ? new RulePackageSignatureVerification(RulePackageCodes.SignatureValid)
                : new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, "signature-mismatch");
        }
        catch (CryptographicException ex)
        {
            return new RulePackageSignatureVerification(RulePackageCodes.SignatureInvalid, "key-invalid",
                new Dictionary<string, string?> { ["errorType"] = ex.GetType().Name });
        }
        catch (Exception ex)
        {
            return new RulePackageSignatureVerification(RulePackageCodes.UnknownKey, "trust-anchor-unavailable",
                new Dictionary<string, string?> { ["errorType"] = ex.GetType().Name });
        }
    }
}
