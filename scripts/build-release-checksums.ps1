<#
.SYNOPSIS
  Build the SHA-256 checksum manifest (SHA256SUMS.txt) for release artifacts.
.DESCRIPTION
  Resolves -Path (a literal path or a glob), computes the SHA-256 digest of each
  matched file and writes a standard sha256sum-format manifest —
  "<digest>  <filename>" (lowercase hex, two-space separator), LF line endings
  with one trailing newline, ASCII encoding — as SHA256SUMS.txt in the matched
  files' directory. Nothing is written when nothing matches or the matches span
  several directories.

  Shared by the tag-release workflow (.github/workflows/build-release.yml) and
  scripts/build-winui.ps1, so locally built installers carry the same manifest
  as CI releases.
#>
param(
    # Artifact to hash; a literal path or a glob (e.g. "GameOptimizer-*-Setup.exe").
    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$Path
)

$ErrorActionPreference = "Stop"

# Exclude the manifest itself so re-running with a broad glob never hashes a
# stale SHA256SUMS.txt into the fresh one.
$files = @(Resolve-Path -Path $Path -ErrorAction SilentlyContinue | Where-Object {
    -not $_.PSIsContainer -and (Split-Path -Leaf $_.Path) -ne "SHA256SUMS.txt"
})
if ($files.Count -eq 0) {
    throw "no file matched '$Path'; SHA256SUMS.txt was not written"
}

$directories = @($files | ForEach-Object { Split-Path -Parent $_.Path } | Sort-Object -Unique)
if ($directories.Count -gt 1) {
    throw "matched files span $($directories.Count) directories; SHA256SUMS.txt needs a single artifact directory"
}

$entries = foreach ($file in $files) {
    "{0}  {1}" -f (Get-FileHash -Algorithm SHA256 -LiteralPath $file.Path).Hash.ToLowerInvariant(),
        (Split-Path -Leaf $file.Path)
}

$manifestPath = Join-Path $directories[0] "SHA256SUMS.txt"
# LF line endings and one trailing newline: the sha256sum(1) manifest convention.
Set-Content -LiteralPath $manifestPath -Value (($entries -join "`n") + "`n") -Encoding ascii -NoNewline

Write-Host "==> $manifestPath"
$entries | ForEach-Object { Write-Host "    $_" }
