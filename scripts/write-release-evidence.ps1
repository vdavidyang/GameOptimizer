<#[CmdletBinding()]
.SYNOPSIS
  Write the release evidence envelope used by the release checklist.

.DESCRIPTION
  The script is deliberately an evidence aggregator. It never upgrades a missing
  environment check to a pass: absent artifacts become `not-run`, opt-in checks
  that were deliberately disabled (or explicitly skipped by the selector) become
  `skipped`, and an explicit failure is recorded as `blocked` (the four-state schema
  is passed / skipped / not-run / blocked, see docs/release-checklist.md).
  Deterministic evidence parses TRX XML (ResultSummary@outcome, Counters failed/total)
  and requires a full-suite TRX for every project derived from test-projects.ps1.
  UI smoke evidence reads report.json recursively (or the explicit job status passed
  by build-release.yml). The JSON file is the machine contract; Markdown is the
  human-readable projection.
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory = '',
    [string]$Version = '',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$DeterministicStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$IntegrationStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$UiSmokeStatus = 'auto',
    [string]$UiSmokeReason = '',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$VmStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$RemoteWorkflowStatus = 'auto',
    [ValidateSet('auto', 'passed', 'skipped', 'not-run', 'blocked')]
    [string]$ReleaseArtifactStatus = 'auto',
    [string]$TestResultsDirectory = 'artifacts/test-results',
    [string]$UiSmokeDirectory = 'artifacts/ui-smoke',
    [string]$RepoRoot = '',
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($RepoRoot)) {
    $RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
}
$repoRoot = (Resolve-Path $RepoRoot).Path
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot 'artifacts\release-evidence'
}
$scriptDirectory = $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($scriptDirectory)) {
    $scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
}

function Resolve-UnderRoot([string]$root, [string]$path) {
    if ([IO.Path]::IsPathRooted($path)) { return [IO.Path]::GetFullPath($path) }
    return [IO.Path]::GetFullPath((Join-Path $root $path))
}

function Get-EvidenceFiles([string]$path, [string]$filter = '*', [bool]$recurse = $true) {
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { return @() }
    return @(Get-ChildItem -LiteralPath $path -Filter $filter -File -Recurse:$recurse -ErrorAction SilentlyContinue)
}

function New-StatusResult([string]$status, [string]$reason) {
    return [pscustomobject]@{ Status = $status; Reason = $reason }
}

function Resolve-Status([string]$requested, [scriptblock]$probe, [string]$explicitReason = '') {
    if ($requested -ne 'auto') {
        $reason = if (-not [string]::IsNullOrWhiteSpace($explicitReason)) { $explicitReason } else { "Status was explicitly reported as '$requested' by the caller." }
        return (New-StatusResult $requested $reason)
    }
    return (& $probe)
}

function Get-DeterministicProbe {
    $resultsDir = Resolve-UnderRoot $repoRoot $TestResultsDirectory
    $trxFiles = @(Get-EvidenceFiles $resultsDir '*.trx' $true)
    if ($trxFiles.Count -eq 0) {
        return (New-StatusResult 'not-run' "No deterministic TRX files were found (searched recursively under $TestResultsDirectory).")
    }

    $expectedLabels = @()
    try {
        $derivedProjects = @(& (Join-Path $scriptDirectory 'test-projects.ps1'))
        $expectedLabels = @($derivedProjects | ForEach-Object {
            ($_.Suite -replace '^GameOptimizer\.', '' -replace '\.Tests$', '').ToLowerInvariant()
        } | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Sort-Object -Unique)
    }
    catch {
        return (New-StatusResult 'not-run' "Could not derive expected deterministic suites from test-projects.ps1: $($_.Exception.Message)")
    }
    if ($expectedLabels.Count -eq 0) {
        return (New-StatusResult 'not-run' 'test-projects.ps1 returned zero expected deterministic suites.')
    }

    $parsed = @()
    $failures = [System.Collections.Generic.List[string]]::new()
    $emptyRuns = [System.Collections.Generic.List[string]]::new()
    foreach ($file in $trxFiles) {
        try {
            [xml]$doc = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8 -ErrorAction Stop
        }
        catch {
            $failures.Add("$($file.Name) (XML parse error: $($_.Exception.Message))")
            continue
        }
        $summary = $doc.SelectSingleNode('//*[local-name()="ResultSummary"]')
        if ($null -eq $summary) {
            $failures.Add("$($file.Name) (missing ResultSummary)")
            continue
        }
        $counters = $summary.SelectSingleNode('*[local-name()="Counters"]')
        if ($null -eq $counters) { $counters = $summary.SelectSingleNode('.//*[local-name()="Counters"]') }
        if ($null -eq $counters) {
            $failures.Add("$($file.Name) (missing Counters)")
            continue
        }
        $outcome = [string]$summary.GetAttribute('outcome')
        $failed = 0
        $total = 0
        $passed = 0
        [void][int]::TryParse([string]$counters.GetAttribute('failed'), [ref]$failed)
        [void][int]::TryParse([string]$counters.GetAttribute('total'), [ref]$total)
        [void][int]::TryParse([string]$counters.GetAttribute('passed'), [ref]$passed)
        $parsed += [pscustomobject]@{ Name = $file.Name; Outcome = $outcome; Failed = $failed; Total = $total; Passed = $passed }
        if ($outcome -ne 'Completed' -or $failed -ne 0) {
            $failures.Add("$($file.Name) (outcome=$outcome, failed=$failed, total=$total)")
        }
        elseif ($total -le 0) {
            $emptyRuns.Add("$($file.Name) (total=$total)")
        }
    }

    if ($failures.Count -gt 0) {
        $shown = @($failures | Select-Object -First 5) -join '; '
        return (New-StatusResult 'blocked' "Deterministic TRX evidence contains failed/incomplete/malformed runs ($($failures.Count) of $($trxFiles.Count)): $shown")
    }
    if ($emptyRuns.Count -gt 0) {
        $shown = @($emptyRuns | Select-Object -First 5) -join '; '
        return (New-StatusResult 'not-run' "Deterministic TRX files reported zero executed/discovered tests (total=0): $shown")
    }

    $missingSuites = [System.Collections.Generic.List[string]]::new()
    $fullSuiteTotal = 0
    $fullSuitePassed = 0
    foreach ($label in $expectedLabels) {
        $fullName = "$label-tests.trx"
        $matching = @($parsed | Where-Object { $_.Name -ieq $fullName })
        if ($matching.Count -eq 0) {
            $missingSuites.Add("$label ($fullName)")
            continue
        }
        $fullSuiteTotal += ($matching | Measure-Object -Property Total -Sum).Sum
        $fullSuitePassed += ($matching | Measure-Object -Property Passed -Sum).Sum
    }
    if ($missingSuites.Count -gt 0) {
        return (New-StatusResult 'not-run' "Missing full-suite TRX for expected deterministic suite(s): $($missingSuites -join ', '). Category-filter TRX or partial runs do not count as a full suite pass.")
    }

    return (New-StatusResult 'passed' "Verified $($expectedLabels.Count) expected suite TRX files and all other TRX runs ($($trxFiles.Count) TRX files total; every ResultSummary outcome=Completed, failed=0, total>0; full-suite total=$fullSuiteTotal, passed=$fullSuitePassed).")
}

function Get-UiSmokeProbe {
    $smokeDir = Resolve-UnderRoot $repoRoot $UiSmokeDirectory
    $reports = @(Get-EvidenceFiles $smokeDir 'report.json' $true | Sort-Object LastWriteTimeUtc -Descending)
    if ($reports.Count -eq 0) {
        return (New-StatusResult 'not-run' "No UI smoke report.json was found (searched recursively under $UiSmokeDirectory; report was not attached/downloaded to this job).")
    }
    $latest = $reports[0]
    try {
        $report = Get-Content -LiteralPath $latest.FullName -Raw -Encoding UTF8 -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        return (New-StatusResult 'blocked' "UI smoke report.json exists but is not valid JSON: $($latest.FullName)")
    }
    if ($null -eq $report.PSObject.Properties['Passed'] -or $null -eq $report.Passed) {
        return (New-StatusResult 'not-run' "UI smoke report.json has no Passed field: $($latest.FullName)")
    }
    if ($report.Passed -eq $true) {
        return (New-StatusResult 'passed' "Latest UI smoke report.json reports Passed=true ($($latest.FullName)).")
    }
    return (New-StatusResult 'blocked' "Latest UI smoke report.json reports Passed=false ($($latest.FullName)).")
}

function Get-RemoteWorkflowAutoStatus {
    if ($env:RELEASE_EVIDENCE_REMOTE_STATUS -in @('passed', 'skipped', 'not-run', 'blocked')) {
        return (New-StatusResult $env:RELEASE_EVIDENCE_REMOTE_STATUS 'Status supplied by RELEASE_EVIDENCE_REMOTE_STATUS from the release job environment.')
    }
    if ($env:GITHUB_ACTIONS -eq 'true' -and -not [string]::IsNullOrWhiteSpace($env:GITHUB_RUN_ID)) {
        $runUrl = if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_SERVER_URL) -and -not [string]::IsNullOrWhiteSpace($env:GITHUB_REPOSITORY)) {
            "$($env:GITHUB_SERVER_URL)/$($env:GITHUB_REPOSITORY)/actions/runs/$($env:GITHUB_RUN_ID)"
        } else { "run id $env:GITHUB_RUN_ID" }
        $workflowName = if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_WORKFLOW)) { $env:GITHUB_WORKFLOW } else { 'unknown workflow' }
        return (New-StatusResult 'passed' "Executing inside GitHub Actions remote workflow '$workflowName' ($runUrl); evidence generated after release build, test and packaging steps succeeded in this run.")
    }
    return (New-StatusResult 'not-run' 'Not running inside a GitHub Actions remote workflow (GITHUB_ACTIONS / GITHUB_RUN_ID not set); remote workflow evidence was not attached.')
}

if ($SelfTest) {
    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerReleaseEvidence-' + [guid]::NewGuid().ToString('N'))
    $scriptPath = $PSCommandPath
    if ([string]::IsNullOrWhiteSpace($scriptPath)) { $scriptPath = Join-Path $scriptDirectory 'write-release-evidence.ps1' }
    $shellPath = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }
    New-Item -ItemType Directory -Path $tempRoot | Out-Null
    $savedEnv = @{}
    $envNames = @('GITHUB_ACTIONS', 'GITHUB_RUN_ID', 'GITHUB_WORKFLOW', 'GITHUB_SERVER_URL', 'GITHUB_REPOSITORY', 'RELEASE_EVIDENCE_REMOTE_STATUS', 'GAMEOPTIMIZER_ITEST', 'GITHUB_STEP_SUMMARY', 'GITHUB_SHA')
    foreach ($name in $envNames) { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name) }

    function Write-TrxFixture([string]$Path, [int]$Total, [int]$Passed, [int]$Failed, [string]$Outcome = 'Completed') {
        $dir = Split-Path -Parent $Path
        if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
        $xml = @"
<?xml version="1.0" encoding="utf-8"?>
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
  <ResultSummary outcome="$Outcome">
    <Counters total="$Total" executed="$Total" passed="$Passed" failed="$Failed" />
  </ResultSummary>
</TestRun>
"@
        [IO.File]::WriteAllText($Path, $xml, [Text.UTF8Encoding]::new($false))
    }

    function Invoke-EvidenceCase([string]$CaseName, [string[]]$ExtraArgs = @()) {
        $outDir = Join-Path $tempRoot ("out-" + $CaseName)
        $argsAll = @('-RepoRoot', $tempRoot, '-OutputDirectory', $outDir, '-Version', '1.2.3') + $ExtraArgs
        $prev = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $childOut = & $shellPath -NoProfile -ExecutionPolicy Bypass -File $scriptPath @argsAll 2>&1 | Out-String
            $code = $LASTEXITCODE
        }
        finally { $ErrorActionPreference = $prev }
        if ($code -ne 0) { throw "Evidence case '$CaseName' exited ${code}: $childOut" }
        $jsonPath = Join-Path $outDir 'release-evidence.json'
        $map = @{}
        foreach ($item in (Get-Content -LiteralPath $jsonPath -Raw -Encoding UTF8 | ConvertFrom-Json).evidence) {
            $map[$item.category] = $item
        }
        return $map
    }

    function Assert-CategoryStatus($Map, [string]$Category, [string]$Expected) {
        if ($Map[$Category].status -ne $Expected) {
            throw "Expected $Category status '$Expected', got '$($Map[$Category].status)' (reason: $($Map[$Category].reason))"
        }
    }

    try {
        foreach ($name in $envNames) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }

        # 1. Empty workspace: never upgrade missing evidence to pass; integration skipped (not enabled), remote not-run.
        $empty = Invoke-EvidenceCase 'empty'
        Assert-CategoryStatus $empty 'deterministic' 'not-run'
        Assert-CategoryStatus $empty 'uiSmoke' 'not-run'
        Assert-CategoryStatus $empty 'gatedIntegration' 'skipped'
        Assert-CategoryStatus $empty 'remoteWorkflow' 'not-run'
        Assert-CategoryStatus $empty 'releaseArtifact' 'not-run'

        # 2. Nested TRX + nested ui-smoke report.json + dist layout + GitHub remote env.
        $labels = @(& (Join-Path $scriptDirectory 'test-projects.ps1') | ForEach-Object {
            ($_.Suite -replace '^GameOptimizer\.', '' -replace '\.Tests$', '').ToLowerInvariant()
        })
        if ($labels.Count -lt 5) { throw "Expected at least 5 deterministic suites from slnx, got $($labels.Count)" }
        foreach ($label in $labels) {
            Write-TrxFixture (Join-Path $tempRoot "artifacts\test-results\nested\$label-tests.trx") 100 100 0
            Write-TrxFixture (Join-Path $tempRoot "artifacts\test-results\nested\$label-process-tests.trx") 10 10 0
        }
        $smokeReportDir = Join-Path $tempRoot 'artifacts\ui-smoke\20261231-120000'
        New-Item -ItemType Directory -Force -Path $smokeReportDir | Out-Null
        [IO.File]::WriteAllText((Join-Path $smokeReportDir 'report.json'), '{"Passed":true,"Scenarios":[]}', [Text.UTF8Encoding]::new($false))
        $distDir = Join-Path $tempRoot 'dist'
        New-Item -ItemType Directory -Force -Path $distDir | Out-Null
        [IO.File]::WriteAllText((Join-Path $distDir 'GameOptimizer-1.2.3-Setup.exe'), 'setup', [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $distDir 'SHA256SUMS.txt'), 'hash  GameOptimizer-1.2.3-Setup.exe', [Text.UTF8Encoding]::new($false))

        $env:GITHUB_ACTIONS = 'true'
        $env:GITHUB_RUN_ID = '987654321'
        $env:GITHUB_WORKFLOW = 'Build Release'
        $env:GITHUB_SERVER_URL = 'https://github.com'
        $env:GITHUB_REPOSITORY = 'example/gameoptimizer'
        $good = Invoke-EvidenceCase 'good'
        Assert-CategoryStatus $good 'deterministic' 'passed'
        Assert-CategoryStatus $good 'uiSmoke' 'passed'
        Assert-CategoryStatus $good 'releaseArtifact' 'passed'
        Assert-CategoryStatus $good 'remoteWorkflow' 'passed'
        if (-not $good['remoteWorkflow'].reason.Contains('987654321')) { throw 'remoteWorkflow reason did not include run id/url' }

        # 3. One TRX with failed=1 / outcome=Failed must be blocked (explicit failure), never passed/not-run.
        Write-TrxFixture (Join-Path $tempRoot 'artifacts\test-results\nested\windows-tests.trx') 100 98 2 'Failed'
        $failedTrx = Invoke-EvidenceCase 'failed-trx'
        Assert-CategoryStatus $failedTrx 'deterministic' 'blocked'
        Write-TrxFixture (Join-Path $tempRoot 'artifacts\test-results\nested\windows-tests.trx') 100 100 0 'Completed'

        # 4. Remove one expected suite's full TRX while leaving category TRX -> not-run, never passed.
        Remove-Item -LiteralPath (Join-Path $tempRoot 'artifacts\test-results\nested\core-tests.trx') -Force
        $partialTrx = Invoke-EvidenceCase 'partial-trx'
        Assert-CategoryStatus $partialTrx 'deterministic' 'not-run'
        Write-TrxFixture (Join-Path $tempRoot 'artifacts\test-results\nested\core-tests.trx') 100 100 0 'Completed'

        # 5. Failed report.json -> blocked in auto; explicit skipped override is honest skipped + reason.
        [IO.File]::WriteAllText((Join-Path $smokeReportDir 'report.json'), '{"Passed":false}', [Text.UTF8Encoding]::new($false))
        $failedSmoke = Invoke-EvidenceCase 'failed-smoke'
        Assert-CategoryStatus $failedSmoke 'uiSmoke' 'blocked'
        $skippedSmoke = Invoke-EvidenceCase 'skipped-smoke' @('-UiSmokeStatus', 'skipped', '-UiSmokeReason', 'Selector smoke=false: no UI-surface changes.')
        Assert-CategoryStatus $skippedSmoke 'uiSmoke' 'skipped'
        if (-not $skippedSmoke['uiSmoke'].reason.Contains('Selector smoke=false')) { throw 'Explicit skip reason was not preserved' }

        # 6. Integration requested via env but without attached evidence -> not-run, never passed.
        $env:GAMEOPTIMIZER_ITEST = '1'
        $itRequested = Invoke-EvidenceCase 'it-requested'
        Assert-CategoryStatus $itRequested 'gatedIntegration' 'not-run'
        Remove-Item Env:GAMEOPTIMIZER_ITEST -ErrorAction SilentlyContinue

        Write-Host "write-release-evidence self-test passed under $($PSVersionTable.PSEdition)."
        exit 0
    }
    finally {
        foreach ($name in $envNames) {
            if ($null -ne $savedEnv[$name]) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name]) }
            else { Remove-Item "Env:$name" -ErrorAction SilentlyContinue }
        }
        $resolved = [IO.Path]::GetFullPath($tempRoot)
        $prefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        if ($resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $resolved) -like 'GameOptimizerReleaseEvidence-*') {
            Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force -Path $output | Out-Null

$deterministicProbe = { Get-DeterministicProbe }
$rows = [ordered]@{
    deterministic = Resolve-Status $DeterministicStatus $deterministicProbe 'Deterministic status supplied explicitly.'
    gatedIntegration = if ($IntegrationStatus -ne 'auto') {
        Resolve-Status $IntegrationStatus { $false } 'Integration status was supplied explicitly.'
    } elseif ($env:GAMEOPTIMIZER_ITEST -eq '1') {
        New-StatusResult 'not-run' 'GAMEOPTIMIZER_ITEST=1 was requested, but no integration evidence was attached.'
    } else {
        New-StatusResult 'skipped' 'GAMEOPTIMIZER_ITEST is not enabled (opt-in real-system integration group deliberately not run).'
    }
    uiSmoke = Resolve-Status $UiSmokeStatus { Get-UiSmokeProbe } $UiSmokeReason
    isolatedVm = Resolve-Status $VmStatus {
        $vmFiles = @(Get-EvidenceFiles (Resolve-UnderRoot $repoRoot 'artifacts/vm-evidence') '*' $true)
        if ($vmFiles.Count -gt 0) { New-StatusResult 'passed' "Found $($vmFiles.Count) VM evidence file(s) under artifacts/vm-evidence." }
        else { New-StatusResult 'not-run' 'No isolated VM evidence files were attached (artifacts/vm-evidence empty or absent).' }
    } ''
    remoteWorkflow = Resolve-Status $RemoteWorkflowStatus { Get-RemoteWorkflowAutoStatus } 'Remote workflow status was supplied explicitly.'
    releaseArtifact = Resolve-Status $ReleaseArtifactStatus {
        $rootSetup = @(Get-EvidenceFiles $repoRoot 'GameOptimizer-*-Setup.exe' $false)
        $rootSums = Test-Path -LiteralPath (Join-Path $repoRoot 'SHA256SUMS.txt') -PathType Leaf
        if ($rootSetup.Count -gt 0 -and $rootSums) {
            New-StatusResult 'passed' 'Found Setup.exe and SHA256SUMS.txt in the repository root (CI layout).'
        } else {
            $distDir = Resolve-UnderRoot $repoRoot 'dist'
            $distSetup = @(Get-EvidenceFiles $distDir '*-Setup.exe' $true)
            $withSums = @($distSetup | Where-Object { (Test-Path -LiteralPath (Join-Path $_.DirectoryName 'SHA256SUMS.txt') -PathType Leaf) -or $rootSums })
            if ($withSums.Count -gt 0) {
                New-StatusResult 'passed' "Found Setup.exe and SHA256SUMS.txt under dist (local build-winui layout: $($withSums[0].Name))."
            } else {
                New-StatusResult 'not-run' 'Setup.exe and SHA256SUMS.txt were not both found (checked repository root and dist).'
            }
        }
    } ''
}

$commit = if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_SHA)) { $env:GITHUB_SHA } else { '' }
if ([string]::IsNullOrWhiteSpace($commit)) {
    $prevPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $gitOut = @(git -C $repoRoot rev-parse HEAD 2>$null)
        if ($LASTEXITCODE -eq 0 -and $gitOut.Count -gt 0 -and $null -ne $gitOut[0]) { $commit = ([string]$gitOut[0]).Trim() }
    }
    catch { $commit = '' }
    finally { $ErrorActionPreference = $prevPreference }
}

$generatedAt = [DateTimeOffset]::Now
$evidence = [ordered]@{
    schemaVersion = 1
    kind = 'gameoptimizer.releaseEvidence'
    version = $Version
    generatedAt = $generatedAt.ToString('O')
    commit = $commit
    evidence = @($rows.GetEnumerator() | ForEach-Object {
        [ordered]@{ category = $_.Key; status = $_.Value.Status; reason = $_.Value.Reason }
    })
}

$jsonPath = Join-Path $output 'release-evidence.json'
$markdownPath = Join-Path $output 'release-evidence.md'
[IO.File]::WriteAllText($jsonPath, ($evidence | ConvertTo-Json -Depth 6), [Text.UTF8Encoding]::new($false))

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
