[CmdletBinding()]
param(
    [string]$SummaryPath = (Join-Path $PSScriptRoot '..\artifacts\coverage\summary.json'),
    [string]$BaselinePath = (Join-Path $PSScriptRoot 'coverage-baseline.json')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$summaryFullPath = [IO.Path]::GetFullPath($SummaryPath)
$baselineFullPath = [IO.Path]::GetFullPath($BaselinePath)
if (-not (Test-Path -LiteralPath $summaryFullPath -PathType Leaf)) { throw "Coverage summary not found: $summaryFullPath" }
if (-not (Test-Path -LiteralPath $baselineFullPath -PathType Leaf)) { throw "Coverage baseline not found: $baselineFullPath" }

$summary = Get-Content -LiteralPath $summaryFullPath -Raw | ConvertFrom-Json
$baseline = Get-Content -LiteralPath $baselineFullPath -Raw | ConvertFrom-Json
if ($null -ne $summary.PSObject.Properties['configuration'] -and $summary.configuration -ne 'Release') {
    throw "Coverage baseline gate requires Release configuration, but summary configuration is '$($summary.configuration)'"
}
if ($baseline.schemaVersion -ne 1) { throw "Unsupported coverage baseline schema: $($baseline.schemaVersion)" }
if ($baseline.tolerance -lt 0 -or $baseline.branchTolerance -lt 0) { throw 'Coverage tolerances must be non-negative' }

$results = @()
$failures = @()
foreach ($layerName in @($baseline.enforced)) {
    $currentLayer = $summary.layers.($layerName)
    $baselineLayer = $baseline.layers.($layerName)
    if ($null -eq $currentLayer -or $null -eq $baselineLayer) {
        throw "Coverage data is missing the enforced layer '$layerName'"
    }
    if ($currentLayer.linesValid -le 0 -or $currentLayer.branchesValid -le 0) {
        throw "Coverage data for '$layerName' has no line or branch measurements"
    }
    if ($currentLayer.assembly -ne $baselineLayer.assembly) {
        throw "Coverage assembly mismatch for '$layerName'"
    }

    $lineDelta = [math]::Round([double]$currentLayer.lineRate - [double]$baselineLayer.lineRate, 2)
    $branchDelta = [math]::Round([double]$currentLayer.branchRate - [double]$baselineLayer.branchRate, 2)
    $linePassed = $lineDelta -ge -[double]$baseline.tolerance
    $branchPassed = $branchDelta -ge -[double]$baseline.branchTolerance
    $verdict = if ($linePassed -and $branchPassed) { 'PASS' } else { 'FAIL' }
    if (-not $linePassed) {
        $failures += "$layerName line coverage $($currentLayer.lineRate)% is below $($baselineLayer.lineRate)% by more than $($baseline.tolerance) points"
    }
    if (-not $branchPassed) {
        $failures += "$layerName branch coverage $($currentLayer.branchRate)% is below $($baselineLayer.branchRate)% by more than $($baseline.branchTolerance) points"
    }

    $currentLayer | Add-Member -NotePropertyName baselineLineRate -NotePropertyValue ([double]$baselineLayer.lineRate) -Force
    $currentLayer | Add-Member -NotePropertyName baselineBranchRate -NotePropertyValue ([double]$baselineLayer.branchRate) -Force
    $currentLayer | Add-Member -NotePropertyName lineDelta -NotePropertyValue $lineDelta -Force
    $currentLayer | Add-Member -NotePropertyName branchDelta -NotePropertyValue $branchDelta -Force
    $currentLayer | Add-Member -NotePropertyName verdict -NotePropertyValue $verdict -Force
    $results += [pscustomobject]@{
        Layer = $layerName
        LineRate = [double]$currentLayer.lineRate
        LineDelta = $lineDelta
        BranchRate = [double]$currentLayer.branchRate
        BranchDelta = $branchDelta
        Verdict = $verdict
    }
}

$summary | Add-Member -NotePropertyName ratchet -NotePropertyValue ([pscustomobject]@{
    baselineMeasuredOn = $baseline.measuredOn
    tolerance = [double]$baseline.tolerance
    branchTolerance = [double]$baseline.branchTolerance
    enforced = @($baseline.enforced)
    results = $results
}) -Force
[IO.File]::WriteAllText($summaryFullPath, ($summary | ConvertTo-Json -Depth 10), [System.Text.UTF8Encoding]::new($false))

$markdownPath = [IO.Path]::ChangeExtension($summaryFullPath, '.md')
if (Test-Path -LiteralPath $markdownPath -PathType Leaf) {
    $table = @(
        '',
        '## Coverage baseline gate',
        '',
        '| Layer | Line coverage | Change | Branch coverage | Change | Result |',
        '| --- | ---: | ---: | ---: | ---: | --- |'
    )
    foreach ($result in $results) {
        $table += ('| {0} | {1}% | {2:+0.00;-0.00;0.00} pp | {3}% | {4:+0.00;-0.00;0.00} pp | {5} |' -f `
            $result.Layer, $result.LineRate, $result.LineDelta, $result.BranchRate, $result.BranchDelta, $result.Verdict)
    }
    [IO.File]::AppendAllText($markdownPath, [Environment]::NewLine + ($table -join [Environment]::NewLine) + [Environment]::NewLine, [System.Text.UTF8Encoding]::new($false))
}

foreach ($result in $results) {
    Write-Host ('{0,-8} line {1,6}% ({2:+0.00;-0.00;0.00} pp)  branch {3,6}% ({4:+0.00;-0.00;0.00} pp)  {5}' -f `
        $result.Layer, $result.LineRate, $result.LineDelta, $result.BranchRate, $result.BranchDelta, $result.Verdict)
}
if ($failures.Count -gt 0) { throw ('Coverage baseline gate failed: ' + ($failures -join '; ')) }
