<#[CmdletBinding()]
.SYNOPSIS
  Write the release evidence envelope used by the release checklist.

.DESCRIPTION
  The script is deliberately an evidence aggregator. It never upgrades a missing
  environment check to a pass: absent artifacts become `not-run`, opt-in checks
  that were deliberately disabled become `skipped`, and an explicit failure is
  recorded as `blocked`. The JSON file is the machine contract; Markdown is the
  reviewer-friendly projection.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = (Join-Path (Join-Path $PSScriptRoot '..') 'artifacts\release-evidence'),
    [string]$Version = '',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$DeterministicStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$IntegrationStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$UiSmokeStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$VmStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$RemoteWorkflowStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$ReleaseArtifactStatus = 'auto'
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $output | Out-Null

function Resolve-Status([string]$requested, [scriptblock]$probe, [string]$missingReason) {
    if ($requested -ne 'auto') { return [pscustomobject]@{ Status = $requested; Reason = $missingReason } }
    if (& $probe) { return [pscustomobject]@{ Status = 'passed'; Reason = 'Required evidence was present.' } }
    return [pscustomobject]@{ Status = 'not-run'; Reason = $missingReason }
}

function HasFiles([string]$path, [string]$filter = '*') {
    return ((Test-Path -LiteralPath (Join-Path $repoRoot $path) -PathType Container) -and
        (@(Get-ChildItem -LiteralPath (Join-Path $repoRoot $path) -Filter $filter -File -ErrorAction SilentlyContinue).Count -gt 0))
}

$rows = [ordered]@{
    deterministic = Resolve-Status $DeterministicStatus { HasFiles 'artifacts/test-results' '*.trx' } 'No deterministic TRX results were found.'
    gatedIntegration = if ($IntegrationStatus -ne 'auto') {
        Resolve-Status $IntegrationStatus { $true } 'Integration status was supplied explicitly.'
    } elseif ($env:GAMEOPTIMIZER_ITEST -eq '1') {
        Resolve-Status 'not-run' { $false } 'GAMEOPTIMIZER_ITEST=1 was requested, but no integration evidence was attached.'
    } else {
        [pscustomobject]@{ Status = 'skipped'; Reason = 'GAMEOPTIMIZER_ITEST is not enabled.' }
    }
    uiSmoke = Resolve-Status $UiSmokeStatus { HasFiles 'artifacts/ui-smoke' 'report.json' } 'No UI smoke report was attached.'
    isolatedVm = Resolve-Status $VmStatus { HasFiles 'artifacts/vm-evidence' '*' } 'No isolated VM evidence was attached.'
    remoteWorkflow = if ($RemoteWorkflowStatus -ne 'auto') {
        Resolve-Status $RemoteWorkflowStatus { $true } 'Remote workflow status was supplied explicitly.'
    } elseif ($env:RELEASE_EVIDENCE_REMOTE_STATUS -in @('passed', 'skipped', 'not-run', 'blocked')) {
        [pscustomobject]@{ Status = $env:RELEASE_EVIDENCE_REMOTE_STATUS; Reason = 'Status supplied by the release job environment.' }
    } else {
        [pscustomobject]@{ Status = 'not-run'; Reason = 'A remote workflow run was not inspected by this local step.' }
    }
    releaseArtifact = Resolve-Status $ReleaseArtifactStatus {
        ((HasFiles 'dist' '*-Setup.exe') -and (Test-Path -LiteralPath (Join-Path $repoRoot 'SHA256SUMS.txt') -PathType Leaf)) -or
        ((HasFiles '.' 'GameOptimizer-*-Setup.exe') -and (Test-Path -LiteralPath (Join-Path $repoRoot 'SHA256SUMS.txt') -PathType Leaf))
    } 'Setup.exe and SHA256SUMS.txt were not both found.'
}

$generatedAt = [DateTimeOffset]::Now
$evidence = [ordered]@{
    schemaVersion = 1
    kind = 'gameoptimizer.releaseEvidence'
    version = $Version
    generatedAt = $generatedAt.ToString('O')
    commit = ((git -C $repoRoot rev-parse HEAD 2>$null) | Select-Object -First 1).Trim()
    evidence = @($rows.GetEnumerator() | ForEach-Object {
        [ordered]@{ category = $_.Key; status = $_.Value.Status; reason = $_.Value.Reason }
    })
}

$jsonPath = Join-Path $output 'release-evidence.json'
$markdownPath = Join-Path $output 'release-evidence.md'
$evidence | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $jsonPath -Encoding utf8

$lines = [Collections.Generic.List[string]]::new()
$lines.Add('# Release evidence')
$lines.Add('')
$lines.Add("> Generated: $($evidence.generatedAt)")
$lines.Add("> Version: $($evidence.version)")
$lines.Add("> Commit: $($evidence.commit)")
$lines.Add('')
$lines.Add('| Evidence category | Status | Reason |')
$lines.Add('| --- | --- | --- |')
foreach ($item in $evidence.evidence) {
    $reason = ([string]$item.reason).Replace('|', '\|').Replace("`r", ' ').Replace("`n", ' ')
    $lines.Add("| $($item.category) | **$($item.status)** | $reason |")
}
$lines.Add('')
$lines.Add('`skipped` and `not-run` are reported states; they are never converted to `passed`.')
[IO.File]::WriteAllLines($markdownPath, $lines, [Text.UTF8Encoding]::new($false))

if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value (($lines -join [Environment]::NewLine) + [Environment]::NewLine) }
Write-Output "Wrote $jsonPath"
Write-Output "Wrote $markdownPath"
