<# .SYNOPSIS
  CI-09 selector regression matrix using an isolated git repository; never runs the application.
#>
$ErrorActionPreference = 'Stop'
$selector = Join-Path $PSScriptRoot 'detect-ui-changes.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('GameOptimizerUiSelector-' + [guid]::NewGuid().ToString('N'))
$originalOutput = $env:GITHUB_OUTPUT
New-Item -ItemType Directory -Path $fixture | Out-Null
Push-Location $fixture
try {
    git init --quiet
    git config user.name 'Selector Test'
    git config user.email 'selector@example.invalid'
    git commit --quiet --allow-empty -m baseline
    function Assert-Decision([bool]$Expected, [string]$HeadRef = 'HEAD') {
        $env:GITHUB_OUTPUT = Join-Path $fixture 'result.txt'
        if (Test-Path $env:GITHUB_OUTPUT) { Remove-Item -LiteralPath $env:GITHUB_OUTPUT }
        & pwsh -NoProfile -File $selector -CurrentRef v2.0.0 -Head $HeadRef
        if ($LASTEXITCODE -ne 0) { throw 'selector failed' }
        $actual = Get-Content -LiteralPath $env:GITHUB_OUTPUT
        if ($actual -ne "smoke=$($Expected.ToString().ToLowerInvariant())") { throw "Expected $Expected, got $actual" }
    }
    Assert-Decision $true # first release
    git tag v1.0.0
    foreach ($path in @('src/GameOptimizer.App/ViewModels/AutoOptimizeViewModel.cs',
        'src/GameOptimizer.App/Composition/AppComposition.cs', 'src/GameOptimizer.App/ExclusiveOperationRunner.cs',
        'src/GameOptimizer.Core/Example.cs', 'src/GameOptimizer.Windows/Example.cs',
        'Directory.Packages.props', 'Directory.Build.targets', 'global.json', 'NuGet.Config',
        'tests/GameOptimizer.UiSmoke/Example.cs', 'docs/example.md')) {
        $directory = Split-Path -Parent $path
        if ($directory) { New-Item -ItemType Directory -Force -Path $directory | Out-Null }
        Set-Content -LiteralPath $path -Value test
        git add -- $path
        git commit --quiet -m change
        Assert-Decision ($path -ne 'docs/example.md')
        git tag -f v1.0.0 | Out-Null
    }
    Assert-Decision $false # reliable empty diff
    Assert-Decision $true 'missing-ref' # history / git failure
    # Valid history but failing diff: wrap git only in the child process via a function.
    $probe = Join-Path $fixture 'diff-failure.ps1'
    @'
param($Selector)
function git {
    if ($args[0] -eq 'diff') { $global:LASTEXITCODE = 128; return }
    & git.exe @args
}
& $Selector -CurrentRef v2.0.0
'@ | Set-Content -LiteralPath $probe
    Remove-Item -LiteralPath $env:GITHUB_OUTPUT
    & pwsh -NoProfile -File $probe -Selector $selector
    if ((Get-Content $env:GITHUB_OUTPUT) -ne 'smoke=true') { throw 'Diff failure must run smoke' }
    Write-Host 'UI selector matrix passed.'
}
finally {
    Pop-Location
    $env:GITHUB_OUTPUT = $originalOutput
    # This script owns exactly the resolved temporary fixture, never any caller repository.
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ($resolved -ne $fixture -or (Split-Path -Leaf $resolved) -notlike 'GameOptimizerUiSelector-*') { throw 'Unexpected fixture path' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
