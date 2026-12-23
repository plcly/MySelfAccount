@echo off
setlocal
chcp 65001 >nul
set "ROOT=%~dp0"
set "PC_DIR=%ROOT%publish\WPFSelfAccount"
set "PC_EXE=%PC_DIR%\WPFSelfAccount.exe"

if not exist "%PC_EXE%" (
    echo 未找到 %PC_EXE%
    echo 请先运行 publish-pc.bat 完成发布。
    pause
    exit /b 1
)

echo 启动 PC 端 ...
start "" /d "%PC_DIR%" "%PC_EXE%"
exit /b 0
