# AutoTest 试验分支的工作与证据

[研发规则](../../../AGENTS.md) · [架构](../../r1/product-design/WEB_UI.md) · [八区操作](../../r1/product-design/UI_WORKFLOWS.md) · [验证流程](UI_ITERATION.md) · [分支历史](https://github.com/ch3758134-prog/AutoTest/commits/experiment/astra)

## 当前接续点

**当前进行 W2。** 分支 `experiment/astra`。2026-12-22 已决定 C# + React + TypeScript + WebView2。已建立双入口资源构建、WebView2 离线审查宿主和真实 TEST 读写消息通道。隔离 Playwright 使用正式构建资源和 C# 测试驱动，已验证等待参数修改、撤销、重做、保存及从磁盘重开。宿主实际窗口尚未运行，生产准出 NO-GO。继续补齐结构编辑、布局矩阵和真实 CAN 只读投影，再进入 W3。

- **上一次产品基线** 为 [38bb8702](https://github.com/ch3758134-prog/AutoTest/commit/38bb870247c8e35eb51a5cb2230c48e081d5fb6e)，[8d0b0146](https://github.com/ch3758134-prog/AutoTest/commit/8d0b0146ad78f4f6182d674d9a67511ff91c2f2c) 为该轮操作单与记录。原机回执称 Release 零警告零错误，1,588 项通过，无失败与跳过。原生 WPF 在途改动已进入历史候选，禁止再做一次。没有证据表明新架构已完成。
- **本轮首个可交成果** 是真实 TEST 和 CAN 的离线工作区。正式配置通过 C# 读写、React 编辑、无头操作、重新加载独立核验。不能停在脚手架、首页、静态样例、纯 JS 数据、截图或设计文档。
- **优先顺序** 为错件、误动作、停止受阻、数据丢失和假通过优先，其余按 W0～W8。仅确实依赖外部条件的子项可先记缺口，继续独立工作。无需等待下一条聊天或逐页批准。禁止接管桌面、真实设备接入、在其他分支实施或强推。

### 下一项怎么选

UX 是工作区，W 是研发顺序，E/P/T/H/U 是原有 18 组验收场景。三者不分别建立待办列表。按本表找首项，读取对应章节和真实入口，完成后原地推进。

| 阶段 | 直接实施 | 必须留下的证据与下一步 |
|---|---|---|
| W0 环境与首个反例 | 核对实际项目引用、桌面编辑器命令、测试和资源。按 [D2](../../r1/product-design/WEB_UI.md#d2)、[V1](UI_ITERATION.md#v1) 落实锁文件、双入口构建、测试命令、隔离输出。复用旧 STA 基线，写首个能识别截断的反例 | 干净输入能重复构建，前端类型检查独立运行，浏览器有可证明的失败检测。缺工具按 V1 处理。直接进入 W1 |
| W1 贯通读写 | 按 [D3–D5](../../r1/product-design/WEB_UI.md#d3) 和 [V2](UI_ITERATION.md#v2) 实现同一 C# 处理器、WebView2 适配及测试进程。先做握手、真实打开、读取、修改等待时间、保存和重新加载 | 从实际文件读回修改。拒绝旧版本、重复操作、离线设备写和越权路径。原生映射和网页运行结果分列，禁止只接测试管道 |
| W2 首个完整工作区 | 完成 [UX2](../../r1/product-design/UI_WORKFLOWS.md#ux2) 及必要 UX1、UX3。工程端嵌入整个 TEST 区，包含用例、结构表、属性浮窗、CAN 栏。按 [V3](UI_ITERATION.md#v3) 做矩阵、四种反例和对照 | 五用例九步样例、连续编辑、取消、重开、选区、撤销、跨文档、长内容和窄屏均有证据。代码已接入真实宿主，离线新入口可构建。无可修复的共用阻断就继续 W3，不等待人工截图 |
| W3 工程与 TEST 完整能力 | [UX1](../../r1/product-design/UI_WORKFLOWS.md#ux1)、[E1–E4](../../r1/product-design/ENGINEERING_TEST.md#e1)。资源绑定与替换、共享定义、正式调用、跨用例、控制流、断点和调试许可。补完带类型公共流程 | A/B 两次调用、各两轮、外部改写和保存失败。调试选 B 不改变正式 A/B。参数回归见下。真实运行缺口留在对应 E 项 |
| W4 专业数据 | [UX3](../../r1/product-design/UI_WORKFLOWS.md#ux3)、[UX4](../../r1/product-design/UI_WORKFLOWS.md#ux4)，按 T1、T2、T4 接入 DBC、CAN 收发配置与回放、标准和波形判定 | 同一信号在编辑、监视配置、TEST、历史中的解释一致。核对失效订阅、替换周期期限、共同区间与缺路证据。没有获准原件不得伪造实测 |
| W5 专业操作 | [UX5](../../r1/product-design/UI_WORKFLOWS.md#ux5)、[UX6](../../r1/product-design/UI_WORKFLOWS.md#ux6)。UDS 序列、烧录准备、按键与台架共用授权和设备投影 | 工程配置重开一致。离线拒绝、占用互斥、旧回执与未知状态不通过。真实通信仅列工位缺口 |
| W6 记录 | [UX8](../../r1/product-design/UI_WORKFLOWS.md#ux8) 和 [H1–H2](../../r1/product-design/STATION_RECORDS.md#h1)。接通两个程序的只读查询、详情和导出 | 多根历史、损坏来源、重复条码、原始观测、schema 1/2、原件只读和重开。无现场记录时不替 G4 签字 |
| W7 生产 | [UX7](../../r1/product-design/UI_WORKFLOWS.md#ux7)、[P1–P6](../../r1/product-design/STATION_RECORDS.md#p1)。接入独立 Production、原生停止、扫码许可、烧录、TEST、收尾和记录 | 离线不可启动，角色与入口隔离，重载不重发，首因与终态一致。用 C# 回归核对停止不依赖网页。真实窗口和硬件列 G2–G4 |
| W8 统一候选 | 核实迁移后的所有消费者与旧入口，检查清洁构建、包内容、旧工程可读、重启、异常、资源与性能，做 [Full](UI_ITERATION.md#v1) | 同一产品 SHA 的完整回执、受影响的 18 组证据、新操作单、外部缺口和回退条件。仍有离线阻断就回对应 W 项，不能用交接文档结项 |

### 迁移与回退

- **切换单位是完整工作区。** W0～W2 从 Desktop 的 TEST 开始。未迁移区继续原有入口。完成的工作区接到试验分支对应的显式离线审查路径，使用真实编辑和读写能力。保留 `--offline-ui-review` 隔离语义。浏览器测试不能调用正式 EXE。真实工位默认路径在缺少对应 G2 与工位授权前不自动切换。
- **一个会话一个所有者。** 同一文档、订阅、工位和执行不能同时从两套界面写入。接管前清点原有命令和测试，做等价或明确改善的对照。使用同一宿主组合点选择路径，禁止新增永久用户开关。禁止自动切换在线模式。保留原有未迁移能力、故障保护和回退依据，实际替代并复核后再移除失效入口。
- **升级判据。** 每一阶段按本次影响面做真实回归。先有一个前后端都接通的任务，再扩展同类入口。具备重复验证条件仍缺能力时继续研发。若新的共享机制使关键能力倒退，先修它。确实不能消除的回归只撤回受影响部分，保留测试与可验证原因，其他独立项继续。
- **W3 的明确缺口。** [E3](../../r1/product-design/ENGINEERING_TEST.md#e3) 中类型化输入输出不能按早期“第一阶段空参数”永久延期。按既有类型系统做显式输入、局部变量、输出赋值和每次调用隔离。正例为同一版本两次调用输入不同、输出分别写回，各自循环不互串。缺参、错型、输出目标无效、递归、异常、取消和零轮未赋值都要拒绝或不回传。编辑、保存重开、编译、执行和证据要一致，无参数旧工程仍能用。禁止靠共享同名变量规避。
- **无人值守范围。** 以 [V5](UI_ITERATION.md#v5) 的方式在当前会话内持续实施，只有用户明确中止、执行条件确实耗尽，或达到[集中验收](#收敛验收和回退)才交接。仅剩外部条件时写清楚哪一条被什么挡住。旧历史台账不作为新任务。

### 每次结束留下什么

只更新上方首项指针、对应证据格与必要的历史依据。用“产品提交、W 和 UX 编号、用户可做的事、失败反例及实际结果、缺口、下一动作”接续。不要只报构建成功或测试总数。遇到并发提交先比较影响，不得强推，文档提交不借用未生成的自身 SHA。

### 当前迁移证据

| 路径 | 本轮可核查的事实 | 下一动作 |
|---|---|---|
| W0～W8 | 设计已定，尚无新产品提交及实际测试结果。不得把下方原生候选结果归给迁移版 | W0 建立前端与测试入口，W1 贯通等待步骤写入与重开，W2 验证完整 TEST 工作区 |

开始实施后用实际阶段行替换此占位。记录已实现能力和有效范围，原 18 行保留场景语义，证据列按已验证范围更新。新旧证据分别保留其适用版本。

## 旧版回执

以下表格属于 8d0b0146 及之前的原生 WPF 候选，供定位回归和已解决问题。记录当时的测试范围，不计作 Web 版本验收。

| 已验证的子条件 | 证据与剩余范围 |
|---|---|
| E3 | 公共流程编辑器接回固定版本的嵌套调用选择器，排除自身；保存时沿用依赖图校验，循环引用拒绝。隔离工程验证两次调用独立展开。声明了参数的公共流程目前仍拒绝执行，输入输出映射尚未实现 |
| E1–E3、U1 | [c3433f42](https://github.com/ch3758134-prog/AutoTest/commit/c3433f42) 用隔离工程验证公共流程复制、撤销重做、保存重开；[96377ada](https://github.com/ch3758134-prog/AutoTest/commit/96377ada5f18e0c1c8829a22ce4f5b54832a3c70) 替换原生表格并隔离离线启动设置。STA 测试构造正式资源、两端窗口和已填充编辑器，测量布局，验证选区与草稿。实际键鼠、焦点、DPI 和连续操作待负责人检查 |
| P1–P4 | [06124730](https://github.com/ch3758134-prog/AutoTest/commit/06124730) 验证新扫描撤销旧启动许可及旧回调隔离；[7b0501e0](https://github.com/ch3758134-prog/AutoTest/commit/7b0501e0) 验证本地 HID 绑定。 [3f4836b4](https://github.com/ch3758134-prog/AutoTest/commit/3f4836b4) 保留有效超限并阻止缺证据时误判；[fb7135f0](https://github.com/ch3758134-prog/AutoTest/commit/fb7135f0) 保留首个失败和中断证据。实物扫码、启动及工位闭环未验 |
| P5/P6、H1/H2 | [75eaa368](https://github.com/ch3758134-prog/AutoTest/commit/75eaa368) 阻止中断后按正常完成自动松夹；[098f6cc8](https://github.com/ch3758134-prog/AutoTest/commit/098f6cc8e5f0e2692bc80a228da15f496b3a6077) 历史 SQLite 只读查询和导出不改原件。跨根、实物复检、异常恢复和真实归档仍须独立证据 |
| T1–T4 | [1c22ffaa](https://github.com/ch3758134-prog/AutoTest/commit/1c22ffaa1fe) 与 [9f43736d](https://github.com/ch3758134-prog/AutoTest/commit/9f43736d07e) 验证 DBC 帧格式及旧回调隔离；[9e97fc65](https://github.com/ch3758134-prog/AutoTest/commit/9e97fc65f793f6184535263a40b071d430493e88) 隔离替换任务的旧期限；[e7e4d61c](https://github.com/ch3758134-prog/AutoTest/commit/e7e4d61c2442bcb550e6f97e4cf31327857d6a3b) 诊断接收先登记再发送，按代次失效释放；[d962ac6d](https://github.com/ch3758134-prog/AutoTest/commit/d962ac6d20908cd0570149997c7665ac3b347f59) 标准截取限制在多路共同观测范围。CAN、诊断、烧录与波形实测待工位 |
| P6 | 工位恢复日志目录被文件占用或不可读取时拒绝开始，避免将访问错误误认为无待恢复记录。隔离文件反例已验证，现场恢复仍未验 |
| H2 | 历史来源超过 16 个仍可只读发现，损坏来源明确提示；来源检查在后台，关闭取消查询，查询只保留最近 500 条。隔离 SQLite 回归覆盖 18 个来源及取消。跨重启现场检索仍未验 |
| U2 | 复用同一 TEST 文档的规范序列化，编辑、撤销、重做的脏状态经实际 STA 编辑器核对。多通道 A/B 拖动按有序时间二分查找。实测帧率、输入延迟和大记录负载仍未验 |

| 对象 | 可信的已知事实 | 不可继承的结论 |
|---|---|---|
| [96377ada](https://github.com/ch3758134-prog/AutoTest/commit/96377ada5f18e0c1c8829a22ce4f5b54832a3c70) | 恢复原基点 8715cde5 的本地改动并合入管理更新。原生 DataGrid、可见行选区恢复、离线启动设置隔离。Release 0/0，Desktop 625/625 | 真实窗口交互和 DPI 仍待负责人验收。离线测试不能证明实际工位行为 |
| 远端历史候选 [08938369](https://github.com/ch3758134-prog/AutoTest/commit/08938369ce6bce4c57ddfd972966c0cf4377bc88) | [当时回执](https://github.com/ch3758134-prog/AutoTest/blob/67e4ae917a27d84ceff207c59bcccae921c75acd/docs/project-management/current/README.md) 记录 1,560 项通过。下表是这一版的子条件索引 | 不代表任何整组验收通过。后续纯管理提交不增加产品能力。旧盘 R1 或同名 EXE 不得混入对照 |

## 怎样验证一次改动

- **先确定原来哪里会错。** 用场景编号定位同一输入的正常结果与一个只改变一项条件的反例。复用真实入口、已有回归和获准副本。没有复现时标明静态推断，优先找能区分原因的观察点，禁止造实物或结果。
- **查一个事实的所有消费方。** 例如同一 `Car_State` 由哪个判据消费、依据哪条原始观测、哪处拒绝、界面和历史怎样解释。对照 [H1](../../r1/product-design/STATION_RECORDS.md#h1)。若记录正确、界面错误，修展示。若记录拒绝真实观测，修关联。若确缺原件，保留未完成。
- **每次扩大检查有理由。** 工程身份或资源变化查 E、P1/P2、T、H2。执行流变化查 E3/E4、P4/P5、H1。主控会话变化查 P、T、H1。报告变化查 P4～P6、H、U1。公共控件变化查两个入口与 U。按实际依赖增减，纯文档变更只查规则、链接和可接续性。
- **回执随成果。** 业务提交说明场景、原问题、输入、实际变化、正反例结果及未验项。下表按“产品 SHA · 证据方式 · 观察到的范围和结果 · 缺口”索引。可链接已有脱敏回执，不能贴敏感原件。若缺对照就写缺对照。失败证据保留到相同条件被复核。改动影响到的旧结论标待复核，不相关证据保留原适用范围。

## 端到端验证场景

每行必须能回答两个问题。正常操作如何被确认？条件改变后，系统最容易在哪里给出错误答案？表内描述验证范围，已有能力经核对后保留。证据栏仅索引试验观察，不改变 R1 正式工作状态。

**历史基点的场景覆盖口径。** 在 `08938369`，研发端报告全量自动化通过，当时没有完整执行任何一条 E/P/T/H/U 端到端场景。表中测试类仅证明其自动化子条件，不能推定窗口操作、连续流程或实物结果通过。这些结果不自动继承到新版本。

| 编号 | 用真实对象完成的任务 | 必查反例与判定 | 证据 |
|---|---|---|---|
| [E1](../../r1/product-design/ENGINEERING_TEST.md#e1) | 新建或打开 HydEPB，绑定 DBC、公共流程、波形、烧录与 TEST，保存后重开 | 同一用例被调用两次，定义数、调用数、标准数分别正确。缺资源指向具体引用，不能显示成正常空工程 | 自动子测：ProjectCompositionContracts / ProjectResourceManagement / ProjectDbcCurrentUse；端到端未跑 |
| [E2](../../r1/product-design/ENGINEERING_TEST.md#e2) | 复制到另一工程，替换 DBC 或标准，修改并撤销 | 同名异物、外部修改、写入失败、自动保存期间切换。原工程不被改变，失败保留草稿，执行不读错版 | 自动子测：ProjectResourceManagement / ProjectWorkspaceChangeClassifier / WaveStandardAuthoring；端到端未跑 |
| [E3](../../r1/product-design/ENGINEERING_TEST.md#e3) | 多选结构化步骤跨用例粘贴，提取公共流程，配置参数、变量、条件、选择与循环 | 引用冲突、嵌套块、零次循环、重复调用。拒绝非法依赖，独立复制不相互改写，单次撤销恢复完整结构 | 自动子测：FrozenStepEditorInteraction / TestStepReuse / AuthoringAndRuntime；跨用例 UI 未跑 |
| [E4](../../r1/product-design/ENGINEERING_TEST.md#e4) | 运行到、断点、单步、跳过、暂停恢复，再跑完整工程 | 未到达分支、准备失败、停止后重入。跳过不计通过，准备成功不计功能通过，调试选择不污染生产 | 自动子测：RealExecution / PlanCompiler / ContinuousProjectRun；WPF 调试交互未跑 |
| [P1](../../r1/product-design/STATION_RECORDS.md#p1) | 用已绑定 COM 和 HID 分别扫码，完整原文立即可见、唯一匹配并等待启动 | 无匹配、多匹配、失效路径、残帧、键盘、同路径重连、无效新码及旧回调。不得保留错误启动许可 | 自动子测：StationBarcodeMatcher / HidBarcodeFrame / ScanIdentityPolicy / SerialBarcodeFrameDecoder；实物扫描未跑 |
| [P2](../../r1/product-design/STATION_RECORDS.md#p2) | 充分准备后以实体键或软件 START 启动，确认同一工程和当次实物 | 记录位置不可写、无可达判定、扫码后工程改变、重复 START、运行中扫码。拒绝无效启动且不重复致动 | 自动子测：ProductionBarcodeContract / ProductionCatalogRouting / ProductionOperatorViewContract；真实 START 未跑 |
| [P3](../../r1/product-design/STATION_RECORDS.md#p3) | 检查夹具、IGN、ECU CAN1 新帧、前置烧录实进度和校验 | 旧帧、CAN0、发送 ACK、超时、校验失败、烧录中 STOP。错误对象不得进入后续阶段 | 自动子测：EcuCanFixtureFeedback / DeviceDiagnosticSession / PhysicalCan1FlashFence；USB/CAN/电气未测 |
| [P4](../../r1/product-design/STATION_RECORDS.md#p4) | 全部调用依次执行，跟随当前步骤。合格和真实功能失败各有原始数据 | 准备成功而无有效判定、失败后后续操作成功、波形无数据。不能覆盖失败或误报 PASS | 自动子测：RealTestRecordSession / InspectionRunFacts；真实整台流程未跑 |
| [P5](../../r1/product-design/STATION_RECORDS.md#p5) | 分阶段检查暂停、恢复、红键及软件停止，验证已执行和未执行部分 | 停止与最后回执同时发生、USB 断开、记录写入失败。首因区分人工与故障，一次受控收尾，不补跑普通步骤 | 自动子测：ProductionInterruptionPresentation / StationActuationRecoveryStore / OperatorReceiptWriter；实体 STOP 未跑 |
| [P6](../../r1/product-design/STATION_RECORDS.md#p6) | 收尾确认后重新扫码做下一台及同编号复检 | 周期停止未确认、夹具状态未知、重启后残留、旧设备迟到响应。未满足恢复条件不得放行，复检重新烧录并独立归档 | 自动子测：ProductionCatalogRouting / ProductionIdentityIsolation / OperatorReceiptWriter；跨重启复检未跑 |
| [T1](../../r1/product-design/DEVICE_TOOLS.md#t1) | DBC 搜索编辑和实时解码，同一报文在 TEST、手动台架发送，在监视器查看并离线回放 | 大量 ID、相同名称、删除信号、旧帧以及回放切实时。核对原始字节、物理值、方向、次数和来源 | 自动子测：DbcWorkbench / DbcEditorWorkflow / UnifiedCanInteraction / LiveDbcSignalDecoder；真实 CAN 与回放连续流程未跑 |
| [T2](../../r1/product-design/DEVICE_TOOLS.md#t2) | 周期 CAN 和 KEY_SIM 跨普通用例与窗口保持，明确停止指定周期任务 | 无关 ID 不受影响。工程停止与生产整台收尾分开。设备断开不推断输出，旧操作不得落到新连接 | 自动子测：PeriodicCanDeadline / ManualCanBatchFence / PhysicalTestRunFence / KeyActionCatalog；实物发送未跑 |
| [T3](../../r1/product-design/DEVICE_TOOLS.md#t3) | UDS 多请求序列保存重开，独立及生产烧录核对配置、固件和回执 | NRC、超时、分帧缺失、通道占用、取消、重连及校验失败。无串应答、无遗留占用、无敏感数据泄漏 | 自动子测：IsoTpUds / UdsLiveSequenceContract / UdsDiagnosticFence / PhysicalCan1FlashFence；ECU 诊断和烧录未跑 |
| [T4](../../r1/product-design/DEVICE_TOOLS.md#t4) | 多路电流采集、离零至回零截取、手调 A/B、保存多标准、关闭重开、TEST 整体判定 | 静止伴随通道、弱动作、尖峰、起点已非零、尾部不回零、无数据。保留原迹和相对时间，不以截取替代判定 | 自动子测：WaveFeatureAnalysis / WaveComparator / WaveCropStore / WaveAnalysisConfig / WaveCheckScope；实测波形未跑 |
| [H1](../../r1/product-design/STATION_RECORDS.md#h1) | 从一次检测回读各实例、原始 CAN、波形、数据库、JSON、HTML 和 ZIP | 磁盘故障、关键帧丢失、附件损坏、终态标记缺失。只允许保留可证明的结论，禁止伪完整 | 自动子测：ProductionInspectionArchive / OperatorReceiptWriter / RunRecordContract / RealTestRecordSession；现场归档未跑 |
| [H2](../../r1/product-design/STATION_RECORDS.md#h2) | 连续两台及复检后换存储目录、重启、检索并导出旧报告 | 相同条码不同运行、重名文件、工程后来被编辑、导出失败。各次证据独立，原件和旧导出不被破坏 | 自动子测：InspectionOutputStorage / RunRecordContract / OperationTraceAndExport；真实跨重启检索未跑 |
| [U1](../../r1/product-design/ENGINEERING_TEST.md#u1) | 两个程序分别完成各自主任务，覆盖 100%、125%、150% 缩放、窄窗、长中文与长条码 | 按实际窗口核查关键数据、浮窗、键鼠、焦点、回退、当前步骤、停止入口与错误定位。不能靠截图局部美化判通过 | 自动子测：R1ProductWorkflowContracts / StandaloneProductionHost / TableHeaderLayoutContract；未启动窗口，缩放与视觉未测 |
| [U2](../../r1/product-design/ENGINEERING_TEST.md#u2) | 大量用例连续编辑，CAN 持续刷新时调试、切页，长波形拖动，查询导出历史 | 观察输入反馈、卡顿、订阅释放、旧结果晚到和证据丢失。对比同一设备、数据规模和动作，不用主观流畅度代替测量 | 没有受控 UI/负载实测；订阅、时序单元测试只覆盖子条件 |

## 试验有没有价值

| 复盘事项 | 可以复核的改善 | 发现问题后的固定处置 |
|---|---|---|
| 同一业务能否完成 | 对照同工程、设备、动作和输入规模，观察多余确认、重新选择、跨页次数、数据丢失和实际耗时 | 主路径更长或损失已用能力时撤回无益部分。无实测不填性能成绩 |
| 能否解释异常 | 同一执行分别改变一次功能超限、停止、证据缺失，界面、报告、重开三处都能指出原因 | 三种情况仍被合并时，追查首次失去区别的边界，增加能暴露原错误的行为回归 |
| 能否自主继续 | 重新接手能定位唯一下一项、沿用既有证据、主动覆盖同类入口，无需用户复述 | 重复决策就将反例落回负责的业务章节。重复实现就收回到唯一责任方。检查失真就改验证条件 |

测试数、提交数、耗时和模型自评分都不能单独提高成熟度。一次尝试没有区分出原因时更换观察点。同因连续两次没有新证据时停止重复同一做法，保留最小分歧和可验证预测，转向独立项。严禁因此降低原验收条件。

## 收敛、验收和回退

[验收操作单与历史基线](ACCEPTANCE_RUNBOOK.md)。新候选须在 W8 更新实际版本和离线操作单。

| 阶段 | 证据和负责人 |
|---|---|
| G1 软件 | 固定产品 SHA 通过 [Full](UI_ITERATION.md#v1)、[Windows Release](../../../HOST/README.md) 和全部可离线集成工作。按版记录无头浏览器、真实 C# 服务、STA 与宿主未验范围。未解决的关键软件阻断不得转交人工兜底 |
| G2 交互 | 负责人用同一构建集中检查两个真实 WebView2 宿主、安装离线性、焦点和输入法、主路径、浮窗、CAN 恢复、DPI、连续操作、原生停止可达及故障恢复。只在已授权范围验证，不以无头 Chromium 或浏览器缩放替代 Windows 结果 |
| G3 工位 | 负责人另行安排获准工位。正常、功能失败、人工 STOP、断连、烧录失败、无数据、收尾异常和复检均关联真实输入、设备版本和检测身份。禁止为取得样本在生产工位强造危险故障 |
| G4 记录 | 按同一次真实检测查原始 CAN、波形、数据库、各报告、归档失败及重启回读。确认运行身份、首因、数据和结论一致。可先做离线检查，不替代现场证据 |
| G5 综合准出 | 负责人按同一候选和全部 18 组证据决定。无证据或仍有关键阻断保持 NO-GO。接受试验、授权回迁与正式发布分别决定 |

**只交一份验收操作单。** 给出产品 SHA、实际两个 EXE 绝对路径、经核实的离线启动方式和副本位置。按工程端、生产端、另行安排的真实工位列出动作、期望与反馈定位。不要让负责人整理资料或排查版本。只凭旧路径、未知开关或默认启动可能接触设备时，不交作离线验收。

**回退。** 试验不采纳时保留独立 R1。格式变化先用隔离副本核验升级失败、原件可读和回退限制。回退用可追溯的逆向提交，不改写历史，不假设自动恢复实物或数据。若后续获准回迁，在目标基线上复核差异，不带入试验专属权限。正式管理关系见[管理入口](../README.md)。
