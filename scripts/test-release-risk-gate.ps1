$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$checker = Join-Path $PSScriptRoot 'check-release-risk-gate.ps1'
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerReleaseRiskGate-' + [guid]::NewGuid().ToString('N'))
$shellPath = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }
New-Item -ItemType Directory -Path $tempRoot | Out-Null

function Write-Fixture([string]$Path, [string]$Content) {
    $directory = Split-Path -Parent $Path
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) { New-Item -ItemType Directory -Path $directory -Force | Out-Null }
    [IO.File]::WriteAllText($Path, $Content, [System.Text.UTF8Encoding]::new($false))
}

function Invoke-Check([string]$RiskPath, [string]$WaiverDirectory, [string]$OutputPath) {
    $output = & $shellPath -NoProfile -File $checker -Version '1.2.3' -RiskPath $RiskPath -WaiverDirectory $WaiverDirectory -OutputPath $OutputPath 2>&1 | Out-String
    return [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output }
}

try {
    $riskPath = Join-Path $tempRoot 'open-risks.md'
    $waiverDirectory = Join-Path $tempRoot 'waivers'
    $outputPath = Join-Path $tempRoot 'release-notes.md'

    Write-Fixture $riskPath @'
# Open risks

| # | Title | Severity | State |
| --- | --- | --- | --- |
| 4 | UI review | S3 | pending |
'@
    $noRisk = Invoke-Check $riskPath $waiverDirectory $outputPath
    if ($noRisk.ExitCode -ne 0 -or -not (Get-Content -LiteralPath $outputPath -Raw).Contains('No open S1 risks')) {
        throw "No-S1 release gate failed: $($noRisk.Output)"
    }

    Write-Fixture $riskPath @'
# Open risks

| # | Title | Severity | State |
| --- | --- | --- | --- |
| 3 | Isolated VM acceptance | S1 | pending |
'@
    $missingWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath
    if ($missingWaiver.ExitCode -eq 0) { throw 'An open S1 risk without a versioned waiver was accepted' }

    Write-Fixture (Join-Path $waiverDirectory '1.2.3.md') @'
# Release risk waivers for 1.2.3

## Risk 3
Reason: This release is required for the scheduled compatibility fix while the isolated VM slot is unavailable. The deterministic safety checks passed, and the remaining install lifecycle matrix is scheduled before the next release.
'@
    $validWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath
    if ($validWaiver.ExitCode -ne 0) { throw "A complete versioned waiver failed: $($validWaiver.Output)" }
    $releaseNotes = Get-Content -LiteralPath $outputPath -Raw
    if (-not $releaseNotes.Contains('Risk #3') -or -not $releaseNotes.Contains('scheduled compatibility fix')) {
        throw 'The release notes omitted the S1 risk number or rationale'
    }

    Write-Fixture $riskPath @'
# Open risks

| # | Title | Severity | State |
| --- | --- | --- | --- |
| 3 | Isolated VM acceptance | S1 | pending |
| 6 | Restore verification | S1 | pending |
'@
    $partialWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath
    if ($partialWaiver.ExitCode -eq 0) { throw 'A waiver that omitted one open S1 risk was accepted' }

    Write-Host 'Release risk gate checks passed.'
    exit 0
}
finally {
    $resolvedTempRoot = [IO.Path]::GetFullPath($tempRoot)
    $expectedPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolvedTempRoot.StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $resolvedTempRoot) -notlike 'GameOptimizerReleaseRiskGate-*') {
        throw 'Unexpected temporary release-risk-test path'
    }
    Remove-Item -LiteralPath $resolvedTempRoot -Recurse -Force
}
