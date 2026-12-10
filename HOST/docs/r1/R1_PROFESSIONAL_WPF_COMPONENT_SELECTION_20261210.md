# AutoTest R1 专业 WPF 组件选型、迁移边界与验收规范

> **2026-12-10 用户授权边界更新（覆盖本文旧版付费主选）**：用户为个人自用、非商用，明确允许符合资格的**免费社区版**以及免费开源组件。故本文原 DevExpress 商业订阅作为主选的决议已撤销；不再把“必须 OSI 开源”当成唯一门槛，也不允许任何需要实际付费的库。
> 
> **现行候选组合**：Syncfusion Essential Studio for WPF v35.2.17（官方 2026-12-08 发布）作为复杂专业交互的优先评估对象：SfTreeGrid（TEST 多选/层级/编辑）、SfDataGrid（DBC/CAN/资源）、DockingManager（多文档/工具面板）、PropertyGrid（通用属性）。WPF UI v4.3.0（MIT、支持 net10.0-windows）作为 Fluent 轻量基础层；ScottPlot.WPF 和 AvalonDock 作为有性能/许可/行为证据时才引入的备选，不把三套容器/主题混用。
> 
> **授权事实**：Syncfusion 官网明确 Community License 向符合条件的个人开发者开放，申请需通过官方资格确认，密钥必须由用户登录获得。个人非商用并不自动免除条款和注册要求。nuget.org 页面将其标为商业产品，但满足 Community License 的开发者有免费许可使用渠道。正式组件依赖不能在无密钥/无实际 .NET 构建情况下被宣称可分发。
> 
> **实施状态**：R1 已提交 WPF UI 4.3.0 的双 EXE 主题与 TEST、CAN、公共资源表格的初步替换；尚无 Syncfusion 正式控件集成，也无 Windows Release/硬件验收记录。以 [Issue #89](https://github.com/ch3758134-prog/AutoTest/issues/89) 为活跃迁移与验收基线。下文 DevExpress 价格/技术章节保留为历史研究，不再代表当前执行选型。
> 
> 证据：[社区许可](https://www.syncfusion.com/products/communitylicense)、[WPF v35.2.17 更新日志](https://help.syncfusion.com/wpf/release-notes/v35.2.17)、[SfTreeGrid 多选与拖拽](https://help.syncfusion.com/wpf/treegrid/interactive-features)、[许可证注册](https://help.syncfusion.com/wpf/licensing/how-to-register-in-an-application)、[WPF UI NuGet](https://www.nuget.org/packages/WPF-UI/4.3.0)。


**研究日期**：2026-12-10  
**审查对象**：GitHub `R1`，本次取样 HEAD `01a38c75a2de393e34386a5c68225a627526d81c`  
**性质**：厂商正式文档 + 版本/许可核查 + 仓库静态代码审查；**不是** Windows 安装、试用许可证、Release 构建或硬件验收。  
**约束**：现有 C#/.NET 10、Windows 离线、工程开发/生产检测双 EXE、WinUSB/CAN 主控及 UDS/FLASH/TEST 保持，禁止 mock、未授权硬件协议更改、额外运行时强依赖和无验证的全量替换。

## 1. 选型决议（有条件）

**优先实施方向：DevExpress WPF Subscription 的正式稳定版本，基于厂商截至 2026-12-10 的支持版本表锁定 v26.1.7 系列作为试用评估基线。**  
**价格/授权不合适时的首要备选：Syncfusion Essential Studio for WPF v35.2.17（2026-12-08 发布）；另以 Telerik UI for WPF 2026.4.1201（2026-12 月初更新）作为技术反证对象。**  
**暂不依赖 DevExpress v26.2 的计划/CTP Fluent 特性**：v26.2 文档和路线图已经出现，但这次核查到的官方「supported versions」表仍列出 WPF v26.1.7；在正式发布与本机可用性验证前，不把预览能力写成已交付条件。

原因不是 DevExpress 最时髦，而是其 WPF TreeList / Grid / DockLayoutManager / PropertyGrid 四大核心组件正对应当前 AutoTest 的高成本自研部分，且当前软件无需为了换组件重建 C# 硬件与业务层。应以真实 TEST 流程验证厂商组件，而不是仅凭产品页面做批量代码迁移。

**特别注意**：软件的可编辑性、多选、跨工程资源复用、采集/测试执行安全由 AutoTest 领域/应用代码保证；厂商组件仅提供可靠展示与输入设施。只有试用/合法授权和本机 Restore/Release 构建证据后，才允许在正式生产 EXE 引入新依赖。

## 2. 2026-12-10 当前仍维护的主要 WPF 组件套件

| 候选 | 本次可核对版本 | 关键能力 | 主要风险 | 定位 |
|---|---|---|---|---|
| **DevExpress WPF** | 受支持上限 **v26.1.7**，.NET 10 + VS 2022/2026；v26.2 Fluent 路线图尚不能当稳定交付 | TreeListControl、GridControl、DockLayoutManager、DocumentGroup、PropertyGridControl、数据校验、内置搜索、MVVM | $1,099.99/开发者首年，续费参考 $549.99；许可/源码仓库 NuGet 管理；多视图/复杂 XAML 风格调试 | **第一推荐** |
| **Telerik UI for WPF** | **2026.4.1201**，2026-12-01/02 版本记录 | RadTreeListView、RadGridView、RadDocking、RadPropertyGrid；成熟本地主题、筛选、选区 | 商业许可证和 NuGet 许可机制；控件与具体编辑场景仍需适配 | 竞争路线 |
| **Syncfusion WPF** | **v35.2.17，2026-12-08** | SfTreeGrid、SfDataGrid、DockingManager、PropertyGrid、皮肤和高级编辑控件 | 需注册许可；社区许可仅符合企业人数/收入条件；DockingManager 还原时对动态 child 集合有特殊约束 | **成本备选第一** |
| **Actipro WPF** | **v26.1，2026 年正式发布**，.NET10 | Docking/MDI、Bars、Grids/PropertyGrid、SyntaxEditor、Themes | 专业 IDE UI 强，但 AutoTest 的大量 CAN 表格是否需另配大数据表格，成本和集成更复杂 | 细分领域备选 |

> 版本证据：
> - DevExpress 支持版/IDE 表：https://www.devexpress.com/Support/versions.xml
> - DevExpress 26.2 路线图（计划功能）：https://community.devexpress.com/Blogs/wpf/archive/2026/08/27/wpf-year-end-roadmap-v26-2.aspx
> - Telerik 最新 WPF 发布：https://www.telerik.com/support/whats-new/wpf/release-history
> - Syncfusion 35.2.17 WPF release notes：https://help.syncfusion.com/wpf/release-notes/v35.2.17
> - Actipro 26.1：https://www.actiprosoftware.com/blog/post/26769/wpf-controls-v2610-released

## 3. R1 现有控件情况（本轮实际读取源码）

- `HOST/Directory.Packages.props`：Prism.DryIoc 9.0.537、SQLite、SerialPort、xUnit；**暂无完整专业 UI 套件**。
- `HOST/src/AutoTest.Desktop/Shell/MainWindow.xaml`：工程树 + 编辑器 + CAN + Inspector + 观察区；`DocumentTabs` 被设为 `Visibility=Collapsed`，以宽 220 的 `ComboBox` 选已打开文档；默认固定列宽与用户已反馈的文字遮挡有关。
- `HOST/src/AutoTest.Desktop/Testing/TestEditorView.xaml`：核心步骤 `ListBox` / `SelectedItem`，用自绘表头和行模板实现多列；`TestEditorView.xaml.cs` 拖动载荷为单个 `StepRowProjection`；已部分使用 WPF 虚拟化，不应误称完全没有虚拟化。
- `HOST/src/AutoTest.Desktop/Testing/TestEditorViewModel.cs`：以单个选中步骤实现复制、提取公共流程；新剪贴板可以跨用例复制一个步骤树，尚非多选片段批量复制。
- `HOST/src/AutoTest.Desktop/Shell/WaveWorkbenchWindow.xaml`：大量专用控件、采集/标准/比较页面；其原始采样与判定代码不应因替换窗体而重写。
- `HOST/src/AutoTest.Desktop/Hardware/EngineeringCanMonitorView.xaml`：已使用 DataGrid 和虚拟化，需保留 CAN 原始数据采集与业务线程/显示投影分离。
- `HOST/src/AutoTest.Desktop/Shell/ResourceLibraryView.xaml`：基础 DataGrid、分离的资源库操作入口；底层 `LocalResourceLibrary.StoreAsync` 按文件名产生 `(2)` 等副本，不由更换控件自动解决。
- `HOST/src/AutoTest.Production/AutoTest.Production.csproj`：生产 EXE 仍直接依赖 Desktop；这应单独做逻辑/服务解耦，不必因改 UI 才修。
- 未执行本机编译或触碰 WinUSB/CAN/FLASH 主控协议。

## 4. 具体控件替换策略（不是全面重写）

| UI 表面 | 推荐正式控件 | 要替代的旧做法 | 必须保留或新增的 AutoTest 领域逻辑 |
|---|---|---|---|
| 工程开发主工作台 | `DevExpress.Wpf.Docking`：`DockLayoutManager`、`DocumentGroup`、`DocumentPanel` | 固定多栏 + 隐藏的 TabControl + ComboBox 文档切换 | 当前打开文档、草稿、保存/关闭阻断、观察面板状态不因布局刷新而丢失；布局保存在用户设置而非项目资源 |
| TEST 步骤表格 | `DevExpress.Wpf.Grid.Core`：`TreeListControl` / `TreeListView` | 单选 ListBox + 人工拼接的多列表头/行 + 单对象拖放 | `EditorSelection` 显式多选（步骤 ID + 同级/上下文限制），批量复制/拖动/禁用/删除/组操作，操作事务原子验证和单次撤销 |
| TEST 用例顺序、工程资源 | `GridControl` / `TreeListControl` | 重复写选择器、排序、多个数据列表 | 测试正式顺序/本次调试选择独立，原资源使用关系明确；模型不被控件排序/筛选偷偷改变 |
| 步骤属性 | `DevExpress.Wpf.PropertyGrid` / 类型化编辑器 | 单一超长的 TestStepInspector 表单和多级弹窗 | 公共字段分类/筛选/校验；CAN 报文搜索、20 Key 矩阵、波形预览、UDS 会话等保留专业业务编辑器，不能全变为自动反射属性 |
| CAN 监视与分析 | `GridControl`，启用行/列虚拟化、筛选、可调列宽、复制、条件样式 | 自定义基础 DataGrid 固定列、部分文字不可见 | 原始 CAN 接收、完整持久化不随 UI 滚动；UI 合并/限频更新，不把渲染吞吐当成实际接收吞吐 |
| DBC 编辑器 | `GridControl` / 搜索选择器 | 多处独立的 ID/信号选择组件 | 总是先明确 CAN ID/报文，再选信号；保留 DBC 验证、编码/解码、中文别名及来源 |
| 波形工具 | **先保留已有实时采集/绘图逻辑**；如性能或游标能力实测不足，再专项比较 ScottPlot 5 WPF vs DXChart | 不能为了界面统一就替换采样算法 | 真实采样完整性、相对时间轴、裁剪区间、参考叠加与判定证据不变 |
| 生产检测界面 | DevExpress 主题/基础编辑及结果 Grid **按需引入**，不强行采用复杂 Docking | 旧的复杂提示与调试入口 | 保持扫码→夹具→IGN→烧录进度→连续 TEST→结果/日志，一屏清晰和硬件按键操作 |

核心控件证据：
- TreeList 多节点/单元格选择、拖放：https://docs.devexpress.com/WPF/9759/controls-and-libraries/tree-list
- DockLayoutManager：https://docs.devexpress.com/WPF/6191/controls-and-libraries/layout-management/dock-windows
- Docking 布局持久化/标签内容缓存：https://docs.devexpress.com/WPF/7059/controls-and-libraries/layout-management/dock-windows/saving-and-restoring-the-layout-of-dock-panels-and-controls
- PropertyGrid：https://docs.devexpress.com/WPF/15640/controls-and-libraries/property-grid
- Telerik RadTreeListView 多选：https://www.telerik.com/products/wpf/documentation/controls/radtreelistview/features/selection
- Syncfusion SfTreeGrid 多选与拖动：https://help.syncfusion.com/wpf/treegrid/interactive-features
- ScottPlot 5 实时波形：https://scottplot.net/cookbook/5/LiveData/DataStreamerQuickstart/

## 5. 版本、设计风格、中文与许可证

**版本**：初期固定完整补丁版本（DevExpress 26.1.7 系列，确切包号以厂商源验证），不在同一解决方案里混用 25.2/26.1/26.2；升级先看 release notes 与 breaking changes。v26.2 Fluent CTP 不进入正式产品，发布后再判断。

**视觉**：一套专业 UI 主题贯穿工程开发；禁止叠加彼此不兼容的 WPF UI、MaterialDesign、DevExpress 大全局样式。风格目标：浅色、清晰层级、文本少、正常列宽、操作可见。专业控件不会自然变成好产品，必须在 1280x720、1920x1080、多 DPI 走查。中文本地化由用户词典/厂商 Localizer 统一，不泄露技术级 Revision/SHA/内部编码。

**许可**：
- DevExpress WPF Subscription：官方首年 **US$1,099.99/开发者**；厂商公开的按期续费参考 **US$549.99**（2025-07 更新，仅供参考）。通常无最终用户按座收费，仍以 EULA 为准；需要合规开发者许可和编译机 license key，不应将密钥、私有 NuGet token 提交仓库。
- Telerik UI for WPF：官方 **US$749 / 849 / 1,249** 不同支持等级；自 2025 Q1 起有许可证机制。
- Syncfusion：符合条件的 Community License 可免费，公开条件包括 **年总收入低于 US$1M、开发者不超过 5 人、总员工不超过 10 人**；实际授权以所属组织条件与 EULA 为准，不可默认 AutoTest 项目一定满足。商业价格需要产品/组织报价，不编造单开发者报价。
- 所有商业方案即使控件可从 NuGet.org 下载，也不等于软件拥有合法可长期编译和分发的许可证；评估版不能当正式交付。
来源：https://www.devexpress.com/buy/winforms-wpf-blazor-asp-net-maui/ ; https://www.telerik.com/purchase/individual/wpf.aspx ; https://www.syncfusion.com/products/communitylicense ; https://docs.devexpress.com/GeneralInformation/405494/trial-register/set-up-your-dev-express-license-key

**离线部署**：开发机按许可证配置包源与许可；源代码记录依赖和固定版本，离线包/缓存内包含合法依赖；两个 Release EXE 在断网 Windows 真机运行；主控 WinUSB 唯一会话、协议与数据采集由业务层持有。

## 6. 比较与准入：受控真实 POC

只选**一套 DevExpress 正式稳定试用版**接入一个可运行的真实 R1 工作区小范围样板；如许可无法获得或其核心测试达不到标准，则用同一 TEST 项目和任务在 Syncfusion 35.2.17 复现，Telerik 2026.4.1201 用来交叉校验。

A. **项目环境与法务**：可合法获取 30 天评估包；本机 `net10.0-windows` Release restore/build/start 成功；项目仓库无令牌、key、试用 DLL；不因此修改主控板 USB 协议。

B. **TEST 编辑真实任务**：50+真实步骤/嵌套流程可以多选、选区保持；跨用例 Ctrl+C/V、拖动/粘贴/禁用和单次 Undo；从连续步骤提取为公共流程，原位替换调用，工程保存、重启后仍正确；跨工程有具体资源映射选择。不可仅演示选中行颜色变化。

C. **文档与布局**：两个以上用例与公共流程标签同时可见，可关闭/切换/恢复；保存时不丢未确认草稿；真实 CAN 监视不因用例切换而清空、重启或重复订阅；250+级的 XAML 弹窗与多层窗口减少；100%/125%/150% DPI 以及 1280x720/1920x1080 关键操作完整可达。

D. **CAN/波形**：真实 USB 0x41 数据到原始日志完整，表格只消费派生/合并 UI 视图；有大量报文时渲染与鼠标操作流畅；真实波形采集和参考判定结果不变。必要时测量 CPU/内存/帧率/输入延迟并和原版本进行相同硬件基准对照。

E. **生产端**：前端主题变化不改变扫码解析、夹具状态、IGN、0x40/0x50–0x53、FLASH 进度、连续 TEST、记录/报告；真实工位才可声称验收。

## 7. 实施顺序：不要先全面替换 XAML

1. `UI-0` 锁定评估版本与合法许可/离线包来源，确定组件主题与版本管理规范；建立用户动作清单，保留现有 Release 可运行基线。
2. `UI-1` 在原 TEST 编辑真实工程中抽出选区/命令/事务契约，再以 TreeList 构建替代；先功能、后皮肤；支持多选、内联编辑、批量操作与完全可撤销。
3. `UI-2` 迁移工程工作台：DockLayoutManager DocumentGroup、工程树、可按需展示的 CAN/Inspector/运行观察；保持旧业务服务唯一实例。
4. `UI-3` 迁移工程资源、公共库、用例顺序、CAN/DBC 搜索；建立统一搜索/选择/操作模型，公共资源跨工程引用按正式领域模型执行。
5. `UI-4` 迁移专项工具的必要输入组件；波形图专项性能比选，生产端只做需要的清晰化、结果表格与进度，不按工程开发的 IDE 结构装饰。
6. `UI-5` 清理已替代的自定义交互、重复布局和无用说明；本机 Release 双 EXE、完整用户操作/真实硬件回归证据齐全后才可标记完成。

**不得宣称已完成**：本文件仅完成源码审查与外部厂商事实核对，尚未获取合法试用/正式授权、未修改 R1 源代码、未做 Windows/USB/CAN/ECU 测试。
