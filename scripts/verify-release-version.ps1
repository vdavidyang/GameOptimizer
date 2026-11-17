# verify-release-version.ps1
# Release-version consistency gate (REL-01): after packaging, every shipped
# binary must report the same resolved release version. CI (build-release.yml)
# and the local pipeline (build-winui.ps1) call this script with the same
# expected version the resolver produced, so a mismatch between the installer,
# the App / Worker assemblies and the runtime version fails the release instead
# of shipping an installer that says one version while the About page, update
# check, diagnostics report and snapshots say another.
#
# Checks, in order:
#   1. App / Worker / Setup executables: Win32 version resource
#      (FileMajorPart / FileMinorPart / FileBuildPart) equals X.Y.Z.
#   2. The published Worker run with `--version`: exit code 0 and a single
#      stdout line exactly equal to X.Y.Z. That output reads the runtime
#      assembly version — the same value the About page, the update check and
#      the diagnostics report display — so this check pins the assembly-level
#      versioning end to end, not just the file resources. Running the Worker
#      goes through its normal startup (data-directory provisioning + worker
#      log), which is the product's own benign local behavior.
#
# Usage:
#   ./scripts/verify-release-version.ps1 -ExpectedVersion "1.2.3" `
#     -AppExe artifacts/publish/app/GameOptimizer.App.exe `
#     -WorkerExe artifacts/publish/worker/GameOptimizer.Worker.exe `
#     -SetupExe GameOptimizer-1.2.3-Setup.exe
# -SetupExe is optional (build-winui.ps1 -SkipInstaller verifies App + Worker only).
#
# Exit codes:
#   0  every observed version matched -ExpectedVersion
#   1  any missing artifact or mismatch (uncaught throw listing all problems)

[CmdletBinding()]
param(
    # The resolved release version (X.Y.Z) the whole chain must agree on.
    [Parameter(Mandatory = $true)][string]$ExpectedVersion,
    # Published App executable (artifacts/publish/app/GameOptimizer.App.exe).
    [Parameter(Mandatory = $true)][string]$AppExe,
    # Published Worker executable (artifacts/publish/worker/GameOptimizer.Worker.exe).
    [Parameter(Mandatory = $true)][string]$WorkerExe,
    # Packaged NSIS installer; omit when packaging was skipped.
    [string]$SetupExe = ""
)

$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$expectedParts = $ExpectedVersion.Split('.')
if ($expectedParts.Count -ne 3) {
    throw "verify-release-version: -ExpectedVersion must be X.Y.Z, got '$ExpectedVersion'."
}

$problems = New-Object System.Collections.Generic.List[string]

function Test-ExeVersion([string]$Label, [string]$Path) {
    if (-not (Test-Path -LiteralPath $Path)) {
        $problems.Add("$Label not found: $Path")
        return
    }
    $info = (Get-Item -LiteralPath $Path).VersionInfo
    $observed = "$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)"
    if ($observed -ne $ExpectedVersion) {
        $problems.Add("$Label version resource is $observed, expected $ExpectedVersion ($Path)")
    }
    Write-Host "verify-release-version: $Label FileVersion=$observed"
}

Test-ExeVersion 'App' $AppExe
Test-ExeVersion 'Worker' $WorkerExe
if ($SetupExe) { Test-ExeVersion 'Setup' $SetupExe }

# Runtime check: the Worker --version output is the assembly version the
# user-visible surfaces read, so it must match too — not just the file resource.
if (Test-Path -LiteralPath $WorkerExe) {
    $output = & $WorkerExe --version 2>&1 | Out-String
    $workerExit = $LASTEXITCODE
    $observed = $output.Trim()
    if ($workerExit -ne 0) {
        $problems.Add("Worker --version exited $workerExit, expected 0 (output: '$observed')")
    }
    elseif ($observed -ne $ExpectedVersion) {
        $problems.Add("Worker --version reported '$observed', expected '$ExpectedVersion'")
    }
    else {
        Write-Host "verify-release-version: Worker --version stdout=$observed"
    }
}

if ($problems.Count -gt 0) {
    throw "Release-version consistency gate failed (REL-01):`n  - " +
          ($problems -join "`n  - ")
}
Write-Host "verify-release-version: all reported versions match $ExpectedVersion"
exit 0
