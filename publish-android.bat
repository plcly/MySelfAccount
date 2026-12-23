@echo off
setlocal
chcp 65001 >nul
set "ROOT=%~dp0"
set "OUT=%ROOT%publish"

echo ============================================
echo   编译 Android 端 (ADSelfAccount) 到 publish\
echo ============================================
echo.

if not exist "%OUT%" mkdir "%OUT%"

if exist "%OUT%\ADSelfAccount" rmdir /s /q "%OUT%\ADSelfAccount"
mkdir "%OUT%\ADSelfAccount"
call "%ROOT%ADSelfAccount\gradlew.bat" -p "%ROOT%ADSelfAccount" :app:assembleDebug --console=plain
if errorlevel 1 (
    echo   [失败] ADSelfAccount 编译失败
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

copy /y "%ROOT%ADSelfAccount\app\build\outputs\apk\debug\app-debug.apk" "%OUT%\ADSelfAccount\ADSelfAccount.apk" >nul
if errorlevel 1 (
    echo   [失败] 复制 APK 失败
    if /i not "%~1"=="--no-pause" pause
    exit /b 1
)

echo   [完成] publish\ADSelfAccount\ADSelfAccount.apk
if /i not "%~1"=="--no-pause" pause
exit /b 0
