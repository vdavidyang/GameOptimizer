<#
.SYNOPSIS
  REL-03 Authenticode access point: sign release binaries (SHA-256 + RFC3161
  timestamp) and/or verify their signatures.
.DESCRIPTION
  Called by the tag-release workflow (.github/workflows/build-release.yml) for
  App / Worker / the INS-04 uninstall launcher / Setup.exe; also usable to sign
  or verify locally staged release artifacts. Behavior:

  * No certificate configured (-CertificatePath empty and $env:SIGNING_CERT_PFX
    unset): prints the honest "接入完成、签名待证书" marker and exits 0 without
    touching any file - signatures are never faked.
  * Certificate configured: reads the PFX (direct path, or base64 bytes from
    $env:SIGNING_CERT_PFX written to a temp file), imports it into the current
    user's personal store, signs every -Binaries file with
    Set-AuthenticodeSignature (SHA-256, RFC3161 timestamp via -TimestampUrl),
    removes the imported certificate again, then verifies every file with
    Get-AuthenticodeSignature (Status must be Valid and a timestamp certificate
    must be present).
  * -VerifyOnly: skips signing; every file must already carry a valid,
    timestamped signature.

  No certificate or private key is stored in the repository; CI passes the
  certificate as base64 through secrets (SIGNING_CERT_PFX + SIGNING_CERT_PASSWORD).
#>
param(
    # Files to sign / verify (literal paths).
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string[]]$Binaries,

    # PFX file to sign with. Falls back to base64 $env:SIGNING_CERT_PFX.
    [string]$CertificatePath,

    # PFX password. Falls back to $env:SIGNING_CERT_PASSWORD.
    [string]$CertificatePassword,

    # Timestamp server; Set-AuthenticodeSignature uses RFC3161 for http:// URLs.
    [string]$TimestampUrl = "http://timestamp.digicert.com",

    # Verification-only mode: every file must already be signed and timestamped.
    [switch]$VerifyOnly
)

$ErrorActionPreference = "Stop"

function Assert-Signature([string]$Path) {
    $sig = Get-AuthenticodeSignature -FilePath $Path
    if ($sig.Status -ne "Valid") {
        throw "signature check failed for '$($sig.Path)': Status=$($sig.Status) ($($sig.StatusMessage))"
    }
    if (-not $sig.TimeStamperCertificate) {
        throw "signature for '$($sig.Path)' carries no timestamp"
    }
    Write-Host ("    {0}: signed by '{1}', timestamped" -f (Split-Path -Leaf $Path), $sig.SignerCertificate.Subject)
}

function Get-BinaryPaths {
    $paths = @()
    foreach ($b in $Binaries) {
        $item = Get-Item -LiteralPath $b -ErrorAction Stop
        if ($item.PSIsContainer) { throw "not a file: $b" }
        $paths += $item.FullName
    }
    return $paths
}

if ($VerifyOnly) {
    Write-Host "==> [REL-03] Authenticode verification"
    foreach ($p in Get-BinaryPaths) { Assert-Signature $p }
    Write-Host "    all signatures valid and timestamped"
    exit 0
}

# 证书来源：显式参数优先；否则取 base64 的 SIGNING_CERT_PFX（CI secrets）写入临时文件、
# 用后即删。两者皆缺 → 如实标注"接入完成、签名待证书"，产物保持未签名，不伪造签名结果。
$pfxPath = $CertificatePath
$pfxIsTemp = $false
$cert = $null
if ([string]::IsNullOrWhiteSpace($pfxPath)) {
    if ([string]::IsNullOrWhiteSpace($env:SIGNING_CERT_PFX)) {
        Write-Host "==> [REL-03] signing access point ready, no certificate configured"
        Write-Host "    接入完成、签名待证书：本轮产物保持未签名，发布说明须如实注明"
        exit 0
    }
    $pfxPath = Join-Path ([IO.Path]::GetTempPath()) ("GameOptimizer-signing-" + [guid]::NewGuid().ToString("N") + ".pfx")
    [IO.File]::WriteAllBytes($pfxPath, [Convert]::FromBase64String($env:SIGNING_CERT_PFX))
    $pfxIsTemp = $true
}

try {
    if (-not (Test-Path -LiteralPath $pfxPath)) { throw "certificate file not found: $pfxPath" }
    $password = if (-not [string]::IsNullOrWhiteSpace($CertificatePassword)) { $CertificatePassword } else { $env:SIGNING_CERT_PASSWORD }
    $importArgs = @{ FilePath = $pfxPath; CertStoreLocation = "Cert:\CurrentUser\My" }
    if (-not [string]::IsNullOrWhiteSpace($password)) { $importArgs.Password = ConvertTo-SecureString $password -AsPlainText -Force }
    $cert = Import-PfxCertificate @importArgs -ErrorAction Stop

    $paths = Get-BinaryPaths
    Write-Host ("==> [REL-03] signing {0} file(s) with '{1}' (timestamp: {2})" -f $paths.Count, $cert.Subject, $TimestampUrl)
    foreach ($p in $paths) {
        $result = Set-AuthenticodeSignature -FilePath $p -Certificate $cert -TimeStampServer $TimestampUrl -HashAlgorithm SHA256
        if ($result.Status -ne "Valid") {
            throw "signing failed for '$p': Status=$($result.Status) ($($result.StatusMessage))"
        }
    }
}
finally {
    if ($pfxIsTemp -and (Test-Path -LiteralPath $pfxPath)) { Remove-Item -LiteralPath $pfxPath -Force }
    if ($cert) {
        # 导入的证书（连同私钥）用后即从当前用户存储移除，不在 runner / 本机留存。
        $store = New-Object System.Security.Cryptography.X509Certificates.X509Store("My", "CurrentUser")
        $store.Open([System.Security.Cryptography.X509Certificates.OpenFlags]::ReadWrite)
        $store.Remove($cert)
        $store.Close()
    }
}

Write-Host "==> [REL-03] Authenticode verification"
foreach ($p in Get-BinaryPaths) { Assert-Signature $p }
Write-Host ("    {0} file(s) signed and verified" -f (Get-BinaryPaths).Count)
