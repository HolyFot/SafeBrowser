@echo off
REM ============================================================
REM SafeBrowser - build / publish script
REM Produces a single-file framework-dependent Windows x64 .exe
REM Output: publish\SafeBrowser.exe
REM ============================================================
setlocal
pushd "%~dp0"

where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ERROR] .NET SDK not found. Install .NET 9 SDK from https://dotnet.microsoft.com/download
    popd
    exit /b 1
)

REM Stop any running instance so the exe isn't locked
taskkill /IM SafeBrowser.exe /F >nul 2>nul

REM Regenerate the app icon if missing
if not exist "app.ico" (
    echo [icon] Generating app.ico
    powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0make-icon.ps1"
    if errorlevel 1 (
        echo [ERROR] Icon generation failed
        popd
        exit /b 1
    )
)

echo [build] Publishing SafeBrowser...
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish -nologo
if errorlevel 1 (
    echo [ERROR] Build failed
    popd
    exit /b 1
)

echo.
echo [done] Output: %CD%\publish\SafeBrowser.exe
popd
endlocal
