# AutoTest 试验分支的决策与管理

仅适用于 `experiment/astra`。[研发规则](../../AGENTS.md)规定权限，[当前任务和证据](current/README.md)规定下一步。此页负责解释设计依据、如何纠错、如何与 R1 协作。日常执行不要求通读历史。

**当前决定（2026-12-22）。** 负责人确认独立 UI 产品研发路线。解除尚未获得体验认可的旧 UI 约束；保留 C#、业务对象、执行语义与真实设备边界。按 [D6](../r1/product-design/WEB_UI.md#d6)、[首版实建 UI 蓝图](../r1/product-design/UI_BLUEPRINT.md) 自上而下定案、[完整工作空间](../r1/product-design/UI_WORKFLOWS.md)、[V1～V5](current/UI_ITERATION.md) 实施 UI-0→UI-1，在不依赖 C# / Computer Use 的环境做出可完整操作的双端体验。之后负责人持续反馈，管理端分析共因、修订方案与任务，Luna 自主实施和验证。真实联调及 G1～G5 后续集中推进，继续保持 NO-GO。旧 S6 分批顺序仅为 Integration 参考。

## 一个问题由一处回答

| 层级 | 唯一维护位置与责任 | 后续研发直接怎么做 |
|---|---|---|
| L0 产品 | [产品定义](../r1/product-design/AUTOTEST_SYSTEM.md) · 项目管理端依据负责人确定的业务边界维护 | 确定角色、工作方式、成功结果和禁止动作，不根据现有菜单反推需求 |
| L1 架构 | [A01–A09](../r1/product-design/ARCHITECTURE.md) 和 [D1–D6](../r1/product-design/WEB_UI.md) · 项目管理端决定技术路线、对象、权限和接口 | 按已定边界实施，可跨项目重构。前端不另建执行、设备或记录系统 |
| L2 行为 | [工程与交互](../r1/product-design/ENGINEERING_TEST.md)、[工位与记录](../r1/product-design/STATION_RECORDS.md)、[设备与工具](../r1/product-design/DEVICE_TOOLS.md)、[界面行为](../r1/product-design/UI_WORKFLOWS.md)与[工具操作和调用](../r1/product-design/PROFESSIONAL_TOOLS_TEST.md) | E/P/T/H/U 定义业务。UX 定义可见行为与操作代价，UI_BLUEPRINT 确定第一版实际界面及操作路径。场景不因迁移自动通过 |
| L3 实施与回归 | [无桌面研发](current/UI_ITERATION.md) · Luna 或获授权的 Codex | 在同一工作树按阶段修改产品、运行检查、核对失败反例并推送。技术细节落在实现与回归中 |
| L4 进展与验收 | [接续页](current/README.md) · 研发更新分支证据，管理端复核决定，负责人验收实物与使用体验 | 同一处保留当前任务、实际产品提交、子条件证据、剩余缺口和下一项。G1～G5 分别判断 |

**项目内优先序。** 负责人最新明确决定优先，其后是本分支 AGENTS 的授权边界、L0 已确认产品要求、L1 统一架构和 L2 具体行为。L2 在其适用场景内细化上层规则。旧 UI 布局、前端实现、历史 HTML/PDF 与精确尺寸断言降为参考，最新 UI_BLUEPRINT（具体实现）、UI_WORKFLOWS（通用行为）与 V1～V5（治理）优先。已经确认的真实业务规则与保护仍受控。历史设计可用于追溯。当前实现只能说明做了什么，在特定输入下的运行证据才能说明表现如何。历史缺陷描述、发布日期、旧评分、测试总数都不能改变业务要求。

## 冲突与采用依据

下表给出取舍的来由。实际修改规则时只在对应章节维护完整语义。表内历史文件保留原始日期和当时分支，不重新激活其任务、权限或验证结论。

| 易反复的分歧 | 采用的决定与边界 | 历史依据或分歧来源 |
|---|---|---|
| 一个工程是否需要再做一套发布或生产配置 | [E1、E2](../r1/product-design/ENGINEERING_TEST.md#e1) 采用已保存工程与本机登记。TCF/TBC、额外 Recipe、二次用例选择不再参与新工程生产决策。保留旧资产，不能悄悄启用历史排除项 | [配置边界](../../docs/r1/product-integration/R1_MINIMAL_CONFIGURATION_BOUNDARY.md)、[集成合同](../../docs/r1/product-integration/R1_PRODUCT_INTEGRATION_CONTRACT.md)、[资源合同](../../docs/r1/AUTOTEST_EXECUTION_RESOURCE_CONTRACT_20261122.md) |
| 固定条码模板或从全部文件猜工程 | [P1](../r1/product-design/STATION_RECORDS.md#p1) 采用已绑定设备、原码、工程型号与客户标记、登记范围内唯一匹配。旧五字段模板与先选工程方式不再作为普遍前提 | [早期扫码预期](../../docs/r1/R1_PROJECT_BARCODE_EXPECTATION_20261123.md)、[后续业务复核](../../docs/project-management/current/17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) |
| 何时允许物理动作 | [P2、P3](../r1/product-design/STATION_RECORDS.md#p2) 采用后续明确顺序。扫码后只准备，独立 START 后进入压紧与 IGN。早期扫码即夹紧撤销。通信确认不证明机械互锁 | [早期蓝图映射](../../docs/r1/product-design/R1_D1_D2_BLUEPRINT_MAPPING_20261125.md)、[后续操作路径](../../HOST/docs/r1/R1_PRODUCT_INTERACTION_AUDIT_20261210.md)、[夹具约束](../../HOST/docs/r1/R1_STATION_AUTO_FIXTURE_EXECUTION_REBUILD_20261125.md) |
| 控制权与实体按键 | [P2](../r1/product-design/STATION_RECORDS.md#p2) 定义绿启动或恢复、黄暂停请求、红软件 STOP。与 KEY_SIM 分开。输入监听阶段的旧记录不能证明实际映射或现场保护 | [早期输入交接](../../docs/r1/R1_EXTERNAL_KEY_INPUT_USB_MANUAL_BENCH_20261126.md)、[分支既定约束](https://github.com/ch3758134-prog/AutoTest/blob/99c4454ee9e741b906697423a54d291dc575e4ad/docs/r1/product-design/AUTOTEST_SYSTEM.md) |
| 工位码率还是工程码率 | [T2](../r1/product-design/DEVICE_TOOLS.md#t2) 工位持有硬件、能力和本代实际配置。工程给出 ECU 目标。配置回读与实际总线测量分开 | [码率交接](../../docs/r1/ECU_CAN_BITRATE_FIRMWARE_HANDOFF.md)、[工程边界](../../docs/r1/product-integration/R1_MINIMAL_CONFIGURATION_BOUNDARY.md) |
| 用例结束是否一律清理 | [T2](../r1/product-design/DEVICE_TOOLS.md#t2) 普通调试不隐式停止周期与按键输出。生产受控收尾看 [P6](../r1/product-design/STATION_RECORDS.md#p6)。不重新引入 0x54/55 依赖 | [跨用例问题](../../HOST/docs/r1/R1_CAN_PERIODIC_CROSS_CASE_INCIDENT_20261125.md)、[生命周期](../../HOST/docs/r1/R1_DEVICE_STATE_AND_TEST_LIFECYCLE_20261202.md)、[USB 简化约定](../../HOST/docs/r1/R1_USB_CAN_PERIODIC_SIMPLE_20261202.md) |
| TEST 是否另绑 DBC 版本，实测怎样证明结论 | [H1](../r1/product-design/STATION_RECORDS.md#h1) 按本次冻结定义和实际发生验证，不强加重复的历史版本要求。不同发生或无因果关系的读数不能借用 | [生产误中断原例](../../HOST/docs/r1/R1_PRODUCTION_RESULT_CONTRACT_AUDIT_20261209.md)、[因果判定复核](../../docs/test-record/TR-02B_B01_CAUSAL_JUDGEMENT_FIX_20261119.md) |
| 条件、循环与多次调用 | [E3、E4](../r1/product-design/ENGINEERING_TEST.md#e3) 统一真实执行语义、数据缺失、作用域和跳过。工程试运行与生产不受临时勾选影响 | [IF 研究](../../HOST/docs/r1/R1_TEST_IF_FLOW_RESEARCH_20261125.md)、[SWITCH 记录](../../HOST/docs/r1/R1_TEST_SWITCH_FLOW_IMPLEMENTATION_20261125.md)、[连续执行](../../HOST/docs/r1/R1_P0_CONTINUOUS_PROJECT_TEST_IMPLEMENTATION_20261125.md) |
| 单路工作台和多路判定 | [T4](../r1/product-design/DEVICE_TOOLS.md#t4) 一次采集共享时间轴，整体比较可独立用。自动截取只产生候选区间。原迹、标准和判定证据分开 | [波形复审](../../HOST/docs/r1/R1_WAVE_WORKBENCH_FULL_PRODUCT_AUDIT_20261209.md) |
| 是否继续原生 UI 或操作桌面 | 新 [A07](../r1/product-design/ARCHITECTURE.md#已决定的取舍) 决定本地网页工作区。保留 WPF 宿主和已有业务回归。仅自建无头 Chromium 测试页面可接收浏览器内交互。禁止接管桌面、抓取桌面截图或自动打开产品窗口；仅允许独立无头页渲染检查 | [旧原生候选](https://github.com/ch3758134-prog/AutoTest/tree/8d0b0146ad78f4f6182d674d9a67511ff91c2f2c)、[早期选型](../../HOST/docs/r1/R1_PROFESSIONAL_WPF_COMPONENT_SELECTION_20261210.md)、[现行宿主决定](../r1/product-design/WEB_UI.md#d1) |

## 反馈与任务授权

负责人自由描述体验，无需提交截图或技术工单。管理端按 V5 将主观反馈和实际任务关联，复核共因/影响范围、业务语义与其他工作区，原地更新设计及 current/README，推送并回读后交 Luna。初始 UI 默认方案是研发假设，未接受的允许整体改变，不视为已批准架构。Luna 自主处理组件、布局实现、端口映射、检查和基础缺陷；不可擅自代填用户反馈或改变真实业务。每轮交一个可操作版本，保留已接受体验与变化理由。没有反馈明确记待体验。

## 哪些情况需要重新决定

| 新信息 | 谁直接处理 | 后续工作 |
|---|---|---|
| 已有规则明确，代码、测试或界面与其冲突 | Luna 核对真实入口和输入，修正最早出错的边界及同类使用者 | 保留正例和能分辨错误的反例。旧测试若固化错误行为，说明依据并替换，不能仅删断言 |
| 文档缺小细节，已有行为不违背约束 | Luna 沿用现有一致行为。多个实现可行时，依次选不丢数据、可回退、复用现有边界、操作步骤少者 | 用最小可复核改动验证，写在业务提交。无需等管理端批准 |
| 同类缺陷再出现 | Luna 对照历史反例，区分入口分叉、数据身份失效、约定空白、证据观察错位 | 可定的回归直接做。若仅补充现有规则的例子，在对应段落补一处。不得复制第二份规则 |
| 确有新证据推翻 A01–A09 或 D1–D6 前提、两个已确认目标互斥、需改变关键格式或判定含义 | 项目管理端集中复核，提出一个推荐决定。Luna 保持原合同并继续无关工作 | 接续点只记冲突场景、现有规则、最小反例、影响范围、建议及回退。经决定后更新原章节、消费者与受影响证据 |
| 涉及实际接线、硬件参数、未知实物条件、费用、外部发送、正式交付或合并 | 由负责人决定或安排验证。已有明确有效授权沿用 | 仅隔离依赖该条件的操作。恢复前有可核实的实物依据或明确授权 |

**管理端不需要常驻。** 仅在上述跨边界决策、反复出现且已有规则无法解释的系统性问题、负责人体验反馈或整体验收时集中介入。日常修复由研发在会话内连续推进。交接靠 Git 和记载的证据，不依赖模型记忆、特定模型名称、另购服务或持续运行的代理。

## 与正式 R1 的衔接

- 分支起点为 [R1@042d179d](https://github.com/ch3758134-prog/AutoTest/tree/042d179da9a2bd5d1653b4e246427dcd7b9bd407)。[原始管理入口](https://github.com/ch3758134-prog/AutoTest/blob/042d179da9a2bd5d1653b4e246427dcd7b9bd407/docs/project-management/current/README.md)、[实施登记](../../docs/project-management/current/18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md)、[治理映射](../../docs/project-management/current/19_R1_GITHUB_GOVERNANCE_20261209.md)、[验收台账](../../docs/project-management/current/20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md)与[历史清单](../../docs/project-management/current/21_R1_GITHUB_COMPLETE_INVENTORY_20261209.md)用于追溯。不得把其中的旧本机路径、仅 R1 写入、仅编译、本地逐屏验证或旧成熟度照搬到试验。
- 分支继承的 [M2](current/PROJECT_MANAGEMENT.json)、[结构](current/PROJECT_STRUCTURE.json)、[项目认识](current/PROJECT_VIEW.json) 属于 R1 的只读快照。正式状态以 [R1 当前记录](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/project-management/current/PROJECT_MANAGEMENT.json) 为准。试验不另建正式事件流，不修改这些文件、Issue、PR、其他分支或[固定版 Project-AI-Sys](https://github.com/ch3758134-prog/Project-AI-Sys/tree/9c89cfe898c074fe393bdc235bf1640a9e05b789)。
- 试验结果只能作为后续采纳的输入。C0～C6 各自接受后才具备 C7 联合验收的前置条件，试验不代签。若获准回迁，按下表选择受影响的业务差异、证据、未决项和回退条件，在目标版本复核。

| R1 工作 | 对应试验范围 |
|---|---|
| [#81](https://github.com/ch3758134-prog/AutoTest/issues/81) C0 治理 | 授权、设计来源、接续、版本与回退 |
| [#82](https://github.com/ch3758134-prog/AutoTest/issues/82) C1 生产架构 | A01–A06、E3/E4、P2～P6、H1 |
| [#83](https://github.com/ch3758134-prog/AutoTest/issues/83) C2 工程资源 | E1～E3、P1/P2、T1/T4 |
| [#84](https://github.com/ch3758134-prog/AutoTest/issues/84) C3 工位 | P1～P6、T2/T3 |
| [#85](https://github.com/ch3758134-prog/AutoTest/issues/85) C4 记录 | H1/H2、P4～P6、T1/T4 |
| [#86](https://github.com/ch3758134-prog/AutoTest/issues/86) C5 交互 | U1/U2 与各任务对应界面 |
| [#87](https://github.com/ch3758134-prog/AutoTest/issues/87) C6 专业工具 | T1～T4、E2/E4 |
| [#88](https://github.com/ch3758134-prog/AutoTest/issues/88) C7 联合验收 | 18 组完整任务及 G1～G5，含未完成项 |

