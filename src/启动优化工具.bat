@echo off
REM
 REM @Author: vdavidyang vdavidyang@gmail.com
 REM @GitHub: https://github.com/vdavidyang
REM

setlocal EnableDelayedExpansion

title 游戏 / 反作弊 进程优化工具

REM 设置控制台输出编码为 GBK
chcp 936 >nul

REM 检查管理员权限，如果当前用户不是管理员，则请求管理员权限
>nul 2>&1 "%SYSTEMROOT%\system32\cacls.exe" "%SYSTEMROOT%\system32\config\system"
if %errorlevel% neq 0 (
    echo 正在请求管理员权限...
    goto UACPrompt
) else ( goto gotAdmin )

:UACPrompt
echo Set UAC = CreateObject^("Shell.Application"^) > "%temp%\getadmin.vbs"
echo UAC.ShellExecute "%~s0", "", "", "runas", 1 >> "%temp%\getadmin.vbs"
"%temp%\getadmin.vbs"
exit /b

:gotAdmin
if exist "%temp%\getadmin.vbs" ( del "%temp%\getadmin.vbs" )
pushd "%CD%"
cd /d "%~dp0"

REM 检查是否以管理员身份运行
net session >nul 2>&1
if %errorLevel% neq 0 (
    echo.
    echo    ╔══════════════════════════════════════════════╗
    echo    ║                                              ║
    echo    ║        请右键"以管理员身份运行"此脚本！       ║
    echo    ║                                              ║
    echo    ╚══════════════════════════════════════════════╝
    echo.
    pause
    exit /b
)

REM 以管理员权限运行统一菜单脚本
PowerShell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\SetAntiCheatOptimizer.ps1"

echo.
pause
exit /b
