# AutoTest R1｜当前项目级实施指引（2026-11-27）

> 这是现行的 AutoTest 产品设计与代码实施基线。旧 G4、UI 研究分支、HOST 实验分支、生产发布和“准入门控”文档不能覆盖本文件，也不能作为拒绝修复真实产品问题的理由。

## 仓库和工作分支

- 仓库：`ch3758134-prog/AutoTest`，包含 `HOST/`（Windows .NET 10 / WPF / Prism）、`Main_Control/`（MK20 主控 Keil）、`Key_Sim/`（MC9S08 按键固件）。
- **`R1` 是当前唯一活跃的整机产品与上位机开发分支**；所有本轮 HOST 产品重构直接提交 `R1`，不要另开 UI/研究/功能分支；`main` 仍为受控整机基线，未经批准不修改。
- 主控板和按键板源码只是硬件事实来源，固件源码的存在不代表板卡已烧录。未经具体固件任务不要擅改固件。设备事实、接线和 USB 协议必须与用户实物一致。
- 在任何修改前读取 R1 最新准确 HEAD，核对相关完整调用链；本机 Windows Codex 由用户用于拉取、Release 编译、启动和提供错误日志，软件源码修复仍由 R1 实施者负责。不主动启动 GitHub CI。
- 项目管理、产品设计、系统架构、UI/UX、软件实施和复审是同一项整体责任。不要向用户反复抛出应该由产品设计者自行判断的菜单、开关、审批或可选方案。

## 唯一产品与用户模型

**2026-11-30 最新跨模块架构复审裁决（优先执行）**：[`R1_USER_TASK_SYSTEM_ARCHITECTURE_REVIEW_20261130.md`](HOST/docs/r1-ui-workbench/R1_USER_TASK_SYSTEM_ARCHITECTURE_REVIEW_20261130.md)。该审查确认：2026-11-29 新增的“生产首页导入”只是局部入口，不代表工程/工位上下文隔离、唯一 RunController、父级 Inspection 查询等完整闭环完成。任何后续实现必须按该审查的用户任务切片处理跨层状态和行为，不能再按反馈逐点叠加按钮、检查或发布步骤。对于早期文档的 START/夹具时序矛盾，必须以用户最新确定的工位真实流程和现场证据收敛，不得凭旧文档擅改真实物理动作。

完整基准：[`HOST/docs/r1-ui-workbench/AUTOTEST_PRODUCT_ARCHITECTURE_RESET_20261127.md`](HOST/docs/r1-ui-workbench/AUTOTEST_PRODUCT_ARCHITECTURE_RESET_20261127.md)。

**所有 UI/业务修改必须遵守完整用户任务合同**：[`HOST/docs/r1-ui-workbench/R1_USER_JOURNEYS_AND_SYSTEM_REBUILD_CONTRACT_20261127.md`](HOST/docs/r1-ui-workbench/R1_USER_JOURNEYS_AND_SYSTEM_REBUILD_CONTRACT_20261127.md)。不得因截图反馈仅逐点打补丁或复活已废弃的二级业务模型。
**组件级/UI/TEST 流程执行规范**：[`HOST/docs/r1-ui-workbench/R1_DETAILED_COMPONENT_FLOW_UX_REBUILD_20261127.md`](HOST/docs/r1-ui-workbench/R1_DETAILED_COMPONENT_FLOW_UX_REBUILD_20261127.md)。必须统一步骤语义、字段编辑、运行状态、完整 CAN/KEY、生产工程和报告入口；禁止按截图补按钮代替完整用户任务审查。

- 四个工作区：生产检测、工程开发、专业工具、设备调试。Windows 离线、单 PC 单工位，浅色现代、高可读、自然的编辑和操作方式。
- 一个 ECU 型号一份工程；工程只有一个有序 TEST 项目、一份当前 DBC、一份原生 FLASH/HEX，支持多个波形标准及公共流程。TEST、波形、DBC、FLASH 各有完整专业编辑/调试闭环。
- **一个 TEST DSL 和一套真实解释/执行内核**。
- **TEST 操作定义唯一来源**：`AutoTest.Testing.Authoring.StepDescriptorCatalog` 同时定义节点结构、参数类型/默认值、真实执行能力和用户动作元数据；Desktop 的步骤选择器、编辑器和显示名称只能从它投影。禁止再维护独立步骤数组、独立可执行白名单或第二套默认值表。整个 TEST 项目连续运行，跨用例 CAN 周期发送、KEY_SIM 最后状态、IGN 和变量持续直到显式改变或项目收尾；工程局部调试只改变运行范围。
- 扫一个真实完整编号，按可识别的型号标记匹配**整个工程**；生产仅执行完整项目，不产生第二套测试配方、启用清单、工位脚本或外部 FLASH 配置。
- **生产首页必须能独立导入完整 ECU 工程**（本地 `project.autotest-project.json` 或 `.atpkg`）并直接扫码检测，工程开发/“用于生产”不再是生产检测必经入口；导入后直接显示当前 TEST，不能要求再打开管理窗口或二次选择 TEST/FLASH。
- 新导入工程的扫码标记如果尚未匹配，在生产首页**第一次真实扫码时确认一次**该标记与选中工程的关系，确认后同型号自动匹配；已有标记绑定必须无条件按该标记选择原工程，不能因最近导入的工程而诱导重绑其他型号。不得从 FLASH 型号、文件名或本机唯一已安装版本猜测标记；实际物理操作和失败记录仍严格核验。
- **R1 当前正式工位顺序（2026-11-30）**：完整扫码 → 唯一匹配工程及资源冻结 → 固定两夹具压紧 → 压紧后收到真实 ECU CAN 报文（仅通信就绪）→ **实体 START 或生产界面 START（二者为不同真实来源，归档标明；必须在通信就绪后）** → 每次正式检测必经原生 FLASH → 全量连续 TEST → 受控收尾与释放 → 真实父级 Inspection JSON/HTML 及原子终态归档。当前选择“扫码后自动装夹、通信就绪后允许启动”，不允许凭旧文档悄悄改成“START 后装夹”。扫码单独不触发 FLASH；实体 START/STOP 未接线时允许显式软件 START/STOP，但不能伪称有实体按键事件；已接线的真实实体 STOP 始终有效。人员安全/气动保护仍由独立真实工位安全设计承担。
- MCU USB 夹具 GPIO ACK/回读不能冒充机械位置；ECU CAN 通信也不能冒充机械安全互锁。人员安全、电气和气动风险由真实工位安全设计负责。
- 工程资源合法性主要在专业编辑和引用建立阶段保证。运行时真实设备断开、ECU CAN 超时、FLASH/TEST 失败和磁盘写入错误均按实际原因处理，不另设人工“生产准入/可信认证/发布批准”系统。

## 破坏性重构与交付事实

- **可以删除错误业务模型与不可达旧路径**；不兼容旧工程、不用 Mock 冒充硬件、不因旧代码类名或技术审查合同阻止正确重构。
- 复用真实 CAN/UDS/FLASH/DBC/KEY 硬件能力，不因修正 UI 或资源组织另造协议内核。
- 生产与工程复用相同硬件会话、TEST 执行器、FLASH 内核，但保留明确的业务运行来源与真实结果。
- 只在**真实测试运行事实全部可归档**时给出生产 PASS；没有数据或证据不得臆造。
- 区分四种完成状态：源码已提交、Windows 编译和启动、真实 USB/ECU/扫码枪/夹具联调、单台/批量报告与异常恢复验收。任何一种不自动代替另一种。
- 工程操作质量必须以新建—编辑—自动保存—调试—扫码生产—报告—关闭恢复的完整用户流程评价，而不是按单个按钮、静态检查、Commit、主观评分宣称通过。

当前源码复审记录：[`R1_REBUILD_IMPLEMENTATION_AUDIT_20261127.md`](HOST/docs/r1-ui-workbench/R1_REBUILD_IMPLEMENTATION_AUDIT_20261127.md)。
