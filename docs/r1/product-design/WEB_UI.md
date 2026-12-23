# AutoTest 界面架构 · C#、React、TypeScript 与 WebView2

2026-12-22 · `experiment/astra` · 已决定实施，尚未证明迁移效果

[系统决策](ARCHITECTURE.md#已决定的取舍) · [各工作区](UI_WORKFLOWS.md) · [无桌面验证](../../project-management/current/UI_ITERATION.md) · [当前任务](../../project-management/current/README.md#当前接续点)

## D1

**产品形态。** 继续离线 Windows 单机、两个 EXE、一个工位。两端保留 .NET 10、WPF/Prism 启动和原生宿主，采用本地静态 React 工作区。正式程序不依赖开发服务器、Node、浏览器调试端口、账户、云端或另装前端服务。第一条交付路径为 Desktop 的真实 TEST 编辑器与 CAN 栏。沿同一接口完成八个工作区，Production 的受控切换最后做。

**选择理由。** 现有 WPF 已有 STA、资源与业务测试。保留这些回归。把高频交互放进可独立运行的同一份前端后，研发可用 DOM、可访问性树、边界测量和真实持久化结果自查。此前 HTML 样例只用于表达设计意图，不能复制其临时数据模型充当产品。不要另做一份只能在浏览器演示的编辑器。

| 取舍 | 决定与代价 |
|---|---|
| WPF 与 WebView2 | 每个正式主窗口最多一个主要 WebView2。整块工作区归 React，保留必要原生边框、文件对话框、运行保护与故障提示。不同标签不各建 WebView。标准 WPF WebView2 采用不重叠的兄弟区域。浮窗、拖动提示、菜单在同一 DOM 内，禁止跨 HWND 叠放。无需先引入合成控件 |
| 迁移大小 | 第一阶段可以把整个 TEST 工作区作为一个宿主区域，旧工作区仍走既有路径。在切换时以功能为单位替换，禁止每格嵌入网页、两棵树双向同步或两个编辑器同时持有一份草稿 |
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

两条传输路径在不同进程环境中选择，不在一个会话中并存。离线构造根不注册真实设备、自动连接、扫码、生产写入和设备命令。即使网页发来格式完整的启动请求，仍被 C# 拒绝。测试进程只处理隔离工程和批准的记录副本。

## D2

**代码落点。** 下面是目标路径，按现有仓库的同职责实现就地复用。创建前先检查真实引用，不能假定已有模块完全解耦。保持 solution、受控包版本与现有构建约定。

| 落点 | 职责和依赖方向 |
|---|---|
| `HOST/web/` | 单 npm 工程，两个 HTML 入口 `desktop.html`、`production.html`，共用 `src/core` 的桥、状态、主题、控件。业务按 `src/features` 分工程、TEST、CAN、波形、诊断、台架、生产、历史。两个入口只组合自己的功能。Production 不导入工程编辑器 |
| `HOST/src/AutoTest.Contracts` | 只放跨边界需要的 DTO、命令名字、错误码、版本。不要暴露 WPF 类型、任意文件路径、设备句柄或可反射调用的对象 |
| `HOST/src/AutoTest.Application` | 复用服务，组织请求校验、业务命令、投影、权限和取消。原先在 ViewModel 内的业务决定按使用路径迁出，不能让网页调用 ViewModel 或另写解释器 |
| `HOST/src/AutoTest.OperatorUI` | 复用共同的 Windows 宿主适配、Runtime 探测、加载与故障处理。共享适配不得反向依赖任一 EXE。若现有引用造成环，先移除反向依赖，不再复制宿主 |
| `AutoTest.Desktop`、`AutoTest.Production` | 各自组合启动、模式、已获准服务、原生停止和恢复。保留 XAML 启动边界与旧入口直至该路径可替换。两个 EXE 不能互相引用新逻辑 |
| `Projects / Testing / Devices / Specialists / FlashLab / Records` | 继续持有工程读写、TEST 语义、设备会话、算法、烧录和证据。保持工程文件与报告版本，禁止因 UI 迁移另存一份网页工程 |
| `HOST/tests/AutoTest.UiDriver/` 与 `HOST/web/tests/` | 一个仅用于测试的 .NET 控制台传输适配和浏览器用例。复用真实 Application 与既有测试资产。只被测试目标调用，禁止打包到两个 EXE。测试支持不成为第三个产品端 |

**技术基线。** 在 W0 首次落地用下列主版本内兼容的正式补丁，直接依赖写确切版本并提交 `package-lock.json`，记录实际 Node、npm、.NET SDK、WebView2 SDK、Playwright 和浏览器版本。禁用预发布与浮动 latest。后续用 `npm ci`，升级独立验证。无须让负责人再次选库。

- 研发使用 Node 24 LTS、npm、React 与 react-dom 19 同版、TypeScript 6 严格模式、Vite 8 与兼容的 React 插件。启用 `strict`、`noUncheckedIndexedAccess`、`exactOptionalPropertyTypes`、`isolatedModules`。Vite 打包前独立执行 `tsc --noEmit`。
- 使用 CSS Modules、CSS Grid、语义化 HTML、统一 CSS 变量、系统中文字体和内置 SVG。只在长表引入 `@tanstack/react-virtual` 3。TEST 树使用按稳定 ID 展平的可见行、键盘模型和虚拟列表。波形优先 Canvas 2D，交互层用 DOM。禁止把商业组件授权、CDN 字体或在线图标作为启动条件。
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
6. 默认 CSP 只允本地自有脚本与样式、同源图像和字体。禁止外连、第三方脚本、对象、框架、表单提交、内联脚本与动态代码执行。虚拟行定位等确需样式属性时只开放样式属性并限制为计算出的数字。禁止网页持有密钥、访问材料、任意路径读写或通用宿主对象。发布构建不包含测试挂钩、调试端口或开发服务器地址。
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

W1 先让下面的同一请求从 C# 合同测试、无头页面和宿主适配三个入口指向相同的编辑事务。以下 ID 仅为结构示意，运行时必须从实际打开结果与握手获取。测试样例不能作为现场记录。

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

## 技术依据

- Microsoft Learn 的 [WPF 叠放限制](https://learn.microsoft.com/en-us/microsoft-edge/webview2/platforms/wpf)、[线程模型](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/threading-model)、[进程故障](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/process-related-events)和[性能建议](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/performance)支持单一宿主、异步调度与批量更新。
- [本地资源](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/working-with-local-content)、[来源与消息校验](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)、[数据目录](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/user-data-folder)、[Runtime 分发](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)用于确定部署边界。
- [Node 维护版本](https://nodejs.org/en/about/previous-releases)、[npm ci](https://docs.npmjs.com/cli/v11/commands/npm-ci/)、[Vite 构建](https://vite.dev/guide/build)、[独立类型检查](https://vite.dev/guide/features)、[严格类型](https://www.typescriptlang.org/tsconfig/strict.html)、[React 订阅](https://react.dev/reference/react/useSyncExternalStore)、[StrictMode](https://react.dev/reference/react/StrictMode)、[虚拟列表](https://tanstack.com/virtual/latest/docs/introduction)、[Zod](https://zod.dev/basics)和[拒绝未知成员](https://learn.microsoft.com/en-us/dotnet/standard/serialization/system-text-json/missing-members)为工程选型依据。版本线、目录、消息预算和 UI 判据是本项目决定，仍由首轮实际构建与对照验证。

