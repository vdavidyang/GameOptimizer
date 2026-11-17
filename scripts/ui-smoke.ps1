# ui-smoke.ps1
# UI-02: interactive UI automation smoke for the WinUI shell (FlaUI / UI Automation).
#
# Why a separate script: the suite needs an interactive Windows session and an
# elevated process (the App manifest is requireAdministrator, and UIPI blocks
# UI Automation from a medium-integrity process). It is deliberately NOT part of
# GameOptimizer.slnx, the default deterministic test counts, or no-interactive CI.
#
# Coverage: seven-page navigation, default 1040x720 client, narrow 800x600 client,
# 200% text scaling, dark theme, high contrast, dialog interaction paths (edit /
# preset / export / import / snapshot two-phase gating, all read-only), accessible
# names, keyboard focus, busy disabling, the error InfoBar, explanation-text
# no-clip probes, and screenshots + structured node evidence.
#
# Safety: the suite only performs read-only interactions (navigation, refresh,
# diagnostics report, invalid-path preview, dialog cancel, snapshot dry-run
# preview). It never writes IFEO / WMI / power plans and never deletes Cross
# files. Text scaling, theme and high contrast are restored in a finally block
# (the harness restores them too).
#
# Usage:
#   pwsh scripts/ui-smoke.ps1
#   pwsh scripts/ui-smoke.ps1 -SkipTextScale -SkipHighContrast -SkipDarkTheme
#   pwsh scripts/ui-smoke.ps1 -ExpectDpiPercent 150   # on a non-100% scale session
#   pwsh scripts/ui-smoke.ps1 -NoElevate      # when the shell is already elevated
#
# Exit codes: 0 = all scenarios passed; 1 = failed checks / harness error;
#             2 = environment or usage problem (no elevation, app already running).

[CmdletBinding()]
param(
    # App executable; defaults to the Release build output.
    [string]$AppPath = "",
    # Evidence root; a timestamped child directory is created below it.
    [string]$OutputRoot = "",
    [switch]$SkipTextScale,
    [switch]$SkipHighContrast,
    [switch]$SkipDarkTheme,
    # Assert the session renders at this DPI percent (for non-100% scale sessions;
    # the suite never changes the system display scale itself).
    [int]$ExpectDpiPercent = 0,
    # Do not request elevation (the current shell must already be elevated).
    [switch]$NoElevate
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

function Test-IsElevated {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not $NoElevate -and -not (Test-IsElevated)) {
    $pwsh = (Get-Command pwsh -ErrorAction SilentlyContinue).Source
    if (-not $pwsh) { $pwsh = (Get-Command powershell.exe -ErrorAction SilentlyContinue).Source }
    if (-not $pwsh) { throw "找不到 PowerShell 可执行文件，无法请求提升。" }

    $arguments = @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", "`"$PSCommandPath`"")
    if ($AppPath) { $arguments += @("-AppPath", "`"$AppPath`"") }
    if ($OutputRoot) { $arguments += @("-OutputRoot", "`"$OutputRoot`"") }
    if ($SkipTextScale) { $arguments += "-SkipTextScale" }
    if ($SkipHighContrast) { $arguments += "-SkipHighContrast" }
    if ($SkipDarkTheme) { $arguments += "-SkipDarkTheme" }
    if ($ExpectDpiPercent -gt 0) { $arguments += @("-ExpectDpiPercent", "$ExpectDpiPercent") }
    $arguments += "-NoElevate"

    Write-Host "==> 请求提升权限（UAC）后运行 UI 冒烟..." -ForegroundColor Cyan
    try {
        $process = Start-Process -FilePath $pwsh -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    }
    catch {
        Write-Error "提权失败或被取消：$($_.Exception.Message)"
        exit 1
    }

    exit $process.ExitCode
}

Push-Location $repoRoot
try {
    if (-not $AppPath) {
        # 2026-11-18（FEAT-19 验证）：默认路径必须与下方"仅项目构建"的实际产物一致 ——
        # 项目级 dotnet build（无 -p:Platform=x64）输出 bin\Release\...\win-x64，而 bin\x64\Release
        # 只在恰好跑过 x64 平台解构建时才存在；否则这里要么永远抛"找不到应用"（全新检出），
        # 要么长期运行陈旧二进制（2026-11-18 冒烟两轮假失败即由此而来）。
        $AppPath = Join-Path $repoRoot "src\GameOptimizer.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\GameOptimizer.App.exe"
    }
    if (-not (Test-Path -LiteralPath $AppPath)) {
        Write-Host "==> 应用未构建，先构建 Release..." -ForegroundColor Cyan
        dotnet build "src/GameOptimizer.App/GameOptimizer.App.csproj" -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "App build failed" }
    }
    if (-not (Test-Path -LiteralPath $AppPath)) {
        throw "找不到应用：$AppPath"
    }

    $running = Get-Process -Name "GameOptimizer.App" -ErrorAction SilentlyContinue
    if ($running) {
        throw "检测到已运行的 GameOptimizer.App；套件不会强杀用户进程，请先手动关闭后重试。"
    }

    if (-not $OutputRoot) { $OutputRoot = Join-Path $repoRoot "artifacts\ui-smoke" }
    $evidenceDir = Join-Path $OutputRoot (Get-Date -Format "yyyyMMdd-HHmmss")

    Write-Host "==> 构建 UI 冒烟工程" -ForegroundColor Cyan
    dotnet build "tests/GameOptimizer.UiSmoke/GameOptimizer.UiSmoke.csproj" -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "UI smoke build failed" }

    $smokeExe = Join-Path $repoRoot "tests\GameOptimizer.UiSmoke\bin\x64\Release\net10.0-windows10.0.19041.0\GameOptimizer.UiSmoke.exe"
    if (-not (Test-Path -LiteralPath $smokeExe)) { throw "找不到 UI 冒烟可执行文件：$smokeExe" }

    # Fallback restore for text scaling; the harness also restores in finally.
    $accessibilityKey = "HKCU:\Software\Microsoft\Accessibility"
    $originalTextScale = $null
    $hadTextScale = $false
    try {
        $originalTextScale = (Get-ItemProperty -Path $accessibilityKey -Name "TextScaleFactor" -ErrorAction Stop).TextScaleFactor
        $hadTextScale = $true
    }
    catch {
        $hadTextScale = $false
    }

    $argumentList = @("--app", $AppPath, "--output", $evidenceDir)
    if ($SkipTextScale) { $argumentList += "--skip-text-scale" }
    if ($SkipHighContrast) { $argumentList += "--skip-high-contrast" }
    if ($SkipDarkTheme) { $argumentList += "--skip-dark-theme" }
    if ($ExpectDpiPercent -gt 0) { $argumentList += @("--expect-dpi-percent", "$ExpectDpiPercent") }

    try {
        Write-Host "==> 运行交互式 UI 冒烟（证据：$evidenceDir）" -ForegroundColor Cyan
        & $smokeExe @argumentList
        $exitCode = $LASTEXITCODE
    }
    finally {
        if ($hadTextScale) {
            New-ItemProperty -Path $accessibilityKey -Name "TextScaleFactor" -Value $originalTextScale -PropertyType DWord -Force | Out-Null
        }
        else {
            Remove-ItemProperty -Path $accessibilityKey -Name "TextScaleFactor" -ErrorAction SilentlyContinue
        }
    }

    Write-Host ""
    Write-Host "证据目录：$evidenceDir" -ForegroundColor Cyan
    exit $exitCode
}
catch {
    Write-Error $_.Exception.Message
    exit 1
}
finally {
    Pop-Location
}
