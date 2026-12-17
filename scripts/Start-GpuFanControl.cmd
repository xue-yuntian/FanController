@echo off
cd /d "%~dp0"
if not exist "data" mkdir "data"
if exist "data\paused.flag" del "data\paused.flag"
schtasks /Run /TN "GpuFanController" >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process schtasks.exe -ArgumentList '/Run /TN GpuFanController' -Verb RunAs -Wait"
)
echo Fan controller start requested.
timeout /t 3 >nul
