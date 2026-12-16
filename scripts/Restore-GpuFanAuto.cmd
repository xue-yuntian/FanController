@echo off
cd /d "%~dp0"
schtasks /Run /TN "GpuFanControllerRestore" >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process schtasks.exe -ArgumentList '/Run /TN GpuFanControllerRestore' -Verb RunAs -Wait"
)
echo Restore request sent. The restore task will return both fans to automatic mode.
timeout /t 3 >nul
