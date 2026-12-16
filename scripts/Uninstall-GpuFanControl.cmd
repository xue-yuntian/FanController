@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Uninstall-GpuFanControl.ps1"
echo.
echo If a UAC prompt was shown, the uninstaller is running in a new window.
echo Check data\uninstall-log.txt for the result.
timeout /t 3 >nul
