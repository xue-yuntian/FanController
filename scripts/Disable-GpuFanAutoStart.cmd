@echo off
cd /d "%~dp0"
schtasks /Change /TN "GpuFanController" /DISABLE >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process schtasks.exe -ArgumentList '/Change /TN GpuFanController /DISABLE' -Verb RunAs -Wait"
)
echo Fan controller auto-start disabled. The current controller instance, if running, is not stopped.
timeout /t 3 >nul
