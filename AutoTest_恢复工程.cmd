@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
if "%~1"=="" (
  echo 将损坏的 .autotest 工程文件拖到本文件上运行。
  echo 原工程不会被覆盖，恢复结果会保存在原目录旁边。
  pause
  exit /b 2
)
dotnet run --project "HOST\tools\AutoTest.ProjectRecovery\AutoTest.ProjectRecovery.csproj" -c Release -- "%~1"
echo.
if errorlevel 1 (
  echo 恢复未完成，原工程文件完全未修改；请检查缺失的真实 TEST/DBC 资源。
) else (
  echo 请在工程开发端打开输出的恢复工程，核对 TEST、DBC 和 FLASH。
)
pause
endlocal
