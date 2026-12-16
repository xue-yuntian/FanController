@echo off
cd /d "%~dp0"
if not exist "data" mkdir "data"
echo stop > "data\stop.flag"
echo Stop requested. The controller will return both fans to EC automatic control within about a second.
echo If the controller is not running, you can ignore this message.
timeout /t 3 >nul
