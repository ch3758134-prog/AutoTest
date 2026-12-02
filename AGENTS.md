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
- **TEST 操作定义唯一来源**：`AutoTest.Testing.Authoring.StepDescriptorCatalog` 同时定义节点结构、参数类型/默认值、真实执行能力和用户动作元数据；Desktop 的步骤选择器、编辑器和显示名称只能从它投影。禁止再维护独立步骤数组、独立可执行白名单或第二套默认值表。TEST 的 MCU 周期 CAN、KEY_SIM 最后状态和相关环境状态不得因普通用例结束自动复位；周期 CAN 即使在独立用例和工程连续调试正常结束后仍由 MCU 保持，直到显式 STOP、配置的到时停止、设备 USB 断开。正式生产整台 ECU 流程结束时明确停止 MCU 周期发送后再释放夹具；工程局部调试只改变运行范围。
- 扫码标记仅绑定**稳定 ECU 工程 ID 及所在位置**，不绑定 SHA、文件修订、工程包、HEX 或第二套 TEST。工程师自己判断何时可用于生产；工程编辑自动保存后下一台自然使用同一个工程的新保存内容，正在运行的操作不被编辑器变化改写。
- 生产首页可直接打开保存的工程；工程开发中的当前工程可直接带入生产，无发布、安装、调试完成、审批状态；`.atpkg` 仅在换电脑时作为工程文件传递，正常生产不依赖它。
- 新扫码标记可在工位设置提前关联，或选中某 ECU 工程后首次真实扫码确认一次。已有标记始终匹配它原来的工程，不能因刚选择另一工程被覆盖。完整扫码编号原样记录。
- **R1 最终用户确认的生产工艺（2026-11-30）**：扫码取得完整 ECU 编号 → 按型号标记匹配稳定 ECU 工程及其已保存 TEST、DBC、波形、公共流程、原生 FLASH/固件、CAN 波特率 → **仅等待 START，不操作夹具或 IGN** → 实体 KEY 或界面 START（只接受一次，记录真实来源）→ 两夹具压紧 → **IGN ON** → IGN 后真实收到 ECU CAN1 新帧作为用户确定的夹具功能就绪判据（并非机械到位证明）→ 每台都执行原生 FLASH → 完整有序 TEST → IGN OFF → 受控释放夹具 → 单台真实 Inspection 和报告。任何旧“扫码就压紧、夹紧后再等待 START”工艺立即废弃。已接线 STOP 生效，未接线可用界面控制。
- **2026-12-02 设备状态保持与 TEST 生命周期最终裁决（优先于旧 Cleanup 规则）：** [`R1_DEVICE_STATE_AND_TEST_LIFECYCLE_20261202.md`](HOST/docs/r1/R1_DEVICE_STATE_AND_TEST_LIFECYCLE_20261202.md)。MCU 周期 CAN、KEY_SIM、IGN 等持续输出由明确命令改变；普通 TEST/调试结束、错误、取消、手动台架窗口关闭、工程切换都不自动复位。TEST 的用户 Cleanup 阶段只作为**正常流程中显式可见的“后续操作”**执行，不再在异常 finally 中强制执行。软件 Cleanup/Dispose 只释放订阅、文件、采集与本次写入许可；工程“停止执行”不等于“停止周期 CAN”。生产完整工位流程另行执行明确收尾；主控看门狗与 USB 断连按固件自身处理，不添加第二套上位机自动恢复系统。手动台架与 TEST 必须复用同一个 MCU 自主周期发送服务，**不能复活 Windows 周期 0x40 发送循环**。
- **2026-12-01 P0 MCU 周期 CAN 架构裁决：** TEST 周期报文由主控板固件的 `0x50` 配表、`0x51` 启动执行，禁止恢复 Windows 定时 `0x40` 循环；必须使用 `0x53` 状态、`0x54` 真实帧表和 `0x55` MCU EAL 发送结果计数回读。用例结束不停止，单条/全部显式停止对应 0x50 原子减表/0x52；保留 USB 断连安全停发。周期 20～60000ms，最多8条。**主控 Keil 烧录、HOST Windows 编译和独立 CAN 分析仪实测均未完成，不能宣称真实闭环通过。** 详见 [`R1_MCU_PERIODIC_CAN_ARCHITECTURE_20261201.md`](HOST/docs/r1/R1_MCU_PERIODIC_CAN_ARCHITECTURE_20261201.md)。
- **2026-12-01 现场确认：生产工位实体 KEY1 为绿色按钮（START/RESUME），KEY2 为黄色按钮（PAUSE），KEY3 为红色按钮（STOP/软件中止）**。这三个 KEY 是主控板的外部实体输入，与 KEY_SIM 的 20 个模拟按键无关。上位机工位配置按 `MCU:KEY1 / MCU:KEY2 / MCU:KEY3` 固定映射，不再作为待识别颜色或随产品调整的可选参数。红色 STOP 通过软件发起中止及受控收尾，**不等于独立硬件安全急停**；按键 USB 事件、电平极性及实体动作响应仍需现场联调验证。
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
