<#
.SYNOPSIS
  Build, test and package the .NET 10 / WinUI 3 refactor solution (P2+).
.DESCRIPTION
  1. dotnet build (Release) - zero warnings/errors expected.
  2. dotnet test (Core.Tests + App.Tests + Worker.Tests always; Windows.Tests gated by GAMEOPTIMIZER_ITEST=1 internally).
  3. dotnet publish App + Worker (self-contained, win-x64) into artifacts/publish/.
  4. Build the NSIS installer (scripts/..\src\Installer\GameOptimizer.nsi) with makensis
     and write the SHA-256 checksum manifest (SHA256SUMS.txt) next to it.
  Exit codes: 0 = success, 1 = any step failed.
#>
param(
    # Installer version; defaults to the latest v* git tag, else 1.0.0.
    [string]$Version = "",
    # Skip installer packaging (build + test + publish only).
    [switch]$SkipInstaller
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if (-not $Version) {
        $tag = git describe --tags --abbrev=0 --match "v*" 2>$null
        if ($LASTEXITCODE -eq 0 -and $tag) { $Version = $tag.TrimStart("v") } else { $Version = "1.0.0" }
    }
    Write-Host "==> [1/4] Build (Release, x64)" -ForegroundColor Cyan
    dotnet build GameOptimizer.slnx -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "build failed" }

    Write-Host "==> [2/4] Test" -ForegroundColor Cyan
    dotnet test tests/GameOptimizer.Core.Tests/GameOptimizer.Core.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "core tests failed" }
    dotnet test tests/GameOptimizer.App.Tests/GameOptimizer.App.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "app tests failed" }
    dotnet test tests/GameOptimizer.Windows.Tests/GameOptimizer.Windows.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "windows tests failed" }
    dotnet test tests/GameOptimizer.Worker.Tests/GameOptimizer.Worker.Tests.csproj -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "worker tests failed" }

    Write-Host "==> [3/4] Publish (self-contained win-x64)" -ForegroundColor Cyan
    dotnet publish src/GameOptimizer.App/GameOptimizer.App.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -o artifacts/publish/app --nologo
    if ($LASTEXITCODE -ne 0) { throw "app publish failed" }
    dotnet publish src/GameOptimizer.Worker/GameOptimizer.Worker.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64 -o artifacts/publish/worker --nologo
    if ($LASTEXITCODE -ne 0) { throw "worker publish failed" }
    $appSize = [math]::Round((Get-ChildItem artifacts/publish/app -Recurse | Measure-Object Length -Sum).Sum / 1MB)
    $workerSize = [math]::Round((Get-ChildItem artifacts/publish/worker -Recurse | Measure-Object Length -Sum).Sum / 1MB)
    Write-Host ("    publish sizes: app={0} MB, worker={1} MB" -f $appSize, $workerSize) -ForegroundColor Green

    if (-not $SkipInstaller) {
        Write-Host "==> [4/4] NSIS installer ($Version)" -ForegroundColor Cyan
        $makensis = "makensis.exe"
        if (-not (Get-Command $makensis -ErrorAction SilentlyContinue)) {
            if (Test-Path "D:\NSIS\makensis.exe") { $makensis = "D:\NSIS\makensis.exe" }
        }
        & $makensis "/DVERSION=$Version" "/DROOT=$repoRoot" "src\Installer\GameOptimizer.nsi"
        if ($LASTEXITCODE -ne 0) { throw "makensis failed" }
        $setup = "GameOptimizer-$Version-Setup.exe"
        if (-not (Test-Path $setup)) { throw "installer not produced: $setup" }
        $distDir = Join-Path $repoRoot "dist"
        if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir | Out-Null }
        $distSetup = Join-Path $distDir $setup
        Move-Item -Path $setup -Destination $distSetup -Force
        $setupSize = [math]::Round((Get-Item $distSetup).Length / 1MB)
        Write-Host "    $distSetup ($setupSize MB)" -ForegroundColor Green
        & (Join-Path $PSScriptRoot "build-release-checksums.ps1") -Path $distSetup
    }
    Write-Host "ALL STEPS PASSED" -ForegroundColor Green
    exit 0
}
catch {
    Write-Host "FAILED: $_" -ForegroundColor Red
    exit 1
}
finally {
    Pop-Location
}
