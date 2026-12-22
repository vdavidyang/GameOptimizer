[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Version,
    [string]$RiskPath = (Join-Path $PSScriptRoot '..\docs\development\open-risks.md'),
    [string]$WaiverDirectory = (Join-Path $PSScriptRoot '..\docs\release-waivers'),
    [string]$OutputPath = (Join-Path $PSScriptRoot '..\artifacts\release-notes\release-risk-notes.md'),
    [switch]$GitHubOutput
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Release version must be X.Y.Z: $Version" }
$riskFullPath = [IO.Path]::GetFullPath($RiskPath)
$waiverFullPath = [IO.Path]::GetFullPath((Join-Path $WaiverDirectory ($Version + '.md')))
$outputFullPath = [IO.Path]::GetFullPath($OutputPath)
if (-not (Test-Path -LiteralPath $riskFullPath -PathType Leaf)) { throw "Open-risk registry not found: $riskFullPath" }

$openRiskIds = [System.Collections.Generic.List[int]]::new()
foreach ($line in [IO.File]::ReadAllLines($riskFullPath)) {
    if ($line -notmatch '^\s*\|') { continue }
    $cells = @($line.Trim().Trim('|').Split('|') | ForEach-Object { $_.Trim() })
    if ($cells.Count -ge 3 -and $cells[0] -match '^\d+$' -and $cells[2] -eq 'S1') {
        $openRiskIds.Add([int]$cells[0])
    }
}
if (@($openRiskIds | Select-Object -Unique).Count -ne $openRiskIds.Count) { throw 'Open-risk registry contains a duplicate S1 risk ID' }

$waivers = @{}
if ($openRiskIds.Count -gt 0) {
    if (-not (Test-Path -LiteralPath $waiverFullPath -PathType Leaf)) {
        throw "Open S1 risk(s) $($openRiskIds -join ', ') require a versioned waiver at $waiverFullPath"
    }

    $waiverText = [IO.File]::ReadAllText($waiverFullPath)
    if ($waiverText -notmatch ('(?m)^# Release risk waivers for ' + [regex]::Escape($Version) + '\s*$')) {
        throw "Waiver file must start with '# Release risk waivers for $Version'"
    }
    $sections = [regex]::Matches($waiverText, '(?m)^## Risk (?<id>\d+)\s*$')
    for ($index = 0; $index -lt $sections.Count; $index++) {
        $section = $sections[$index]
        $sectionId = [int]$section.Groups['id'].Value
        if ($waivers.ContainsKey($sectionId)) { throw "Waiver file repeats risk #$sectionId" }
        $bodyStart = $section.Index + $section.Length
        $bodyEnd = if ($index + 1 -lt $sections.Count) { $sections[$index + 1].Index } else { $waiverText.Length }
        $body = $waiverText.Substring($bodyStart, $bodyEnd - $bodyStart)
        if ($body -notmatch '(?m)^Reason:\s*(?<reason>\S.*)$') { throw "Waiver for risk #$sectionId must include a non-empty Reason line" }
        $waivers[$sectionId] = $matches['reason'].Trim()
    }

    foreach ($riskId in $openRiskIds) {
        if (-not $waivers.ContainsKey($riskId)) { throw "Open S1 risk #$riskId has no reason in $waiverFullPath" }
    }
    foreach ($waivedRiskId in $waivers.Keys) {
        if ($openRiskIds -notcontains [int]$waivedRiskId) { throw "Waiver references risk #$waivedRiskId, which is not an open S1 risk" }
    }
}

$notes = [System.Collections.Generic.List[string]]::new()
if ($openRiskIds.Count -eq 0) {
    $notes.Add("## S1 risk gate for $Version")
    $notes.Add('No open S1 risks were listed in the release risk registry.')
}
else {
    $notes.Add("## S1 risk waivers for $Version")
    $notes.Add('The following open S1 risks are waived for this release. The versioned waiver records the release-specific rationale.')
    foreach ($riskId in $openRiskIds) {
        $notes.Add("### Risk #$riskId")
        $notes.Add('')
        $notes.Add(('Reason: ' + $waivers[$riskId]))
    }
}

$outputDirectory = Split-Path -Parent $outputFullPath
if ($outputDirectory -and -not (Test-Path -LiteralPath $outputDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}
[IO.File]::WriteAllText($outputFullPath, (($notes -join [Environment]::NewLine) + [Environment]::NewLine), [System.Text.UTF8Encoding]::new($false))

if ($GitHubOutput) {
    if ([string]::IsNullOrWhiteSpace($env:GITHUB_OUTPUT)) { throw 'GITHUB_OUTPUT is required when -GitHubOutput is set' }
    $relativeOutputPath = [IO.Path]::GetRelativePath((Resolve-Path (Join-Path $PSScriptRoot '..')).Path, $outputFullPath).Replace('\', '/')
    [IO.File]::AppendAllText($env:GITHUB_OUTPUT, "notes_path=$relativeOutputPath$([Environment]::NewLine)", [System.Text.UTF8Encoding]::new($false))
}

if ($openRiskIds.Count -eq 0) {
    Write-Host 'Release S1 risk gate passed: no open S1 risks.'
}
else {
    Write-Host "Release S1 risk gate passed with waiver(s): $($openRiskIds -join ', ')."
}
