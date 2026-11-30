# AutoTest R1｜全产品任务模型破坏性重构：源码实施与真实验收边界

时间：2026-11-30（北京时间）
基线与范围：仅 GitHub `ch3758134-prog/AutoTest` 的 `R1`，未创建新分支；`main` 不变；未运行 CI。
定位：对 2026-11-30 [完整任务系统复审](R1_USER_TASK_SYSTEM_ARCHITECTURE_REVIEW_20261130.md) 的真实源代码整改清单。**下述“已改”指源码已提交，并非 Windows 编译、USB/ECU/气动实物或工业生产完整验收。**

## 1. 用户任务已重新分为互不依赖的两个主入口

- **直接生产**：生产检测首页 → 导入完整 ECU 工程（`project.autotest-project.json` 或 `.atpkg`）→ 立即展示其真实完整 TEST → 扫码、显示原文 → 型号识别 → 真实工位周期 → 单台 Inspection 报告/历史。
- **工程调试再投入生产**：工程开发 → 编辑 TEST、DBC、波形、公共流程、原生 FLASH → 保存/真实调试 → “到生产检测使用”直接安装当前完整资源闭包、选为工位工程并导航到生产 → 扫码。不再强制先打开生产库发布窗口。
- 扫码标记是工位与工程间的关系，不是 TEST/FLASH 配方。新标记首次确认一次；已有标记只能匹配既有工程，不允许刚导入一个不同工程时鼓励重绑别的型号。
- 内部保留不可变文件包和实际 SHA/闭包校验，但不作为人工审批流程。

## 2. 已完成的跨层破坏性整改

| 用户事实/系统不变量 | R1 已修改的关键源码 |
| --- | --- |
| 生产工位持有独立可恢复工程选择；扫码生产 A 不替换工程师正在编辑的 B | `Projects/ProductionProjectCatalog.cs` 新 `station_selection`；`Shell/MainWindowViewModel.Production.cs` 不再对生产快照执行 `_workspace.OpenAsync`；`Shell/AutomaticTestHomeViewModel.cs` 独立恢复生产工程；移除“切回开发时恢复旧项目”路径 |
| 四工作区为显式真实任务模式，而非“生产/非生产 + 当前标签” | `Shell/MainWindowViewModel.ToolWorkspaces.cs` 新 `AutoTestWorkspaceKind`；`Shell/MainWindowViewModel.Production.cs` 显式切换；`Shell/MainWindow.xaml` 根据工作台归属呈现；专业工具/设备调试不要求进入工程开发、打开工程 |
| 正式 TEST 内容等于工程中可见的整个有序用例树 | `AutoTest.Testing/Authoring/TestProjectDocument.cs` 删除正式 `Enabled`，Schema 6；`Projects/AutomaticTestResourceContract.cs`、TEST 编辑 ViewModel/XAML、工程资源树及测试用例创建代码同步修改；本次调试勾选只保留为临时选择 |
| 生产全组运行真实使用已冻结工程，不从编辑器当前工程取 DBC/KEY/WAVE/公共流程 | `Testing/RealTestWorkbenchService*.cs`、`Testing/ConfiguredStationActionPort.cs`、`Testing/ConfiguredWavePort.cs`、`Hardware/LiveDbcSignalService.cs`、`Shell/AutomaticTestHomeViewModel.Run.cs`，统一传递 `OpenProjectContext runProject`，运行结束释放独立的信号订阅 |
| 工位一次运行持有资源到证据归档结束 | `Testing/RealTestWorkbenchService.Project.cs` `DisposeAsync`：硬件状态清理、连续 CAN 时间线、TEST 持久化结束后方释放唯一运行许可；异常不能被算作通过 |
| 真实 START/STOP 不再构成伪造的产品许可 | `Shell/ProductionPhysicalKeyGate.cs` 支持可选 START/STOP 已接线按键；`Shell/AutomaticTestHomeViewModel.Run.cs` 和生产 UI 提供实际按键或软件 START，同在夹具 CAN 就绪后允许 FLASH；记录真实 `StartSource`；未接线不能显示“实体 START 已确认”，已接线 STOP 实时取消 |
| 一台 ECU 一次 Inspection 为正式结果/历史权威 | `Shell/ProductionInspectionArchive.cs` `ReadHistory`：按完整原码/日期查父 Inspection，只有校验过 JSON、HTML 与 terminal marker 的记录才可 PASS/FAIL；`Shell/ProductionInspectionHistoryWindow.xaml[.cs]` 主历史 UI；`Shell/MainWindowViewModel.cs` 直接打开父级历史，子层按真实 RunId 进入 SQLite 详细证据；`Records/Operations/RecordHistoryToolSource.cs` 支持按精确 RunId 查询旧历史，不受最近 500 条限制 |
| 运行中新的不同扫码号不能在旧 ECU 身份下开始烧录 | `Shell/AutomaticTestHomeViewModel.Scanner.cs`：等待 START 时收到不同原码，取消本次运行并收尾，结果不可冒充旧 DUT PASS |

## 3. 本轮同步的源码层测试（已写入，未执行）

- `AutoTest.Desktop.Tests/Projects/StationProjectContextTests.cs`：生产 A 项目与工程 B 的独立数据上下文；
- `AutoTest.Desktop.Tests/Projects/ProductionCatalogRoutingTests.cs`：工位工程选择与扫码 marker 路由相互独立；
- `AutoTest.Testing.Tests/TestProjectTreeContractTests.cs`、`AutoTest.Desktop.Tests/Testing/TestProjectCurrentDefinitionTests.cs`、`AutoTest.Desktop.Tests/Projects/ProductionTestCurrentDefinitionTests.cs`：正式 TEST 全树，调试选择不修改正式定义；
- `AutoTest.Desktop.Tests/Projects/ProductionInspectionArchiveTests.cs`：每个父级检测尝试独立计数；未提交 PASS 与报告被更改都不得呈现为真实 PASS。

## 4. 尚不能声称完成的事实

1. **未进行 Windows Release 编译/WPF 实际交互**。当前环境不具备 Windows/WPF 运行及 `dotnet`，只能核对 GitHub 文件、关键调用/绑定、结构和明显旧引用；实际 C# 编译报错仍必须修到通过。
2. **未进行真实设备验证**。主控 USB、CAN0/1、扫码枪串口 CR/LF、夹具两路 GPIO、实体 KEY1/2/3、真实 FLASH/SeedKey、连续 TEST、跨用例周期 CAN、KEY 最后组合保持以及波形判定都需要用户现场实物才能作为通过证据。
3. **安全和工艺仍需以真机确认**。R1 当前工艺为“扫码→装夹→夹具后新 ECU CAN 反馈→实体或软件 START→每台 FLASH→连续 TEST→归档与释放”。ECU CAN 表示通信可用，不证明真实机械压紧、气压与人员安全，不能代替独立硬件防护。
4. **功能完整性和 UX 仍需整体交互审查**。专业 DBC/波形工具、复杂 TEST 步骤/分支编辑、手动台架、UDS/FLASH 工具和 DPI 交互本轮保留已有真实内核及现存窗口，未逐项宣告成熟度合格。
5. **静态审查不等于验收**。不要把新增文件、单元测试代码、提交 HEAD 或现有注释当成现场 PASS。

## 5. 下一个可证伪的现场验证路径

在 Windows 本机从 R1 运行 Release 构建（现有 `HOST/tools/Start-R1-Release.ps1`），先按顺序验证以下现实流程：

- 不打开工程开发，启动即从生产页直接导入完整工程，真实 TEST 树可见，退出/重新启动仍显示该生产选择；
- 再打开工程开发 B，回生产仍为 A；工程开发调试 B 不依赖生产扫码，正式生产 A 不读取 B 的 DBC、波形或 FLASH；
- 工程 B 调好后点击“到生产检测使用”，一键进入生产，已保存完整资源闭包和 TEST，不再经过发布/审批管理页面；
- 扫描 `EPB-TEST001`（仅合法样例，正式以实际工程 marker 为准），屏幕原文一致，工位后续按明确的真实顺序执行，完全真实的前置 FLASH 和连续 TEST；
- 分别试实体/界面 START、实体/界面 STOP、重扫相同编号、等待 START 时扫不同编号、CAN 超时、FLASH 中断、波形不确定、记录写盘异常；
- 检查单台 Inspection 能按编号查询首测和复检，从父级看实际 FLASH、TEST、CAN/WAVE/故障证据，且无任何未经核实的 PASS。

如发现 Windows 编译或真机行为有问题，必须直接修改 R1 完整对应调用链，不能通过加“旧格式转换”、双层发布说明或模拟通过来规避。
