# AutoTest · 当前项目管理唯一入口（R1）

## 2026-12-23 · 全新产品设计研究（当前优先入口）

**[两个软件的产品定义、整体操作、共享底层与场景演进](22_PRODUCT_DESIGN_AND_SCENARIO_EVOLUTION_20261223.md)**：依据负责人最新要求，从真实需求与工位事实出发重新研究工程调试、生产检测两个独立软件，底层共同。第二轮将初始 43 个场景深化为 58 个连续与复合场景，明确工程对象及一致保存、工具与 TEST 的共同动作、实际执行/调试、生产异常恢复、当次证据与场景影响关系；场景用于逐步增补、推翻和修正设计，不是固定待办或评分表。第三轮已进一步确定两软件完整 UI 操作候选（工程直接任务、按需组合观察与编辑、生产一屏连续检测及异常/详情路径），提出 .NET 10 C# 共享底层 + 两独立 WinForms 薄宿主/WebView2 + React/TypeScript/Vite 的首选验证路线、免费成熟组件边界、SQLite 工程事务及记录存储、设备和性能边界，以及可操作 UI 的整体迭代方式。首选研究路线不是最终界面/精确依赖版本冻结；**2.4 为研究端已经作出的首轮明确实施基线：两个软件的直接入口、默认工作布局、测试编辑、DBC/波形/烧录、生产流程、共用数据和技术；Luna 不自主改变产品设计，实际新增场景由研究端继续决策。**4.11/5.3 已继续确定各实际编辑区、步骤插入与参数、跨编辑器提交/返回、独立调试、采集/标准、以及生产主屏每个状态的具体操作反馈。**** 当前研究端已收到 UI 首屏候选截图的反馈，在 2.2 更新工作组织：取消“专业工具”专门分类与空工程首页，首次直接 CAN 收发、按工作内容组合界面；3.4 进一步确定工程从零搭建、边建边调的主路径与临时探索路径，不强制先准备资源；3.5 进一步重审自动测试组织，正式用例顺序即直接操作列表、按需提取/调用流程、DBC/烧录/波形就近编辑、采集记录/标准/判定/实际结果区分，取消“公共资源”门户；未核验候选源码/运行，不动产品源码。旧管理研究、过程和实现资料只用于事实/证据溯源，不从旧设计自动继承新的产品约束。

**[双软件可操作 UI 整体迭代与 Luna 实施要求](23_UI_ITERATION_AND_LUNA_HANDOFF_20261223.md)**：负责人最新方向为先做 UI、不急着接真实底层。明确两个独立可操作入口、共同 UI 合同、隔离演示数据及交互状态、工程/生产/跨软件连续路径、真实编辑/保存、场景反馈传播和实际交付纪律。4.1.1 已承接负责人候选首屏反馈；4.2 补充从空工程直接逐步构建、以及从临时调试接续的完整实际路径；4.2.1 按实际用例组织与波形闭环要求；依据 2.4、4.11、5.3 的具体产品设计决策，不再把产品交互/整体设计交给 Luna；第 4 章开头已统一下一轮实现主线（从空工程实际构建→编辑/调试与复用→采集/判定→同一工程生产检测→故障回看与变体），下一轮修正同一 UI 候选；研究端未核验候选提交/运行，不是正式底层、固件、设备或生产交付授权。首批以本地可操作 React 双入口为先，同一前端按需再包装 WebView2 试验宿主；不制作平行 UI、不评分、不自动推进底层。

本页下方 M2 正式目标/任务与接受状态继续有效；当前设计认识仅用于连续研究，不改变既有任务状态、不代表设计批准或新的实施授权。



## Project-AI-Sys M2 接入（2026-12-15）

**现行正式管理记录**：[`PROJECT_MANAGEMENT.json`](PROJECT_MANAGEMENT.json)，来源 `AutoTest/R1`，按 `project-ai-sys/management/1` 合法事件管理项目目标、C0～C7 工作和责任。现有 #81～#88 均以原编号关联，没有重复创建 Issue。固定框架版本为 [Project-AI-Sys main 固定版 @9c89cfe](https://github.com/ch3758134-prog/Project-AI-Sys/tree/9c89cfe898c074fe393bdc235bf1640a9e05b789)；这次按 Project-AI-Sys 唯一 `main` 的已核对版本更新接入，框架仍属未正式接受的研发候选，不能据此宣称 AutoTest 的本地工作台或硬件已完成验收。

**项目管理系统的三个直接数据入口：**[`PROJECT_MANAGEMENT.json`](PROJECT_MANAGEMENT.json) 是唯一正式目标、工作、授权与验收状态；[`PROJECT_STRUCTURE.json`](PROJECT_STRUCTURE.json) 将已有 C0～C7/#81～#88 和实际源码、资料关联为 8 个业务领域；[`PROJECT_VIEW.json`](PROJECT_VIEW.json) 是有来源的项目整体认识、当前差距与主要产出投影。结构与认识绝不替代管理状态或实物测试结论。

本目录 17～21 资料为既有源码审查、历史计划和验收证据，原文件保留且其中旧 SHA 与旧状态**不能**取代新管理记录和最新真实源码；GitHub 实际 `R1` HEAD 和 Windows/ECU 原始日志分别决定代码与实测事实。以后实际工作状态只追加 M2 事件；Issue 继续用于问题讨论与来源，不在 Issue、Markdown、JSON 三处重复编辑进度。登记本地 Desktop 项目时，仓库 `ch3758134-prog/AutoTest`、管理分支 `R1`、索引 `docs/project-management/current/README.md`，本机目录及硬件实测仍由负责人自行保管。

> 更新：2026-12-09（America/Los_Angeles） · 审查的实际 HOST 源码：`R1@d51e15a005ea59407488763929714e5fe36c6cd5`。**此目录记录当前计划，不代表已完成 Windows/ECU 验收。**

**历史实现及管理证据索引**（按需要回查，不是本轮新产品设计基线）：

1. [17 · 源码事实与成熟度](17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) — 当前权威分支、代码证据、成熟度 M2/5、NO-GO。
2. [18 · 全量收敛实施台账](18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md) — C0～C7、每阶段退出条件、代码与 UI 共改。
3. [19 · GitHub 治理和旧方案取代](19_R1_GITHUB_GOVERNANCE_20261209.md) — main/R1/PM 权威顺序、42 分支、14 历史 Draft、旧 Issue 分类。
4. [20 · Windows/ECU 验收证据](20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md) — 编译/界面/工位/报告的真实 PASS/NOT_RUN/NO-GO。
5. [21 · 完整 GitHub 资产清单](21_R1_GITHUB_COMPLETE_INVENTORY_20261209.md) — 42 分支、14 PR、全部普通 Issue、各源模块与重点大类。

**既有 M2 工作关联的 GitHub Issues（保持原任务状态）**：[81 治理](https://github.com/ch3758134-prog/AutoTest/issues/81) · [82 架构](https://github.com/ch3758134-prog/AutoTest/issues/82) · [83 工程资源](https://github.com/ch3758134-prog/AutoTest/issues/83) · [84 生产流程](https://github.com/ch3758134-prog/AutoTest/issues/84) · [85 记录归档](https://github.com/ch3758134-prog/AutoTest/issues/85) · [86 UI](https://github.com/ch3758134-prog/AutoTest/issues/86) · [87 专业工具](https://github.com/ch3758134-prog/AutoTest/issues/87) · [88 最终验收](https://github.com/ch3758134-prog/AutoTest/issues/88)。

**源代码权威**：[R1](https://github.com/ch3758134-prog/AutoTest/tree/R1)；**正式发布基线**：main（不可将旧 HEAD 冒充最新）；**历史管理研究**：[Project_Management](https://github.com/ch3758134-prog/AutoTest/tree/Project_Management/docs/project-management/current)。业务和硬件合同按用户最新确认与真实源码为准，旧资料继续留档。

