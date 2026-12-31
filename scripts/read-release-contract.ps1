[CmdletBinding()]
param(
    [string]$Path = '',
    [switch]$GitHubOutput,
    [switch]$SelfTest
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ([string]::IsNullOrWhiteSpace($Path)) { $Path = Join-Path $PSScriptRoot 'release-contract.json' }

function Read-ReleaseContractValues([string]$ContractPath) {
    $fullPath = [IO.Path]::GetFullPath($ContractPath)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) { throw "Release contract not found: $fullPath" }
    $contract = Get-Content -LiteralPath $fullPath -Raw | ConvertFrom-Json
    if ($contract.schemaVersion -ne 1) { throw "Unsupported release contract schema: $($contract.schemaVersion)" }
    if ($contract.platform -notin @('x64')) { throw "Unsupported release platform: $($contract.platform)" }
    if ([string]::IsNullOrWhiteSpace($contract.runtimeIdentifier)) { throw 'runtimeIdentifier is required' }
    if (-not $contract.selfContained) { throw 'selfContained must remain enabled for the product release' }
    if (-not $contract.workerReadyToRun) { throw 'workerReadyToRun must remain enabled for the Worker release' }
    if ([string]::IsNullOrWhiteSpace($contract.testResultsDirectory)) { throw 'testResultsDirectory is required' }
    foreach ($name in @('app', 'worker', 'uninstaller')) {
        if ([string]::IsNullOrWhiteSpace($contract.publishDirectories.$name)) { throw "publishDirectories.$name is required" }
    }

    return [ordered]@{
        platform = [string]$contract.platform
        runtimeIdentifier = [string]$contract.runtimeIdentifier
        selfContained = ([bool]$contract.selfContained).ToString().ToLowerInvariant()
        workerReadyToRun = ([bool]$contract.workerReadyToRun).ToString().ToLowerInvariant()
        appPublishDirectory = [string]$contract.publishDirectories.app
        workerPublishDirectory = [string]$contract.publishDirectories.worker
        uninstallerPublishDirectory = [string]$contract.publishDirectories.uninstaller
        testResultsDirectory = [string]$contract.testResultsDirectory
    }
}

if ($SelfTest) {
    $tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerReleaseContract-' + [guid]::NewGuid().ToString('N'))
    $shellPath = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }
    $originalGhOutput = $env:GITHUB_OUTPUT
    $scriptPath = $PSCommandPath
    if ([string]::IsNullOrWhiteSpace($scriptPath)) { $scriptPath = Join-Path $PSScriptRoot 'read-release-contract.ps1' }
    New-Item -ItemType Directory -Path $tempRoot | Out-Null

    function Invoke-ContractChild([string[]]$ChildArgs, [string]$GhOutputValue) {
        $env:GITHUB_OUTPUT = $GhOutputValue
        $prev = $ErrorActionPreference
        $ErrorActionPreference = 'Continue'
        try {
            $stdout = & $shellPath -NoProfile -ExecutionPolicy Bypass -File $scriptPath @ChildArgs 2>$null
            $code = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $prev
            $env:GITHUB_OUTPUT = $originalGhOutput
        }
        return [pscustomobject]@{ ExitCode = $code; StdOut = (@($stdout) -join "`n") }
    }

    try {
        $jsonRun = Invoke-ContractChild @('-Path', (Join-Path $PSScriptRoot 'release-contract.json')) ''
        if ($jsonRun.ExitCode -ne 0) { throw "Default JSON mode failed: $($jsonRun.StdOut)" }
        $parsed = $jsonRun.StdOut | ConvertFrom-Json
        if ($parsed.platform -ne 'x64' -or -not $parsed.selfContained -or $parsed.testResultsDirectory -ne 'artifacts/test-results') {
            throw 'Default JSON mode returned unexpected values'
        }

        # -GitHubOutput must write directly to GITHUB_OUTPUT (UTF-8 no BOM, append, no stdout payload).
        $ghFile = Join-Path $tempRoot 'github-output.txt'
        [IO.File]::WriteAllText($ghFile, "existing=1`n", [Text.UTF8Encoding]::new($false))
        $ghRun = Invoke-ContractChild @('-GitHubOutput') $ghFile
        if ($ghRun.ExitCode -ne 0) { throw "-GitHubOutput failed: $($ghRun.StdOut)" }
        if (-not [string]::IsNullOrWhiteSpace($ghRun.StdOut)) { throw "-GitHubOutput must not emit key=value to stdout (got: $($ghRun.StdOut))" }
        $bytes = [IO.File]::ReadAllBytes($ghFile)
        if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { throw 'GITHUB_OUTPUT gained a BOM' }
        $content = [IO.File]::ReadAllText($ghFile)
        if (-not $content.StartsWith("existing=1`n")) { throw 'GITHUB_OUTPUT existing content was overwritten instead of appended' }
        foreach ($key in @('platform=x64', 'runtimeIdentifier=win-x64', 'selfContained=true', 'workerReadyToRun=true', 'appPublishDirectory=', 'workerPublishDirectory=', 'uninstallerPublishDirectory=', 'testResultsDirectory=artifacts/test-results')) {
            if (-not $content.Contains($key)) { throw "GITHUB_OUTPUT missing line: $key" }
        }

        # Missing GITHUB_OUTPUT must fail closed.
        $missingEnvRun = Invoke-ContractChild @('-GitHubOutput') ''
        if ($missingEnvRun.ExitCode -eq 0) { throw '-GitHubOutput without GITHUB_OUTPUT unexpectedly succeeded' }

        # Invalid contract values fail closed.
        $badContractPath = Join-Path $tempRoot 'bad-contract.json'
        [IO.File]::WriteAllText($badContractPath, '{"schemaVersion":1,"platform":"x86"}', [Text.UTF8Encoding]::new($false))
        $badRun = Invoke-ContractChild @('-Path', $badContractPath) ''
        if ($badRun.ExitCode -eq 0) { throw 'Unsupported platform contract was accepted' }

        Write-Host "read-release-contract self-test passed under $($PSVersionTable.PSEdition)."
        exit 0
    }
    finally {
        $env:GITHUB_OUTPUT = $originalGhOutput
        $resolved = [IO.Path]::GetFullPath($tempRoot)
        $prefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
        if ($resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and (Split-Path -Leaf $resolved) -like 'GameOptimizerReleaseContract-*') {
            Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

$values = Read-ReleaseContractValues $Path
if ($GitHubOutput) {
    if ([string]::IsNullOrWhiteSpace($env:GITHUB_OUTPUT)) { throw 'GITHUB_OUTPUT is required when -GitHubOutput is set' }
    $lines = @($values.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" })
    [IO.File]::AppendAllText($env:GITHUB_OUTPUT, (($lines -join [Environment]::NewLine) + [Environment]::NewLine), [Text.UTF8Encoding]::new($false))
} else {
    $values | ConvertTo-Json -Compress
}
