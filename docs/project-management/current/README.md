# AutoTest · 当前项目管理唯一入口（R1）


## Project-AI-Sys M2 接入（2026-12-15）

**现行正式管理记录**：[`PROJECT_MANAGEMENT.json`](PROJECT_MANAGEMENT.json)，来源 `AutoTest/R1`，按 `project-ai-sys/management/1` 合法事件管理项目目标、C0～C7 工作和责任。现有 #81～#88 均以原编号关联，没有重复创建 Issue。固定框架版本为 [Project-AI-Sys main 固定版 @9c89cfe](https://github.com/ch3758134-prog/Project-AI-Sys/tree/9c89cfe898c074fe393bdc235bf1640a9e05b789)；这次按 Project-AI-Sys 唯一 `main` 的已核对版本更新接入，框架仍属未正式接受的研发候选，不能据此宣称 AutoTest 的本地工作台或硬件已完成验收。

**项目管理系统的三个直接数据入口：**[`PROJECT_MANAGEMENT.json`](PROJECT_MANAGEMENT.json) 是唯一正式目标、工作、授权与验收状态；[`PROJECT_STRUCTURE.json`](PROJECT_STRUCTURE.json) 将已有 C0～C7/#81～#88 和实际源码、资料关联为 8 个业务领域；[`PROJECT_VIEW.json`](PROJECT_VIEW.json) 是有来源的项目整体认识、当前差距与主要产出投影。结构与认识绝不替代管理状态或实物测试结论。

本目录 17～21 资料为既有源码审查、历史计划和验收证据，原文件保留且其中旧 SHA 与旧状态**不能**取代新管理记录和最新真实源码；GitHub 实际 `R1` HEAD 和 Windows/ECU 原始日志分别决定代码与实测事实。以后实际工作状态只追加 M2 事件；Issue 继续用于问题讨论与来源，不在 Issue、Markdown、JSON 三处重复编辑进度。登记本地 Desktop 项目时，仓库 `ch3758134-prog/AutoTest`、管理分支 `R1`、索引 `docs/project-management/current/README.md`，本机目录及硬件实测仍由负责人自行保管。

> 更新：2026-12-09（America/Los_Angeles） · 审查的实际 HOST 源码：`R1@d51e15a005ea59407488763929714e5fe36c6cd5`。**此目录记录当前计划，不代表已完成 Windows/ECU 验收。**

**先读这四份现行资料**，不从旧日期的 P0/G4 或 2026-11-19 R1 文件推断当前状态：

1. [17 · 源码事实与成熟度](17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) — 当前权威分支、代码证据、成熟度 M2/5、NO-GO。
2. [18 · 全量收敛实施台账](18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md) — C0～C7、每阶段退出条件、代码与 UI 共改。
3. [19 · GitHub 治理和旧方案取代](19_R1_GITHUB_GOVERNANCE_20261209.md) — main/R1/PM 权威顺序、42 分支、14 历史 Draft、旧 Issue 分类。
4. [20 · Windows/ECU 验收证据](20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md) — 编译/界面/工位/报告的真实 PASS/NOT_RUN/NO-GO。
5. [21 · 完整 GitHub 资产清单](21_R1_GITHUB_COMPLETE_INVENTORY_20261209.md) — 42 分支、14 PR、全部普通 Issue、各源模块与重点大类。

**活跃 GitHub Issues**：[81 治理](https://github.com/ch3758134-prog/AutoTest/issues/81) · [82 架构](https://github.com/ch3758134-prog/AutoTest/issues/82) · [83 工程资源](https://github.com/ch3758134-prog/AutoTest/issues/83) · [84 生产流程](https://github.com/ch3758134-prog/AutoTest/issues/84) · [85 记录归档](https://github.com/ch3758134-prog/AutoTest/issues/85) · [86 UI](https://github.com/ch3758134-prog/AutoTest/issues/86) · [87 专业工具](https://github.com/ch3758134-prog/AutoTest/issues/87) · [88 最终验收](https://github.com/ch3758134-prog/AutoTest/issues/88)。

**源代码权威**：[R1](https://github.com/ch3758134-prog/AutoTest/tree/R1)；**正式发布基线**：main（不可将旧 HEAD 冒充最新）；**历史管理研究**：[Project_Management](https://github.com/ch3758134-prog/AutoTest/tree/Project_Management/docs/project-management/current)。业务和硬件合同按用户最新确认与真实源码为准，旧资料继续留档。

