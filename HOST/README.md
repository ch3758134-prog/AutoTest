# AutoTest HOST · Windows 上位机

> **当前工程状态与验收**：先看 [R1 当前管理入口](../docs/project-management/current/README.md) 和 [验收证据台账](../docs/project-management/current/20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md)。当前是 M2/5 的源码候选，生产 NO-GO。要在本地验证，可在 `F:\AutoTest\Host\HOST` 运行 `验收R1.cmd`；未提供本 SHA 的 Windows 和 ECU 完整 PASS 证据。工程/资源/真机历史数据不得跟随源码更新被覆盖。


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

## R1 产品与源码唯一组织原则

**产品形态：** 同一套 ECU 工程与真实测试执行后端，工程开发 EXE 负责资源编辑、调试与完整工位试运行；生产 EXE 负责扫码、启动、显示步骤和报告。单工位、单 DUT、离线 Windows；专业 CAN/DBC/UDS/FLASH/波形工具独立使用，不建立第二套生产配方。

**完整工位业务：** 扫码识别 → 匹配唯一 ECU 工程 → 确认准备完成 → 实体或软件 START → 夹具/IGN → 前置 FLASH → 有序 TEST → 收尾 → 真实记录。工程试运行与生产检测采用同一执行语义，正式生产才产生生产检测结论。

### 业务事实归属

| 事实 | 唯一权属 | 不允许做的事 |
| --- | --- | --- |
| ECU 型号、DBC、TEST、FLASH、波形、公共流程 | Projects | 操作员端另建测试序列或在 TEST 内改写工程文件 |
| 工位设置和硬件 USB/CAN/KEY/IGN/夹具状态 | Devices / 工位连接 | 在不同 ViewModel 各维护一份实体设备控制规则 |
| 扫码、工位完整流程与运行准备 | Application | WPF 页面决定真实流程、重算 PASS |
| TEST 程序和条件判定 | Testing | 根据此前动作类型隐式改变判定条件 |
| FLASH/UDS 和波形专用能力 | Specialists / FlashLab | 自行接管完整生产流程 |
| 原始事实与报告 | Records | 根据界面中文标签再次推断结果 |
| 工程/生产页面 | Desktop / Production | 依赖界面调度速度才能接收真实 CAN |

*这些是目标权属，不是宣称当前源码已经全部迁移到位。*

### 工程数据、工位数据与运行数据

- **工程**：一个 ECU 型号，组合唯一当前 DBC、唯一 TEST 顺序、所需用例、FLASH 工艺、标准波形和公共流程。独立专业工具允许直接编辑适合的资源；工程内引用统一保存。
- **工位**：扫码方式、USB 主控和线束、CAN 码率、夹具/IGN 与实体按键，保存在本地设置，不复制到每台 ECU 的记录。
- **运行**：每次真实 DUT 有唯一运行号，记录实际采用的工程、原始 CAN、操作事件、判定事实、收尾和报告。日志不能覆盖工程，UI 不能改变历史结论。
- **运行快照**：只服务于同一次运行的资源与硬件会话一致性检查。不向操作员暴露散列、历史修订、恢复路径或技术调试文本。
- **状态保持**：用例切换不能隐式停止 MCU 周期 CAN、KEY_SIM、IGN 或清空共享变量；只有工程明示的操作、真实设备失效和安全收尾可以更改它们。

### 开发与变更纪律

1. 先按上述完整业务过程确定唯一所有者，再修改实现；不要因为一个界面报错就单独新建一套后端。
2. 一个业务模块整改后，应当删除旧的重复实现和多余状态；不以兼容层、历史副本、额外设置开关代替完成。
3. 不破坏已现场稳定的扫码、USB 固件协议、KEY_SIM 状态保持、CAN 监视、DBC/FLASH/UDS/波形真实能力。
4. 源码完成、Windows Release 构建、实体 ECU 验证是三种不同的结果，不互相冒充；现场问题未定位不得静默改变测试期望值。
5. `docs/` 中历史阶段性方案是调查资料，不与本 README 争夺当前 R1 产品/代码决策权。产品流程或架构变更应更新这里和相应源码测试，不建立新的并行规范。

### 结构性收敛边界及当前差距

- 已有两个独立启动的 EXE，使用同一真实 TEST 服务。
- 当前 `AutoTest.Production` 仍直接引用 `AutoTest.Desktop`；终态应是两个界面各自依赖同一个公共业务核心，不能继续复制生产代码。
- 当前生产完整工位流程仍有一部分位于 `AutomaticTestHomeViewModel.Run.cs`，尚未完整迁入 `Application`。完成迁移前不得声称 UI/业务解耦完成。
- 主控 USB 自动连接与项目码率应用必须只有一套物理实现；工位占用/重试时机仍由两个程序的各自会话拥有者控制。
- 工程清单在解析和建立指纹时必须来源于同一份文件内容，不通过分开读取制造错误的工程身份。
- 当前 TEST 信号判定回归是单独待验证问题，不通过添加兼容回放、修改期望值或模拟数据绕过。

### 本地正式检查

在 Windows 的 `HOST` 目录双击 `验证R1.cmd`（或执行 `verify-release.ps1`）：检查 .NET 10 SDK，完成还原、Release 编译、.NET 自动测试并核对两个 EXE；完整日志保存在 `%LOCALAPPDATA%\\AutoTest\\logs\\release-validation`。这只覆盖软件层；真实扫码、夹具、IGN、ECU CAN/KEY、烧录、波形与报告仍须现场验收。

## 数据与设备边界

工程 `.autotest` 与配套 DBC、TEST、FLASH、标准波形属于外部 ECU 工程数据；工位设备/扫码本机设置属于 `%LOCALAPPDATA%/AutoTest`。重克隆只替换 Git 源码，不会重置工位配置。

主控板和 KEY_SIM 的固件分别在仓库根目录 `Main_Control/`、`Key_Sim/`。R1 软件收敛不得擅改硬件协议与已现场确认的状态保持行为。
