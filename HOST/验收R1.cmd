@echo off
setlocal EnableExtensions
cd /d "%~dp0"
echo.
echo AutoTest R1 - Windows Release verification
echo.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0verify-release.ps1"
if errorlevel 1 goto :buildfailed
:choose
echo.
echo ======================================================
echo   1  Launch engineering desktop (close it to return)
echo   2  Launch production station (close it to return)
echo   0  Exit
echo ======================================================
choice /C 120 /N /M "Select: "
if errorlevel 3 goto :end
if errorlevel 2 goto :production
if errorlevel 1 goto :engineering
:engineering
start "" /wait "%~dp0src\AutoTest.Desktop\bin\Release\net10.0-windows\AutoTest.Desktop.exe"
goto :choose
:production
start "" /wait "%~dp0src\AutoTest.Production\bin\Release\net10.0-windows\AutoTest.Production.exe"
goto :choose
:buildfailed
echo.
echo Release build or automated tests FAILED. Do not use this candidate for production.
echo The verification log is under the configured AutoTest logs\release-validation folder.
pause
:end
endlocal
