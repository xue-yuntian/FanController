@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-controller-task.ps1"
echo.
echo If a UAC prompt was shown, the installer is running in a new window.
echo Check data\install-log.txt for the result.
timeout /t 3 >nul
