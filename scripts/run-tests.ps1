<#
.SYNOPSIS
  Verify core PowerShell module and GUI subprocess queries do not hang.
.DESCRIPTION
  1. Import the core module with Windows PowerShell 5.1, confirm no errors and check exported function count.
  2. For each read-only query switch (-QueryAntiCheatWmi / -QueryGameAffinityWmi / -QueryPowerPlan /
     -QueryGamePriority) start a subprocess with a hard 20s timeout to prevent any Read-Host hang regression.
  3. Validate games.json parses.
  Note: if launched under PowerShell 7, this script auto-restarts itself under 5.1 to avoid profile noise.
#>
param()

$ErrorActionPreference = "Continue"
$root = Split-Path -Parent $PSScriptRoot
$scriptsDir = Join-Path $root "src\scripts"
$coreMod = Join-Path $scriptsDir "GameOptimizer.Core.psm1"
$entry = Join-Path $scriptsDir "SetAntiCheatOptimizer.ps1"
$gamesJson = Join-Path $scriptsDir "games.json"

$winPS = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
if (-not (Test-Path $winPS)) { $winPS = "powershell.exe" }

# If running under PowerShell 7, re-exec under 5.1 to avoid 7's $PROFILE noise.
if ($PSVersionTable.PSVersion.Major -gt 5) {
    & $winPS -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath @args
    exit $LASTEXITCODE
}

$report = [System.Collections.Generic.List[string]]::new()
$fail = 0

# 1) Module import
$report.Add("==> [1] Import core module...")
Write-Host "==> [1] Import core module..." -ForegroundColor Cyan
$importOut = & $winPS -NoProfile -ExecutionPolicy Bypass -Command "
    Import-Module '$coreMod' -Force
    (Get-Command -Module GameOptimizer.Core).Count
" 2>&1
if ($LASTEXITCODE -eq 0 -and ($importOut -match '^\d+$')) {
    $report.Add("    Module imported OK, exported functions: $importOut")
    Write-Host "    Module imported OK, exported functions: $importOut" -ForegroundColor Green
}
else {
    $report.Add("    Module import FAILED!")
    Write-Host "    Module import FAILED!" -ForegroundColor Red
    $importOut | ForEach-Object { $report.Add("      $_"); Write-Host "      $_" }
    $fail++
}

# 2) Query switch timeout test
function Test-Query {
    param([string[]]$Args, [string]$Label)
    $report.Add("==> [2] Test $Label ...")
    Write-Host "==> [2] Test $Label ..." -ForegroundColor Cyan
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $winPS
    $psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$entry`" " + ($Args -join ' ')
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $p = [System.Diagnostics.Process]::Start($psi)
    if (-not $p.WaitForExit(20000)) {
        $p.Kill()
        $report.Add("    FAIL: subprocess did not exit within 20s (possible hang)")
        Write-Host "    FAIL: subprocess did not exit within 20s (possible hang)" -ForegroundColor Red
        $fail++
        return
    }
    $out = $p.StandardOutput.ReadToEnd().Trim()
    $err = $p.StandardError.ReadToEnd().Trim()
    $report.Add("    exit=$($p.ExitCode) out=[$out]")
    Write-Host "    exit=$($p.ExitCode) out=[$out]" -ForegroundColor Green
    if ($err) { $report.Add("    stderr: $($err | Select-Object -First 2)"); Write-Host "    stderr: $($err | Select-Object -First 2)" -ForegroundColor Yellow }
}

Test-Query @("-QueryAntiCheatWmi") "QueryAntiCheatWmi"
Test-Query @("-QueryGameAffinityWmi") "QueryGameAffinityWmi"
Test-Query @("-QueryPowerPlan") "QueryPowerPlan"
Test-Query @("-QueryGamePriority", "-CustomProcess", "League of Legends.exe") "QueryGamePriority(custom process)"

# 3) games.json parse (versioned root-object format)
$report.Add("==> [3] Parse games.json (schemaVersion 1 root object)...")
Write-Host "==> [3] Parse games.json (schemaVersion 1 root object)..." -ForegroundColor Cyan
if (Test-Path $gamesJson) {
    try {
        $obj = Get-Content $gamesJson -Raw -Encoding UTF8 | ConvertFrom-Json
        $gamesCount = @($obj.games).Count
        $acCount = @($obj.antiCheat).Count
        if ($obj.schemaVersion -eq 1 -and $gamesCount -gt 0) {
            $report.Add("    Parsed OK: schemaVersion=$($obj.schemaVersion), games=$gamesCount, antiCheat=$acCount")
            Write-Host "    Parsed OK: schemaVersion=$($obj.schemaVersion), games=$gamesCount, antiCheat=$acCount" -ForegroundColor Green
        }
        else {
            $report.Add("    Parse FAILED: unexpected structure (schemaVersion=$($obj.schemaVersion), games=$gamesCount)")
            Write-Host "    Parse FAILED: unexpected structure (schemaVersion=$($obj.schemaVersion), games=$gamesCount)" -ForegroundColor Red
            $fail++
        }
    }
    catch {
        $report.Add("    Parse FAILED: $_")
        Write-Host "    Parse FAILED: $_" -ForegroundColor Red
        $fail++
    }
}
else {
    $report.Add("    games.json not found (built-in fallback list will be used)")
    Write-Host "    games.json not found (built-in fallback list will be used)" -ForegroundColor Yellow
}

$report.Add("")
if ($fail -eq 0) { $report.Add("ALL TESTS PASSED"); Write-Host "ALL TESTS PASSED" -ForegroundColor Green }
else { $report.Add("$fail TEST(S) FAILED"); Write-Host "$fail TEST(S) FAILED" -ForegroundColor Red }

$resultFile = Join-Path $PSScriptRoot "test_result.txt"
Set-Content -Path $resultFile -Value $report -Encoding UTF8
Write-Host "Result written to: $resultFile" -ForegroundColor Cyan

if ($fail -ne 0) { exit 1 }
