# AutoTest 界面架构 · C#、React、TypeScript 与 WebView2

2026-12-22 · `experiment/astra` · 独立 UI 研发路线已修订，尚待实施和负责人体验

[系统决策](ARCHITECTURE.md#已决定的取舍) · [实建 UI 蓝图](UI_BLUEPRINT.md) · [工作空间通用行为](UI_WORKFLOWS.md) · [无桌面验证](../../project-management/current/UI_ITERATION.md) · [当前任务](../../project-management/current/README.md#当前接续点)

## D1

**产品形态。** 继续离线 Windows 单机、两个 EXE、一个工位。两端保留 .NET 10、WPF/Prism 启动和原生宿主，采用本地静态 React 工作区。正式程序不依赖开发服务器、Node、浏览器调试端口、账户、云端或另装前端服务。当前第一交付为 [D6](#d6) 的完整双端 UI 体验环境，统一真实组件与可替换端口。正式 C# 接线和真实 Production 受控切换在体验收敛后继续。允许重写旧工作区和布局。

**选择理由。** 现有 WPF 已有 STA、资源与业务测试。保留这些回归。把高频交互放进可独立运行的同一份前端后，研发可用 DOM、可访问性树、边界测量和真实持久化结果自查。此前 HTML 样例只用于表达设计意图，不能复制其临时数据模型充当产品。体验环境使用同一正式组件，只更换端口装配，不复制浏览器演示编辑器。

| 取舍 | 决定与代价 |
|---|---|
| WPF 与 WebView2 | 每个正式主窗口最多一个主要 WebView2。整块工作区归 React，保留必要原生边框、文件对话框、运行保护与故障提示。不同标签不各建 WebView。标准 WPF WebView2 采用不重叠的兄弟区域。浮窗、拖动提示、菜单在同一 DOM 内，禁止跨 HWND 叠放。无需先引入合成控件 |
| 迁移大小 | 原生默认控制保留，UI 体验阶段允许整体替换 React 工作空间。在正式切换时以功能为单位替换，禁止每格嵌入网页、两棵树双向同步或两个编辑器同时持有一份草稿 |
| 其他方案 | 不引入 Electron、第二套桌面运行时、常驻 HTTP 服务、远程站点和生产用 CDP。WebView2 的代价是 Runtime、进程恢复、桥接和宿主验收。把这些成本纳入候选比较 |
| 采纳依据 | 同输入检查操作数、可见有效行、关键字段、焦点、故障恢复、保存重开、长列表负载和缺陷检出能力。无同条件对照就写缺对照，禁止依据技术偏好宣布提速 |

```mermaid
flowchart TD
  W["Windows 双程序宿主"] --> R["本地 React 工作区"]
  R --> B["WebView2 消息适配"]
  P["无头 Chromium 同一前端"] --> Q["测试专用进程管道"]
  B --> S["C# 界面请求处理"]
  Q --> S
  S --> A["Application 业务会话"]
  A --> E["工程、TEST、专业算法和记录"]
  A --> D["仅真实获准会话可接入设备"]
  N["原生停止入口和实体输入"] --> A
  A --> V["带版本的只读状态与回执"]
  V --> S
```

此图仅说明真实服务联调与产品两条路径。独立体验按 [D6](#d6) 装配，不调用该 C# 路径。各传输在独立环境选择，不在一个会话中并存。离线构造根不注册真实设备、自动连接、扫码、生产写入和设备命令。即使网页发来格式完整的启动请求，仍被 C# 拒绝。测试进程只处理隔离工程和批准的记录副本。

## D2

**代码落点。** 下面是目标路径，按现有仓库的同职责实现就地复用。创建前先检查真实引用，不能假定已有模块完全解耦。保持 solution、受控包版本与现有构建约定。

| 落点 | 职责和依赖方向 |
|---|---|
| `HOST/web/` | 单 npm 工程，正式 desktop.html、production.html，独立 Review 入口与输出。按 [D6](#d6) 分应用组合、类型端口、公共控件、可组合功能和模拟装配。Production 不导入工程编辑器 |
| `HOST/src/AutoTest.Contracts` | 只放跨边界需要的 DTO、命令名字、错误码、版本。不要暴露 WPF 类型、任意文件路径、设备句柄或可反射调用的对象 |
| `HOST/src/AutoTest.Application` | 复用服务，组织请求校验、业务命令、投影、权限和取消。原先在 ViewModel 内的业务决定按使用路径迁出，不能让网页调用 ViewModel 或另写解释器 |
| `HOST/src/AutoTest.OperatorUI` | 复用共同的 Windows 宿主适配、Runtime 探测、加载与故障处理。共享适配不得反向依赖任一 EXE。若现有引用造成环，先移除反向依赖，不再复制宿主 |
| `AutoTest.Desktop`、`AutoTest.Production` | 各自组合启动、模式、已获准服务、原生停止和恢复。保留 XAML 启动边界与旧入口直至该路径可替换。两个 EXE 不能互相引用新逻辑 |
| `Projects / Testing / Devices / Specialists / FlashLab / Records` | 继续持有工程读写、TEST 语义、设备会话、算法、烧录和证据。保持工程文件与报告版本，禁止因 UI 迁移另存一份网页工程 |
| `HOST/tests/AutoTest.UiDriver/` 与 `HOST/web/tests/` | 一个仅用于测试的 .NET 控制台传输适配和浏览器用例。复用真实 Application 与既有测试资产。只被测试目标调用，禁止打包到两个 EXE。测试支持不成为第三个产品端 |

**技术基线。** 本阶段复用现有锁定栈，并按下列选型补齐兼容正式补丁，直接依赖写确切版本并提交 `package-lock.json`，记录实际 Node、npm、.NET SDK、WebView2 SDK、Playwright 和浏览器版本。禁用预发布与浮动 latest。后续用 `npm ci`，升级独立验证。无须让负责人再次选库。

- 研发使用 Node 24 LTS、npm、React 与 react-dom 19 同版、TypeScript 6 严格模式、Vite 8 与兼容的 React 插件。启用 `strict`、`noUncheckedIndexedAccess`、`exactOptionalPropertyTypes`、`isolatedModules`。Vite 打包前独立执行 `tsc --noEmit`。
- **组件选型确定为 Ant Design 6 + @ant-design/icons 6（MIT）承担表单、浮窗、菜单、普通表格和状态，Dockview React 免费 MIT 包承担工程端停靠组合，Apache ECharts 6（Apache-2.0）Canvas 承担波形显示，现有 @tanstack/react-virtual 3 承担高频/长表和 TEST 展平树。** 复用 React 19 与现有 Vite、Zod、Vitest、Playwright，统一紧凑 token、CSS variables、语义 HTML 和系统字体。ECharts 只显示分桶及曲线，A/B 由独立交互层和服务原始数据计算。不得为同一职责引入多套组件库。正式补丁在本地核对依赖、许可证、离线构建与兼容后锁定；遇实际阻断先验证最小替代，不把常规选型交用户。禁止付费/Enterprise/CDN/外部资源。
- React 局部状态只存选区、展开、滚动、未应用文本和可撤销的视图偏好。用 `useSyncExternalStore` 按文档或通道订阅不可变缓存，快照未变返回相同引用。禁止每帧重建全树。开发打开 StrictMode，重复挂载、卸载和订阅不得触发业务写入。写命令只从明确用户意图发出。
- C# 使用稳定版 `Microsoft.Web.WebView2`，沿用 `HOST/Directory.Packages.props` 集中锁定。桥用 System.Text.Json，TS 侧 Zod 4 严格校验并推导类型。单元测试用 Vitest 兼容稳定版，浏览器用 `@playwright/test` 1.x 与匹配 Chromium。所有新增包核实来源、许可和离线可分发性，记录在现有依赖说明。
- 仓库内不提交 node_modules、dist、浏览器缓存、用户数据目录、私有工程、日志和测试生成物。只把确需共享且已脱敏的小型配置纳入既有测试资产。开发命令和分发约定见 [自动验证](../../project-management/current/UI_ITERATION.md#v1)。

## D3

**宿主启动顺序。**

1. 先解析 Desktop 或 Production 和显式 `--offline-ui-review`。在创建任何硬件服务前选定组合根，离线禁止枚举或连接 USB、COM、HID、自动扫码及设备输出，也不读写操作者的最近工程和工位设置。宿主决定身份与角色，网页不得提升。
2. 加载从当前构建产生的静态资源。Vite 两入口、相对资源基址、文件名带内容指纹，打包清单登记构建 ID、协议主版本、入口和所需资源。构建 ID 绑定提交与输入内容，不能靠修改时间。两个 EXE 引用同一次构建的产物，按入口依赖清单复制，避免旧分块混入。Release 缺件、错版、漏入口或复制冲突直接失败。
3. 用 Evergreen Runtime 为默认方案，安装前核实已有可用版本，隔离工位可随交付准备官方离线安装包。固定 Runtime 仅在明确要求锁版并安排更新责任后使用。研发不得自行改变现场安装或系统设置。Runtime 不在、版本不满足使用的 API、资源损坏、UDF 不可写均在原生区域给具体原因，禁止悄悄联网或从旧目录加载。
4. 在 WPF STA 线程异步初始化 WebView2。用户数据目录按程序与模式隔离，普通模式放本机可写的应用目录，审查和测试用独立临时目录。创建前挂好导航、消息、权限和进程故障处理。在 STA 取必要参数后交给异步服务，回到相同 Dispatcher 发送。不得在回调里阻塞等待、启动嵌套消息循环或做大文件处理。
5. 只映射随应用发布的只读资源目录到 `https://autotest.example/`，用 `SetVirtualHostNameToFolderMapping` 与 `Deny` 限制跨源访问。分别只允许本程序入口及清单内同源资源。资源目录不得指向工程、可写记录根或用户下载目录。禁止外站、用户提供的 HTML、任意文件导航、子框架、弹窗、下载、未经许可的系统协议和浏览器设备权限。报告在应用中用结构化事实渲染。
6. 默认 CSP 只允本地自有脚本与样式、同源图像和字体。禁止外连、第三方脚本、对象、框架、表单提交、内联脚本与动态代码执行。虚拟行定位等确需样式属性时只开放样式属性并限制为计算出的数字。Ant Design 样式生成、Dockview 尺寸、ECharts 资源须在集成阶段验证 CSP；优先静态提取和可信 nonce 样式、限定数值样式属性，不放宽脚本、来源或宿主权限。禁止网页持有密钥、访问材料、任意路径读写或通用宿主对象。发布构建不包含测试挂钩、调试端口或开发服务器地址。
7. 先完成 D4 握手、首份状态和订阅，再按 C# 现有条件显示命令。加载中、握手失败、资源错版和未知状态不得显示可启动。保留真实程序原有经批准的连接行为，不把网页挂载、刷新或恢复解释成连接、启动、复位或继续。

**原生边界。** 实物操作期间保留 WebView 之外独立、明确可用的原生停止与工位故障提示，位于相邻区域，不覆盖网页。实体按键仍由 C# 接收，浏览器焦点不得截获设备命令。软件停止统一汇入现有工位会话，不能取代硬接线急停。未验证受控操作可用之前，不将新宿主切为真实工位默认入口。

## D4

**消息合同 v1。** 产品只用 `window.chrome.webview.postMessage(object)` 和 `PostWebMessageAsJson`。页面监听 message，宿主仅处理顶层文档的 WebMessageReceived。入站同时核对当前顶层 URI、消息来源、角色、会话、大小、允许的命令、参数和当前业务许可。消息失败不得降级成直接调用原生对象。下面字段为协议名，既有领域 ID 可以直接映射。

| 消息 | 必需语义 |
|---|---|
| 启动 | 宿主每次受信文档加载生成新 sessionId。前端先注册监听，再发 `ui.hello`，含 v、requestId、buildId、期望入口。宿主返回 `ui.ready`，给出本次 sessionId、实际模式、能力集和初始状态版本。握手前只接受 hello。旧页面回执不投递给新页面 |
| 请求 | `v, kind=request, sessionId, requestId, name, scope, payload`。涉及编辑再带 baseRevision 和 operationId。作用域是宿主已给出的工程、文档、实例或当次会话身份。设备授权和操作者角色只从宿主取 |
| 应答 | `v, kind=reply, sessionId, requestId, ok`，成功给 result 和对应 revision，失败给 error 的 code、可读原因、对象、字段及可执行的恢复动作。受理、完成、物理确认和正式结案分开 |
| 通知 | `v, kind=event, sessionId, streamId, seq, name, scope, payload`。同一订阅按序，重订阅换 streamId。全量快照带 seq 水位，水位之后再应用增量。遇到缺号、基版不合或缓冲溢出丢弃不可信增量并取新快照 |
| 操作查询 | `operation.get` 按原操作身份和授权作用域查已受理、完成、拒绝或未知。断页或超时先查询原事实，未知时不自动重发。重新握手不重置业务幂等记录 |

- JSON UTF-8、camelCase、固定枚举、未知版本或未知命令拒绝。ID、修订、长序号和高精度时间戳用无损字符串，长度有上限。禁止 NaN、重复键、越权字段和非预期 null。命令与消息类型做判别联合。C# 必填校验和拒绝未知成员，TS 用严格 schema。先生成 C# 合法样例交 TS 解析，再反向传入 C#，两侧共享拒绝向量。不得在 TS 重写工程语义。
- v1 单条 JSON 限 256 KiB，超限分页，单批列表先限 200 条并按实际字节再缩减。长树只发索引和所需行，旧页失效整页拒绝。单项过大转受控分段读取，按资源、版本、偏移和总量核对。不得截断后当作完整数据。上述为试验预算，不能改变采集或协议上限。
- 请求等待默认 5 秒后显示“等待确认”，这是交互提示，不能据此判业务超时。读请求可取消并忽略迟到回执。写入按 operationId 与作用域去重，同 ID 同内容返回原结果，同 ID 异内容拒绝。持久性依赖现有保存版本、工位受理与记录事实，禁止仅靠前端去重。页面退出不等于取消已经受理的动作。
- 主控连接代次、扫码事件、InspectionId、文档 revision 与 WebView sessionId 相互独立。旧成功和旧失败都不能污染新对象。对旧角色、旧文档、旧连接的请求在进入服务和真正写出前分别校验。权限变化不等待 React 刷新。
- 错误至少能区分 `INVALID_MESSAGE / NOT_ALLOWED / OFFLINE / STALE_REVISION / STALE_SESSION / BUSY / NOT_FOUND / STORAGE_ERROR / OUTCOME_UNKNOWN`。错误保留已有领域原因。禁止把任何错误映射成空列表、0、已停止或通过。

### 首批调用

| 名称 | 业务输入与输出 | 不可违反 |
|---|---|---|
| `workspace.open`、`document.read` | 宿主颁发的资源句柄、工程 ID、文档 ID → 当前版本、定义、实例、阶段和分页行 | 选择文件由宿主明确操作，测试根仅允许隔离副本。拒绝网页传入绝对路径、路径逃逸及失效句柄 |
| `test.apply` | baseRevision、稳定节点和一次编辑意图 → 新内存版本、受影响节点、持久化状态 | 修改、结构移动、复制、撤销和重做调用同一 C# 编辑事务。冲突保留草稿。选择变化不触发保存 |
| `document.save`、`document.close` | 文档身份与目标版本 → 持久版本或明确缺口 | 自动保存合并同文档请求。关闭和运行先处理未决草稿，再等对应保存，不用旧回执清除新修改 |
| `test.plan`、`debug.capabilities` | 调试或正式范围 → 真实编译计划、错误、命令许可与定位 | 临时勾选不得改正式顺序。离线只验证计划，不能产生实物事实 |
| `view.subscribe`、`view.unsubscribe` | 允许的主题和作用域 → 订阅 ID 与对应快照 | 卸载和重订阅无泄漏。浏览器不可订阅另一个角色的私有主题 |
| `history.query`、`history.detail` | 条件、分页与已授权运行身份 → 只读事实及不完整提示 | 不重新解释历史判定，不用生产记录作为默认演示数据 |

后续按 [S1～S5](PROFESSIONAL_TOOLS_TEST.md#s1)的已定工具与调用合同增加或复用具体命令，逐个列出允许角色、离线许可、必要状态、输入、回执、失败及反例。工具操作引用、TEST 发生、周期任务和采集引用与网页 requestId 分开，不能用当前页面或选中行承担业务身份。禁止提供通用 `invoke`、脚本执行、直接 USB 或 SQL 通道。调试运行、正式 START、暂停、恢复、STOP 等使用各自的既有处理器。STOP 不得被浏览器批量消息、普通编辑队列、失效的业务页面或大表刷新阻塞。

### 首条可执行合同

真实联调阶段保留下面的同一请求从 C# 合同测试、无头页面和宿主适配三个入口指向相同的编辑事务。以下 ID 仅为结构示意，运行时必须从实际打开结果与握手获取。测试样例不能作为现场记录。

```json
{
  "v": 1,
  "kind": "request",
  "sessionId": "review-1",
  "requestId": "req-7",
  "operationId": "edit-3",
  "name": "test.apply",
  "scope": {
    "projectId": "project-1",
    "documentId": "test-1"
  },
  "baseRevision": "12",
  "payload": {
    "action": "setWaitDuration",
    "stepId": "wait-1",
    "durationMs": 2250
  }
}
```

| 变化 | 处理器和页面必须共同满足 |
|---|---|
| 编辑成功 | 只修改所选文档中该 StepId。回复原 requestId、新 revision、已应用值和保存状态。异步保存未完成前不能提示已落盘 |
| 相同 operationId、相同意图、换 requestId | 当前有效会话先核权再检索历史操作，复用首次结果并回应新的 requestId，不因首次改版再执行一次，不多一次撤销记录 |
| 相同 operationId 改成另一等待值 | 以冲突拒绝，值不再改变。请求身份与业务去重身份不同 |
| 另一个新意图仍携带旧版 | 返回 STALE_REVISION 和当前版本，不重放，保留草稿。旧页面、错误文档和已撤销权限更早拒绝 |
| 保存期间切到另一文档 | 持久回执只结清原文档对应版本。新文档标题、选区及脏状态不变化。新进程重开原件要能读回 2250 ms |

将同一组实际输入、DTO、错误和用户可观察结果加入跨语言回归。这里定义传输层的意图名，C# 复用已有编辑命令，不建立第二套步骤格式。

## D5

**更新和故障。** 软件发布、界面刷新、正式采集各有独立生命周期。

| 事实 | 默认传送策略 | 超载或故障 |
|---|---|---|
| 操作结果、工位阶段、首因、故障与终态 | 独立优先队列，立即发，宿主保存可回读状态 | 不与监视合批。缺序重新取快照，禁止靠消息数量判断完成 |
| CAN 监视 | C# 以通道、方向、帧格式、ID 聚合最新帧和累计计数，初始每 50 ms 最多一次显示批量更新 | 每订阅最多一份在途显示批与一份待合并批，慢消费者合并最新值。正式逐帧记录走独立链路。显示跳帧与原始丢帧分别统计 |
| 波形 | C# 持有原始时间与样本，按视口和像素宽度返回分桶峰谷及原始索引。A/B 放手后回到原样本和共同时间轴 | 多路分片按同一视口版本提交，晚到曲线不得覆盖新缩放。比较、截取和归档不使用绘图降采样值 |
| 大树、DBC 和历史 | 查询分页、增量更新、稳定键与虚拟行。搜索、切换和版本变化取消旧读 | 不因滚动重新解析完整资源或创建新设备订阅。回收行不能丢失草稿或改变选中对象 |

显示批量和绘图节奏仅约束投影。禁止按浏览器帧率驱动等待、周期 CAN、KEY、诊断保活、采集、关断或进度判定。标签隐藏后停止不必要绘图，恢复时重新请求快照，不停止业务。

**页面故障的固定处理。** 导航、崩溃、ProcessFailed 或 BrowserProcessExited 时先隔离故障实例，关闭其订阅并撤销页面写入机会。保留工位会话及已受理命令，禁止自动重新发动作。按故障种类区分页面、浏览器进程与无关辅助进程。原生故障提示及停止入口仍由宿主管理。工位运行时遵循 [P5、P6](STATION_RECORDS.md#p5) 的真实保护规则，界面故障不授权放松工艺、自动松夹或越过确认。无法证明运行监督可用时阻止新启动并交现有故障策略处理，不由网页另设安全策略。

无活动写入时可重建一次宿主并重新握手。已应用未落盘的数据由 C# 保存协调器恢复。未应用草稿采用按文档和基版隔离的进程内临时草稿缓存，明确区分已接收和未确认。失去最后一笔未同步输入时提示重新核对，不得承诺恢复。重新进入以真实状态为准，工位未恢复、保存未确认或连接待核实均不得自动继续。

## D6

**独立 UI 研发组合根（2026-12-22）。** 同一份正式 React 前端独立运行、交互和测试，使布局、模块、业务投影与操作路径先由负责人体验确定。当前优先实现本节，不等 C# 接线。模拟只发生在独立研发装配，不产生真实物理或正式业务事实。D3～D5 的真实权限、通信及生命周期继续有效。

| 模式 | 组合根、访问范围与责任 | 交付与验证 |
|---|---|---|
| UI_REVIEW | Vite 专用体验入口，内存/浏览器 IndexedDB 模拟端口。设备、CAN、诊断、采集、TEST 和工位由场景服务提供；无驱动、SDK、C# 或真实路径依赖 | 本机浏览器，明确“UI 体验 · 模拟数据”，两个角色均完整可操作。Playwright 独立浏览器检查 |
| SOFTWARE_INTEGRATION | 现有 UiDriver 与显式离线审查，经桥接真实 C# 处理和隔离文件；--offline-ui-review/--web-ui-review 保持物理拒绝 | 编辑保存、协议/算法、权限拒绝、消息/版本、真实文件与隔离记录，.NET 回归；无虚假设备事实 |
| PRODUCT | 双正式 EXE 组合根、真实 C# Application、设备与授权、正式存储；未验证的新 Web 执行链不切默认入口 | D3～D5、G1～G5；不得装配 Review adapter 或假扫码 |

- 三种环境共用产品 UI、领域类型、命令与结果语义，各自在启动时选择唯一适配器。组件不根据模式复制一套页面；模拟 adapter 不得在真实 Bridge 失败时用作回退。
- Review 使用专用 Vite 配置、入口和独立输出 dist-review。正式 dist 只含 desktop.html/production.html 与正式资源清单。正式 build graph 和打包清单必须排除 review/**、scenario 资源、模拟事件驱动器、测试存储及生产注入入口。验证两端均不能装配 Review；禁止只靠隐藏按钮、查询参数或运行时 if。无测试 flag 可让真实组合根变成模拟器。
- 体验服务器仅绑定 127.0.0.1 专用端口（默认 4178；冲突明确报告，不杀其他进程）。使用独立 origin 与 IndexedDB autotest-ui-review-v1，profile 按体验工作区隔离。**同一 profile 内工程端与生产端共享已保存工程目录、独立资料与模拟记录，角色各自保存导航、布局、草稿，写权按同一模拟单工位独占。** 默认同一页返回启动页后切角色，前一角色必须显式结清任务并断开，不自动恢复连接、扫码或执行许可；第二页可只读浏览但不能取得第二份写权。自有自动化浏览器使用临时 profile，不能改负责人体验资料。负责人同一入口可重开，重置必须明确操作。具体样例及切换规则见 B12；角色选择只在体验启动页，正式生产没有角色切换。
- 模拟记录、样例输入、导出和日志均标记来源 UI_REVIEW、scenarioId、reviewRunId 等，文件名含 REVIEW。界面顶部持续标明环境，不每行重复；“已连接”“PASS”等属于该模拟场景。测试专属 JSON 包不伪装正式 .autotest 或生产数据库/记录。模拟扫码、实体键事件、故障选择只在独立控制条/fixture port，由产品组件接收同样形状的状态。真实服务拒绝 Review 来源与类型，统计不扫描体验目录。
- 不读取真实扫码枪、主控、串口/HID、烧录工具、真实密钥、工程原件及正式存储。合成 CAN、UDS 参数、固件名、电流值和编号不复制客户资料。真实离线无设备仍拒绝写入；原生独立停止和工位保护不变。

### 前端模块与依赖

一个 HOST/web npm 项目、一个正式组件实现，按以下职责原地迁移，不为改名保留旧重复 Workspaces。

| 模块 | 责任与公共入口 | 状态归属 |
|---|---|---|
| src/app/ | Desktop/Production composition、导航、文档注册与恢复、状态条、停靠组合 | 当前工程、活动工作空间、打开文档、布局；不吞全部业务状态 |
| src/core/ | 类型化命令/查询/订阅、schema、端口、身份、异步请求和缓存；真实 Bridge 为适配器 | 连接代次、作用域缓存、服务投影；不直接引用 feature |
| src/shared/ | Ant Design 主题、公共表格/树、属性浮窗、选择器、工具栏、错误与空态、键盘、图表原语 | 仅展示和可逆交互状态 |
| src/features/projects/ 与 test/ | 工程资源/引用、正式顺序、TEST 编辑和调试、公共流程；公开 panel/dialog / typed actions | ProjectId+DocumentId+revision 草稿；RunId/occurrence 观察指向端口事实 |
| src/features/can/ 与 dbc/ | CAN 发送/任务/监视/过滤，信号定义与编码；同一观察模块可注册至其他工作区 | 文档、通道/帧键、任务、各实例独立筛选/滚动 |
| src/features/uds/ 与 flash/ | 目标、请求/流程、响应及详情；烧录配置、进度、结果 | 草稿/配置 ID，会话及操作 ID，不同目标/实例分开 |
| src/features/wave/ | 采集、视图、A/B、区间、标准与比较证据 | captureRef、标准 ID、AnalysisViewId+sourceRevision+cursor |
| src/features/bench/ | 命名 KEY 动作、IGN、夹具与手动控制 | 配置草稿、操作请求，回读来自服务 |
| src/features/production/ 与 records/ | 操作员状态与命令，检索、只读详情、证据定位 | InspectionId、扫描代次、记录来源；Production 不导入工程编辑 |
| src/review/ | 专用入口、fixture registry、模拟端口、时钟/任务队列、隔离持久化、scenario 控制条 | 拥有模拟任务和状态机，禁止访问真实 Bridge/设备/记录 |
| tests/review/ 与现有联调 tests | 独立组件/模块、完整任务、场景反例和隔离检查；已有真实驱动只供集成 | 各测试 profile/seed 隔离，固定输入可重放 |

依赖 app→各模块公开入口→shared/core；模块用类型化命令、上下文、导航和选择协议组合，不读取兄弟私有 hook/store，无循环依赖。不增加全局巨型 store 或第二状态管理框架，延续 React 局部 state 与按作用域 useSyncExternalStore 缓存。应用根持有 session，feature 关闭释放订阅、DOM、定时器与读请求，不停止服务任务。相同文档唯一草稿；分析及观察可有多实例、独立来源/游标。布局/挂载不触发业务命令；恢复失败回默认布局，不丢编辑。Production 只读证据可共用展示控件，不能继承工程权限。

### 应用端口、共享契约和状态

组件不直接 new Bridge()、不读 window.chrome 或按测试模式修改按钮逻辑。根注入统一 typed port，复用 D4 与 Zod schema；按领域定义 Request/Reply/Event 判别联合与 typed actions。以下行为必须支持，名字可映射现有 D4 命令：

| 能力 | 输入/输出 | 异步与错误 |
|---|---|---|
| 握手、上下文 | role、mode、buildId、sessionId、capabilities，项目和来源 | mode 由根赋予，不由页面升级 |
| 查询/订阅 | scope、版本、游标、筛选 → 快照/事件/分页 | 缺序、迟到、取消和重订阅按 D4；空与错误分开 |
| 文档及资源 | 身份、基版、operationId、编辑/采用意图 → 新版、持久版、草稿 | 冲突不清新改动；重复只应用一次 |
| 设备/工具/执行 | 连接代次、所有者、对象、typed inputs、动作 → 受理、task/run/captureRef、状态与终态 | 受理≠完成；取消等待≠停止；超时/未知查原 operation，不重发 |
| 工位/记录 | 模拟扫码/实体事件仅 fixture port，普通 START/STOP 经产品端口；InspectionId、输入、发生、结果与来源 | 记录失败、收尾未知、无数据、非预期 NRC 分别解释，保存与判定不混用 |

端口领域有正常、错误与邻接作用域样例，Review 和真实 adapter 消费同 schema。UI 需要尚不存在的真实字段时依 S/P/T 定义前端契约，在接续页记录待映射、期望来源、真实完成点与物理边界；不改产品格式、固件或猜 ECU 参数，不因缺真实字段阻塞体验。Integration 阶段再补 DTO 与应用服务，双向合同测试。不为模拟另建正式 API。真实服务不接受合成身份或来源。

### 模拟场景数据和完整使用行为

确定场景 + 可控时钟 + 最小模拟任务状态机，禁止散落页面 setTimeout 假成功。服务持有模拟任务，组件消费交互响应。体验正常速度，自动化可控制时钟、故障点。配置、顺序、参数变化影响状态和结果；停止选中、切页、保存重开真正改变隔离数据。初始未连接待扫码，主动动作须显式触发，重开文档不恢复旧连接/执行许可。

首版合成 DEMO_EPB 只按 [B12](UI_BLUEPRINT.md#b12--首版体验数据任务和预期结果明确实现样本) 的统一样本落实（五定义六实例、两次不同保持参数的调用、诊断请求与序列、双通道/帧格式、双路波形、普通锚定和显式采集、20Key 多段动作、模拟烧录/记录、唯一条码规则）；不在本节定义第二组默认值。独立资料与已采用工程对象身份不同，负责人保存后的版本在同一 profile 直接供生产匹配；示例仅预填配置和历史，不预置已连接/已运行。测试控制条可选场景：

| 场景 | 动态行为 |
|---|---|
| 正常 | 模拟连接、相关 CAN 流量/周期、UDS 对应响应、采集就绪及曲线；编辑序列并按明确动作与参数推进；生产按 P 阶段保存模拟记录 |
| 空/加载/长数据 | 延迟快照、空表、多路长表和大波形，固定 seed；切源后的旧事件不能覆盖 |
| 协议与测量失败 | NRC、超时、挂起、未知、跨来源、波形超差/缺路/缺口，固定输入可复算；不生成真实证据 |
| 断连/占用/停止 | 运行中切连接代次，旧响应延迟，选中停止不误伤；暂停显示不暂停任务，重开查询状态 |
| 生产异常 | 匹配失败/歧义、资源缺失、烧录失败、功能失败、STOP、归档失败、收尾未知，复检新身份、恢复前不放行 |
| 持久化故障 | 写失败模拟回执、损坏引用、失效布局/版本，正常实际保存到隔离 IndexedDB，新进程重开；明确重置与导出 |

模拟只需表达完整操作及可确定的反例，不实现 ISO-TP、真实调度精度、完整正式 DSL 编译、正式工程/记录格式、实际协议或第二套生产安全系统。R09 中 IF/SWITCH/LOOP 等在受限示例内根据用户编辑与合同推进，未覆盖输入明确报模拟不支持；不能固定演出或无视编辑。波形数值用明确合成真值/纯计算 fixture，正式算法仍 C#；不把体验状态机作为生产算法未来迁移。完整正常与异常体验不可因业务接线缺项拖延。

### 构建与演进

当前浏览器直接体验，无需 WebView2/正式 EXE 或 .NET。原生真实执行路径保留。纯前端迭代执行 Review 与正式前端构建、包隔离检查。后续接真实 Bridge、Windows 宿主，维持同一份认可后的产品前端，不维护两套页面。按 [V1～V5](../../project-management/current/UI_ITERATION.md) 提供正常启动、观察、验证与反馈；体验后再验证真实文件、输入法/DPI、实际许可、原生停止及工位。回退通过 Git 与副本，不倒退真实业务能力。

## 技术依据

- Microsoft Learn 的 [WPF 叠放限制](https://learn.microsoft.com/en-us/microsoft-edge/webview2/platforms/wpf)、[线程模型](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/threading-model)、[进程故障](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-related-events)和[性能建议](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/performance)支持单一宿主、异步调度与批量更新。
- [本地资源](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content)、[来源与消息校验](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)、[数据目录](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder)、[Runtime 分发](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)用于确定部署边界。
- [Node 维护版本](https://nodejs.org/en/about/previous-releases)、[npm ci](https://docs.npmjs.com/cli/v11/commands/npm-ci/)、[Vite 构建](https://vite.dev/guide/build)、[独立类型检查](https://vite.dev/guide/features)、[严格类型](https://www.typescriptlang.org/tsconfig/strict.html)、[React 订阅](https://react.dev/reference/react/useSyncExternalStore)、[StrictMode](https://react.dev/reference/react/StrictMode)、[虚拟列表](https://tanstack.com/virtual/latest/docs/introduction)、[Zod](https://zod.dev/basics)和[拒绝未知成员](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/missing-members)为工程选型依据。版本线、目录、消息预算和 UI 判据是本项目决定，仍由首轮实际构建与对照验证。


- 新组件依据：[Ant Design v6 及 React 支持](https://ant.design/docs/react/migration-v6/)、[Ant Design 许可](https://github.com/ant-design/ant-design/blob/master/LICENSE)、[Dockview 许可](https://github.com/dockview/dockview/blob/master/LICENCE.md)、[ECharts 下载与许可](https://echarts.apache.org/en/download.html)、[ECharts 坐标轴](https://echarts.apache.org/handbook/en/concepts/axis/)。资料确认能力及许可方向，具体锁定版本、视觉与性能仍待本地验证。
