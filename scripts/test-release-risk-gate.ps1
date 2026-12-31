# Pure ASCII source so both Windows PowerShell 5.1 (BOM-less ANSI fallback) and pwsh parse it identically.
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

function Invoke-CheckerArgs([string[]]$Arguments) {
    # PS 5.1 turns native stderr lines into terminating NativeCommandError under ErrorActionPreference=Stop
    # when merged with 2>&1. Lower locally so expected non-zero exits are asserted via ExitCode.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $shellPath -NoProfile -ExecutionPolicy Bypass -File $checker @Arguments 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    return [pscustomobject]@{ ExitCode = $code; Output = $output }
}

function Invoke-Check([string]$RiskPath, [string]$WaiverDirectory, [string]$OutputPath, [string]$SigningStatus = 'signed') {
    return Invoke-CheckerArgs @('-Version', '1.2.3', '-RiskPath', $RiskPath, '-WaiverDirectory', $WaiverDirectory, '-OutputPath', $OutputPath, '-SigningStatus', $SigningStatus)
}

function Assert-NoBom([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) {
        throw "Release notes file has a UTF-8 BOM: $Path"
    }
}

function Assert-UnsignedNotice([string]$Notes) {
    # Chinese markers written as \uXXXX regex escapes so this file stays pure ASCII:
    # \u672a\u7b7e\u540d = unsigned, \u81ea\u52a8\u66f4\u65b0 = automatic update.
    if ($Notes -notmatch 'Unsigned prerelease' -or $Notes -notmatch '\u672a\u7b7e\u540d' -or
        $Notes -notmatch 'prerelease' -or $Notes -notmatch '\u81ea\u52a8\u66f4\u65b0' -or
        $Notes -notmatch 'GitHubReleaseFeed' -or $Notes -notmatch 'SHA256SUMS\.txt' -or $Notes -notmatch 'SHA-256') {
        throw 'Unsigned release notes missing required Chinese/English notice content'
    }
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
    $noRisk = Invoke-Check $riskPath $waiverDirectory $outputPath 'signed'
    if ($noRisk.ExitCode -ne 0 -or -not (Get-Content -LiteralPath $outputPath -Raw).Contains('No open S1 risks')) {
        throw "No-S1 release gate failed: $($noRisk.Output)"
    }
    Assert-NoBom $outputPath
    if ((Get-Content -LiteralPath $outputPath -Raw) -match 'Unsigned prerelease') {
        throw 'Signed release notes must not contain the unsigned notice'
    }

    Write-Fixture $riskPath @'
# Open risks

| # | Title | Severity | State |
| --- | --- | --- | --- |
| 3 | Isolated VM acceptance | S1 | pending |
'@
    $missingWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath 'signed'
    if ($missingWaiver.ExitCode -eq 0) { throw 'An open S1 risk without a versioned waiver was accepted' }

    Write-Fixture (Join-Path $waiverDirectory '1.2.3.md') @'
# Release risk waivers for 1.2.3

## Risk 3
Reason: This release is required for the scheduled compatibility fix while the isolated VM slot is unavailable. The deterministic safety checks passed, and the remaining install lifecycle matrix is scheduled before the next release.
'@
    $validWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath 'signed'
    if ($validWaiver.ExitCode -ne 0) { throw "A complete versioned waiver failed: $($validWaiver.Output)" }
    $releaseNotes = Get-Content -LiteralPath $outputPath -Raw
    if (-not $releaseNotes.Contains('Risk #3') -or -not $releaseNotes.Contains('scheduled compatibility fix')) {
        throw 'The release notes omitted the S1 risk number or rationale'
    }
    Assert-NoBom $outputPath
    if ($releaseNotes -match 'Unsigned prerelease') { throw 'Signed waiver notes must not contain unsigned notice' }

    $unsignedWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath 'unsigned'
    if ($unsignedWaiver.ExitCode -ne 0) { throw "Unsigned waiver run failed: $($unsignedWaiver.Output)" }
    $unsignedNotes = [IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8)
    Assert-NoBom $outputPath
    Assert-UnsignedNotice $unsignedNotes
    if (-not $unsignedNotes.Contains('scheduled compatibility fix') -or -not $unsignedNotes.Contains('Risk #3')) {
        throw 'Unsigned notice clobbered the S1 waiver notes'
    }

    Write-Fixture $riskPath @'
# Open risks

| # | Title | Severity | State |
| --- | --- | --- | --- |
| 4 | UI review | S3 | pending |
'@
    $unsignedNoRisk = Invoke-Check $riskPath $waiverDirectory $outputPath 'unsigned'
    if ($unsignedNoRisk.ExitCode -ne 0) { throw "Unsigned no-risk run failed: $($unsignedNoRisk.Output)" }
    Assert-UnsignedNotice ([IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8))

    # Omitted -SigningStatus must fail safe to unsigned notice.
    $defaultResult = Invoke-CheckerArgs @('-Version', '1.2.3', '-RiskPath', $riskPath, '-WaiverDirectory', $waiverDirectory, '-OutputPath', $outputPath)
    if ($defaultResult.ExitCode -ne 0) { throw "Default SigningStatus run failed: $($defaultResult.Output)" }
    Assert-UnsignedNotice ([IO.File]::ReadAllText($outputPath, [System.Text.Encoding]::UTF8))
    Assert-NoBom $outputPath

    # GITHUB_OUTPUT contract (notes_path + UTF-8 no BOM append).
    $ghOutput = Join-Path $tempRoot 'github-output.txt'
    $env:GITHUB_OUTPUT = $ghOutput
    try {
        $ghResult = Invoke-CheckerArgs @('-Version', '1.2.3', '-RiskPath', $riskPath, '-WaiverDirectory', $waiverDirectory, '-OutputPath', $outputPath, '-SigningStatus', 'unsigned', '-GitHubOutput')
        if ($ghResult.ExitCode -ne 0) { throw "GitHubOutput run failed: $($ghResult.Output)" }
        if ((Get-Content -LiteralPath $ghOutput -Raw) -notmatch 'notes_path=') { throw 'notes_path was not written to GITHUB_OUTPUT' }
    }
    finally {
        Remove-Item Env:GITHUB_OUTPUT -ErrorAction SilentlyContinue
    }

    Write-Fixture $riskPath @'
# Open risks

| # | Title | Severity | State |
| --- | --- | --- | --- |
| 3 | Isolated VM acceptance | S1 | pending |
| 6 | Restore verification | S1 | pending |
'@
    $partialWaiver = Invoke-Check $riskPath $waiverDirectory $outputPath 'signed'
    if ($partialWaiver.ExitCode -eq 0) { throw 'A waiver that omitted one open S1 risk was accepted' }

    Write-Host "Release risk gate checks passed under $($PSVersionTable.PSEdition)."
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
