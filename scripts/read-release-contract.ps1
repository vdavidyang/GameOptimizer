[CmdletBinding()]
param(
    [string]$Path = (Join-Path $PSScriptRoot 'release-contract.json'),
    [switch]$GitHubOutput
)

$ErrorActionPreference = 'Stop'
$contractPath = [IO.Path]::GetFullPath($Path)
$contract = Get-Content -LiteralPath $contractPath -Raw | ConvertFrom-Json
if ($contract.schemaVersion -ne 1) { throw "Unsupported release contract schema: $($contract.schemaVersion)" }
if ($contract.platform -notin @('x64')) { throw "Unsupported release platform: $($contract.platform)" }
if ([string]::IsNullOrWhiteSpace($contract.runtimeIdentifier)) { throw 'runtimeIdentifier is required' }
if (-not $contract.selfContained) { throw 'selfContained must remain enabled for the product release' }
if (-not $contract.workerReadyToRun) { throw 'workerReadyToRun must remain enabled for the Worker release' }
foreach ($name in @('app', 'worker', 'uninstaller')) {
    if ([string]::IsNullOrWhiteSpace($contract.publishDirectories.$name)) { throw "publishDirectories.$name is required" }
}

$values = [ordered]@{
    platform = [string]$contract.platform
    runtimeIdentifier = [string]$contract.runtimeIdentifier
    selfContained = ([bool]$contract.selfContained).ToString().ToLowerInvariant()
    workerReadyToRun = ([bool]$contract.workerReadyToRun).ToString().ToLowerInvariant()
    appPublishDirectory = [string]$contract.publishDirectories.app
    workerPublishDirectory = [string]$contract.publishDirectories.worker
    uninstallerPublishDirectory = [string]$contract.publishDirectories.uninstaller
    testResultsDirectory = [string]$contract.testResultsDirectory
}

if ($GitHubOutput) {
    foreach ($entry in $values.GetEnumerator()) { "$($entry.Key)=$($entry.Value)" }
} else {
    $values | ConvertTo-Json -Compress
}
