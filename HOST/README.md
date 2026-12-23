# AutoTest HOST · Windows 上位机

`experiment/astra` 研发从[分支规则](../AGENTS.md)和[当前任务](../docs/project-management/current/README.md)进入。新架构沿用 Windows、.NET 10 和 WPF/Prism 双宿主，逐区接入本地 React + TypeScript 与 WebView2。下文区分新架构目标与原有 .NET 检查。

| 项目 | 用途 | Release EXE |
| --- | --- | --- |
| `src/AutoTest.Desktop` | 工程开发、TEST/DBC/UDS/波形/设备调试 | `AutoTest.Desktop.exe` |
| `src/AutoTest.Production` | 扫码、夹具、IGN、前置 FLASH、完整 TEST、报告 | `AutoTest.Production.exe` |

[产品定义](../docs/r1/product-design/AUTOTEST_SYSTEM.md) · [模块边界](../docs/r1/product-design/ARCHITECTURE.md) · [工程与 TEST](../docs/r1/product-design/ENGINEERING_TEST.md) · [工位与记录](../docs/r1/product-design/STATION_RECORDS.md) · [主控与工具](../docs/r1/product-design/DEVICE_TOOLS.md)

## 独立 UI 体验（当前研发目标）

按 [D6 独立研发](../docs/r1/product-design/WEB_UI.md#d6) 与 [V1～V5](../docs/project-management/current/UI_ITERATION.md) 重建 UI-0→UI-1。目标新增 HOST/tools/Start-UiReview.cmd 及同职责 PowerShell 启动脚本，浏览器直开，不依赖 C# 或真实设备；同一产品组件、隔离的测试数据、任务与存储、明确 UI_REVIEW 标识。前端迭代优先 Verify-WebUi.ps1 -Scope Review；待 Luna 实现并回写实际启动方式，不能因文档宣称已可启动。以下真实 Windows/离线联调说明留作后续 Integration，纯 UI 改动不需要每次全量 .NET。

## Web 前端与离线宿主

- 真实联调按[模块与构建决策](../docs/r1/product-design/WEB_UI.md#d2)和[无桌面统一入口](../docs/project-management/current/UI_ITERATION.md#v1)落地 `web/`、`tests/AutoTest.UiDriver/` 和 `tools/Verify-WebUi.ps1`。这是研发任务，不能仅凭文档假设脚本已存在。
- React 正式分发产物与无头检查使用同一构建。Node 只用于研发构建，正式工位只使用本地资源与受支持的 WebView2 Runtime。不启动开发服务。禁止通过生产调试端口、桌面脚本或真实外设验证 UI。
- 下列 .NET 命令保留为构建回归的一部分。引入新前端后还须运行 Full，核对资源清单、入口与两套程序的输出。历史原生版本的通过数量不得填给新候选。

## Windows 软件验证

先核对 Git 提交、差异、SDK、当前目录、输出目录和测试的外部依赖。使用隔离目录与获准副本。研发过程先检查受影响项目。固定候选在本目录执行以下命令，任一失败先保留原始错误、修复并重跑相应检查。

```powershell
dotnet --version
dotnet restore AutoTest.sln
dotnet build AutoTest.sln -c Release --no-restore
dotnet test AutoTest.sln -c Release --no-build
```

- 历史软件回执使用 SDK 10.0.400。本次以实际版本和项目要求为准。记录构建警告、失败、跳过和未运行范围。必要时分别构建两个项目并核对依赖，不能只给出工程端子集结果。
- 涉及共享设备、依赖或工具变更时复核 solution 外的 `tools/AutoTest.LabLinkGui`、`tools/AutoTest.HardwareDebug` 等实际使用者。分别还原和 Release 构建，不能把 solution 的还原结果当作独立项目已还原。
- 允许在隔离测试进程验证真实视图资源、绑定和命令。先确保没有硬件连接、可见窗口、剪贴板、用户设置等外部副作用。研发端不直接启动双 EXE、硬件调试工具或会接管桌面的旧脚本。
- 交付人工操作单时从实际输出核实 `src/<项目名>/bin/Release/net10.0-windows/` 下的两个 EXE、产品版本及显式离线入口。核对安装副本、旧盘和测试目录的差异。窗口与实物结果按[验收规则](../docs/project-management/current/README.md#收敛验收和回退)单列。

## 工程与设备

`.autotest` 和配套 TEST、DBC、标准波形与烧录资源属于用户工程。本机设备绑定和登记保存在用户环境。运行证据按本次固定的记录根保存。不得在同步源码、还原、构建或测试时覆盖这些数据。主控与按键板固件在仓库根目录 `Main_Control/` 和 `Key_Sim/`，本试验不改固件、接线或运行中的工位配置。
