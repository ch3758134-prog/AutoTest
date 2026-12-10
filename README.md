# AutoTest · R1

> **当前项目管理与成熟度（2026-12-09）：** [唯一管理入口](docs/project-management/current/README.md) · [源码成熟度 M2/5、准出 NO-GO](docs/project-management/current/17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) · [全量收敛工作包](docs/project-management/current/18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md)。审查的源码为 R1@d51e15a；GitHub 源码提交不代表 Windows/ECU 验收；默认 main 仍是旧的受控交付基线。


Windows ECU 检测与工程调试软件，仓库同时保存主控板和按键板的真实固件源码。

## 当前研发和交付

- `R1`：当前唯一活跃的软件收敛与验收分支；`main` 是受控整机基线，未经确认不修改。
- `HOST/`：.NET 10 / WPF / Prism，上位机包含两个正式入口：`AutoTest.Desktop.exe`（工程开发）与 `AutoTest.Production.exe`（生产检测）。
- `Main_Control/`：MK20 主控板 Keil 固件；`Key_Sim/`：按键板固件。固件改动与上位机收敛分离。
- `HOST/tests/`：真实业务规则、工程文件与执行边界的回归测试；不以 mock 结果冒充实体 ECU 实测。
- 通用项目管理系统独立维护在 [Project-AI-Sys](https://github.com/ch3758134-prog/Project-AI-Sys)。旧 `tools/project-control-v2` 已退出 R1；其原始代码仍可从 AutoTest 历史提交 [`600a6532`](https://github.com/ch3758134-prog/AutoTest/tree/600a65322904a2fb0608049da8ccf0433807e43a/tools/project-control-v2) 追溯，不作为当前产品的构建依赖。

## Windows 本地构建

在仓库根目录，使用 .NET SDK 10.0.400：

```powershell
dotnet build HOST/src/AutoTest.Desktop/AutoTest.Desktop.csproj -c Release
dotnet build HOST/src/AutoTest.Production/AutoTest.Production.csproj -c Release
```

直接从各自的 `bin/Release/net10.0-windows/` 目录运行对应 EXE。不需要 Publish、CI 或额外的启动脚本。两个应用共享真实工位设备，不能同时占有主控。

## 工程数据

- `.autotest` 位于用户创建/打开的 ECU 工程根目录；TEST、DBC、FLASH、标准波形等是该工程资源，不保存在源码 `src/` 下。
- 本机工位的工程登记、设备和扫码绑定位于 `%LOCALAPPDATA%/AutoTest`；重新克隆源码不会清除这些个人数据，也不会修复已失效的外部工程路径。
- 不要将本地唯一的 ECU 工程、HEX、标准波形、检测记录和报告随源码目录一同删除。

当前源码实施约束：见 [AGENTS.md](AGENTS.md)。主控固件与按键板源码分别见 [Main_Control](Main_Control) 和 [Key_Sim](Key_Sim)。历史方案和变更可在 Git 提交历史查阅，不作为当前程序操作说明。
