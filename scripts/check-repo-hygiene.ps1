# check-repo-hygiene.ps1
# Fails when files that must never be committed are tracked by git
# (build outputs, temporary logs, test results, publish/staging directories).
# The rule set mirrors the build-output, log and scratch-directory rules of
# .gitignore: anything ignored there should stay out of
# the index, and this script turns that policy into a CI gate. It scans
# `git ls-files` (the tracked set) — untracked working-tree files are never
# flagged, and no file is modified or deleted.
#
# CI-11 additionally asserts the single build-output convention on the working
# tree: every build / test entry point passes -p:Platform=x64, so outputs live in
# bin/x64/<Configuration>/ only. A platform-less bin/Debug or bin/Release tree
# belonging to any .csproj discovered recursively under src/, tests/ or scripts/
# (including nested tools such as scripts/vm-acceptance/AcceptanceHarness) means
# some entry point ignored the convention and --no-build consumers may read the
# stale copy; such trees are reported (not deleted) and fail the gate. (obj/ is
# intentionally not gated here: MSBuild writes obj/<Configuration> intermediates
# and obj/project.assets.json independently of OutputPath platform.)
#
# Usage:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts/check-repo-hygiene.ps1
#   .\scripts\check-repo-hygiene.ps1 -SelfTest   # verify the rules against synthetic samples
#
# Exit codes:
#   0  no forbidden tracked files / no platform-less build trees (or -SelfTest passed)
#   1  forbidden tracked files found / platform-less build tree found / not inside a git repository / -SelfTest failed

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

# CI-11: working-tree scan for platform-less build trees. This is not a tracked-file
# rule — build outputs are git-ignored, so `git ls-files` can never see them. Only
# directories that contain a .csproj are inspected (discovered recursively under
# src/, tests/ and scripts/, skipping bin/obj), and their bin/Debug and bin/Release
# subfolders are checked for platform-less outputs.
function Find-PlatformlessBuildTrees([string]$Root) {
    $violations = @()
    $projectDirs = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($scope in @('src', 'tests', 'scripts')) {
        $scopePath = Join-Path $Root $scope
        if (-not (Test-Path -LiteralPath $scopePath)) { continue }
        $projectFiles = @(Get-ChildItem -LiteralPath $scopePath -Filter '*.csproj' -File -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' })
        foreach ($projectFile in $projectFiles) {
            [void]$projectDirs.Add($projectFile.DirectoryName)
        }
    }
    foreach ($projectDir in @($projectDirs | Sort-Object)) {
        $binDir = Join-Path $projectDir 'bin'
        if (-not (Test-Path -LiteralPath $binDir)) { continue }
        foreach ($configuration in @('Debug', 'Release')) {
            $tree = Join-Path $binDir $configuration
            if (Test-Path -LiteralPath $tree) {
                $relative = ($tree.Substring($Root.Length + 1)) -replace '\\', '/'
                $violations += [pscustomobject]@{
                    File = $relative
                    Rule = 'platform-less build output tree (CI-11: pass -p:Platform=x64)'
                }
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
        'docs/README.md',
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

    # CI-11: platform-less bin trees are detected on a synthetic working tree, including
    # nested csproj under scripts/ (AcceptanceHarness layout); obj intermediates are ignored.
    $sandbox = Join-Path ([IO.Path]::GetTempPath()) ("go-hygiene-selftest-" + [guid]::NewGuid().ToString('N'))
    try {
        foreach ($sample in @(
            'src/ProjA/bin/Release/net10.0',
            'tests/ProjB/bin/Debug/net10.0',
            'src/ProjC/bin/x64/Release/net10.0',
            'src/ProjC/obj/Release/net10.0',
            'src/NoProject/bin/Release/net10.0',
            'scripts/vm-acceptance/NestedHarness/bin/Release/net10.0')) {
            New-Item -ItemType Directory -Path (Join-Path $sandbox $sample) -Force | Out-Null
        }
        foreach ($project in @(
            'src/ProjA/ProjA.csproj',
            'tests/ProjB/ProjB.csproj',
            'src/ProjC/ProjC.csproj',
            'scripts/vm-acceptance/NestedHarness/NestedHarness.csproj',
            'scripts/vm-acceptance/bin/Copied.csproj')) {
            New-Item -ItemType File -Path (Join-Path $sandbox $project) -Force | Out-Null
        }
        $treeHits = @(Find-PlatformlessBuildTrees $sandbox)
        $expectedHits = @(
            'scripts/vm-acceptance/NestedHarness/bin/Release',
            'src/ProjA/bin/Release',
            'tests/ProjB/bin/Debug'
        )
        if ($treeHits.Count -ne $expectedHits.Count -or
            @($treeHits.File | Where-Object { $expectedHits -notcontains $_ }).Count -ne 0) {
            Write-Host "  SELF-TEST FAIL: platform-less tree detection returned: $($treeHits.File -join ', ')" -ForegroundColor Red
            $failed = $true
        }
    }
    finally {
        Remove-Item -LiteralPath $sandbox -Recurse -Force -ErrorAction SilentlyContinue
    }

    if ($failed) { Write-Host 'hygiene self-test FAILED' -ForegroundColor Red; exit 1 }
    Write-Host "  self-test OK ($($mustFlag.Count) forbidden + $($mustAllow.Count) legitimate samples + build-tree convention)" -ForegroundColor Green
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

Write-Host '==> repo hygiene: checking build output trees (CI-11: bin/x64 only)' -ForegroundColor Cyan
$trees = @(Find-PlatformlessBuildTrees $repoRoot)
if ($trees.Count -gt 0) {
    Write-Host 'Platform-less build output trees found (every build must pass -p:Platform=x64; delete these stale trees or run clean with -p:Platform=x64):' -ForegroundColor Red
    $trees | Sort-Object File | ForEach-Object { Write-Host ("  {0}  [{1}]" -f $_.File, $_.Rule) -ForegroundColor Red }
    exit 1
}
Write-Host '    repo hygiene OK: no build outputs or temp logs are tracked; output trees use bin/x64 only' -ForegroundColor Green
exit 0
