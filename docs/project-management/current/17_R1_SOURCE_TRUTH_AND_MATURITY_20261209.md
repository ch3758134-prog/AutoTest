# AutoTest R1 · 当前源码事实、成熟度与准出判断
> 维护时间：2026-12-09（America/Los_Angeles）。首次审计的真实源码快照为 `R1@d51e15a005ea59407488763929714e5fe36c6cd5`（GitHub 提交时间 2026-12-10 02:51 UTC）。本页的结论只适用于明确列出的源码快照，不能自动代表之后的提交、用户本地 `F:\AutoTest\Host`，也不是 Windows/现场验收报告。
>
> **判定：研发源码候选（整体 M2/5）；正式生产放行 NO-GO。** M2 是工程管理的证据等级，不是编译测试通过率、代码覆盖率或主观的“完成百分比”。

## 1. 哪些事实可确认，哪些尚不成立

| 证据对象 | 本次可确认的事实 | 不能推出的结论 |
|---|---|---|
| GitHub 仓库 | `ch3758134-prog/AutoTest`，默认 `main@ffb23f8c05ec4a64b82cd781db6357685d082c04`；唯一活跃 HOST 研发分支 `R1@d51e15a` | 默认 main 即最新 HOST，或 R1 已受控合入 main |
| 管理分支 | `Project_Management@42c4779c543f1067a9ac0ee732be0abcf359b6fa`，11 月 29 日基线 | 旧 `current/`、Issue #70/#71/#72 与 12 月源码一致 |
| 源码目录 | R1 有 11 个 `HOST/src/AutoTest.*` 工程；约 355 个 C# 源文件、59 个 XAML、149 个 C# 测试文件（快照统计） | 全部文件逐行审查、全部测试通过或 GUI 无遮挡 |
| 真实产物 | 两个正式项目 `AutoTest.Desktop`、`AutoTest.Production`，已写有 `HOST/验收R1.cmd` 与 `verify-release.ps1` | 本 SHA 的 Windows Restore/Release/Test/启动已执行 |
| 现场证据 | 用户在多轮讨论中反馈 CAN 监视、波形采集、生产界面等实际操作问题；这些反馈是缺陷依据 | 本 SHA 的完整扫码→装夹→IGN→烧录→TEST→归档及各失败路径已经通过 |
| 本地工作树 | 用户指定 `F:\AutoTest\Host` 作为本地同步、Release、验收目录 | GitHub 可证明该磁盘现有内容与 R1 完全一致 |

**管理约束**：`SOURCE_EXISTS`、`STATIC_REVIEWED`、`WINDOWS_BUILD_VERIFIED`、`WINDOWS_UI_VERIFIED`、`ECU_FIELD_VERIFIED`、`PRODUCT_ACCEPTED` 分开登记；缺证据一律 NOT_RUN，不得隐性升级。

## 2. 产品目标与不可变业务合同

- 单 PC 单工位，首个 DUT 为 EPB；离线 Windows，工程调试和生产检测为两个 EXE。
- 一个 ECU 型号对应一个正式工程，唯一 DBC、TEST 项目/用例顺序、FLASH 配置和关联资源；TEST 是工程正式执行树，不是第二个生产方案。工程可创建、编辑、自动保存；资源库为可复用定义，不覆盖工程实际选用的副本。
- 专业工具包括 CAN 监视/发送/回放、DBC 编辑与解码、UDS 连续序列、FLASH、波形标准采集管理与判定、手动台架；工具不自动生成虚假的测试结果。
- 生产闭环：一次扫码→唯一工程自动匹配→准备→实体 START/夹具→IGN→收到 ECU CAN 作为通信确认→前置烧录→所有正式有效 TEST→收尾→记录与报告。扫码完整编号保留，不把固定分隔符/日期/流水号想象成唯一法定格式。
- 停止、超时、无数据、功能 FAIL、设备断连、归档失败必须指明阶段、用例、步骤、原因和最终工位状态；无完整真实证据不显示 PASS。
- USB 主控、CAN 通道映射、KEY_SIM 20 Key 组合、CAN 周期 0x50～0x53、夹具/IGN/实体 START/PAUSE/STOP 语义属于现有硬件边界；**未经确认不改固件或主控交互**。

## 3. 本轮基于实际源码的成熟度评估（五级量表）

量表：M0 无业务实现；M1 局部设计/原型；**M2 有实际工程代码与测试候选，但缺本 SHA Windows/完整现场证明**；M3 同 SHA Release、自动测试、核心 GUI 操作可复核；M4 全链实体 ECU 的正反例和异常场景通过；M5 连续生产稳定性、追溯、维护、发布准出得到正式接受。

| 维度 | 审查等级 | 源码依据与仍欠缺的证据 |
|---|---:|---|
| 功能广度 | M2 | CAN、DBC、TEST、UDS、FLASH、Wave、记录和生产都有实代码；不能把“有模块”认定为可交付 |
| 工程/TEST/资源 | M2 | `ProjectWorkspaceService`、`LocalResourceLibrary`；TEST 正式树已实现，但资源库可复用类型主要为 DBC、TEST、公共流程、标准波形，FLASH 仍与之分离，编辑体验未全部贯通 |
| CAN/DBC/设备调试 | M2 + 部分历史现场反馈 | 真实 USB/CAN 服务和监视 UI 存在，用户曾实测接收；整套发送、DBC、周期保持及设备故障路径仍需同 SHA 现场复核 |
| TEST 运行/流程 | M2 | `RealRunCoordinator`、`RealTestWorkbenchService`、正式 RunId/StepFact 存在；跨用例执行、停止和异常对账需要端到端验证 |
| FLASH/UDS | M2 | 独立专业工具及测试端口已有，真实烧录字节 ACK 进度绑定源码已接入；实际 ECU 的多路径成功/失败和 APP 后验仍缺本 SHA 完整证据 |
| WAVE/判定 | M2 | 标准波形、采集、自动截取及比较器已实现；用户反馈过采样有效但判定无数据、资源修订阻断，须用实际 CAN/DBC 原始证据复核 |
| 生产检测 | M2 / **NO-GO** | 已有单工位入口、扫码、实时步骤列表、FLASH 进度和归档；完整编排仍在约 1,977 行 `AutomaticTestHomeViewModel.Run.cs` 中，类型化状态尚未成为唯一执行事实 |
| 记录/归档 | M2 | 已将 TEST SQLite/artifacts/报告移向统一数据目录，并修复 ZIP/波形证据根目录混用；缺文件级完整性和跨根历史的 Windows 验证 |
| WPF 视觉/交互 | M2 | 全局表格样式、CAN 表头及中文度量测试已新增；仍有固定尺寸、重复内容、内部开发术语、DPI/长文本的实际显示风险 |
| 软件架构可维护性 | M1～M2 | `AutoTest.Production.csproj` **直接引用 Desktop.csproj**，Application 未拥有完整编排；大 ViewModel 混合设备/流程/呈现；不宜继续靠页面内修补 |
| 验证/发布成熟度 | **M1** | Windows 一键门禁已写好，但本次无运行结果、无对应 SHA 的两个 EXE 校验、无 GUI/实体台架报告 |
| GitHub 项目管理（更新前） | **M1** | 42 分支、14 开放旧 Draft PR、23 旧开放 Issue；管理 `current` 基线停止于 11 月末，源码 12 月持续变更 |

**综合判断**：原型/模块验证阶段已过，处于**多功能集成源码候选阶段 M2**；距离“成熟 ECU 出厂软件”还有架构、UI、完整证据与交付门禁的系统性差距。不能按“功能已经看起来很多”给出 80%～90% 的无依据完成率。

## 4. 主要根因（按系统影响排序）

1. **权威对象与入口不一**：工程名、TEST 资源名、执行树、源码文档、工位项目映射分别存在；UI 曾把 TEST 资源名误作另一个工程标题。
2. **业务权力位于 UI**：生产服务项目仍依赖整个 Desktop；真机流程在页面 ViewModel 中，UI 事件字符串/状态难以证明终局。
3. **操作与数据双路径**：外层生产归档与内部 TEST 记录曾各存不同路径；改一层不检查全链会让 ZIP 无法完整归档。当前修复是源码候选，仍需文件验证。
4. **公共 UI 缺可执行质量标准**：中文表头裁切、长标签、鼠标滚轮、布局空间利用、弹窗操作等靠用户截图驱动。
5. **工程治理与证据倒挂**：大量更新在 R1 代码，旧“当前文档”、研究分支/PR 和 Issue 没有同步退役；存在已删除 API 仍被测试引用的问题。
6. **复杂性累积**：历史 Revision/SHA 机制既用于必要并发/完整性，也混进普通用户的编辑和操作提示，造成额外阻断与解释负担；应按真实必要性逐条裁剪而非全面禁用数据校验。

## 5. 准出结论和下一步

- **现在不能判定 R1 可正式生产放行**，即使最近代码提交及静态检查持续推进。
- 项目管理重建工作包：[C0 #81](https://github.com/ch3758134-prog/AutoTest/issues/81)、[C1 #82](https://github.com/ch3758134-prog/AutoTest/issues/82)、[C2 #83](https://github.com/ch3758134-prog/AutoTest/issues/83)、[C3 #84](https://github.com/ch3758134-prog/AutoTest/issues/84)、[C4 #85](https://github.com/ch3758134-prog/AutoTest/issues/85)、[C5 #86](https://github.com/ch3758134-prog/AutoTest/issues/86)、[C6 #87](https://github.com/ch3758134-prog/AutoTest/issues/87)、[C7 #88](https://github.com/ch3758134-prog/AutoTest/issues/88)。
- 以 [18 号实施台账](18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md) 为唯一当前执行依赖，以 [20 号验收台账](20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md) 为准出依据；历史 R1/G4 原文保留为当时证据，不得覆盖本审查。
