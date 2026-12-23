@echo off
setlocal
chcp 65001 >nul
set "ROOT=%~dp0"
set "OUT=%ROOT%publish"

echo ============================================
echo   发布同步 API (SelfAccountAPI) 到 publish\
echo ============================================
echo.

if not exist "%OUT%" mkdir "%OUT%"

if exist "%OUT%\SelfAccountAPI" rmdir /s /q "%OUT%\SelfAccountAPI"
dotnet publish "%ROOT%SelfAccountAPI\SelfAccountAPI.csproj" -c Release -o "%OUT%\SelfAccountAPI" --nologo
if errorlevel 1 (
    echo   [失败] SelfAccountAPI 发布失败
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

echo   [完成] publish\SelfAccountAPI
if /i not "%~1"=="--no-pause" pause
exit /b 0
