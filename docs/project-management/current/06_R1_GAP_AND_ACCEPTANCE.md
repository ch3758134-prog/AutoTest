# AutoTest｜R1 源码与新业务基线差异、交付和真机验收
**回读快照 2026-11-21｜main@ffb23f8c05ec4a64b82cd781db6357685d082c04｜R1@5f7a2cf42c1a30434431af18e2fb26741075ad2f**
**状态：SOURCE_CANDIDATE / WINDOWS_UNVERIFIED / FULL_PRODUCTION_FIELD_UNVERIFIED / RELEASE_NO-GO**

此 SHA 是检查时的快照，**不是动态最新值**。研发每次修改前先读 R1 当前 HEAD/PR/真实日志。现行用户业务决定见 [00](00_DECISIONS_AND_SUPERSESSION.md)，原 R1 Issue [#70](https://github.com/ch3758134-prog/AutoTest/issues/70) 的目标叙述已部分被取代。

## 2026-11-29 增量源码情况（不覆盖 11-21 历史快照）
R1 `69b3e2dd49d11c1366b714d18c2f4e458af7a3e0` 对 [D19 工程结构唯一性](10_R1_CURRENT_SCHEMA_ONLY_20261129.md) 已进行破坏性源码整改：删除旧格式 TEST 重建入口与对应服务、统一新建 ECU 工程的业务构造、在打开前校验 TEST 资源及引用、去掉加载时隐式修改资源 SHA/修订号、收紧持久化格式解析，附有回归测试源代码。本轮仅有 SOURCE_EXISTS 和局部 XAML 标签静态校验；**没有相同提交的 Windows Debug/Release、单元测试运行、WPF 操作或 ECU 实测**。用户本地截图中的旧 EXE 是否更新也需在实际运行后核对。

## 2026-11-29 开发→交付生产→扫码检测完整路径整改
已提交 [16 全路径操作认知、实际 UI 与源码差异](16_R1_ENGINEERING_TO_PRODUCTION_JOURNEY_20261129.md)：`R1@95aae027` 纠正原设计中“单纯切换生产页就自动把开发工程安装为生产版本”的隐式副作用，删除 `ProductionProjectCatalog.ImportAsync` 从内部 `EcuModelCode` 自动生成生产扫码标记路线的错误；工程师通过独立“当前工程用于生产”一次输入固定标记并安装、绑定版本，后续同项目更新沿用此前明确配置的标记。产线未匹配的扫码清除旧案例树，不显示旧 PASS 属于本次扫码；TEST 开发调试直达可运行选中范围的真实编辑器，不走生产扫码/强制 FLASH；同机不要求导出/再导入。追加 `R1@bc72b8e2` 路由回归测试**源码**。当前 HEAD 未在 Windows 编译、没有现场验收，RELEASE 继续 NO-GO。

## 2026-11-29 生产检测终端 UI 增量
见 [15 生产检测 UI 源码改造与验收边界](15_R1_PRODUCTION_OPERATOR_UI_20261129.md)。R1 已连续提交 `654e2e13`、`ecdae2a4`，主页面以实际 ECU 完整编号、匹配工程、左侧 TEST 步骤、右侧夹具/实体 START/FLASH/TEST/报告为唯一生产任务；接入 HardwareConnectionService 实际 FLASH_PROGRESS 传输/验证字节数和现场事件，显示单独 TEST 已完成数；公共流程步骤树与运行展开一致。扫码匹配失败不得借上一台 PASS 误导。**仍无当次 Windows Build、截图、GPIO/ECU/FLASH 真机日志和最终验收，RELEASE NO-GO。**

## 2026-11-29 公共流程与 WAVE 执行实例增量
已追加 [14 公共流程运行、工程资源闭包与 WAVE StepOccurrence](14_R1_FLOW_RESOURCE_WAVE_OCCURRENCE_20261129.md)：R1 `dea877b6`、`3be3ea5a`、`3a35b255` 实际源码提交。无参数公共流程固定版本/SHA 后展开至唯一真实 TEST 解释器；配置中仍被调用的用例、流程、DBC、固件、波形资源在移除前拒绝；波形真实 Capture 与 Comparison 记录 RunId、StepId、StepOccurrenceId，RECORD 归档核对真实 StepFact。**这只是 SOURCE_COMMITTED，尚无 Windows Build 或 ECU/硬件 PASS。** 参数化公共流程、多信号联合判定、生产故障策略、端到端报告和现场验证仍阻断 RELEASE_GO。

## 2026-11-29 TEST 树与 WAVE 继续整改
已增加 [13 TEST、工程树、实体键快照与 WAVE 多路标准后续源码审查](13_R1_TEST_TREE_WAVE_GROUP_UI_REBUILD_20261129.md)。最新静态读取 R1 `3d6dda0df8ce3fd18f8ffe656da55393713a4e46`：TEST Schema 5 实现真实多级目录/正式顺序与永久 Enabled、工程主导航与用户实际的 ProjectExplorer 使用同一树（搜索高亮而非过滤），波形多路标准要求共同真实观测区间，外部 KEY 初始化竞态收敛。**无同 HEAD Windows BUILD/单测执行/真机证明，仍 NO-GO。** WAVE 跨信号联合时间判定和公共流程真实调用尚未完成。

## 2026-11-29 后续源码整改（最新动态源代码基线仍须实时读取）
[12 生产与 WAVE 持续整改记录](12_R1_PRODUCTION_SOURCE_RECOVERY_AND_NEXT_GATES_20261129.md) 已记录从 `R1@f390c9bf` 到 `R1@524c0f2` 六次源码提交：扫码后进入装夹、实体 START/STOP 门禁、夹具配置不可静默失配、父 JSON/HTML 双文件终态 marker、WAVE TEST RunId 绑定、TEST 永久 Enabled 与临时 RunSelected 分离、异常夹具跨重启锁定及工位实际核查恢复。**这些是 SOURCE_COMMITTED，而非 BUILD_PASS 或 FIELD_PASS；TEST 分类目录树、真实波形时序/多信号联合判据、整机运行实证仍阻断准出，最新裁决 NO-GO。**

## 2026-11-29 最新正式生产/WAVE 全链结论
参见 [11 全功能审查](11_R1_PRODUCTION_WAVE_SYSTEM_RELEASE_AUDIT_20261129.md)，基线 `R1@f390c9bfa943d208593a073f83149e5efb8b77bc`：**NO-GO**。P0：扫码→夹具→实体 START 顺序尚未接好，实体 STOP 未进入生产，夹具固定真实计划忽略部分公开配置字段，TEST 唯一有序 Packages 缺目录/永久 Enabled，最终生产 HTML/JSON 提交次序存在孤儿 PASS 报告风险。WAVE 具备真实 DBC 多路采集、分路比较器、质量门禁、参考 SHA 和记录验证源码，但 HostArrival 不能证明精密时间、正式多路联合判定与真实 ECU 正反例仍待证明。已明确区分代码事实与 Windows/ECU 验收；不得将此前源码提交自动写成 BUILD/FIELD PASS。

## 1. 不要把“以前代码做过”当作“现在业务符合”
| 子系统 | R1 已有或已有局部真实证据 | 与新方向的差距 | 验证门槛 |
|---|---|---|---|
| HOST Shell/UI | WPF 工程树、TEST Inspector、台架/DBC/部分工具独立窗口、浅色局部改造源码 | 工程师/生产双工作区，专业工具无工程运行、生命周期/编辑恢复、全部操作无重复弹窗 | Windows Debug/Release、WPF 操作全路径与退出 |
| PROJECT | ProjectWorkspace/资源 Revision/SHA、部分自动保存/测试选择 | 一个型号唯一当前资源/TEST 树、分类目录、树序、模板、草稿恢复/复制迁移和无工程工具 | 文件创建/编辑/重启/故障恢复、树/引用测试 |
| TEST | RealRunCoordinator/RealTestWorkbenchService、Prepare/Test/Cleanup、StepOccurrence、单步/用例/勾选范围候选 | 生产全部 Enabled、失败后继续/停止由用例逻辑控制、未接线步骤能力显式限制、Flash 与生产前置解耦 | 正常、FAIL、超时、STOP/断连、真实 CAN/KEY/DBC |
| FLASH/UDS | HydEPB 特定独立 FlashLab 真实烧录曾成功；R1 ConfiguredRealTestFlashPort/CanToolFlashJob 有源码 | 原生工程 Profile 不依赖 XML；生产每次必烧/前置独立阶段；独立工具参数与生产配置区分；软件版号后验 | CanTool 字段完整映射、Windows、真实多轮正常/失败烧录 |
| SCAN/Production | R1 ScanRecipeDraft/UT1/正则、扫描匹配、应用 TEST 用例选择等候选 | 多层 Recipe 与新业务冲突；真实扫码型号核对/跨工程、夹具、等待实体键、自动 Flash+TEST、自动归档未闭环 | 真扫描枪 + 工位 + ECU，全链不同型号/连扫/失败 |
| RECORD | RealTestRecordSession、SQLite、HTML/JSON/CSV、原始证据与同 Occurrence 判定代码 | CAN 完整底本与质量、TEST 关键数据提取、简洁单台报告、批量统计/报告、失败可追溯 | 真运行 RunId→Evidence→报告回读、失败/丢帧/断电 |
| WAVE | CAN/DBC 时间序列、比较器及部分 TEST/RECORD 接入 | 多信号真实采集/参考准入、离散信号算法误判、入库证据类型冲突、实际时间质量 | 同一真实信号 PASS/FAIL/缺失，参考/源 SHA 与质量门禁 |
| DEVICE/HW | 现有主控 USB/CAN/IGN/夹具接口，0x42/0x43 候选 | 真实工位启动/停止按键和机械到位证据，异常状态、设备实际 FW 版本 | 原理图、Keil/CodeWarrior、实物输入/输出测试 |

### 已知 R1 文档不能被误读
- [R1 产品准出复审](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/r1/R1_06_PRODUCT_RELEASE_READINESS_REVIEW_20261121.md) 结论 **NO-GO** 对应其检查 SHA；后续代码修复不自动改变该报告的当时事实。
- [R1 全系统整改源码候选](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/r1/R1_07_SYSTEM_WIDE_PRODUCT_REMEDIATION_20261121.md) 有源码提交，但没有相同 SHA 的 Windows/WPF/真实 ECU 完整证明。
- [R1 SCAN×FLASH 接入](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/r1-scan/R1_SCAN_FLASH_CONFIG_INTEGRATION_20261121.md) 仍使用 ScanRecipe 选择资源和 TEST Flash Step 的 JobFingerprint；其实现不能自动代表新生产流程。
- PR #65 的 TEST-RECORD B-01/C-01 静态复审部分通过，但仍为 Draft；R1 有相关接线候选，不等于 PR 正式合并/现场通过。
- 实物 FlashLab 对特定 HydEPB 成功，不等于迁移后的生产 Flash 或该型号全部版本验证通过。

## 2. 源码迁移的原则与最小改动顺序
**A. 先做差异、保留价值：** 罗列 `ScanRecipePreparationService`、`ProjectScanMatcher`、`ConfiguredRealTestFlashPort.FreezeJobs`、`RealTestWorkbenchService`、`TestProjectWorkbenchViewModel`、`ProductionWorkflow`、`RealTestRecordSession` 等代码真实调用关系。标记可复用后端、与业务冲突的入口、兼容旧工程/数据的转换点。避免直接清空此前 FLASH 真实成果。

**B. PROJECT/TEST 先稳定：** 分类目录→唯一有序 TEST 树、编辑草稿与自动保存、直接 KEY/CAN/DBC/公共流程、失败后的可编辑控制、真实证据。开发调试无需依赖扫描枪/Production。

**C. FLASH/SCAN/工位新增生产编排：** 产品上不要再将 Flash 配成普通 TEST Step 必需项；生产先读取型号工程的一份原生 Flash Profile/固件，真实夹具/按钮条件满足后调用共用 Flash 后端，成功再调用同一 TEST 执行器。停止和失败收尾显式、安全可验证。旧程序/Report 外键引用迁移需保留历史。

**D. REPORT/WAVE 补闭环：** Run/Inspection/FlashAttempt/CaseAttempt/StepOccurrence/CAN 原始附件/WAVE 证据同源；先证成实际单台报告，再研究批量统计。WaveComparison 证据类型冲突及时间质量必须审查，不可伪 PASS。

**E. UI 工具真正独立：** 无工程可启动、独立文件与当前工程资源按工具各自需求使用；生产无鼠标主路径，扫码/按钮可见状态，工具退出和 USB 释放统一。

## 3. R1 交付范围暂不替用户选择
负责人没有确认“R1 必须立即做到完整扫码-夹具-实体按钮-烧录-TEST-批量报告”还是“先验工程师完整 TEST/FLASH/RECORD 技术底座再增量生产”作为当前版本准出要求。**不得把本管理文档的业务目标擅自改成 R1 首版版本承诺。** R1 仍需推进已有真实 TEST/FLASH/RECORD 实测，而不是等待 SCAN/REPORT 全量研究才修基础运行缺陷。建议对每个能力分别标记工程师可用、生产就绪、正式验收等级。

## 4. 四类证据门禁
1. **SOURCE_EXISTS**：文件/入口/实际调用存在，精确 SHA；静态审查不得直接写测试通过。
2. **BUILD_VERIFIED**：同一 HEAD 的 Windows Restore、Debug+Release Build、全量相关测试、WPF 运行；FW 需另给 Keil/CodeWarrior 结果。
3. **FIELD_VERIFIED_EXACT_CASE**：真实 ECU、主控/KEY 固件、扫码枪/夹具/按钮、CAN TX/RX、烧录日志、测量值、报告路径和明确 RunId 共同证明对应具体场景。
4. **PRODUCT_RELEASE_PASS**：必须相应工作区/功能验收满足、异常与恢复受测，且用户明确认可；一个历史真实 Flash 成功不构成整个 R1 准出。

## 5. 最短闭环场景建议（按现有证据推进而非空想）
- **工程师场景**：新建/打开 ECU 工程→修改 DBC/TEST 自动保存→独立手动台架发 CAN/KEY→实际 DBC 信号正反判定→保存步骤日志/原始 CAN/单次结果→关闭再重开完全恢复。
- **Flash 场景**：配置 CanTool XML 参数的原生界面→选当前固件/安全算法→独立工具正常烧录并记录进度/CAN/UDS→与生产 Profile 的关系清楚，真实 ECU 结果可查。
- **生产场景（待现场条件）**：放 DUT→扫码型号核对→夹具压紧→实体启动→本次 Flash→TEST 全部已启用用例→记录/报告→结果保持/下一扫码；必须覆盖异型号、正在运行中误扫、烧录失败、STOP、重复编号。
- **报告场景**：一台 PASS、一台功能 FAIL、一台烧录 FAIL、同号复测，逐条证明 CAN 底本/关键测量/单次报告与批量统计不混数。

## 6. 必须保持的现实风险
真实设备 USB ACK 不等于 ECU 响应；0x43 读回不等于测速；夹具 GPIO 值不等于机械夹紧；APP 50 03 不等于目标软件版本；CAN/DBC/WAVE 数据丢失不得记正式 PASS。用户先前纠正过“把所有 UI 错误都等同电气危险”这类过度设计：设备保护必须依据**真实物理状态与动作权限**分级，不能为管理上的“安全”编造硬件事实。

## 7. 新业务对 Issue 的影响
[#70](https://github.com/ch3758134-prog/AutoTest/issues/70) 旧文仍以 TEST Flash 步骤及人工启动为中心；[#72](https://github.com/ch3758134-prog/AutoTest/issues/72) 旧文偏向多层扫描配方和扫码后确认。必须从本管理基线读取最新用户决定；旧工作单代码候选仍可保留，**实施顺序和业务验收须做迁移评审**。