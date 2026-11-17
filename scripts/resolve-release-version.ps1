# resolve-release-version.ps1
# The single release-version entry (REL-01): resolves and validates the version
# that the whole release chain must use — CI (build-release.yml) and the local
# pipeline (build-winui.ps1) both call this script, so the installer version,
# the App / Worker assembly versions and the consistency gate all share one source.
#
# Accepted form: exactly three numeric segments with an optional leading "v"
# (vX.Y.Z or X.Y.Z). Strict SemVer numeric identifiers: no leading zeros, no
# prerelease suffix, no build metadata, no two- or four-segment input. Anything
# else fails here — before the build starts — instead of silently producing an
# installer whose version does not match the shipped assemblies.
#
# Empty candidate:
#   - with -RequireExplicit: an error (the CI manual trigger must pass its
#     version input; there is no trustworthy default at release time).
#   - without it: falls back to the newest v* git tag reachable from HEAD,
#     else 1.0.0 — the plain local-development build. This default must not be
#     used for an official release.
#
# Usage:
#   $version = ./scripts/resolve-release-version.ps1 -Candidate "v1.2.3" -RequireExplicit
# Inside GitHub Actions the result is also appended to $GITHUB_OUTPUT as
# `version=X.Y.Z` (build-release.yml reads steps.<id>.outputs.version).
#
# Exit codes:
#   0  a validated, normalized X.Y.Z version was produced (echoed to stdout)
#   1  invalid or (with -RequireExplicit) missing version (uncaught throw)

[CmdletBinding()]
param(
    # Raw candidate as received from the release entry: a tag name (github.ref_name),
    # the manual-dispatch version input, or build-winui.ps1's -Version parameter.
    [string]$Candidate = "",
    # Fail on an empty candidate instead of falling back to the git tag / 1.0.0.
    [switch]$RequireExplicit
)

$ErrorActionPreference = 'Stop'
# git emits UTF-8; without this, pwsh decodes native output with the console
# codepage (e.g. GB2312). Same pattern as check-doc-links.ps1.
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

if (-not $Candidate) {
    if ($RequireExplicit) {
        throw "No release version provided. The manual release trigger must pass the " +
              "version input, and a tag push must carry a vX.Y.Z tag name (REL-01: " +
              "the release chain has no silent default)."
    }
    # Local development build: newest v* tag reachable from HEAD, else 1.0.0.
    $tag = git describe --tags --abbrev=0 --match "v*" 2>$null
    if ($LASTEXITCODE -eq 0 -and $tag) { $Candidate = $tag } else { $Candidate = "1.0.0" }
}

$trimmed = $Candidate.Trim()
if ($trimmed -notmatch '^[vV](?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)$' -and
    $trimmed -notmatch '^(?<major>0|[1-9]\d*)\.(?<minor>0|[1-9]\d*)\.(?<patch>0|[1-9]\d*)$') {
    throw "Release version '$Candidate' is not vX.Y.Z. Only three numeric segments with an " +
          "optional leading 'v' are accepted (no prerelease suffix, no build metadata, " +
          "no leading zeros, no two- or four-segment input) — failing before the build " +
          "instead of shipping mismatched versions (REL-01)."
}
$version = "$($Matches.major).$($Matches.minor).$($Matches.patch)"
Write-Host "resolve-release-version: candidate='$Candidate' -> version=$version"

if ($env:GITHUB_OUTPUT) {
    Add-Content -Path $env:GITHUB_OUTPUT -Value "version=$version"
}
Write-Output $version
exit 0
