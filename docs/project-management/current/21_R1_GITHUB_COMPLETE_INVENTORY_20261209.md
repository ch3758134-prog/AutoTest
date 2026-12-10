# AutoTest · GitHub 完整仓库与治理对象清点（2026-12-09）
> 数据读取时间：2026-12-09 美国太平洋时间。R1 HEAD：`43ccf689549e84d044e2a74bce43904f62e330ec`。仅是 GitHub **Git 树/分支/PR/Issue 的全量元数据盘点**，并非 355 个 C# 文件逐行逻辑证明，也未连接本地 Windows 工位。
>
> **原则**：对历史候选统一“先对比独有成果后归档”，不擅自合入/删除；旧 Issue 指向新 Issues #81～#88；R1 是现行 HOST 源码，main 仍不等于研发最新版。

## 规模
- 全树条目：1108；HOST/src 中 C#：355，XAML：59；HOST/tests 中 C#：149。
- GitHub 分支：42；当前开放 Draft PR：14/14；普通 Issue：32（开放 27，已关闭 5）。
- 索引依赖：`AutoTest.Production` 直接引用 `AutoTest.Desktop`；Production 执行仍大量存在 WPF ViewModel；这是架构成熟度主要缺口，而非纯文件数量问题。

## 一、R1 源码模块文件数（不是功能通过率）

| 模块 | C# 文件 | 源码体积（KB，约） |
|---|---:|---:|
| `AutoTest.Application` | 4 | 40 |
| `AutoTest.Contracts` | 8 | 21 |
| `AutoTest.Core` | 5 | 10 |
| `AutoTest.Desktop` | 175 | 2232 |
| `AutoTest.Devices` | 31 | 200 |
| `AutoTest.FlashLab` | 20 | 170 |
| `AutoTest.Production` | 3 | 22 |
| `AutoTest.Projects` | 30 | 149 |
| `AutoTest.Records` | 17 | 165 |
| `AutoTest.Specialists` | 41 | 219 |
| `AutoTest.Testing` | 21 | 182 |

## 二、体量最大的 C# 文件（集中复杂性复审入口）

| 文件 | 字节 |
|---|---:|
| `HOST/src/AutoTest.Desktop/Shell/MainWindowViewModel.cs` | 140907 |
| `HOST/src/AutoTest.Desktop/Testing/TestStepInspector.xaml.cs` | 108479 |
| `HOST/src/AutoTest.Desktop/Shell/AutomaticTestHomeViewModel.Run.cs` | 101548 |
| `HOST/src/AutoTest.Desktop/Testing/TestEditorViewModel.cs` | 94494 |
| `HOST/src/AutoTest.Desktop/Hardware/HardwareConnectionService.cs` | 64538 |
| `HOST/src/AutoTest.Devices/Usb/PhysicalCommandFence.cs` | 61955 |
| `HOST/src/AutoTest.Testing/Runtime/RealRunCoordinator.cs` | 59351 |
| `HOST/src/AutoTest.Desktop/Testing/TestProjectWorkbenchViewModel.cs` | 56449 |
| `HOST/src/AutoTest.Desktop/Configuration/ConfigurationWorkbenchViewModel.cs` | 55889 |
| `HOST/src/AutoTest.Desktop/Projects/ProjectWorkspaceService.cs` | 54499 |
| `HOST/src/AutoTest.Desktop/Dbc/DbcWorkbenchViewModel.cs` | 53871 |
| `HOST/src/AutoTest.Desktop/Shell/AutomaticTestHomeViewModel.cs` | 50831 |
| `HOST/src/AutoTest.Desktop/Shell/ManualBenchViewModel.cs` | 45647 |
| `HOST/src/AutoTest.Desktop/Shell/WaveWorkbenchWindow.xaml.cs` | 45536 |
| `HOST/src/AutoTest.Desktop/Shell/ManualBenchCanRows.cs` | 40840 |

## 三、全部远端分支及 HEAD（不含未查询的私有本地分支）

| 分支 | HEAD (12 位) | 建议归类 |
|---|---|---|
| `HOST` | `ffb23f8c05ec` | 受控/历史整机基线 |
| `Key_Sim` | `313ed34ecc8a` | 固件维护（另行管控） |
| `Main_Control` | `92642b89bbfa` | 固件维护（另行管控） |
| `Project_Management` | `43c4cabc6277` | 管理历史镜像 |
| `R1` | `43ccf689549e` | 活跃上位机研发 |
| `feature/flash-lab-20261114` | `aafc2099793d` | 历史候选，需独有内容复核 |
| `feature/fluent-bench-test-ui-20261119` | `7ec1f0fc53e8` | 历史候选，需独有内容复核 |
| `feature/g4-html-parity-20261115` | `92c6cb46a35a` | 历史候选，需独有内容复核 |
| `feature/host-fluent-integration-20261119` | `f4519561bbd1` | 历史候选，需独有内容复核 |
| `feature/r1-usb-com-scan-preflight-20261122` | `55acdbb3db95` | 历史候选，需独有内容复核 |
| `feature/test-record-backend-20261119` | `655e1bfe0d95` | 历史候选，需独有内容复核 |
| `feature/uds-lab-20261118` | `2da524617238` | 历史候选，需独有内容复核 |
| `feature/ui-full-rebuild-20261119` | `2b1fa41fcc28` | 历史候选，需独有内容复核 |
| `feature/ui-product-full-pure-20261119` | `750ee2e0420f` | 历史候选，需独有内容复核 |
| `feature/ui-product-rebuild-20261119` | `44031c3264c4` | 历史候选，需独有内容复核 |
| `feature/ui-rebuild-20261119` | `ff05b117f510` | 历史候选，需独有内容复核 |
| `feature/ux-i01-real-editor-20261119` | `817e8c5405be` | 历史候选，需独有内容复核 |
| `fw/air-valve-control-review-20261117` | `80cfb28285b2` | 历史候选，需独有内容复核 |
| `fw/main-control-source-cleanup-20261116` | `632dd9e66f3a` | 历史候选，需独有内容复核 |
| `hw/hardware-reference-20261116` | `b82badb68b2e` | 历史候选，需独有内容复核 |
| `integration/g4-pr61-resolved-20261119` | `92c6cb46a35a` | 历史候选，需独有内容复核 |
| `local` | `a9a26ebfba1e` | 历史候选，需独有内容复核 |
| `main` | `ffb23f8c05ec` | 受控/历史整机基线 |
| `management/project-control-delivery-review-20261112` | `237636f0f371` | 历史候选，需独有内容复核 |
| `packaging/project-control-461-standalone` | `0081e52a412f` | 历史候选，需独有内容复核 |
| `quick` | `4c89afa822e5` | 历史候选，需独有内容复核 |
| `research/r1-scan-configuration-20261120` | `68fb72b503cd` | 历史候选，需独有内容复核 |
| `research/r1-wave-judgement-20261120` | `81a3019ae39d` | 历史候选，需独有内容复核 |
| `ui/ide-design` | `8f690c5c46f5` | 历史候选，需独有内容复核 |
| `ui/r1-auto-test-ui01-20261122` | `8f0bcb7c016c` | 历史候选，需独有内容复核 |
| `ui/r1-inline-test-acceptance-20261121` | `4a00f9a426c0` | 历史候选，需独有内容复核 |
| `ui/r7-1-com-scanner-production-20261122` | `c0951e6c2737` | 历史候选，需独有内容复核 |
| `ui/r7-2-production-test-list-20261122` | `b536fc4b0ec8` | 历史候选，需独有内容复核 |
| `ui/r7-full-product-ux-design-20261121` | `3db09612d8c0` | 历史候选，需独有内容复核 |
| `ui/research-product-ux-reset-20261121` | `dfd3e1d954ef` | 历史候选，需独有内容复核 |
| `ui/research-system-clarification-20261121` | `93682f3afc69` | 历史候选，需独有内容复核 |
| `ui/test-editor-v02-04` | `398399083927` | 历史候选，需独有内容复核 |
| `ui/test-hifi-white-v01` | `390cfd830f7e` | 历史候选，需独有内容复核 |
| `ui/ui03-project-files-20261120` | `82224d0f1fc9` | 历史候选，需独有内容复核 |
| `ui/ui05-specialist-workbenches-20261120` | `b0efcc4a458f` | 历史候选，需独有内容复核 |
| `ui/ux01-02-shell-files-20261120` | `40a6e6620c65` | 历史候选，需独有内容复核 |
| `ui/workspace-files-v01` | `7e7611085099` | 历史候选，需独有内容复核 |

## 四、全部开放 Draft/PR 及基线

| PR | 类型 | head → base | 原始状态 | 下一动作 |
|---|---|---|---|---|
| [#79](https://github.com/ch3758134-prog/AutoTest/pull/79) | Draft | `ui/r7-2-production-test-list-20261122` → `ui/r7-1-com-scanner-production-20261122` | UI R7.2｜生产流程改纵向，测试用例与步骤始终可见 | 与 R1 比对独有成果再决定归档 |
| [#78](https://github.com/ch3758134-prog/AutoTest/pull/78) | Draft | `ui/r7-1-com-scanner-production-20261122` → `ui/r7-full-product-ux-design-20261121` | UI R7.1｜COM 串口扫码与生产检测操作界面纠偏 | 与 R1 比对独有成果再决定归档 |
| [#77](https://github.com/ch3758134-prog/AutoTest/pull/77) | Draft | `ui/r7-full-product-ux-design-20261121` → `ui/research-system-clarification-20261121` | UI R7｜全产品独立重设计、可操作原型和逐页面设计合同 | 与 R1 比对独有成果再决定归档 |
| [#75](https://github.com/ch3758134-prog/AutoTest/pull/75) | Draft | `ui/research-system-clarification-20261121` → `ui/research-product-ux-reset-20261121` | UI R6｜按现行全系统澄清重建独立产品 UX 研究基线 | 与 R1 比对独有成果再决定归档 |
| [#74](https://github.com/ch3758134-prog/AutoTest/pull/74) | Draft | `ui/research-product-ux-reset-20261121` → `ui/ux01-02-shell-files-20261120` | UI Research D0–D3｜独立产品设计与交互验收候选 | 与 R1 比对独有成果再决定归档 |
| [#73](https://github.com/ch3758134-prog/AutoTest/pull/73) | Draft | `ui/r1-inline-test-acceptance-20261121` → `R1` | R1 UI: 主窗口内嵌 TEST 编辑入口与正式验收工程一键生成 | 与 R1 比对独有成果再决定归档 |
| [#69](https://github.com/ch3758134-prog/AutoTest/pull/69) | Draft | `feature/ui-product-rebuild-20261119` → `main` | UI 全产品从零重建：纯 WPF/Prism 工作环境与逐批设计归档 | 与 R1 比对独有成果再决定归档 |
| [#68](https://github.com/ch3758134-prog/AutoTest/pull/68) | Draft | `feature/ui-product-full-pure-20261119` → `main` | UI: full standalone WPF/Prism product rebuild (no backend wiring) | 与 R1 比对独有成果再决定归档 |
| [#66](https://github.com/ch3758134-prog/AutoTest/pull/66) | Draft | `feature/host-fluent-integration-20261119` → `main` | [Draft][HOST] Fluent UI × 真实 AutoTest 上位机集成候选 | 与 R1 比对独有成果再决定归档 |
| [#65](https://github.com/ch3758134-prog/AutoTest/pull/65) | Draft | `feature/test-record-backend-20261119` → `HOST` | [Draft][TEST-RECORD][PM review] P0 后端统一执行结果、证据门禁及正式报告 | 与 R1 比对独有成果再决定归档 |
| [#63](https://github.com/ch3758134-prog/AutoTest/pull/63) | Draft | `feature/fluent-bench-test-ui-20261119` → `main` | [Draft][UI] AutoTest 全产品 Fluent Light 纯前端重建 | 与 R1 比对独有成果再决定归档 |
| [#60](https://github.com/ch3758134-prog/AutoTest/pull/60) | Draft | `feature/uds-lab-20261118` → `main` | [DRAFT] UDS Lab L1 — standalone WPF diagnostic action workbench / real ECU verification pending | 与 R1 比对独有成果再决定归档 |
| [#56](https://github.com/ch3758134-prog/AutoTest/pull/56) | Draft | `hw/hardware-reference-20261116` → `main` | [Draft][HW/FW] 统一 GitHub 双板硬件设计资产：100/64/32 Pin、20 Key 与差异追踪 | 与 R1 比对独有成果再决定归档 |
| [#55](https://github.com/ch3758134-prog/AutoTest/pull/55) | Draft | `feature/flash-lab-20261114` → `main` | [Draft] FlashLab 四区实测工作台：CAN1 日志 / 双安全文件配置 / 参考烧录流程（待 Windows 验证） | 与 R1 比对独有成果再决定归档 |

## 五、全部普通 Issues 当前状态

| Issue | 状态 | 历史/当前 | 主题 |
|---|---|---|---|
| [#88](https://github.com/ch3758134-prog/AutoTest/issues/88) | open | 当前 C0～C7 | [R1-C7][P0] Windows Release 双 EXE 与 ECU 工位准出证据 |
| [#87](https://github.com/ch3758134-prog/AutoTest/issues/87) | open | 当前 C0～C7 | [R1-C6][P1] DBC / CAN / UDS / FLASH / WAVE / 手动台架专业闭环复核 |
| [#86](https://github.com/ch3758134-prog/AutoTest/issues/86) | open | 当前 C0～C7 | [R1-C5][P1] 全 WPF 视觉、文字、表格、弹窗和操作路径一致性 |
| [#85](https://github.com/ch3758134-prog/AutoTest/issues/85) | open | 当前 C0～C7 | [R1-C4][P0] 统一检测记录、CAN 证据、日志、报告与 ZIP 归档 |
| [#84](https://github.com/ch3758134-prog/AutoTest/issues/84) | open | 当前 C0～C7 | [R1-C3][P0] 生产检测生命周期、步骤滚动与故障定位可追溯 |
| [#83](https://github.com/ch3758134-prog/AutoTest/issues/83) | open | 当前 C0～C7 | [R1-C2][P0] ECU 工程、TEST、资源库与生产绑定统一模型 |
| [#82](https://github.com/ch3758134-prog/AutoTest/issues/82) | open | 当前 C0～C7 | [R1-C1][P0] 生产执行从 WPF 剥离，两个 EXE 共享唯一业务核心 |
| [#81](https://github.com/ch3758134-prog/AutoTest/issues/81) | open | 当前 C0～C7 | [R1-C0][P0] GitHub 源码、管理决策与验证证据统一基线 |
| [#72](https://github.com/ch3758134-prog/AutoTest/issues/72) | closed | 历史/需复核 | [历史｜已转入现行 R1 工作包] [R1-SCAN][P0] 扫码枪编号与自动测试工程/配置/烧录匹配研究 |
| [#71](https://github.com/ch3758134-prog/AutoTest/issues/71) | closed | 历史/需复核 | [历史｜已转入现行 R1 工作包] [R1-WAVE][P0] 真实 ECU 波形采集、参考波形与自动测试判定研究 |
| [#70](https://github.com/ch3758134-prog/AutoTest/issues/70) | closed | 历史/需复核 | [历史｜已转入现行 R1 工作包] [R1][P0] 真实 ECU 自动测试全流程 + CAN 烧录 + 日志报告首版交付 |
| [#64](https://github.com/ch3758134-prog/AutoTest/issues/64) | closed | 历史/需复核 | [历史｜已转入现行 R1 工作包] [TEST-RECORD][P0] 自动测试真实执行结果、日志/证据与正式报告闭环 |
| [#62](https://github.com/ch3758134-prog/AutoTest/issues/62) | open | 历史/需复核 | [INTEGRATION][P0] G4 阶段成果受控接收 main｜PR #61 冲突清单、最小合并与 Windows 验证 |
| [#54](https://github.com/ch3758134-prog/AutoTest/issues/54) | open | 历史/需复核 | [HW/FW][研究授权] 主控与按键板引脚/模块全构型、现场 SOL 改线及 HOST 能力边界 |
| [#53](https://github.com/ch3758134-prog/AutoTest/issues/53) | open | 历史/需复核 | [G4][AUTHORIZED][ONE EXECUTOR] 严格按冻结 HTML 重建 AutoTest WPF 自动测试工作台并一次性交付 |
| [#52](https://github.com/ch3758134-prog/AutoTest/issues/52) | open | 历史/需复核 | [G3-TEST-FLOW-01][详细设计] 按当前 UI 补齐流程控制、步骤参数与真实执行语义 |
| [#51](https://github.com/ch3758134-prog/AutoTest/issues/51) | open | 历史/需复核 | [G3-UX][WORKFLOW] GitHub 单一 HTML 交互设计源与后续 WPF 基线 |
| [#50](https://github.com/ch3758134-prog/AutoTest/issues/50) | open | 历史/需复核 | [G1-CR-CAN-01][局部变更候审] CAN 归手动台架与通用输入模拟语义纠偏 |
| [#49](https://github.com/ch3758134-prog/AutoTest/issues/49) | open | 历史/需复核 | [G3-F1 v0.2][候审] 独立只读 UDS Lab / CAN1 TX / 物理授权与设备独占 |
| [#48](https://github.com/ch3758134-prog/AutoTest/issues/48) | open | 历史/需复核 | [G3-A2 v0.2][候审] 多用例真实执行/工位授权与证据接口——按 local 源码修订 |
| [#47](https://github.com/ch3758134-prog/AutoTest/issues/47) | open | 历史/需复核 | [G3-UX-01][V3] 试用反馈六项纠偏与后端接口边界（UI 未批准） |
| [#46](https://github.com/ch3758134-prog/AutoTest/issues/46) | open | 历史/需复核 | [G3][PM-UX] 用户确认的工程/生产/手动台架/专业工具职责与 CAN 工具变更评审 |
| [#45](https://github.com/ch3758134-prog/AutoTest/issues/45) | open | 历史/需复核 | [G3][TECH] DEVICE/WAVE/TEST/FLASH 技术设计协同与 G4 准入（UI 独立） |
| [#44](https://github.com/ch3758134-prog/AutoTest/issues/44) | open | 历史/需复核 | [PLANNED][G2→G3][FLASH-LAB] 独立 CanTool 烧录工作台（尚未授权 G4） |
| [#43](https://github.com/ch3758134-prog/AutoTest/issues/43) | open | 历史/需复核 | [PM][G2 INPUT] HOST 实测经验接管与后续 G3/G4 滚动交付台账 |
| [#25](https://github.com/ch3758134-prog/AutoTest/issues/25) | open | 历史/需复核 | [RESEARCH][FLASH] CanTool 原始配置与真实 ECU 刷写流程逐项复原（无代码分支） |
| [#24](https://github.com/ch3758134-prog/AutoTest/issues/24) | closed | 历史/需复核 | [RESEARCH][UDS] 完整 UDS / ISO-TP 诊断与刷写服务合同审查（无代码分支） |
| [#22](https://github.com/ch3758134-prog/AutoTest/issues/22) | open | 历史/需复核 | [RECOVERY] 工程体系恢复执行：main 复验、SAEF 重建、WPF UI Gallery、模块重集成 |
| [#17](https://github.com/ch3758134-prog/AutoTest/issues/17) | open | 历史/需复核 | [P1 PHY] 同一 WinUSB/CAN Hub 的受控 CAN1 TX → ISO-TP → 真实只读 UDS 联调 |
| [#15](https://github.com/ch3758134-prog/AutoTest/issues/15) | open | 历史/需复核 | [P0 ARCH FIX] 正式将 R1 U1 接入唯一 MainWindow 并承载 UDS/Flash/DBC/WAVE/SCAN 真实专业页面 |
| [#14](https://github.com/ch3758134-prog/AutoTest/issues/14) | open | 历史/需复核 | [R0-LAB P0] DeviceLab 真实控制 Port 与最小 WAVE/PROJECT 启动入口 |
| [#3](https://github.com/ch3758134-prog/AutoTest/issues/3) | open | 历史/需复核 | DEVICE R0-OBS: 诊断证据包 GitBaseSha 不应使用固定旧基线 |

## 六、治理结论

1. 本表的全量范围是**GitHub 当前能访问的全部远程分支、开放 PR、普通 Issue 与 R1 文件树**；不是完整代码语义审计，不是用户磁盘快照比对。
2. `main` 和 `HOST` 审查时指向同一个旧 SHA；旧 Draft 仍可能有唯一研究材料，因此不能因为它们早于 12 月就批量强制删除。
3. 現行开发只从 R1 准确 SHA 推进；旧 PR/Issue 的技术任务转入 [C0～C7 当前工作包](18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md)。新成果必须产生独立工程闭环及同 SHA 验收证据。
4. 最新 R1 真实交付状态见 [源码成熟度](17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) 与 [验证台账](20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md)。分支或提交数量不会提高工程成熟度。
