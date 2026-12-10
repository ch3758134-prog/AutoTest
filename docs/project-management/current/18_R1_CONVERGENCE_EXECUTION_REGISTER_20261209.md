# AutoTest R1 · 全量收敛实施注册表（代码/数据/UI/验收一体化）
> 2026-12-09 · 参考源码 R1@d51e15a。责任主体：AutoTest 主研发 AI / 用户负责本地 Windows 与实物现场验收。不是仅用于展示的项目计划，而是每项修改必须满足的实际退出条件。
>
> 每个工作包都必须：**审查完整调用链 → 确认唯一事实来源 → 全使用方一致修改 → 删除旧实现 → 增补真实契约测试 → 同 SHA Release → GUI/ECU（相关时）验收 → 更新证据台账**。禁止仅调整 XAML 文字或分散补丁后标完成。

## 当前工作包总台账
| ID / GitHub Issue | 优先级 | 当前状态 | 直接代码位置与核心缺口 | 可证明完成的产出 |
|---|---|---|---|---|
| [C0 #81](https://github.com/ch3758134-prog/AutoTest/issues/81) GitHub 治理 | P0 | 管理重整进行中 | R1/main/PM 分叉；历史 42 分支/14 Draft PR/旧 Issue | 唯一入口、工作注册、证据台账 |
| [C1 #82](https://github.com/ch3758134-prog/AutoTest/issues/82) 统一生产核心 | P0 | **结构欠账** | Production.csproj→Desktop.csproj；AutomaticTestHomeViewModel.Run.cs 仍拥有物理流程 | Application 独立编排、清晰状态转换、两个独立 EXE |
| [C2 #83](https://github.com/ch3758134-prog/AutoTest/issues/83) 工程/资源 | P0 | 部分实现 | ProjectWorkspaceService / LocalResourceLibrary / Flash Profile / TestProject | 唯一工程、资源库复用闭环、引用和编辑一致 |
| [C3 #84](https://github.com/ch3758134-prog/AutoTest/issues/84) 生产操作/结果 | P0 | 部分实现 | Scanner/Run/StepTimeline/FLASH telemetry/停机归档 | 全步骤可追溯，任何错误有具体可定位原因 |
| [C4 #85](https://github.com/ch3758134-prog/AutoTest/issues/85) 持久化 | P0 | 源码已有贯通候选，未验收 | InspectionOutputStorage/RealTestWorkbenchService/Archive/WAVE evidence | 唯一归档根，RunId 完整，失败可回读 |
| [C5 #86](https://github.com/ch3758134-prog/AutoTest/issues/86) 全 UI | P1 | 视觉/布局待一轮系统复审 | Themes、所有 XAML、popup、inspector/监视器 | 100/125/150 DPI、长文本和完整键鼠路径 |
| [C6 #87](https://github.com/ch3758134-prog/AutoTest/issues/87) 专业工具 | P1 | 多模块源码候选 | DBC/CAN/UDS/FLASH/WAVE/手动台架共用设备与资源 | 真实正反例、回放、配置/执行一致 |
| [C7 #88](https://github.com/ch3758134-prog/AutoTest/issues/88) 本地/现场准出 | P0 | **NOT_RUN** | HOST/验收R1.cmd、verify-release.ps1、用户工位 | 两 EXE Release + 全测试 + 完整实物验收结果 |

## 实际推进路线：按依赖而不是按控件或技术部门

### Gate A · 冻结可回滚的工程与数据边界（先执行）

- 核对本地 `F:\AutoTest\Host\HOST` 与审查 SHA，分别保存真实 ECU 工程、DBC、标准波形、HEX、历史记录、工位配置；任何自动迁移前产出清单和回滚方案。
- 建立 R1 唯一项目管理入口；关闭开发数据与交付证据的混淆；工具运行只有真实设备，绝不使用 mock 作为产品验收。
- 在 Windows 运行 `验收R1.cmd`；如 FAIL，记录首个构建/测试缺陷，先把基线修至可编译，而不是开始另一轮 UI 大改。
- 结束条件：**BUILD_VERIFIED** 或记录准确编译阻断及负责人，不把“脚本已提交”当成验证完成。

### Gate B · 工程身份、TEST、资源的唯一所有权（C2）

- 统一 `ProjectDefinition.Name`、工程 TEST 执行树、资源库名称、用户界面标题；内部资源可命名，但不能对用户冒充第二工程。
- 对 DBC/TEST/公共流程/标准波形/FLASH 逐项列出 CRUD、文件/数据权属、绑定/复制/导出导入、删除引用、当前使用者、错误提示和运行使用的同一份定义。
- 评估 `ProjectResourceRevisionArchive`、WAVE 的 hash/revision 强制引用：真正用于并发/证据闭包的保留并置于内部；已失去意义的恢复/回退/强阻断要删除，不增加兼容层。
- 结束条件：真实 HydEPB 工程及跨工程复制/编辑/保存/关闭/重开，用例数量、测试顺序和资源闭包完全一致。

### Gate C · 单一运行事实和生产编排（C1 + C3）

- 提取纯业务状态/命令/事件/终态模型；生产执行本身从 `AutomaticTestHomeViewModel.Run.cs` 迁移到 Application，UI 只是状态投影。
- 用于生产与工程完整试运行共享同一工位会话和硬件权威；区分 PREPARED/RUNNING/PAUSE_REQUESTED/ABORTED/FAILED/PASSED/INCOMPLETE 与实际硬件清理结果。
- 保持既有可靠 USB/主控 CAN 0x40 与 0x50～0x53、KEY_SIM 最后状态、IGN 与夹具输出；禁止通过架构调整“顺手修改”硬件协议。
- 避免漏掉关键失败事实：无 ECU 通信、FLASH ACK/校验失败、单步超时/无数据、资源改变、STOP、USB 断开、记录写入失败。
- 结束条件：流程在业务单测可以确定性投影；两个 EXE 不存在第二套判定与编排；真实工位多路径可核对。

### Gate D · 记录、归档、资源与专业工具实际闭环（C4 + C6）

- 所有运行证据使用冻结的 `RecordRoot`；参考波形仍在工程设计资源目录；单次 RunId 内的 CAN 原始文件、SQLite、JSON、HTML、ZIP 可互相查询。
- 真正打通诊断序列/DBC Signal/FLASH/WAVE 与 TEST 执行，检查选择器与历史数据使用方，撤销重复的二次解析/隐式转换和过度的配置页。
- 波形判定以真实采样、首末离零点自动截取、参考整体比较为核心；失败仍可查看、保存原始采集。
- 结束条件：每个工具至少一次成功路径和一次故障路径，完整文件与报告保持证据一致；无过时数据路径。

### Gate E · 全工作区 UI 产品化（C5 与各 C 案同步）

- UI 组件规则为**共同实施约束**而非最后补一轮外观：大小、列宽、最小宽度、中文字体、水平/垂直滚动、DPI、状态色、错误与提示皆由共享规范/适配策略统一。
- 工程端首页→资源绑定→编辑→运行→报告，生产端扫码→步骤滚动→烧录进度→PASS/FAIL/中断→报告，必须在真实窗口中完整走通。
- 避免“每修一张截图才知道一个位置”：所有重复表格、资源选择器、控制按钮和提示共用可复用实现和回归门禁。
- 结束条件：完整窗口矩阵以及 100%、125%、150% 系统缩放、长工程名/扫码、窄窗口无阻断操作；操作步骤可被熟悉 ECU 的工程师直接理解。

### Gate F · Release、现场和正式产品验收（C7）

- 同一准确 SHA 的 Windows Restore/Release、全部测试、两 EXE 运行日志及截图。
- 至少成功、功能 FAIL、设备中断、烧录失败、无数据/波形不可判定、归档失败及运行后重新打开记录的真实场景。
- 统计和报告以正式事实为准，整个流程在一次扫码、实体开始/暂停/急停下不产生“无故自动中断”。
- **任何 P0 尚未按证据关闭或现场 NOT_RUN：R1 NO-GO；不能提前宣布 F 结束**。

## 研发实施与 Git 治理规则

1. 研发源码工作分支 `R1`；`main` 保留经用户正式验收的交付基线，**不自动把 R1 合入 main**。
2. GitHub Issues #81～#88 是当前活跃待办；早期 G0/G4/旧 UI/单功能问题保留可追溯历史，不作为当前工作优先级。
3. 每个 Commit/Issue 必须指出“原行为 → 新行为 → 所有调用方 → 删除的旧路径 → 测试 → GUI/现场证据”，不能用提交次数来评价完成度。
4. 用户 `F:\AutoTest\Host` 可为非 Git 工作树；只要求明确同步的 R1 SHA 和本地构建/运行对象，不把目录是否含 `.git` 当作故障。
5. 任何工位协议/引脚/安全动作的变更必须单独提出，经过负责人确认，不借 UI/项目重构修改真实硬件状态保持。

### 验收约束
[当前成熟度](17_R1_SOURCE_TRUTH_AND_MATURITY_20261209.md) → 本页实施 → [GitHub 治理/取代关系](19_R1_GITHUB_GOVERNANCE_20261209.md) → [证据台账](20_R1_ACCEPTANCE_EVIDENCE_LEDGER_20261209.md)。这些是管理文件，不是自动生成的测试结果。
