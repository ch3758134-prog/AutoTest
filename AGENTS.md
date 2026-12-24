# AutoTest R1 · 当前研发与交付边界（2026-12-07）


## 2026-12-23 · 新产品设计及 UI 优先交接入口

负责人明确要求把两个软件当作第一次开发，独立工程调试软件、独立生产检测软件，共享底层；不受旧上位机成果束缚。**当前本轮仅形成研究与 UI 优先交接要求，未启动 Luna 或代码实施，不以评分决定方案完成。** 后续负责人明确发起 Luna 实施 UI 后，直接按[双软件可操作 UI 整体迭代与 Luna 实施要求](docs/project-management/current/23_UI_ITERATION_AND_LUNA_HANDOFF_20261223.md)执行；只允许隔离的两套完整可操作 UI 候选与演示数据/状态、必要前端构建/测试，不授权真实底层/设备/固件/正式生产，也不改旧 HOST 实现。首批快速实际使用两个独立本地 React 入口，WebView2 薄宿主后按需复用前端验证，不让包装阻塞 UI；持续以新增真实场景修改同一候选，不做积分或自动推进到真实底层。 先读[全新产品设计、实际操作及场景演进](docs/project-management/current/22_PRODUCT_DESIGN_AND_SCENARIO_EVOLUTION_20261223.md)，逐步加入真实使用场景，研究其对两应用、共同对象、资源和执行/设备接口的整体影响，必要时推翻初始设计。该文是设计研究入口，不是已冻结的产品规格。第三轮研究选择 .NET 10 C# 共同底层、两个独立 WinForms 薄宿主/WebView2 + React/TypeScript/Vite 作为未来可操作 UI 的首选验证路线（组件、工程/记录存储、设备/性能边界和完整界面操作候选见该文第 2/4/5/10 章），并未在本轮开始制作候选或实施；下文旧 WPF/Prism 仅记录历史实现事实，不能当作新技术/产品约束。历史业务文档、实现规则与下文 WPF/Prism 等具体结构描述只用于既有 R1 事实和溯源，不约束新产品的选型和软件结构；真实硬件/工艺合同和受控 Git 边界不因此改变。正式目标、历史工作状态与接受仍以既有 M2 记录为准；此前已授权的旧实施工作不被擅自声明完成、取消或转为新方案实施授权。


## Project-AI-Sys 管理接入（R1）

- **管理项目**：本仓库 `R1`，接入索引 `docs/project-management/current/README.md`；Project-AI-Sys 统一管理记录为 [`docs/project-management/current/PROJECT_MANAGEMENT.json`](docs/project-management/current/PROJECT_MANAGEMENT.json)。正式工作目标、责任、状态、成果检查及决定由该 M2 事件记录承载；领域、内容组织及项目理解分别由本目录的 `PROJECT_STRUCTURE.json` 与 `PROJECT_VIEW.json` 投影，**二者只存实际文件和证据关系，不另建工作状态**；原 [Issues #81～#88](https://github.com/ch3758134-prog/AutoTest/issues/81) 与现存 17～21 文档保留为需求、讨论、旧计划和证据来源，**不得并行维护另一份工作状态台账**。其他文件中的旧状态不自动覆盖事件记录，远端实际提交和现场日志始终是工程证据权威。
- **固定框架版本**：[`Project-AI-Sys@9c89cfe898c074fe393bdc235bf1640a9e05b789`](https://github.com/ch3758134-prog/Project-AI-Sys/tree/9c89cfe898c074fe393bdc235bf1640a9e05b789)（2026-12-16 已核对 Project-AI-Sys 唯一 main 的固定源码快照；M2 management/1 协议与该版本兼容，系统仍为未正式验收的研发候选）。网页研发接管时先读该提交的 `AGENTS.md`、`skills/INDEX.md`、`skills/project-context/SKILL.md`、`skills/project-progression/SKILL.md`、`skills/delivery-engineering/SKILL.md`、`skills/desktop-engineering/SKILL.md` 及管理内核合同；本项目只使用和反馈框架，不直接修改公共框架。
- **工程与管理边界**：研发代码仍仅写入 AutoTest `R1`；`main` 受控，旧管理分支作历史；不为 M2 建另一套产品配置、服务或运行时依赖。任何管理事件写入前回读最新 Git blob，追加合法事件并回读，不伪造本地构建/ECU 验收，也不把同一 GitHub 身份当作独立权限隔离。本地 Desktop 项目登记选择 `ch3758134-prog/AutoTest` / `R1` / `docs/project-management/current/README.md`，实际本机项目路径由用户本地保管，本次网页操作未触及本地配置。

## 唯一源码与正式入口

- 本仓库 `R1` 是当前唯一活跃的软件研发和收敛分支；`main` 是受控整机基线。修改前核实 HEAD，不新开平行功能分支。上位机源码在 `HOST/`，主控 Keil 在 `Main_Control/`，按键板固件在 `Key_Sim/`。
- Windows .NET 10 / WPF / Prism：`AutoTest.Desktop.exe` 为工程开发调试，`AutoTest.Production.exe` 为生产检测。共用工程、USB/CAN、TEST、FLASH、波形与记录服务，但各自拥有明确的交互职责。只有这两个正式应用；没有 G4、UiPreview、Publish 或 CI 交付路线。
- **共享操作界面（C1/C5 结构收敛）**：`AutoTest.OperatorUI` 是两个 EXE 共用的 WPF 类库，生产不再 ProjectReference 工程 Desktop EXE；操作首页、扫码连接、记录查看、窗口尺寸和故障日志以源文件链接形式由此类库单独编译，Desktop 项目通过 `Compile/Page Remove` 排除同一源文件，两个 EXE 都仅消费这一套类型。生产公共主题指向 OperatorUI BAML，不加载工程专用的 TestEditorStyles/CanSignalEditor。此处是**依赖图已提交但尚未 Windows 构建回归**，工程版 IDE 其他代码仍只在 Desktop，不能表述为已现场验收。
- **当前 C1 物理执行职责**：`HOST/src/AutoTest.Application/Production/ProductionPreparationService.cs` 仅冻结 ECU 工程、扫码及 TEST/FLASH 资源，禁止在预检中发送 USB；真实夹具授权与写前恢复记录、IGN ON/OFF、ECU CAN 通信就绪、FLASH 验证、周期 CAN 中止收尾、夹具释放与最终 GPIO 回读由 `ProductionStationExecutionService.cs` 执行。连续有序 TEST 的推进、停止许可与用例判定由 `RealTestWorkbenchService.Project.cs` 的 `ProjectExecutionSession.ExecuteOrderedCasesAsync` 负责；WPF 仅提供暂停与展示/持久化回调。正式 ZIP→终态提交在 `ProductionInspectionCapture.PackageAndCommitTerminalAsync` 和 Records 中核验。**这仍是未 Windows 构建及实物验证的研发实现，不得标记整机已验收**。
- 本地 Codex 用于重新拉取、Release 编译、启动并提供真实错误与现场证据；实际产品实现与源码修改由 R1 开发端负责。不可用旧编译输出替代本次构建。

## 生产与工程数据

- 一个 ECU 工程对应一种 ECU 型号、一份有序 TEST 项目、一份当前 DBC、工程内 FLASH/HEX 配置、标准波形及公共流程；编辑和实际 TEST 执行共用这些数据，不创建并行配方。
- 工程文件 `.autotest` 是产品身份及资源的权威来源。**当前 R1 生产扫码实际匹配工程中保存的型号 `EcuModelCode` 与客户 `CustomerCode`**；不是工程显示名称。完整条码原文保留为被测 ECU 身份，不把日期、分隔符和流水号长度硬编码为默认产品规则。
- `station-ecu-projects.json` 仅登记本机工程 ID 与真实位置，不是第二套 ECU 产品配置。生产端只查找工程，并从匹配后的同一工程加载 TEST/DBC/FLASH/波形。失效路径与未匹配编号必须明确区分。
- 扫码枪接收与工程匹配分离。**当前 R1 源码候选**已将既有的 Windows USB HID Raw Input 接收器实际装配进 Production 窗口（同一 OperatorUI 模块），与显式选定、真实打开的 COM 扫码枪共用唯一 SerialScannerWorkbenchViewModel 和 ECU 工程匹配链。正式扫码来源必须是当前连接 COM 或已收到完整条码、来源与 PnP 路径一致的真实 USB HID 设备；普通键盘输入、HID 未绑定事件、跨设备晚到回调都不接受为生产身份。扫码冻结完整编号、实际来源/时间、HID PnP 身份（若适用），扫码本身不触发夹具/IGN/FLASH；必须再经过实体或软件 START。此前 Honeywell OH430 的 HID 成功仅为旧版实测，**本次双 EXE 编译、现场实际扫描及同设备热插拔回归尚未进行**，不能宣称新实现已实测通过。

## 正式生产顺序与硬件

扫码取得完整编号 → 唯一匹配已登记 ECU 工程 → 等待 START（不动作夹具/IGN）→ 夹具压紧 → IGN ON → 在 IGN 后收到 ECU CAN1 新帧作为功能就绪条件 → 前置 FLASH → 有序 TEST → IGN OFF → 受控释放夹具 → 完整 Inspection、CAN 日志与报告。实体 KEY1（绿）为 START/RESUME，KEY2（黄）为 PAUSE，KEY3（红）为软件 STOP；软件 STOP 不等同独立硬接线急停。

- 上位机原始 CAN 单发使用 USB `0x40`；主控自主周期发送仅使用 `0x50` 设置、`0x51` 启动、`0x52` 显式停止、`0x53` 状态，不新增强制 `0x54/0x55`。KEY_SIM 结束保持时间后保持最后 Key 组合；普通 TEST 结束、用例切换、关闭工具窗不自动清空周期 CAN/KEY/IGN。生产全工位流程有单独明确的收尾控制。
- 主控 GPIO ACK 或收到 CAN 帧不能冒充机械安全互锁；正式安全由工位硬件负责。不得为了简化 UI 或清理代码修改主控固件协议或默认物理输出状态。
- 工程开发负责真实 TEST 调试、DBC、UDS、波形标准采集与整体对比、手动台架、CAN 监视。已现场通过的波形和扫码能力以回归验证为主，避免无关重写。

## 收敛代码纪律

- 删除失效 UI、过时文件和重复业务模型时，先核对实际引用并同步删改测试；不保留无人使用的兼容入口、历史状态或过多提示。保留仍被正式应用引用的主题、接口和硬件服务。
- 不使用 mock 冒充硬件实测，不引入人工发布门控，不以 GitHub CI 或 Publish 代替 Windows Release 直接运行。
- 本地干净克隆不等于本机 `%LOCALAPPDATA%/AutoTest` 配置已清除；也不等于原 ECU 工程资源已备份。
- 明确区分：GitHub 提交与静态检查、Windows 构建与运行、实体设备/ECU 现场验证、报告和异常收尾验收。不得以其中一种代替另一种。
- 以完整用户路径验收：新建/打开工程 → 配置资源 → 自动保存 → 工程调试 → 扫码匹配 → START → 生产检测 → 报告 → 关闭和重启恢复。

技术细节与源代码事实分别在 `HOST/docs/r1/`、`Main_Control/`、`Key_Sim/`；旧 R0、G4、原型阶段的审查和原始决策可沿 Git 历史追溯，不能覆盖上述已确认产品行为。
