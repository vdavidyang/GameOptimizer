@echo off
chcp 65001 >nul 2>&1
REM Run verification tests. Double-click to run. Best run as Administrator
REM so the PowerShell query switches return real results instead of #requires prompts.
setlocal
pushd "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-tests.ps1"
popd
pause
