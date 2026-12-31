$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$checker = Join-Path $PSScriptRoot 'check-coverage-baseline.ps1'
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerCoverageGate-' + [guid]::NewGuid().ToString('N'))
$shellPath = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }
New-Item -ItemType Directory -Path $tempRoot | Out-Null

function Write-Fixture([string]$Name, [object]$Value) {
    $path = Join-Path $tempRoot $Name
    [IO.File]::WriteAllText($path, ($Value | ConvertTo-Json -Depth 8), [System.Text.UTF8Encoding]::new($false))
    return $path
}

function Invoke-Check([string]$SummaryPath, [string]$BaselinePath) {
    # PS 5.1 treats native stderr under 2>&1 as terminating NativeCommandError when ErrorActionPreference=Stop.
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = & $shellPath -NoProfile -ExecutionPolicy Bypass -File $checker -SummaryPath $SummaryPath -BaselinePath $BaselinePath 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousPreference }
    return [pscustomobject]@{ ExitCode = $code; Output = $output }
}

try {
    $baselinePath = Write-Fixture 'baseline.json' @{
        schemaVersion = 1
        measuredOn = '2026-12-23'
        tolerance = 0.1
        branchTolerance = 0.25
        enforced = @('Core')
        layers = @{ Core = @{ assembly = 'GameOptimizer.Core'; lineRate = 92.85; branchRate = 82.21 } }
    }
    $passingSummary = Write-Fixture 'passing-summary.json' @{
        measuredOn = '2026-12-23'
        configuration = 'Release'
        layers = @{ Core = @{ assembly = 'GameOptimizer.Core'; lineRate = 92.8; linesValid = 100; branchRate = 82.2; branchesValid = 100 } }
    }
    $passing = Invoke-Check $passingSummary $baselinePath
    if ($passing.ExitCode -ne 0) { throw "Coverage within tolerance failed: $($passing.Output)" }
    if ((Get-Content -LiteralPath $passingSummary -Raw | ConvertFrom-Json).layers.Core.verdict -ne 'PASS') { throw 'Passing result was not written to the summary' }

    $failingSummary = Write-Fixture 'failing-summary.json' @{
        measuredOn = '2026-12-23'
        layers = @{ Core = @{ assembly = 'GameOptimizer.Core'; lineRate = 92.74; linesValid = 100; branchRate = 81.95; branchesValid = 100 } }
    }
    $failing = Invoke-Check $failingSummary $baselinePath
    if ($failing.ExitCode -eq 0) { throw 'Coverage below both tolerances was accepted' }
    $failingResult = (Get-Content -LiteralPath $failingSummary -Raw | ConvertFrom-Json).layers.Core
    if ($failingResult.verdict -ne 'FAIL' -or $failingResult.lineDelta -ge -0.1 -or $failingResult.branchDelta -ge -0.25) {
        throw 'Coverage below either tolerance was not recorded as a failure'
    }

    $debugSummary = Write-Fixture 'debug-summary.json' @{
        measuredOn = '2026-12-23'
        configuration = 'Debug'
        layers = @{ Core = @{ assembly = 'GameOptimizer.Core'; lineRate = 99.0; linesValid = 100; branchRate = 95.0; branchesValid = 100 } }
    }
    $debugRun = Invoke-Check $debugSummary $baselinePath
    if ($debugRun.ExitCode -eq 0 -or $debugRun.Output -notmatch 'Release') { throw "Debug configuration summary was not rejected: $($debugRun.Output)" }

    Write-Host "Coverage baseline gate checks passed under $($PSVersionTable.PSEdition)."
    exit 0
}
finally {
    $resolvedTempRoot = [IO.Path]::GetFullPath($tempRoot)
    $expectedPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if (-not $resolvedTempRoot.StartsWith($expectedPrefix, [StringComparison]::OrdinalIgnoreCase) -or (Split-Path -Leaf $resolvedTempRoot) -notlike 'GameOptimizerCoverageGate-*') {
        throw 'Unexpected temporary coverage-test path'
    }
    Remove-Item -LiteralPath $resolvedTempRoot -Recurse -Force
}
