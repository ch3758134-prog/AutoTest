# AutoTest HOST · Windows 上位机

本目录只维护 Windows 上位机的正式源码、单元测试和必要的设备诊断工具。当前目标是稳定的 R1 Release，而不是独立 UI 原型或历史 G4 入口。

## 正式应用

| 项目 | 用途 | Release EXE |
| --- | --- | --- |
| `src/AutoTest.Desktop` | 工程开发、TEST/DBC/UDS/波形/设备调试 | `AutoTest.Desktop.exe` |
| `src/AutoTest.Production` | 扫码、夹具、IGN、前置 FLASH、完整 TEST、报告 | `AutoTest.Production.exe` |

其他 `src/AutoTest.*` 是两个程序复用的领域、设备和业务库，不是多套 ECU 工程。正式解决方案为 `AutoTest.sln`，只包含两个应用、共享模块和相关测试；独立诊断程序可单独构建，不属于默认正式解决方案。测试编辑器样式位于 `Themes/Controls/TestEditorStyles.xaml`，不再使用独立预览应用。

## 本地验证（Windows .NET 10）

```powershell
dotnet build AutoTest.sln -c Release
dotnet test AutoTest.sln -c Release --no-build
```

也可分别构建正式 EXE：

```powershell
dotnet build src/AutoTest.Desktop/AutoTest.Desktop.csproj -c Release
dotnet build src/AutoTest.Production/AutoTest.Production.csproj -c Release
```

编译成功后直接运行 `src/<项目名>/bin/Release/net10.0-windows/<程序名>.exe`。Windows 界面、USB/CAN、扫码和 ECU 现场测试必须实机验收；不通过构建、源码检查或模拟数据宣称现场通过。

## 数据与设备边界

工程 `.autotest` 与配套 DBC、TEST、FLASH、标准波形属于外部 ECU 工程数据；工位设备/扫码本机设置属于 `%LOCALAPPDATA%/AutoTest`。重克隆只替换 Git 源码，不会重置工位配置。

主控板和 KEY_SIM 的固件分别在仓库根目录 `Main_Control/`、`Key_Sim/`。R1 软件收敛不得擅改硬件协议与已现场确认的状态保持行为。
