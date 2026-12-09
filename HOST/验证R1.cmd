@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0verify-release.ps1"
if errorlevel 1 (
    echo.
    echo R1 Release verification FAILED. See console output and the log in %%LOCALAPPDATA%%\AutoTest\logs\release-validation.
) else (
    echo.
    echo R1 software checks passed. You may now start the generated Desktop or Production EXE for on-site checks.
)
echo.
pause
endlocal
