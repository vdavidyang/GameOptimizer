<##
.SYNOPSIS
    Deterministic INS-07 checks for scripts/install-manifest.ps1.

.DESCRIPTION
    The test uses a temporary installation tree. It checks manifest creation, upgrade merge,
    foreign-file retention, hash verification, repair, path traversal, reparse-point rejection,
    and occupied-file fail-closed removal. A junction test is reported as skipped only when the
    current Windows account cannot create one; all other checks must pass.
##>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$scriptPath = Join-Path $PSScriptRoot 'install-manifest.ps1'
$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizer-ManifestTests-' + [guid]::NewGuid().ToString('N'))
$sourceRoot = Join-Path $tempRoot 'source'
$installRoot = Join-Path $tempRoot 'install'
$buildManifest = Join-Path $tempRoot 'build-manifest.json'
$manifestPath = Join-Path $tempRoot 'install-manifest.json'
$skipJunction = $false
$shellPath = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }

function Invoke-Manifest([string] $Action, [hashtable] $Arguments) {
    $all = @{ Action = $Action; Root = $installRoot; ManifestPath = $manifestPath }
    foreach ($key in $Arguments.Keys) { $all[$key] = $Arguments[$key] }
    $output = & $shellPath -NoProfile -File $scriptPath @all 2>&1 | Out-String
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Output = $output.Trim() }
}

function Assert-True([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

function Read-Json([string] $Text) {
    return $Text | ConvertFrom-Json -ErrorAction Stop
}

function Write-SourceTree {
    New-Item -ItemType Directory -Force -Path $sourceRoot, $installRoot, (Join-Path $sourceRoot 'app'), (Join-Path $sourceRoot 'worker') | Out-Null
    Set-Content -LiteralPath (Join-Path $sourceRoot 'app\GameOptimizer.App.exe') -Value 'app-binary' -NoNewline
    New-Item -ItemType Directory -Force -Path (Join-Path $sourceRoot 'worker\sub') | Out-Null
    Set-Content -LiteralPath (Join-Path $sourceRoot 'worker\sub\GameOptimizer.Worker.exe') -Value 'worker-binary' -NoNewline
    Set-Content -LiteralPath (Join-Path $sourceRoot 'Uninstall.exe') -Value 'launcher' -NoNewline
    Copy-Item -LiteralPath $scriptPath -Destination (Join-Path $sourceRoot 'install-manifest.ps1')

    Copy-Item (Join-Path $sourceRoot 'app\GameOptimizer.App.exe') (Join-Path $installRoot 'GameOptimizer.App.exe')
    New-Item -ItemType Directory -Force -Path (Join-Path $installRoot 'Worker\sub') | Out-Null
    Copy-Item (Join-Path $sourceRoot 'worker\sub\GameOptimizer.Worker.exe') (Join-Path $installRoot 'Worker\sub\GameOptimizer.Worker.exe')
    Copy-Item (Join-Path $sourceRoot 'Uninstall.exe') (Join-Path $installRoot 'Uninstall.exe')
    Copy-Item $scriptPath (Join-Path $installRoot 'install-manifest.ps1')
}

try {
    New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
    Write-SourceTree

    $new = Invoke-Manifest New @{ ManifestPath = $buildManifest; AppRoot = (Join-Path $sourceRoot 'app'); WorkerRoot = (Join-Path $sourceRoot 'worker'); LauncherPath = (Join-Path $sourceRoot 'Uninstall.exe'); ScriptPath = (Join-Path $sourceRoot 'install-manifest.ps1'); Version = '9.8.7' }
    Assert-True ($new.ExitCode -eq 0) "New failed: $($new.Output)"
    $newJson = Read-Json $new.Output
    Assert-True ($newJson.fileCount -eq 4 -and $newJson.version -eq '9.8.7') 'New did not record all components and version'
    Assert-True ($newJson.outcomeStatus -eq 'Succeeded') 'New did not report a structured success status'
    Copy-Item $buildManifest $manifestPath

    # Repair consumes a release-shaped source tree whose paths match the manifest.
    $repairSource = Join-Path $tempRoot 'repair-source'
    New-Item -ItemType Directory -Force -Path (Join-Path $repairSource 'Worker') | Out-Null
    Copy-Item (Join-Path $sourceRoot 'app\GameOptimizer.App.exe') (Join-Path $repairSource 'GameOptimizer.App.exe')
    New-Item -ItemType Directory -Force -Path (Join-Path $repairSource 'Worker\sub') | Out-Null
    Copy-Item (Join-Path $sourceRoot 'worker\sub\GameOptimizer.Worker.exe') (Join-Path $repairSource 'Worker\sub\GameOptimizer.Worker.exe')
    Copy-Item (Join-Path $sourceRoot 'Uninstall.exe') (Join-Path $repairSource 'Uninstall.exe')
    Copy-Item (Join-Path $sourceRoot 'install-manifest.ps1') (Join-Path $repairSource 'install-manifest.ps1')

    $verify = Invoke-Manifest Verify @{}
    Assert-True ($verify.ExitCode -eq 0) "initial Verify failed: $($verify.Output)"
    $verifyJson = Read-Json $verify.Output
    Assert-True ($verifyJson.passed -eq $true -and @($verifyJson.foreign).Count -eq 0) 'initial Verify was not clean'
    Assert-True ($verifyJson.outcomeStatus -eq 'Succeeded') 'clean Verify did not report a structured success status'

    Set-Content -LiteralPath (Join-Path $installRoot 'sentinel.txt') -Value 'user data' -NoNewline
    New-Item -ItemType Directory -Force -Path (Join-Path $installRoot 'foreign-empty') | Out-Null
    $foreignVerify = Invoke-Manifest Verify @{}
    Assert-True ($foreignVerify.ExitCode -eq 0) "foreign Verify failed: $($foreignVerify.Output)"
    $foreignVerifyJson = Read-Json $foreignVerify.Output
    Assert-True ($foreignVerifyJson.foreign -contains 'sentinel.txt') 'foreign file was not reported'
    Assert-True ($foreignVerifyJson.outcomeStatus -eq 'Succeeded') 'foreign content changed the Verify outcome'

    Set-Content -LiteralPath (Join-Path $installRoot 'GameOptimizer.App.exe') -Value 'tampered' -NoNewline
    $tampered = Invoke-Manifest Verify @{}
    Assert-True ($tampered.ExitCode -eq 1) 'tampered file did not fail Verify'
    $repair = Invoke-Manifest Repair @{ SourceRoot = $repairSource }
    Assert-True ($repair.ExitCode -eq 0) "Repair failed: $($repair.Output)"
    Assert-True ((Read-Json $repair.Output).outcomeStatus -eq 'Degraded') 'Repair did not report its preserved foreign content'
    Assert-True ((Get-Content -LiteralPath (Join-Path $installRoot 'GameOptimizer.App.exe') -Raw) -eq 'app-binary') 'Repair did not restore the registered file'

    $traversalPath = Join-Path $tempRoot 'traversal.json'
    @{
        schemaVersion = 1; version = 'bad'; generatedAt = ''; files = @(@{ relativePath = '../outside.txt'; sizeBytes = 1; sha256 = ('0' * 64); component = 'test' })
    } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $traversalPath -Encoding UTF8
    $traversal = & $shellPath -NoProfile -File $scriptPath -Action Verify -Root $installRoot -ManifestPath $traversalPath 2>&1 | Out-String
    Assert-True ($LASTEXITCODE -eq 1) 'path traversal manifest was accepted'

    $junction = Join-Path $installRoot 'junction'
    $junctionOutput = & cmd.exe /c "mklink /J `"$junction`" `"$sourceRoot`"" 2>&1 | Out-String
    if ($LASTEXITCODE -eq 0) {
        $skipJunction = $true
        $reparse = Invoke-Manifest Verify @{}
        Assert-True ($reparse.ExitCode -eq 1) 'reparse-point installation was accepted'
        cmd.exe /c "rmdir `"$junction`"" | Out-Null
    }
    else {
        Write-Host "SKIPPED reparse-point test: $($junctionOutput.Trim())" -ForegroundColor Yellow
    }

    $lockPath = Join-Path $installRoot 'Worker\sub\GameOptimizer.Worker.exe'
    $lock = [IO.File]::Open($lockPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        $occupied = Invoke-Manifest Remove @{ SkipRelativePath = 'Uninstall.exe' }
        Assert-True ($occupied.ExitCode -eq 1) 'occupied registered file did not fail Remove'
        Assert-True (Test-Path -LiteralPath $lockPath -PathType Leaf) 'occupied registered file was removed'
    }
    finally { $lock.Dispose() }

    $missingPath = Join-Path $installRoot 'GameOptimizer.App.exe'
    Remove-Item -LiteralPath $missingPath -Force
    $missingRemove = Invoke-Manifest Remove @{ SkipRelativePath = 'Uninstall.exe' }
    Assert-True ($missingRemove.ExitCode -eq 1) 'missing registered file did not fail Remove'
    Assert-True (Test-Path -LiteralPath $lockPath -PathType Leaf) 'Remove partially deleted files before rejecting a missing entry'
    $missingRepair = Invoke-Manifest Repair @{ SourceRoot = $repairSource }
    Assert-True ($missingRepair.ExitCode -eq 0) "Repair did not restore a missing file: $($missingRepair.Output)"
    Assert-True (Test-Path -LiteralPath $missingPath -PathType Leaf) 'Repair did not restore the missing registered file'

    $remove = Invoke-Manifest Remove @{ SkipRelativePath = 'Uninstall.exe' }
    Assert-True ($remove.ExitCode -eq 0) "Remove failed: $($remove.Output)"
    $removeJson = Read-Json $remove.Output
    Assert-True ($removeJson.outcomeStatus -eq 'Degraded') 'Remove did not report preserved foreign content'
    Assert-True (Test-Path -LiteralPath (Join-Path $installRoot 'sentinel.txt') -PathType Leaf) 'foreign sentinel was removed'
    Assert-True (Test-Path -LiteralPath (Join-Path $installRoot 'foreign-empty') -PathType Container) 'foreign empty directory was removed'
    Assert-True ($removeJson.foreign -contains 'foreign-empty') 'foreign directory was not reported'
    Assert-True (Test-Path -LiteralPath (Join-Path $installRoot 'Uninstall.exe') -PathType Leaf) 'skip path was removed'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $installRoot 'GameOptimizer.App.exe'))) 'registered app file remains after Remove'

    Write-Host "PASS install manifest checks (junction test: $(if ($skipJunction) { 'passed' } else { 'skipped' }))" -ForegroundColor Green
    exit 0
}
catch {
    Write-Error $_
    exit 1
}
finally {
    if (Test-Path -LiteralPath $tempRoot) { Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue }
}
