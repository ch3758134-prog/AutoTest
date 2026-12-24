# AutoTest · 当前项目管理唯一入口（R1）

> **2026-12-23 历史归档提示：本分支保留原管理文档及其历史结论，不再维护正式工作状态或当前设计。** 当前唯一研发及 M2 管理入口为 [AutoTest R1](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/project-management/current/README.md)；当前用户授权的全新双软件研究见 [产品设计与场景演进](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/project-management/current/22_PRODUCT_DESIGN_AND_SCENARIO_EVOLUTION_20261223.md)。下方旧“现行/唯一入口”等字样是当时原文，不能覆盖 R1 最新规则和此轮设计研究。不复制现行设计、不重复维护状态。

> 更新：2026-12-09（America/Los_Angeles） · 审查的实际 HOST 源码：`R1@d51e15a005ea59407488763929714e5fe36c6cd5`。**此目录记录当前计划，不代表已完成 Windows/ECU 验收。**

**先读这四份现行资料**，不从旧日期的 P0/G4 或 2026-11-19 R1 文件推断当前状态：

1. [17 · 源码事实与成熟度](17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) — 当前权威分支、代码证据、成熟度 M2/5、NO-GO。
2. [18 · 全量收敛实施台账](18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md) — C0～C7、每阶段退出条件、代码与 UI 共改。
3. [19 · GitHub 治理和旧方案取代](19_R1_GITHUB_GOVERNANCE_20261209.md) — main/R1/PM 权威顺序、42 分支、14 历史 Draft、旧 Issue 分类。
4. [20 · Windows/ECU 验收证据](20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md) — 编译/界面/工位/报告的真实 PASS/NOT_RUN/NO-GO。
5. [21 · 完整 GitHub 资产清单](21_R1_GITHUB_COMPLETE_INVENTORY_20261209.md) — 42 分支、14 PR、全部普通 Issue、各源模块与重点大类。

**活跃 GitHub Issues**：[81 治理](https://github.com/ch3758134-prog/AutoTest/issues/81) · [82 架构](https://github.com/ch3758134-prog/AutoTest/issues/82) · [83 工程资源](https://github.com/ch3758134-prog/AutoTest/issues/83) · [84 生产流程](https://github.com/ch3758134-prog/AutoTest/issues/84) · [85 记录归档](https://github.com/ch3758134-prog/AutoTest/issues/85) · [86 UI](https://github.com/ch3758134-prog/AutoTest/issues/86) · [87 专业工具](https://github.com/ch3758134-prog/AutoTest/issues/87) · [88 最终验收](https://github.com/ch3758134-prog/AutoTest/issues/88)。

**源代码权威**：[R1](https://github.com/ch3758134-prog/AutoTest/tree/R1)；**正式发布基线**：main（不可将旧 HEAD 冒充最新）；**历史管理研究**：[Project_Management](https://github.com/ch3758134-prog/AutoTest/tree/Project_Management/docs/project-management/current)。业务和硬件合同按用户最新确认与真实源码为准，旧资料继续留档。


---

## 2026-11-29 历史管理资料（保留以便追溯，不是当前实施状态）

**唯一现行业务入口｜负责人本轮逐项确认并直接授权整理 GitHub｜PROJECT MANAGEMENT ACTIVE**

本目录建立在本轮最新的实际业务确认之上，**取代** [current-20261121/](../current-20261121/README.md) 作为日常产品需求与专业交接的优先读取基线。旧 P0～G4、原 2026-11-21 基线、研究分支、Issue 和 PR 仍可追溯，但其中与新决定冲突的内容不能继续当作当前任务合同。**管理落档不等于 R1 编译/真机通过或生产安全授权。**

## 一页读懂新的产品合同
**AutoTest = 独立专业工具 + 可共享资源 + ECU 工程/自动测试 + 生产检测 + 数据与报告 + 真实硬件通信。** 这些体系互相复用而不从属。

- **工程**：一个 ECU 型号、一套当前生效 DBC、固件、生产 Flash 配置、一套有序 TEST 用例树；目录只是分类，只有具体用例有步骤/执行能力；工程编辑自动保存，模板默认填好且可改。
- **工具**：DBC、手动台架、UDS、独立烧录、波形均可无工程运行，可按各工具实际需要使用资源；工具配置不强制等同生产配置。
- **开发 TEST**：单步骤/单用例/勾选范围、流程控制、失败处理、关键数据提取；开发无需扫码或先生产烧录。
- **生产**：放 ECU→扫码校验型号/必要时确认切工程→自动夹紧→等待实体启动键→**每次完整检测重新烧录**→自动执行全部已启用用例→日志/报告→受控收尾释放→显示结果并等待下次扫码；正常无需鼠标。
- **记录**：完整 CAN 底本 + 测试日志 + 简明单台报告 + 独立批量报告。批次/复检统计及真实设备/波形的细节**仍待研究实测**。

## 阅读顺序
| 文件 | 问题 |
|---|---|
| [00 决策与旧结论取代](00_DECISIONS_AND_SUPERSESSION.md) | 用户到底确认了什么、旧 R1/SCAN 哪些结论失效 |
| [01 产品、工具、资源职责](01_PRODUCT_SYSTEM.md) | 三个体系与技术能力如何关系、不再以 TEST 附属工具 |
| [02 ECU 工程与 TEST 树](02_ECU_PROJECT_TEST.md) | 单型号工程、分类目录、用例、模板、自动保存 |
| [03 生产工位与扫码](03_PRODUCTION_STATION_AND_SCAN.md) | 夹具、实体键、每次前置烧录、扫码跨工程、停止 |
| [04 数据、日志与报告](04_RECORD_LOG_REPORT.md) | CAN 底本、关键测量、单台报告、批量报告 |
| [05 硬件/固件和资源事实](05_HARDWARE_AND_RESOURCES.md) | ECU/KEY CAN、IGN、夹具、主控/KEY_SIM 事实与不确定项 |
| [06 R1 差异与验收](06_R1_GAP_AND_ACCEPTANCE.md) | 现有代码保留什么、改变什么、Windows/ECU Gate |
| [07 专项任务交接](07_SPECIALIST_WORKPACKAGES.md) | SCAN×REPORT、FLASH、PROJECT/TEST、WAVE、DEVICE、UI 的实际任务 |
| [08 项目治理与工作台账](08_GOVERNANCE_AND_WORK_REGISTER.md) | 分支/PR、状态、待办、Project Control 区分 |
| [09 来源与未决问题](09_SOURCE_TRACEABILITY_AND_OPEN_DECISIONS.md) | 原历史来源、精确 HEAD 快照、仍需真实研究/用户决定的事项 |
| [10 工程结构唯一性与废止旧格式恢复](10_R1_CURRENT_SCHEMA_ONLY_20261129.md) | 2026-11-29 负责人要求的破坏性重构边界、R1 实施证据与后续管理禁令 |
| [11 R1 正式生产 + WAVE 全功能审查](11_R1_PRODUCTION_WAVE_SYSTEM_RELEASE_AUDIT_20261129.md) | f390c9bf 原始全链审查、P0/P1、算法与证据、准出门槛 |
| [12 R1 NO-GO 后持续整改与验收](12_R1_PRODUCTION_SOURCE_RECOVERY_AND_NEXT_GATES_20261129.md) | 524c0f2 的生产状态机/实体键/证据整改、遗留 P0 和现场准出 |
| [13 TEST 目录树 / 工程导航 / WAVE 标准准入](13_R1_TEST_TREE_WAVE_GROUP_UI_REBUILD_20261129.md) | R1 3d6dda0d 的六次源码整改，严格区分模型实现、WPF 构建和 ECU 真机证据 |
| [14 公共流程、工程资源引用与 WAVE 步骤证据](14_R1_FLOW_RESOURCE_WAVE_OCCURRENCE_20261129.md) | 公共流程复用接入真实 TEST、资源删除依赖核验、波形 StepOccurrence 同源，以及剩余准出阻断 |
| [15 生产检测操作终端专项整改](15_R1_PRODUCTION_OPERATOR_UI_20261129.md) | 真实 FLASH 字节进度、夹具/START、测试树、扫码失败、事件、报告操作，源码与实测准出边界 |
| [16 工程调试 → 用于生产 → 生产扫码全路径](16_R1_ENGINEERING_TO_PRODUCTION_JOURNEY_20261129.md) | 一份编辑工程、开发调试、主动固定生产版本与扫码标记、单次扫码产线执行；完整 UI 与 NO-GO 边界 |

## 必须遵守的管理纪律
1. **USER_CONFIRMED、DESIGN_PROPOSED、SOURCE_EXISTS、BUILD_VERIFIED、FIELD_VERIFIED、PRODUCT_ACCEPTED 分开登记。**
2. 源码开发先回读**实时** GitHub HEAD，不从旧管理 SHA 认作最新；一切烧录/物理接口须真实证据。
3. 新决定优先于冲突的旧 Issue/研究；但不因此清空已有实测的 CanTool/UDS/TEST/RECORD 技术资产。
4. `Project_Management` 仅作管理文档与通用管理工具源码；R1、main、固件和专项分支有独立写入边界。
5. SCAN+REPORT 的条码/批次/复检/固定报告、实体 START/STOP、硬件现场保留与完整 R1 准出范围仍有**未定项**，不借本次整理自行定稿。

**历史入口**：[上一轮 2026-11-21 系统整合基线](../current-20261121/README.md) ｜ [更早 P0/G3 原文](../new-baseline-20261112/) ｜ [通用管理工具](../../../tools/project-control-v2/README.md)。