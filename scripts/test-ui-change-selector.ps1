<# .SYNOPSIS
  CI-09 selector regression matrix using an isolated git repository; never runs the application.
  Compatible with both Windows PowerShell 5.1 and pwsh.
#>
$ErrorActionPreference = 'Stop'
$selector = Join-Path $PSScriptRoot 'detect-ui-changes.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerUiSelector-' + [guid]::NewGuid().ToString('N'))
$originalOutput = $env:GITHUB_OUTPUT
$originalEventName = $env:GITHUB_EVENT_NAME
$shellPath = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }
New-Item -ItemType Directory -Path $fixture | Out-Null
Push-Location $fixture
try {
    git init --quiet
    git config user.name 'Selector Test'
    git config user.email 'selector@example.invalid'
    git commit --quiet --allow-empty -m baseline
    function Assert-Decision([bool]$Expected, [string]$HeadRef = 'HEAD', [string]$EventName = 'push') {
        $env:GITHUB_OUTPUT = Join-Path $fixture 'result.txt'
        if (Test-Path $env:GITHUB_OUTPUT) { Remove-Item -LiteralPath $env:GITHUB_OUTPUT }
        & $shellPath -NoProfile -ExecutionPolicy Bypass -File $selector -CurrentRef v2.0.0 -Head $HeadRef -EventName $EventName
        if ($LASTEXITCODE -ne 0) { throw 'selector failed' }
        $actual = Get-Content -LiteralPath $env:GITHUB_OUTPUT -Raw
        $expectedLine = "smoke=$($Expected.ToString().ToLowerInvariant())"
        if ($actual.Trim() -ne $expectedLine) { throw "Expected '$expectedLine', got '$actual'" }
    }
    Assert-Decision $true # first release
    git tag v1.0.0
    foreach ($path in @('src/GameOptimizer.App/ViewModels/AutoOptimizeViewModel.cs',
        'src/GameOptimizer.App/Composition/AppComposition.cs', 'src/GameOptimizer.App/ExclusiveOperationRunner.cs',
        'src/GameOptimizer.Core/Example.cs', 'src/GameOptimizer.Windows/Example.cs',
        'Directory.Packages.props', 'Directory.Build.targets', 'global.json', 'NuGet.Config',
        'tests/GameOptimizer.UiSmoke/Example.cs', 'tests/GameOptimizer.App.Tests/Example.cs',
        '.github/actions/ui-smoke/action.yml', '.github/workflows/ui-smoke.yml', '.github/workflows/build-release.yml',
        'scripts/ui-smoke.ps1', 'scripts/detect-ui-changes.ps1', 'scripts/test-ui-change-selector.ps1',
        'docs/example.md')) {
        $directory = Split-Path -Parent $path
        if ($directory) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
        Set-Content -LiteralPath $path -Value test
        git add -- $path
        git commit --quiet -m change
        Assert-Decision ($path -ne 'docs/example.md')
        git tag -f v1.0.0 | Out-Null
    }
    Assert-Decision $false # reliable empty diff on push
    # Manual dispatch on a branch pointing at the tag (empty diff vs tag) must always run smoke.
    Assert-Decision $true 'HEAD' 'workflow_dispatch'
    $env:GITHUB_EVENT_NAME = 'workflow_dispatch'
    Remove-Item -LiteralPath $env:GITHUB_OUTPUT -Force
    & $shellPath -NoProfile -ExecutionPolicy Bypass -File $selector -CurrentRef v2.0.0 -Head HEAD
    if ($LASTEXITCODE -ne 0) { throw 'selector failed for env GITHUB_EVENT_NAME' }
    if ((Get-Content -LiteralPath $env:GITHUB_OUTPUT -Raw).Trim() -ne 'smoke=true') { throw 'workflow_dispatch via GITHUB_EVENT_NAME must emit smoke=true' }
    $env:GITHUB_EVENT_NAME = $originalEventName

    Assert-Decision $true 'missing-ref' # history / git failure
    # Valid history but failing diff: wrap git only in the child process via a function.
    $probe = Join-Path $fixture 'diff-failure.ps1'
    @'
param($Selector)
function git {
    if ($args[0] -eq 'diff') { $global:LASTEXITCODE = 128; return }
    & git.exe @args
}
& $Selector -CurrentRef v2.0.0 -EventName push
'@ | Set-Content -LiteralPath $probe
    Remove-Item -LiteralPath $env:GITHUB_OUTPUT
    & $shellPath -NoProfile -ExecutionPolicy Bypass -File $probe -Selector $selector
    if ((Get-Content $env:GITHUB_OUTPUT -Raw).Trim() -ne 'smoke=true') { throw 'Diff failure must run smoke' }
    Write-Host "UI selector matrix passed under $($PSVersionTable.PSEdition)."
}
finally {
    Pop-Location
    $env:GITHUB_OUTPUT = $originalOutput
    $env:GITHUB_EVENT_NAME = $originalEventName
    # This script owns exactly the resolved temporary fixture, never any caller repository.
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ($resolved -ne $fixture -or (Split-Path -Leaf $resolved) -notlike 'GameOptimizerUiSelector-*') { throw 'Unexpected fixture path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
