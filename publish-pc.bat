@echo off
setlocal
chcp 65001 >nul
set "ROOT=%~dp0"
set "OUT=%ROOT%publish"
set "PC_DIR=%OUT%\WPFSelfAccount"
set "PRESERVE=%TEMP%\selfaccount-pc-preserve-%RANDOM%-%RANDOM%"

echo ============================================
echo   发布 PC 端 (WPFSelfAccount) 到 publish\
echo ============================================
echo.

if not exist "%OUT%" mkdir "%OUT%"

if exist "%PC_DIR%" (
    mkdir "%PRESERVE%" >nul 2>&1
    for %%F in ("%PC_DIR%\ac.db*" "%PC_DIR%\settings.json" "%PC_DIR%\sync.json") do (
        if exist "%%~fF" copy /y "%%~fF" "%PRESERVE%\" >nul
    )
    rmdir /s /q "%PC_DIR%"
)

dotnet publish "%ROOT%WPFSelfAccount\WPFSelfAccount.csproj" -c Release -o "%PC_DIR%" --nologo
if errorlevel 1 (
    echo   [失败] WPFSelfAccount 发布失败
    if exist "%PRESERVE%\" (
        if not exist "%PC_DIR%" mkdir "%PC_DIR%"
        for %%F in ("%PRESERVE%\*") do copy /y "%%~fF" "%PC_DIR%\" >nul
        rmdir /s /q "%PRESERVE%"
    )
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

if exist "%PRESERVE%\" (
    for %%F in ("%PRESERVE%\*") do copy /y "%%~fF" "%PC_DIR%\" >nul
    rmdir /s /q "%PRESERVE%"
)

echo   [完成] publish\WPFSelfAccount
if /i not "%~1"=="--no-pause" pause
exit /b 0
