@echo off
setlocal
pushd "%~dp0"
call npm run build --workspace @autotest/engineering
if errorlevel 1 goto failed
dotnet run --project hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj -c Release
set "result=%errorlevel%"
popd
exit /b %result%
:failed
set "result=%errorlevel%"
popd
echo Engineering build failed with exit code %result%.
pause
exit /b %result%
