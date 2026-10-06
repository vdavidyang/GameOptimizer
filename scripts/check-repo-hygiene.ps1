# check-repo-hygiene.ps1
# Fails when files that must never be committed are tracked by git
# (build outputs, temporary logs, test results, publish/staging directories).
# The rule set mirrors the build-output, log and scratch-directory rules of
# .gitignore: anything ignored there should stay out of
# the index, and this script turns that policy into a CI gate. It scans
# `git ls-files` (the tracked set) — untracked working-tree files are never
# flagged, and no file is modified or deleted.
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-repo-hygiene.ps1
#   .\scripts\check-repo-hygiene.ps1 -SelfTest   # verify the rules against synthetic samples
#
# Exit codes:
#   0  no forbidden tracked files (or -SelfTest passed)
#   1  forbidden tracked files found / not inside a git repository / -SelfTest failed

[CmdletBinding()]
param(
    # Run the rule set against built-in positive/negative samples instead of
    # the repository. Lets tests exercise the patterns without staging files.
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
# This script lives in <repo>/scripts/, so one level up is the repo root.
$repoRoot = Resolve-Path (Join-Path $scriptDir '..')

# --- rule set ---------------------------------------------------------------
# Each rule: name (reported on violation) + regex matched against the
# slash-separated repo-relative path.
$rules = @(
    @{
        Name    = 'build output directory (bin/ or obj/)'
        Pattern = '(^|/)(bin|obj)/'
    },
    @{
        Name    = 'temporary log or test result output'
        Pattern = '(\.log$|(^|/)TestResults/|\.coverage$|(^|/)coverage[^/]*\.xml$)'
    },
    @{
        Name    = 'publish/staging/scratch output (artifacts/, dist/, temp/, out/ or scratch/)'
        Pattern = '^(artifacts|dist|temp|out|scratch)/'
    }
)

function Test-TrackedFiles([string[]]$Paths) {
    $violations = @()
    foreach ($path in $Paths) {
        $normalized = $path -replace '\\', '/'
        foreach ($rule in $rules) {
            if ($normalized -match $rule.Pattern) {
                $violations += [pscustomobject]@{ File = $normalized; Rule = $rule.Name }
            }
        }
    }
    return $violations
}

if ($SelfTest) {
    Write-Host '==> hygiene rule self-test (synthetic samples, repository untouched)' -ForegroundColor Cyan
    $mustFlag = @(
        'src/GameOptimizer.App/bin/x64/Release/GameOptimizer.App.exe',
        'src/GameOptimizer.Core/obj/project.assets.json',
        'artifacts/publish/app/GameOptimizer.App.exe',
        'out/some-output.bin',
        'scratch/experiment.txt',
        'scripts/optimizer.log',
        'tests/GameOptimizer.Core.Tests/TestResults/results.trx',
        'tests/GameOptimizer.Windows.Tests/coverage.coverage',
        'coverage-2026-10.xml',
        'dist/GameOptimizer-1.0.0-Setup.exe',
        'temp/out.txt'
    )
    $mustAllow = @(
        'src/GameOptimizer.App/GameOptimizer.App.csproj',
        'scripts/check-repo-hygiene.ps1',
        'AGENTS.md',
        'docs/archive/refactor-p6-report.md',
        'CHANGELOG.md'
    )
    $failed = $false
    foreach ($sample in $mustFlag) {
        $hits = @(Test-TrackedFiles @($sample))
        if ($hits.Count -eq 0) {
            Write-Host "  SELF-TEST FAIL: expected violation not flagged: $sample" -ForegroundColor Red
            $failed = $true
        }
    }
    foreach ($sample in $mustAllow) {
        $hits = @(Test-TrackedFiles @($sample))
        if ($hits.Count -gt 0) {
            Write-Host "  SELF-TEST FAIL: legitimate file flagged as $($hits[0].Rule): $sample" -ForegroundColor Red
            $failed = $true
        }
    }
    if ($failed) { Write-Host 'hygiene self-test FAILED' -ForegroundColor Red; exit 1 }
    Write-Host "  self-test OK ($($mustFlag.Count) forbidden + $($mustAllow.Count) legitimate samples)" -ForegroundColor Green
    exit 0
}

Push-Location $repoRoot
try {
    $tracked = @(git ls-files)
    if ($LASTEXITCODE -ne 0) { throw "git ls-files failed (exit $LASTEXITCODE); run inside a git working tree." }
}
finally { Pop-Location }

Write-Host "==> repo hygiene: scanning $($tracked.Count) tracked files" -ForegroundColor Cyan
$violations = @(Test-TrackedFiles $tracked)
if ($violations.Count -gt 0) {
    Write-Host 'Forbidden tracked files found (remove from the index with `git rm --cached`, keep on disk):' -ForegroundColor Red
    $violations | Sort-Object File | ForEach-Object { Write-Host ("  {0}  [{1}]" -f $_.File, $_.Rule) -ForegroundColor Red }
    exit 1
}
Write-Host '    repo hygiene OK: no build outputs or temp logs are tracked' -ForegroundColor Green
exit 0
