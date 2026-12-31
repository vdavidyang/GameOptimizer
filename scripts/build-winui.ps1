<#
.SYNOPSIS
  Build, test and package the .NET 10 / WinUI 3 refactor solution (P2+).
.DESCRIPTION
  1. Resolve the release version once (REL-01 single entry, scripts/resolve-release-version.ps1).
  2. dotnet build (Release); -p:Version carries the resolved version into every assembly.
     Zero warnings are enforced by CI (-warnaserror in quality.yml / build-release.yml);
     local builds intentionally omit -warnaserror so warnings report without failing iteration.
  3. dotnet test (Core / Architecture / App / Windows / Worker; only real-system Windows cases require GAMEOPTIMIZER_ITEST=1),
     followed by the same per-project Category filter loop CI runs (CI-05).
  4. dotnet publish App + Worker (self-contained, win-x64) with -p:Version, so the
     assembly / file versions match the installer version.
  5. Generate and self-check the versioned install manifest, then build the NSIS installer
     (scripts/..\src\Installer\GameOptimizer.nsi) with makensis; the INS-04 uninstall launcher
     (GameOptimizer.UninstallLauncher.nsi → Uninstall.exe) is compiled first because the main
     installer embeds it.
  6. Verify release-version consistency (scripts/verify-release-version.ps1):
     App / Worker / installer version resources and the Worker --version output
     must match the resolved version; Worker status --json must emit one valid
     JSON envelope with a matching structured outcome status.
  Exit codes: 0 = success, 1 = any step failed.
#>
param(
    # Release version (vX.Y.Z or X.Y.Z); validated by the single version entry and
    # rejected there before the build starts. Defaults to the newest v* git tag,
    # else 1.0.0 — plain local development builds. An official release must pass
    # an explicit version (CI passes the tag name / the manual-dispatch input).
    [string]$Version = "",
    # Skip installer packaging (build + test + publish only).
    [switch]$SkipInstaller,
    # Expected NSIS major.minor (CI pins 3.13.0). Defaults to NSIS_VERSION env or '3.13'.
    # Pass e.g. -ExpectedNsisVersion 3.11 explicitly for a deliberate local build with a
    # different NSIS; the script warns loudly that this is not the CI-identical toolchain.
    [string]$ExpectedNsisVersion = ""
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot

# Use the current PowerShell host executable (works on Windows PowerShell 5.1-only machines
# where pwsh.exe is not installed, and on pwsh 7+).
$hostExe = (Get-Process -Id $PID -ErrorAction SilentlyContinue).Path
if ([string]::IsNullOrWhiteSpace($hostExe)) {
    $hostExe = if ($PSVersionTable.PSEdition -eq 'Desktop') { Join-Path $PSHOME 'powershell.exe' } else { Join-Path $PSHOME 'pwsh.exe' }
}

$nsisVersionExpected = $ExpectedNsisVersion
if ([string]::IsNullOrWhiteSpace($nsisVersionExpected)) { $nsisVersionExpected = $env:NSIS_VERSION }
if ([string]::IsNullOrWhiteSpace($nsisVersionExpected)) { $nsisVersionExpected = '3.13' }

Push-Location $repoRoot
try {
    $contract = & (Join-Path $PSScriptRoot 'read-release-contract.ps1') | ConvertFrom-Json
    # Materialize contract properties as scalar strings before passing them to native
    # commands. Windows PowerShell 5.1 can otherwise serialize a dotted property
    # expression in argument mode (for example `-r $contract.runtimeIdentifier`) as
    # an invalid MSBuild property name.
    [string]$platform = $contract.platform
    [string]$runtimeIdentifier = $contract.runtimeIdentifier
    [string]$selfContained = $contract.selfContained
    [string]$workerReadyToRun = $contract.workerReadyToRun
    [string]$appPublishDirectory = $contract.appPublishDirectory
    [string]$workerPublishDirectory = $contract.workerPublishDirectory
    [string]$testResultsDirectory = $contract.testResultsDirectory
    # REL-01：版本单一入口 —— CI（build-release.yml）与本脚本共用同一解析 / 校验；
    # 非法输入（预发布后缀 / 两段 / 非数字）在构建前失败，不产出版本不一致的安装包。
    $resolver = Join-Path $PSScriptRoot "resolve-release-version.ps1"
    if ($Version) { $Version = & $resolver -Candidate $Version } else { $Version = & $resolver }

    # Early NSIS toolchain gate (CI-02 / CI-05): fail before the multi-minute build if makensis
    # is missing or differs from the CI-pinned major.minor.
    $makensis = $null
    if (-not $SkipInstaller) {
        $makensisCommand = Get-Command "makensis.exe" -ErrorAction SilentlyContinue
        if ($makensisCommand) { $makensis = $makensisCommand.Source }
        if (-not $makensis -and (Test-Path "D:\NSIS\makensis.exe")) { $makensis = "D:\NSIS\makensis.exe" }
        if (-not $makensis -and (Test-Path "C:\Program Files (x86)\NSIS\makensis.exe")) { $makensis = "C:\Program Files (x86)\NSIS\makensis.exe" }
        if (-not $makensis) {
            throw "makensis.exe not found on PATH (checked D:\NSIS and C:\Program Files (x86)\NSIS too). Install NSIS 3.13.0 (CI contract) or pass -SkipInstaller."
        }
        $versionOutput = (& $makensis /VERSION 2>&1 | Out-String)
        if ($LASTEXITCODE -ne 0 -or $versionOutput -notmatch '(\d+)\.(\d+)') {
            throw "Could not determine makensis version from '$makensis' (/VERSION output: $versionOutput)"
        }
        $detectedMajorMinor = "$($Matches[1]).$($Matches[2])"
        if ($nsisVersionExpected -notmatch '^(\d+)\.(\d+)') {
            throw "Invalid -ExpectedNsisVersion '$nsisVersionExpected' (expected major.minor, e.g. 3.13)"
        }
        $expectedMajorMinor = "$($Matches[1]).$($Matches[2])"
        if ($detectedMajorMinor -ne $expectedMajorMinor) {
            throw "NSIS version mismatch: $makensis reports $detectedMajorMinor, expected $expectedMajorMinor (CI pins 3.13.0). For a deliberate local non-CI build pass -ExpectedNsisVersion $detectedMajorMinor or set NSIS_VERSION=$detectedMajorMinor."
        }
        if ($expectedMajorMinor -ne '3.13') {
            Write-Host "WARNING: using non-CI NSIS major.minor $expectedMajorMinor (CI pins 3.13.0); installer is NOT built with the CI-identical NSIS toolchain." -ForegroundColor Yellow
        }
        Write-Host "NSIS toolchain check OK: $makensis ($detectedMajorMinor)" -ForegroundColor DarkCyan
    }

    Write-Host "==> [1/5] Build (Release, x64, version $Version)" -ForegroundColor Cyan
    # CI-11：统一构建口径 —— 每次 build / test 都显式 -p:Platform=x64，产物恒在 bin\x64\...
    dotnet build GameOptimizer.slnx -c Release --nologo -p:Platform=$platform -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "build failed" }

    Write-Host "==> [2/5] Test" -ForegroundColor Cyan
    # MAINT-19：测试项目清单单一来源（GameOptimizer.slnx，经 scripts/test-projects.ps1 派生）；
    # 新增测试项目只需加入解决方案，本脚本与各工作流自动纳入。
    $testProjects = @(& (Join-Path $PSScriptRoot 'test-projects.ps1'))
    foreach ($project in $testProjects) {
        $label = ($project.Suite -replace '^GameOptimizer\.', '' -replace '\.Tests$', '').ToLowerInvariant()
        dotnet test $project.Path -c Release --nologo -p:Platform=$platform --logger "trx;LogFileName=$label-tests.trx" --results-directory $testResultsDirectory
        if ($LASTEXITCODE -ne 0) { throw "$($project.Suite) failed" }
    }
    # CI-05 sync: same per-category filter verification as build-release.yml (assemblies already built above).
    foreach ($project in $testProjects) {
        $label = ($project.Suite -replace '^GameOptimizer\.', '' -replace '\.Tests$', '').ToLowerInvariant()
        foreach ($category in $project.Categories) {
            $slug = $category.ToLowerInvariant()
            dotnet test $project.Path -c Release --nologo -p:Platform=$platform --no-build --filter "Category=$category" --logger "trx;LogFileName=$label-$slug-tests.trx" --results-directory $testResultsDirectory
            if ($LASTEXITCODE -ne 0) { throw "$($project.Suite) Category=$category filter run failed" }
        }
    }

    Write-Host "==> [3/5] Publish (self-contained win-x64, version $Version)" -ForegroundColor Cyan
    dotnet publish src/GameOptimizer.App/GameOptimizer.App.csproj -c Release -r $runtimeIdentifier --self-contained $selfContained -p:Platform=$platform -p:Version=$Version -o $appPublishDirectory --nologo
    if ($LASTEXITCODE -ne 0) { throw "app publish failed" }
    # PERF-02：回调每次冷启动一个 Worker 进程，R2R 预编译削减 JIT 成本（延迟对比见发布测量）。
    # App 不启用 —— WinUI 窗口子类化对发布形态敏感（单文件禁令前科），待发布取证后单独评估。
    dotnet publish src/GameOptimizer.Worker/GameOptimizer.Worker.csproj -c Release -r $runtimeIdentifier --self-contained $selfContained -p:Platform=$platform -p:Version=$Version -p:PublishReadyToRun=$workerReadyToRun -o $workerPublishDirectory --nologo
    if ($LASTEXITCODE -ne 0) { throw "worker publish failed" }
    & (Join-Path $PSScriptRoot 'verify-worker-readytorun.ps1')
    $appSize = [math]::Round((Get-ChildItem -LiteralPath $appPublishDirectory -Recurse | Measure-Object Length -Sum).Sum / 1MB)
    $workerSize = [math]::Round((Get-ChildItem -LiteralPath $workerPublishDirectory -Recurse | Measure-Object Length -Sum).Sum / 1MB)
    Write-Host ("    publish sizes: app={0} MB, worker={1} MB" -f $appSize, $workerSize) -ForegroundColor Green

    $verify = Join-Path $PSScriptRoot "verify-release-version.ps1"
    if (-not $SkipInstaller) {
        Write-Host "==> [4/5] NSIS installer ($Version)" -ForegroundColor Cyan
        # INS-04：先编译卸载启动器（可传播退出码的 Uninstall.exe 包装进程），
        # 主安装器在安装段把它复制到 $INSTDIR，卸载逻辑仍写入 UninstallCore.exe。
        $launcherDir = "artifacts/publish/uninstaller"
        if (-not (Test-Path $launcherDir)) { New-Item -ItemType Directory -Path $launcherDir | Out-Null }
        & $makensis "/DVERSION=$Version" "/DROOT=$repoRoot" "src\Installer\GameOptimizer.UninstallLauncher.nsi"
        if ($LASTEXITCODE -ne 0) { throw "uninstall launcher makensis failed" }
        if (-not (Test-Path "$launcherDir\Uninstall.exe")) { throw "uninstall launcher not produced: $launcherDir\Uninstall.exe" }

        # INS-07 / FEAT-44: create the release manifest from the exact publish trees and the
        # launcher that will be embedded by NSIS. The installer merges this source manifest into
        # the protected ProgramData copy and registers the generated UninstallCore.exe at install
        # time; a build manifest is never treated as the installed manifest itself.
        $manifestScript = Join-Path $repoRoot 'scripts\install-manifest.ps1'
        $manifestPath = Join-Path $repoRoot 'artifacts\publish\install-manifest.json'
        & $hostExe -NoProfile -File $manifestScript -Action New `
            -Root $appPublishDirectory `
            -ManifestPath $manifestPath `
            -AppRoot $appPublishDirectory `
            -WorkerRoot $workerPublishDirectory `
            -LauncherPath "$launcherDir\Uninstall.exe" `
            -ScriptPath $manifestScript `
            -Version $Version
        if ($LASTEXITCODE -ne 0) { throw "install manifest generation failed" }
        $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ([int]$manifest.schemaVersion -ne 1 -or @($manifest.files).Count -eq 0) { throw "install manifest self-check failed" }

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

        # REL-01 / REL-05：打包后检查版本资源、Worker --version 与 status --json stdout 契约；
        # 版本资源和 --version 必须匹配，JSON CLI 必须输出单个合法信封；先于校验清单执行，
        # 版本不一致时不产出 SHA256SUMS.txt。
        Write-Host "==> [5/5] Release-version consistency gate ($Version)" -ForegroundColor Cyan
        & $verify -ExpectedVersion $Version `
            -AppExe "artifacts/publish/app/GameOptimizer.App.exe" `
            -WorkerExe "artifacts/publish/worker/GameOptimizer.Worker.exe" `
            -SetupExe $distSetup
        & (Join-Path $PSScriptRoot "build-release-checksums.ps1") -Path $distSetup
    }
    else {
        # 跳过安装器时仍核对 App / Worker、Worker --version 与 status --json（-SetupExe 缺省为空）。
        Write-Host "==> [5/5] Release-version consistency gate ($Version)" -ForegroundColor Cyan
        & $verify -ExpectedVersion $Version `
            -AppExe "artifacts/publish/app/GameOptimizer.App.exe" `
            -WorkerExe "artifacts/publish/worker/GameOptimizer.Worker.exe"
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
