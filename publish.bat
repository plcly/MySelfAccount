@echo off
setlocal
chcp 65001 >nul
set "ROOT=%~dp0"
set "FAILED=0"

echo ============================================
echo   MySelfAccount 一键发布到 publish\
echo ============================================
echo.

call "%ROOT%publish-pc.bat" --no-pause
if errorlevel 1 set "FAILED=1"
echo.

call "%ROOT%publish-api.bat" --no-pause
if errorlevel 1 set "FAILED=1"
echo.

call "%ROOT%publish-android.bat" --no-pause
if errorlevel 1 set "FAILED=1"
echo.

if "%FAILED%"=="1" (
    echo 发布未全部成功，请检查上方错误信息。
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

echo 全部发布完成，输出目录：%ROOT%publish
echo   - PC 端：运行 open-pc.bat
echo   - 同步 API：运行 open-api.bat
if /i not "%~1"=="--no-pause" pause
exit /b 0
