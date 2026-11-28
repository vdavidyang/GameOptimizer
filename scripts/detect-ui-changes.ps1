<#
.SYNOPSIS
  Select release UI smoke conservatively; unknown git history always runs it (CI-09).
#>
param(
    [string]$CurrentRef = $env:GITHUB_REF_NAME,
    [string]$Head = 'HEAD'
)
$ErrorActionPreference = 'Stop'

$runSmoke = $true
try {
    # Only reachable release tags can provide a meaningful baseline.
    $tags = @(git tag --merged $Head --sort=-version:refname 2>$null)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve release history' }
    $previous = $tags | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' -and $_ -ne $CurrentRef } | Select-Object -First 1
    if ($previous) {
        $changed = @(git diff --name-only $previous $Head -- 2>$null)
        if ($LASTEXITCODE -ne 0) { throw 'Cannot read release diff' }
        # App behavior, all product dependencies, shared build/package inputs and the smoke gate itself.
        $pattern = '^(src/|tests/GameOptimizer\.(App\.Tests|UiSmoke)/|scripts/(ui-smoke|detect-ui-changes|test-ui-change-selector)\.ps1$|\.github/workflows/(build-release|ui-smoke)\.yml$|Directory\.[^/]+\.(props|targets)$|global\.json$|[Nn]u[Gg]et\.[Cc]onfig$|GameOptimizer\.slnx$)'
        $runSmoke = @($changed | Where-Object { $_ -match $pattern }).Count -gt 0
    }
    else {
        Write-Host 'No previous release baseline; running UI smoke.'
    }
}
catch {
    Write-Host "UI change classification unavailable: $_; running UI smoke."
}

$result = $runSmoke.ToString().ToLowerInvariant()
Write-Host "UI smoke required: $result"
if ($env:GITHUB_OUTPUT) { Add-Content -LiteralPath $env:GITHUB_OUTPUT -Value "smoke=$result" }
exit 0
