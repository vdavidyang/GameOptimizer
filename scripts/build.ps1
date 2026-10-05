<#
.SYNOPSIS
  Build and publish the GameOptimizer GUI as a self-contained executable.
.DESCRIPTION
  - dotnet publish -> win-x64 self-contained (multi-file) publish
  - Output: src\GuiHost\bin\Release\net8.0-windows\win-x64\publish\
  - Restores dependencies first.
  注意：不使用 PublishSingleFile，单文件打包会导致 WPF 的 HwndSubclass
        在窗口子类化时抛出 DllNotFoundException。
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$guiDir = Join-Path $root "src\GuiHost"

# GUI requires admin rights (registry IFEO / WMI / power plan). Warn but do not force,
# so a build-only scenario still works.
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    Write-Host "WARNING: not running as administrator. Build will succeed, but the published exe must be launched 'Run as administrator'." -ForegroundColor Yellow
}

Write-Host "==> Restoring dependencies..." -ForegroundColor Cyan
dotnet restore "$guiDir\GameOptimizer.GuiHost.csproj"

Write-Host "==> Publishing ($Configuration, $Runtime, self-contained)..." -ForegroundColor Cyan
dotnet publish "$guiDir\GameOptimizer.GuiHost.csproj" `
    -c $Configuration -r $Runtime --self-contained true

if ($LASTEXITCODE -ne 0) {
    Write-Host "Publish failed (exit=$LASTEXITCODE)" -ForegroundColor Red
    exit $LASTEXITCODE
}

$publishDir = Join-Path $guiDir "bin\$Configuration\net8.0-windows\$Runtime\publish"
Write-Host "==> Publish succeeded: $publishDir" -ForegroundColor Green
Write-Host "    Main exe: $(Join-Path $publishDir 'GameOptimizer.GuiHost.exe')" -ForegroundColor Green

# 打包为 NSIS 安装包（免签名 exe，需本地安装 makensis.exe 并在 PATH 中）。
# 版本号优先取 git tag（形如 v1.2.3），否则回退到模块版本或默认 1.0.0。
$version = "1.0.0"
try {
    $tag = (git describe --tags --abbrev=0 2>$null)
    if ($tag -match '^v?(\d+\.\d+\.\d+)') { $version = $Matches[1] }
} catch { }
Write-Host "==> 打包 NSIS 安装包 (版本 $version)..." -ForegroundColor Cyan
$makensis = Get-Command makensis.exe -ErrorAction SilentlyContinue
if (-not $makensis) {
    Write-Host "NSIS 打包跳过：未找到 makensis.exe（请安装 NSIS 并加入 PATH）。" -ForegroundColor Yellow
} else {
    $repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
    & makensis.exe /DVERSION=$version "/DROOT=$repoRoot" "$PSScriptRoot\GameOptimizer.nsi"
    if ($LASTEXITCODE -ne 0) {
        Write-Host "NSIS 打包失败（返回码 $LASTEXITCODE）。" -ForegroundColor Red
        exit $LASTEXITCODE
    }
    Write-Host "==> 安装包已生成：$repoRoot\GameOptimizer-$version-Setup.exe" -ForegroundColor Green
}
