@echo off
chcp 65001 >nul 2>&1
REM Build & publish the GameOptimizer GUI. Double-click to run.
setlocal
pushd "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1"
popd
pause
