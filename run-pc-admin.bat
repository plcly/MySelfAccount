@echo off
setlocal

:: 检查是否已经是管理员
net session >nul 2>&1
if %errorlevel% equ 0 goto :admin

:: 不是管理员：用 PowerShell 以管理员身份重新启动自己（触发 UAC）
set "SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath $env:SELF -Verb RunAs"
exit /b

:admin
set "EXE=F:\repos\MySelfAccount\publish\WPFSelfAccount\WPFSelfAccount.exe"

if not exist "%EXE%" (
    echo [错误] 找不到程序：%EXE%
    pause
    exit /b 1
)

start "" "%EXE%"
exit /b
