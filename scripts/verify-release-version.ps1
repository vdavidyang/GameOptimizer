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
#      stdout line exactly equal to X.Y.Z. stdout and stderr are captured
#      separately, so a merged PowerShell stream cannot masquerade as stdout.
#      That output reads the runtime
#      assembly version — the same value the About page, the update check and
#      the diagnostics report display — so this check pins the assembly-level
#      versioning end to end, not just the file resources. Running the Worker
#      goes through its normal startup (data-directory provisioning + worker
#      log), which is the product's own benign local behavior.
#   3. The published Worker run with `status --json`: one parseable JSON line
#      and no stderr output, including the additive MAINT-34 outcomeStatus.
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

function Invoke-WorkerCommand([string]$Arguments, [string]$Label) {
    $startInfo = New-Object System.Diagnostics.ProcessStartInfo
    $startInfo.FileName = (Resolve-Path -LiteralPath $WorkerExe).Path
    $startInfo.Arguments = $Arguments
    $startInfo.WorkingDirectory = Split-Path -Parent $startInfo.FileName
    $startInfo.UseShellExecute = $false
    $startInfo.CreateNoWindow = $true
    $startInfo.RedirectStandardOutput = $true
    $startInfo.RedirectStandardError = $true

    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $startInfo
    try {
        if (-not $process.Start()) { throw "$Label process did not start" }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(30000)) {
            try { $process.Kill() } catch { }
            $process.WaitForExit()
            throw "$Label exceeded the 30 second release-check timeout"
        }

        $stdout = $stdoutTask.Result
        $stderr = $stderrTask.Result
        return [pscustomobject]@{ ExitCode = $process.ExitCode; Stdout = $stdout; Stderr = $stderr }
    }
    finally {
        $process.Dispose()
    }
}

function Get-SingleOutputLine([string]$Output, [string]$Label) {
    if ([string]::IsNullOrEmpty($Output)) {
        $problems.Add("$Label stdout was empty")
        return $null
    }

    $withoutTrailingNewline = [regex]::Replace($Output, '(\r\n|\n|\r)$', '')
    $lines = [regex]::Split($withoutTrailingNewline, "\r\n|\n|\r")
    if ($lines.Count -ne 1 -or [string]::IsNullOrEmpty($lines[0])) {
        $problems.Add("$Label stdout must contain exactly one non-empty line")
        return $null
    }

    return $lines[0]
}

Test-ExeVersion 'App' $AppExe
Test-ExeVersion 'Worker' $WorkerExe
if ($SetupExe) { Test-ExeVersion 'Setup' $SetupExe }

# Runtime check: the Worker --version output is the assembly version the
# user-visible surfaces read, so it must match too — not just the file resource.
if (Test-Path -LiteralPath $WorkerExe) {
    try {
        $versionRun = Invoke-WorkerCommand '--version' 'Worker --version'
        $observed = Get-SingleOutputLine $versionRun.Stdout 'Worker --version'
        if ($versionRun.ExitCode -ne 0) {
            $problems.Add("Worker --version exited $($versionRun.ExitCode), expected 0")
        }
        if ($null -ne $observed -and $observed -notmatch '^\d+\.\d+\.\d+$') {
            $problems.Add("Worker --version stdout is not a three-part version: '$observed'")
        }
        elseif ($null -ne $observed -and $observed -ne $ExpectedVersion) {
            $problems.Add("Worker --version reported '$observed', expected '$ExpectedVersion'")
        }
        if (-not [string]::IsNullOrEmpty($versionRun.Stderr)) {
            $problems.Add("Worker --version wrote unexpected stderr: '$($versionRun.Stderr.Trim())'")
        }
        if ($versionRun.ExitCode -eq 0 -and $observed -eq $ExpectedVersion -and [string]::IsNullOrEmpty($versionRun.Stderr)) {
            Write-Host "verify-release-version: Worker --version stdout=$observed"
        }
    }
    catch {
        $problems.Add("Worker --version could not be verified: $($_.Exception.Message)")
    }

    try {
        $statusRun = Invoke-WorkerCommand 'status --json' 'Worker status --json'
        $statusLine = Get-SingleOutputLine $statusRun.Stdout 'Worker status --json'
        if (-not [string]::IsNullOrEmpty($statusRun.Stderr)) {
            $problems.Add("Worker status --json wrote unexpected stderr: '$($statusRun.Stderr.Trim())'")
        }
        if ($null -ne $statusLine) {
            try { $statusEnvelope = $statusLine | ConvertFrom-Json -ErrorAction Stop }
            catch {
                $problems.Add("Worker status --json stdout is not valid JSON: $($_.Exception.Message)")
                $statusEnvelope = $null
            }

            if ($null -ne $statusEnvelope) {
                if ($statusEnvelope.schemaVersion -ne 1 -or $statusEnvelope.command -ne 'status') {
                    $problems.Add('Worker status --json envelope has an unexpected schemaVersion or command')
                }
                $expectedStatus = switch ($statusEnvelope.outcomeCode) {
                    'ok' { 'Succeeded' }
                    'partial' { 'Degraded' }
                    'unavailable' { 'Unavailable' }
                    'skipped' { 'Skipped' }
                    'failed' { 'Failed' }
                    default {
                        $problems.Add("Worker status --json used unknown outcomeCode '$($statusEnvelope.outcomeCode)'")
                        'Failed'
                    }
                }
                if ($statusEnvelope.outcomeStatus -ne $expectedStatus) {
                    $problems.Add("Worker status --json outcomeStatus '$($statusEnvelope.outcomeStatus)' does not match outcomeCode '$($statusEnvelope.outcomeCode)'")
                }
                if ($statusRun.ExitCode -notin @(0, 1, 3)) {
                    $problems.Add("Worker status --json exited $($statusRun.ExitCode), expected a documented CLI exit code")
                }
                if ($statusEnvelope.outcomeCode -eq 'ok' -and $statusRun.ExitCode -ne 0) {
                    $problems.Add("Worker status --json outcomeCode=ok exited $($statusRun.ExitCode), expected 0")
                }
                if ($statusEnvelope.outcomeCode -eq 'unavailable' -and $statusRun.ExitCode -ne 3) {
                    $problems.Add("Worker status --json outcomeCode=unavailable exited $($statusRun.ExitCode), expected 3")
                }
                if ($statusEnvelope.outcomeCode -in @('partial', 'failed') -and $statusRun.ExitCode -ne 1) {
                    $problems.Add("Worker status --json outcomeCode=$($statusEnvelope.outcomeCode) exited $($statusRun.ExitCode), expected 1")
                }
                if ($statusEnvelope.outcomeCode -eq 'skipped' -and $statusRun.ExitCode -ne 0) {
                    $problems.Add("Worker status --json outcomeCode=skipped exited $($statusRun.ExitCode), expected 0")
                }
                Write-Host "verify-release-version: Worker status --json outcomeStatus=$($statusEnvelope.outcomeStatus)"
            }
        }
    }
    catch {
        $problems.Add("Worker status --json could not be verified: $($_.Exception.Message)")
    }
}

if ($problems.Count -gt 0) {
    throw "Release-version consistency gate failed (REL-01):`n  - " +
          ($problems -join "`n  - ")
}
Write-Host "verify-release-version: all reported versions match $ExpectedVersion"
exit 0
