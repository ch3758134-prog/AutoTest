# AutoTest R1 产品交互与易用性系统审查

> **2026-12-10 技术选型纠偏：上一版直接将 React + Electron 列为首选是未经充分比较的推断，现予撤回。** AutoTest 已使用现代 .NET 10，C# 本身不存在被证实的技术落后问题。官方文档确认 WPF 持续维护且可支持现代主题、虚拟化、多选；成熟组件生态包括 WPF UI（Fluent/导航）、AvalonDock（文档停靠）、DevExpress/Telerik（TreeList、可编辑数据表格、属性网格、停靠文档）。WinUI 3 虽提供较新设计语言，官方仍未提供首方稳定 DataGrid；Avalonia 和 Electron/Tauri 的迁移收益需要实证，不得先认定换框架能解决 UX。
>
> **GitHub R1 静态证据：** `Directory.Packages.props` 中只有 Prism、SQLite、Ports 与测试包，尚未采用专业 UI 控件套件；`TestEditorView.xaml` 用原生 ListBox、单一 `SelectedItem`，虽已启用虚拟化与 Recycling，但 `TestEditorView.xaml.cs` 拖动仅传输单个 `StepRowProjection`；多步骤选择/复制/提取流程所需的是选区、命令、事务与资源依赖模型，不是更换语言。资源库 `LocalResourceLibrary.StoreAsync` 的冲突处理按文件名追加 `(2)` 也属于领域交互模型，不是 UI 框架限制。
>
> **新的决策：暂不推动全量技术迁移。** 保留候选路线并以同一真实 TEST 编辑任务对照验证：A. 现有 WPF + 成熟专业控件 + 交互/状态模型重构；B. 现代 Web 前端 + .NET 后端，前提是证实具备显著收益。必须比较多选操作、跨用例复用、公共流程调用、CAN 监控连续性、波形性能、WPF/插件维护成本、离线部署与真实硬件可靠性。只换皮肤或只换框架均不构成验收。生产终端与工程编辑器的逻辑分离仍值得独立评估，但不能以界面重写作为拆分的先决条件。
>
> 参照：[WPF .NET 10 更新](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/whats-new/net100)、[WPF 多选](https://learn.microsoft.com/en-us/dotnet/api/system.windows.controls.selectionmode)、[DevExpress TreeList](https://docs.devexpress.com/WPF/DevExpress.Xpf.Grid.TreeListControl)、[DevExpress Docking](https://docs.devexpress.com/WPF/7209/controls-and-libraries/layout-management/dock-windows/dock-items)、[NI 从步骤提取子序列](https://knowledge.ni.com/KnowledgeArticleDetails?id=kA0VU000000Bf6H0AS&l=en-US)、[WinUI 3 DataGrid 现状](https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/display-tabular-data)。


## 结论

R1 的功能覆盖已具备基础，但尚未形成成熟工程桌面应用的统一操作模型。瓶颈不在于“按钮不够多”，而在于资源生命周期、编辑上下文、操作入口、状态反馈和多工作区规则没有被当作一个产品系统设计。继续增补按钮、窗口和说明文字会提高复杂度，而不是提升易用性。

成熟度应分轴评价：底层功能覆盖“较充足但仍需物理验证”；工程编辑效率“明显不足”；资源复用完整性“不足”；视觉与交互一致性“不足”；生产运行路径“已有独立终端但需任务走查”；发布验收“未获本轮构建/硬件证据”。不能给出脱离实测的总分，也不能把源码存在等同于功能已验收。

## 静态审查证据与判断

| 维度 | 当前代码证据 | 判断与用户影响 | 目标 |
|---|---|---|---|
| 工程导航 | `Shell/MainWindow.xaml` 用 `ProjectExplorerView`、当前编辑面、CAN/Inspector/观察区；`DocumentTabs` 处于 `Visibility="Collapsed"`，开放文档主要经 `ComboBox OpenEditors` 切换。 | 多份用例、公共流程、资源页之间缺乏可扫视的并行文档上下文；需记住刚才在哪里。 | 可关闭、可横向切换的明确文档标签/最近文档；工程树与文档只负责一种任务。 |
| 用户路径割裂 | `EngineeringResourcesView.xaml`、`ResourceLibraryView.xaml`、`TestProjectWorkbenchView.xaml`、`TestEditorView.xaml` 分别提供不同的“加入、打开、编辑、插入”入口。 | 用户从资源到用例要跨多个页面/概念；“存在调用功能”不等于“自然地可插入”。 | 资源从需要它的地方直接搜索/选择/拖入；完整资源管理作为辅助入口，而非必经中转。 |
| 复用模型 | `Testing/TestEditorViewModel.cs` 曾用本用例 StepId 作剪贴板；已在本次之前补入应用内 `TestStepClipboard` 和 `InsertPublicFlowCommand`，但仍局限于单步骤选取、工程内映射冲突手工处理；`Projects/LocalResourceLibrary.cs` 为文件目录＋导入复制。 | 典型“实现功能后补可用性”，未预先定义跨用例、跨工程、共享引用、独立复制四种操作的语义。 | 多选步骤、跨用例剪贴板、提取为公共流程、直接调用/预览、资源绑定检查、显式更新版本。 |
| TEST 编辑器 | `Testing/TestEditorView.xaml` 有搜索、步骤列表、操作弹窗、属性弹窗；`TestEditorView.xaml.cs` 单独实现动作分类、弹窗位置、自适应、键盘、拖动、快速编辑；`TestStepInspector.xaml` 是大型综合属性页。 | 同一任务分散在多个交互层；频繁编辑依赖弹窗，常用操作上下文不稳定；属性需求差异大但展示规范不一致。 | 列表内的主操作、稳定 Inspector、按动作类型专用表单、批量操作、一致 Undo/Redo、重要动作少步骤完成。 |
| 工程资源、公共资源 | `ResourceLibraryView.xaml` 将“资源库”与“工程资源”并排，但类型和使用操作仍以文件导入/保存为中心；`LocalResourceLibrary.StoreAsync` 相同名字不同内容会生成 `(2)`、`(3)` 版本。 | 文件操作替代了用户任务；多份副本容易混乱，缺少明确的“编辑现有/另存为/更新工程引用”动作。 | 用户面对“名称、类型、来源、被谁使用、使用的版本”；可搜索可预览、版本不在主要 UI 中裸露。 |
| 内容与版本关系 | 公共流程 `CallPublicFlow` 用 `flowAssetId/flowRevision/flowSha`；`PublicFlowRuntimeExpander` 验证并展开。 | 底层固定版本是正当需求，但不能让用户理解或修复 hash 级细节；新版本切换需有可理解的动作和受影响用例列表。 | “引用当前已保存流程 / 流程更新后提示受影响用例 / 一键查看并选择更新”，技术标识内部处理。 |
| 面板/布局 | `MainWindow.xaml` 初始左右区域树 238、CAN 400、Inspector 350、中心最小 340；`MainWindow.xaml.cs` 已有 Resize 适配和面板显隐。 | 存在布局响应机制，但多项内容同时抢占工作区；局部文字遮挡和拥挤不能靠逐个 MinWidth 硬补。 | 中心文档优先；CAN/Inspector 自适应侧栏或底部工具窗；窄屏折叠次级内容，状态可见。 |
| 工作区一致性 | 工程开发内有工程首页/资源/TEST；专业 DBC、波形、UDS、FLASH、台架为独立窗口；`WaveWorkbenchWindow.xaml`、`TestProjectWorkbenchView.xaml`、`ResourceLibraryView.xaml` 的命令摆放与编辑方式差异较大。 | 一部分用卡片，一部分用表格/弹窗；同一编辑/保存/删除/复制任务缺乏可迁移的使用习惯。 | 一套可复用设计系统、命令模型、文档模型、搜索与选择模型；专业差异保留，但基本行为一致。 |
| 生产检测 | `Shell/AutomaticTestHomeView.xaml` 为生产专属呈现；工程调试 `MainWindow.xaml` 中生产检测是切换入口。 | 分离方向正确，生产界面须以扫码、启动、夹具、烧录、连续 TEST、结果为主轴，专业概念和历史信息进入必要时的详情。 | 一屏闭环、状态持续明确；异常原因能到具体资源/用例/步骤，不靠操作者解释内部错误。 |
| 可用性验证 | 现有 WPF XAML 测试、源码契约测试覆盖部分控件绑定；缺少可见的端到端“任务完成时长/操作次数/键盘路径/内容保持/窄屏文字”验收证据。 | 自动测试存在不代表完成用户旅程验收。 | 针对每个真实操作剧本建立可重复的本机 UI 验收，并与功能回归、真实硬件测试分离。 |

## 产品模型决策（建议定为统一约束）

1. **工程**：唯一 ECU 型号和正式运行资源集合；生产检测从工程直接读取一条确定的正式 TEST 顺序、DBC、FLASH、波形及配置。
2. **资源库**：存放可复用的 DBC、TEST 定义、公共流程、标准波形等；不是第二套工程执行数据库；工程引入后有自己受控的可运行副本/固定引用。
3. **用例与步骤**：TEST 顺序是用例调用组织；步骤属于用例；复制创建独立步骤；多选和组操作必须一致。
4. **公共流程**：是可复用的动作子程序，用例通过“调用”引用，不能与“复制一份步骤”混为同义。应提供“选中步骤→提取为公共流程→原位替换为调用（可撤销）”；也可保留原步骤或另存资源。
5. **专业工具**：用于编辑/观察内容，不等于另一个隐藏的资源库。DBC 编辑、波形采集/标准管理、UDS、CAN 监视、手动台架各有适合任务的专业视图。
6. **运行记录**：真实采集日志和报告是输出而非公共资源，路径独立设置；历史证据与标准参考明确区分。
7. **界面状态**：当前选中对象、打开文档、草稿、运行中对象、设备连接、资源绑定，必须有唯一事实来源；切换界面不应重建/清零 CAN 观察与运行状态。

## 应成为产品核心的任务路径

### A. 创建工程并复用 DBC
打开/创建 ECU 工程 → 在项目资源栏选择“选用 DBC” → 直接搜索公共库或选择本机 DBC → 显示名称、报文数量、信号数、使用范围 → 确认后回到工程，不强制跳转资源管理页。替换现有 DBC 要显示影响到的步骤、波形标准和判定，而非让用户自己猜。

### B. 复制用例步骤
用例 A 中选 1～N 步（含整个分组）→ Ctrl+C → 切到用例 B 的同一工作区标签 → Ctrl+V → 直接得到可独立编辑、可撤销的新步骤；对资源绑定冲突显示具体资源的目标候选，避免原地覆盖。支持复制/粘贴/剪切/拖动和常规鼠标操作一致。

### C. 提取并调用公共流程
在用例内选中连续步骤 → “提取为公共流程” → 输入名称 → 系统创建工程资源、校验依赖、按意愿把原位置换为一次调用（单次撤销）→ 其他用例通过添加菜单/右键/搜索“公共流程”直接选中；相关步骤预览、用途可见。更新原流程时提示哪些用例引用它，拒绝暗中升级物理动作。

### D. 波形判定
在波形工作台采集真实信号 → 自动截取、人工微调 → 保存为标准 → 回用例插入波形判定时直接看到当前工程的可用标准（名称、信号、预览、质量），选中即可配置常用整体比较；高级判据按需展开。原始证据不能被编辑器改写。

### E. 生产检测
扫码原文可见且解析规则可配置 → 直接匹配唯一工程并显示识别结果 → 实体/软件开始 → 夹具压紧 + IGN ON + 实际 ECU 报文确认 → 烧录进度 → TEST 顺序连续运行 → 结果 + 原因 + 报告/日志存储；工程工具不混入生产主屏。

## 设计原则（对所有工作区生效）

- **就地操作优先**：需要资源时在当前操作位置选择资源；不要把浏览一个独立页面设为前提。
- **主次清楚**：高频操作可见，低频技术参数渐进展开；避免用解释文本代替明确的动词与控件。
- **所见即所得**：一次操作立即反馈目标对象/位置/影响范围；不得因切换用例而清空独立观察工具。
- **连续编辑**：已打开文档可扫视、切换、关闭；修改状态明确；常用快捷键、右键、双击、拖动与工具栏遵守同一事务。
- **上下文正确**：复制需要保留数据与依赖，而不是保存源文档对象 ID；不同工程的资源绑定必须显式解决。
- **安全不扰民**：真实物理执行保留必要权限与停止边界；只对有后果的操作确认，普通编辑尽可能直接可撤销。
- **信息密度有规划**：优先显示完整关键数据，狭窄布局重新分配区域，不堆行、截字或把不可见当作解决方案。
- **可观测性**：性能（切换/搜索/滚动/实时 UI）、来源（CAN 原始帧 vs DBC 解码）、资源关系（引用 vs 副本）都可验证。

## 连续实施的优先级

**P0 — 产品合同与任务路径（先定决策）**：冻结上面的工作对象和主要用户旅程，列出命令/文档/资源/运行状态的单一事实源，整理全部旧入口和页面角色；不新增冗余中间对象。

**P1 — 全局工作区/文档/选择器**：恢复真正好用的多文档切换；统一工具窗口、面板、搜索/列表/资源选择；解决高 DPI/窄屏文字、滚动和焦点，减少页面导航。

**P2 — TEST 与复用工作流**：批量选择、复制剪切粘贴、直接插入已绑定公共流程、提取为公共流程、资源依赖处理、用例顺序与编辑器间的无损切换、自动保存和完整撤销。

**P3 — 专业工具与生产交互**：DBC、CAN、波形、UDS、FLASH、台架的公共操作规范；波形标准选用与 TEST 判定；生产终端的一屏闭环与异常排查。

**P4 — 验收与清理**：清理被取代的控件、旧业务入口和重复说明；完成源码、XAML、Release 编译、本机真实点击流程及硬件跑通，并逐项记录有效证据。未实测不得写成 PASS。

## 任务式验收清单（优先通过用户实操）

- 用鼠标或键盘从任一用例选多个步骤，在另一个用例粘贴、修改、撤销、保存再重开；复制后的资源映射正确。
- 从当前用例选中步骤直接提取公共流程；另一个用例可搜索、插入并执行；用户不需要学习 SHA/修订号。
- 多工程间使用公共资源：明确资源归属，项目复制后可离线独立运行；更新公共库原件不会让生产工程被动变化。
- 工程配置 DBC 后，不需跳转额外中转页即可在 CAN、波形、TEST 等界面选报文/信号。
- 选波形标准时有可用预览，起点/判定条件可理解，采集记录保留。
- 在 100%／125%／150% DPI 和典型笔记本屏幕宽度下，工作区切换和主要数据列无文字遮挡、按钮不可达。
- 切换 TEST 用例与工具窗口，不影响 CAN 监视、主控周期发送、KEY 保持、IGN、运行证据。
- 本机 Release 构建、双 EXE 启动、真实 USB→CAN/ECU 生产流程与 UDS/FLASH/波形验证分别留证。

## 外部参考（研究参照，不等于按原样复制）

- Microsoft Windows UX checklist: https://learn.microsoft.com/en-us/windows/win32/uxguide/top-violations
- Microsoft LOB productivity design: https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/design-for-lob
- NI TestStand sequence and reuse: https://learn.ni.com/courses/getting-started-with-teststand
- NI Creating Subsequences: https://knowledge.ni.com/KnowledgeArticleDetails?id=kA0VU000000Bf6H0AS&l=en-US
- NN/g usability heuristics for complex applications: https://www.nngroup.com/articles/usability-heuristics-complex-applications/

## 本轮状态

本文只确立审查结论、目标交互与连续实施顺序。本轮未修改软件源码、未运行 Windows/WPF、未连接真实 ECU。下一轮代码改造须以任务路径的整体验收作为“完成”的定义，不能再以“新增一个按钮/修好一个字符串”为独立收敛终点。
