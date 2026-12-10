# AutoTest R1：现代桌面交互技术选型与证据评审

**研究日期**：2026-12-10  
**评审基线**：GitHub `R1`，2026-12-10 当前可读代码  
**决策级别**：有条件推荐 + 实验门槛；**不是**未经构建的最终选型批准  
**用户要求**：真实 Windows 离线单机工位、工程开发与生产检测双 EXE、真实 WinUSB/CAN、单一 TEST 真实执行链、DBC/波形/UDS/FLASH、公共资源跨用例跨工程复用；不引入 mock、CI 或未经确认的主控协议变更。

## 0. 概括结论

暂不以“C# 老”“WPF 老”或“React 更现代”为前提做全面迁移。**首选工程验证路线是保留 .NET 10 / WPF 作为 Windows UI 宿主，先独立重构交互对象/命令/事务/资源引用模型，使用成熟的专业 WPF 组件验证高复杂度编辑体验**；只在同题原型确认该路线不能达到关键任务标准时，再进行 React/Electron（或其它框架）的受控替换比较。

此结论是风险与复用成本判断，不是声称 WPF 在所有场景最佳，也不是承诺第三方控件自动解决 UX。用户验收标准必须是具体工作是否方便、连贯、稳定、清晰。

## 1. 逐项证据

### 1.1 R1 现有源码（亲自读取）

| 文件 | 可核对事实 | 能证明 | 不能证明 |
|---|---|---|---|
| `HOST/src/AutoTest.Desktop/AutoTest.Desktop.csproj` | `UseWPF=true`、引用 `Prism.DryIoc` 和业务程序集 | 当前开发前端是 WPF | WPF 本身无法现代化 |
| `HOST/src/AutoTest.Production/AutoTest.Production.csproj` | `UseWPF=true`，直接 `ProjectReference` Desktop | 双 EXE 仍存在 UI 程序集耦合 | 需要换 Electron 才能解耦 |
| `HOST/Directory.Packages.props` | 当前集中管理 Prism、SQLite、Ports、xUnit 等，未采用专业 TreeList、Docking 套件 | 专业组件能力尚未被充分利用 | 引入组件后业务模型会自动正确 |
| `HOST/src/AutoTest.Desktop/Testing/TestEditorView.xaml` | `StepsList` 是单一 `SelectedItem` 的 ListBox，已经有虚拟化、拖拽事件与搜索 | 已有基础，但主选区只能围绕单个对象操作 | WPF 不支持多选（实际上支持） |
| `HOST/src/AutoTest.Desktop/Testing/TestEditorView.xaml.cs` | `DoDragDrop` 载荷仅一个 `StepRowProjection`，`MoveStepAfter` 仅处理一个步骤 | 批量拖动缺少完整选择与事务语义 | 购买 TreeList 就自然获得跨用例复制 |
| `HOST/src/AutoTest.Desktop/Testing/TestEditorViewModel.cs` | `CopyToClipboard`、`CopyAsPublicFlowAsync` 都围绕当前 `SelectedItem.Step`；提取公共流程仅复制单个选中节点，原步骤保留，需另行添加调用 | 关键复用任务尚未设计成多选→提取→替换的连续操作 | 单纯换视觉组件能实现这些语义 |
| `HOST/src/AutoTest.Desktop/Testing/TestStepClipboard.cs` | 应用内复制快照只含一个 StepNode，跨工程带引用的复制会拒绝 | 复用业务契约受限，有物理资源保护动机 | WPF/Prism 天然导致该限制 |
| `HOST/src/AutoTest.Desktop/Shell/MainWindow.xaml` | `DocumentTabs` 为 Collapsed，实际依赖 220 宽 ComboBox 切文档；中心和 CAN/Inspector 使用固定/受限宽度组合 | 产品层明确选择了非典型多文档切换、空间冲突 | 当前所有屏幕下都一定遮挡（尚需 Windows 实测） |
| `HOST/src/AutoTest.Desktop/Projects/LocalResourceLibrary.cs` | 同名异内容复制时追加 `(2)` 等文件名，已存在同内容则复用 | 当前按“文件冲突”而非“资源身份/引用/更新”管理 | 任意 UI 库能解决跨工程资产身份 |
| `HOST/src/AutoTest.Desktop/Projects/ProjectWorkspaceService.cs` | 服务内直接访问 `Application.Current.Dispatcher` | 某些业务/投影边界耦合 WPF，迁移需抽离 | 整套业务必须跨进程重写 |
| `HOST/src/AutoTest.Desktop/Hardware/HardwareConnectionService.cs`、`Testing/RealTestWorkbenchService.cs` | 真 WinUSB 与单工位执行已有 C# 实现，不直接依赖 System.Windows（所检查主文件） | 可以优先保留真实业务实现 | 无需重构状态/边界或不用实测 |

### 1.2 外部官方能力（已核对）

**基础 WPF 本身不是单选限制**：原生 DataGrid 的 `Extended` 模式支持 Shift/Ctrl 多选以及剪贴板；官方 WPF 文档提供面板虚拟化和 .NET 9/10 Fluent 支持。  
参考：https://learn.microsoft.com/en-us/dotnet/desktop/wpf/controls/default-keyboard-and-mouse-behavior-in-the-datagrid-control  
参考：https://learn.microsoft.com/en-us/dotnet/desktop/wpf/whats-new/net100

**成熟 TestStand 的操作语义**：官方 Step Settings Pane 支持多选时仅展示共同属性；官方 Creating Subsequences 直接从选中的一段步骤创建子序列并用 Sequence Call 替换；表明选区、共享动作、原位替换和可追踪调用是成熟测试编辑器的重要能力，不依赖“看起来像网页”。  
参考：https://www.ni.com/docs/en-US/bundle/teststand-api-ref/page/tsref/step-settings-pane.html  
参考：https://knowledge.ni.com/KnowledgeArticleDetails?id=kA0VU000000Bf6H0AS&l=en-US

**可用组件能力**：
- DevExpress WPF TreeList：多节点选择、内联编辑、拖动、数据校验、搜索与剪贴板。https://www.devexpress.com/products/net/controls/wpf/Tree_List/
- Telerik WPF RadTreeListView：树形数据与表格结合、单/多选。https://www.telerik.com/products/wpf/documentation/controls/radtreelistview/overview
- DevExpress DockLayoutManager：文档分组、停靠、浮动、布局持久化。https://docs.devexpress.com/WPF/6191/controls-and-libraries/layout-management/dock-windows
- Dirkster AvalonDock：WPF 可替代开放源代码的停靠窗口组件，维护状态、具体许可仍需评审。https://github.com/Dirkster99/AvalonDock
- WPF UI：MIT Fluent/导航等设计组件，不等于专业 TreeList。https://github.com/lepoco/wpfui
- ScottPlot 5：MIT .NET/WPF 实时图表示例；是否适合 AutoTest 多条真实波形和比对须性能实测。https://www.scottplot.net/cookbook/5/LiveData/

**其他方案必须面对的现实**：
- WinUI 3 稳定版尚没有第一方 DataGrid；需要第三方控件和 XAML 迁移，不能自动降低工程成本。https://learn.microsoft.com/en-us/windows/apps/get-started/line-of-business/display-tabular-data
- Avalonia 是可行 .NET 技术，但其旧开源 `Avalonia.Controls.TreeDataGrid` 仓库已归档，后续专业维护移至商业 Avalonia Accelerate，采购和长期维护要核实。https://github.com/AvaloniaUI/Avalonia.Controls.TreeDataGrid
- Electron 的跨进程/沙箱/隔离是实际工程与安全边界，若采用 Web 前端 + .NET 引擎需定义 IPC、后台崩溃恢复、USB 唯一拥有者与消息顺序。https://www.electronjs.org/docs/latest/tutorial/process-model
- Tauri sidecar 能嵌入 .NET 可执行服务，但会增加宿主与子进程生命周期和离线打包验收内容。https://v2.tauri.app/develop/sidecar/

### 1.3 真实成本与授权

2026-12-10 官方标价，美元：
- DevExpress **WPF Subscription 首年 1,099.99 美元/开发者**；2025-07 页面公布的按时续费参考 **549.99 美元**（价格可能变化），30 天试用；必须遵守分发许可与个人开发许可。https://www.devexpress.com/buy/winforms-wpf-blazor-asp-net-maui/
- Telerik UI for WPF **749 / 849 / 1,249 美元/开发者/年**（不同支持等级）；从 2025 Q1 版本起需许可激活，NuGet 开发也要注册许可。https://www.telerik.com/purchase/individual/wpf.aspx
- WPF UI 与 ScottPlot 为 MIT；开源方案还有兼容性、维护质量、功能覆盖需要检查。
- 公共仓库不能提交商业组件的许可证密钥、私密下载源令牌，开发/构建机器应使用当地受控的许可安装。https://docs.devexpress.com/GeneralInformation/404166/nuget/security-licensing-reliability-considerations 及 https://www.telerik.com/products/wpf/documentation/installation/licensing/installing-license-key

**注意**：上述资料大部分来自厂商文档或营销说明，只能证明“提供相关 API/控件”；不能证明适合 AutoTest 的真实可用性、性能、授权合规性或用户满意度。实际需要在 Windows 机器安装试用并完成任务测试。

## 2. 真实问题按责任边界划分

### A. 编辑器选择/事务模型问题（**必须改业务层**）

选区不仅是 `SelectedItem`，而应包含：所在文档、多个步骤 ID、连续/离散范围、嵌套结构、操作目标、依赖关系。每个命令（复制、剪切、粘贴、移动、删除、禁用、提取公共流程）必须对选区进行单次事务、一次撤销和原子校验。**无论选 WPF 还是 React，这一步都要做**。

### B. 资源身份模型问题（**必须改业务层**）

区分共享源资源与工程内生效副本；区分复制和引用；提供“搜索→预览→绑定”，支持更新影响分析。工程、用例、公共流程、DBC、标准波形须建立明确引用与版本/名称策略。普通用户不应处理内部 hash。跨项目的 ECU 资源映射不能靠猜测或无提示借用，必须有统一的解析界面。

### C. 专业控件与空间占用问题（**适合成熟 UI 库**）

树形表格、独立文档停靠、属性编辑、搜索列表、虚拟化、实时绘图、DPI 和焦点管理。当前均存在可直接对照的成熟库，先评估复用，不继续自行手写。选型要注意同一控件库的主题与滚动/编辑行为一致性，不能让多个库各自接管整窗风格。

### D. 真实硬件状态与 UI 生命周期问题（**必须改架构边界**）

维护单一 WinUSB 会话/TEST 执行器与明确的设备占有权；UI 切换、文档重建、CAN 监视显示刷新不能停止主控周期发送、清空监视或丢掉报告证据。可以通过无 WPF 依赖的应用服务/事件接口实现，不需要为此先引入 Electron 独立进程。以后如选择跨进程宿主，该边界仍可复用。

## 3. 候选方案权衡

| 方案 | 能覆盖的主要需求 | 主要成本/弱点 | 结论 |
|---|---|---|---|
| A0 WPF + 继续手写控件与临时弹窗 | 可继续增补局部功能 | UI 碎片化、复用难、回归难 | **不推荐** |
| A1 WPF + 自身交互模型重构 + 免费专业组件 | 利用现有工程；可验证多选、停靠、主题、波形 | 控件组合一致性、部分高级功能仍需开发 | **第一阶段比较基线** |
| A2 WPF + 自身交互模型重构 + DevExpress/Telerik 试用 | 高级 TreeList、快捷筛选、单元格编辑、Docking；减少自行开发 | 年度费用、许可密钥、依赖锁定、定制适配风险 | **优先做专业控件 POC** |
| B WinUI 3 | 更新的 Windows 原生视觉模型 | XAML/窗口迁移、Stable DataGrid 缺失、业务问题原样存在 | **不建议仅为“现代化”迁移** |
| C Avalonia | .NET、跨平台 UI | 用户当前无跨平台目标，迁移及 TreeDataGrid 商业化要重新估算 | **暂不优先** |
| D React + Electron/Tauri + .NET 服务 | Web 生态高级编辑器、搜索、表格、拖拽成熟 | 当前 WPF UI 重写、IPC 设计、生产可靠性与安全审查、更多技术栈 | **保留反证路线，不能在未做同题实验前宣称最优** |

## 4. 可证伪的原型：同一工程、同一组任务、同一台 Windows 电脑

**实验对象**：选取用户现有真实 HydEPB 工程（不改底层协议），实际 TEST 用例、DBC、标准波形、CAN 会话。对照实现必须使用同一底层文档与运行引擎，不得做 mock、假数据、截图演示。

| 任务 | 必须具备的交互行为 | 可记录证据 |
|---|---|---|
| 步骤批量编辑 | Shift/Ctrl 多选多个同级步骤，粘贴到另一个用例，独立 ID/映射，原子撤销/重做，保存重启后结构稳定 | 选区、操作次数、撤销记录、文件前后差异、执行计划 |
| 公共流程 | 选中连续一段步骤，一次“提取为公共流程”，同一事务原位替换为调用；跨用例直接插入，跨工程按绑定规则复用 | 操作录像、公共资源文件、调用关系与可执行计划 |
| CAN/DBC | 按 ID、报文名、信号名搜索并选定，实际 8 字节发送；数据监视与解码区分，不因切用例丢帧 | CAN 原始日志、绑定/发送参数、切换前后连续性 |
| 波形 | 真采集、裁剪、标准预览与保存、从用例直接选中、比对与判定 | 标准文件、真实时间轴、结果和截图、无效数据原因 |
| 工作区 | 多文档标签/按需停靠与布局恢复、焦点和快捷键一致；1280×720/1920×1080，100%/125%/150% DPI 主操作可达 | 同一任务前后录屏、截图遮挡检查、切换延迟 |
| 生产 | 扫码→匹配工程→设备就绪→启动→真实烧录进度→连续 TEST→报告、异常反馈 | 真实硬件日志、完整流程记录、Release 双 EXE 启动 |

**建议的通过条件（本轮设计目标，非已有实测数据）**：
1. 常见跨用例复制从选中起不经过额外设置页；复制、切换、粘贴各为标准编辑动作；一次撤销撤销整次插入。
2. 从用例直接选择并调用公共流程，不要求用户识别 Revision/SHA/资源文件目录。
3. 常用操作不因每次编辑反复开关多层窗口；能看到多个当前文档及当前选择。
4. 不能出现 UI 切换导致 CAN 原始记录丢失、主控周期发送非预期停止、KEY/IGN 状态非预期改变。
5. 一次真实基线测试记录 CPU、内存、编辑动作数、输入响应和错误次数，再比较新方案；不要预先声称某框架性能优劣。
6. 如果 WPF 专业组件在上述任务失败，必须定位失败是领域模型、控件 API、线程模型、许可证还是高成本定制。**只有证据显示属于 WPF 路线固有障碍、且 Web 原型实际解决，才将正式迁移视为优选。**

## 5. 决策与下一动作

**有条件建议**：本阶段**保留 C#/.NET 10 和 WPF 宿主**，不再投资零散的自定义 UI 小修补；先独立统一编辑选区/事务/复用/资源身份/设备观察生命周期，然后选一个真实用例编辑器做免费组件 vs 专业商业组件对照原型，并以实际 Windows 用户任务验收决定。这个决策能复用已经实现的 CAN/UDS/FLASH/TEST 硬件能力，同时让跨框架迁移仍然可行。

**反对意见**：WPF 老旧生态可能限制一些现代 Canvas/交互创新、专业控件有许可锁定、旧 ViewModel 的控制逻辑迁移本来就痛苦。它们是合理风险，但目前没有来自 AutoTest 的实测证据证明这些风险已大于全量 Web UI 重写的风险。

**立即禁止**：不因技术热度迁移、不因库功能宣传就批量安装、不直接为生产界面接入未经许可的商业库、不提交许可证、不对 USB 主控 0x40/0x41/0x50～0x53 作隐性更改、不将插件视觉 POC 宣称为完整产品收敛。

本文件是技术调研与**待验证架构决策记录**。它不是 UI 代码交付、不是 Release 成功、不是设备验收，也不是购买许可的批准。
