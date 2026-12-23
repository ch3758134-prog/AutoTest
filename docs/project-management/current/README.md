# AutoTest 试验分支的工作与证据

[研发规则](../../../AGENTS.md) · [架构](../../r1/product-design/WEB_UI.md) · [第一版界面实建蓝图](../../r1/product-design/UI_BLUEPRINT.md) · [八区操作](../../r1/product-design/UI_WORKFLOWS.md) · [验证流程](UI_ITERATION.md) · [分支历史](https://github.com/ch3758134-prog/AutoTest/commits/experiment/astra)

## 当前接续点

**当前活动目标：UI-0 → UI-1 独立完整 UI 体验候选，待 Luna 实施。** 2026-12-22 负责人要求解除旧 UI 设计束缚、独立研发、全程参与后续体验。首版具体设计已完成，待实施。上一轮管理修订基于 [6c1c2012](https://github.com/ch3758134-prog/AutoTest/commit/6c1c20121425290d5a6caf265ab68d60f76b12b7)。该 HEAD 已比旧固定候选前进，含工具/采集研发成果；本轮只静态审查与设计，未重新构建或执行这些新增实现。保留所有已有业务改动与在途工作，不回退到旧版本，不改 R1/main。

**本轮 Astra 复审定案（2026-12-23）：** 以 [fe7b4eb7](https://github.com/ch3758134-prog/AutoTest/commit/fe7b4eb7fb4e5d5711a988fc9898ecbfa0fbb49c) 首版设计为审查基点。按独立工具→资源采用→TEST 参数/发生→整台→记录实际连续路径复审；核对现有 KeyActionCatalog、UDS 文档/服务目录/结果与字段、WaveCheckScope、WaveFeatureRules、WaveCropAnalysis。已明确单一有效 DBC 与各文档解释来源、共享资料采用事务及返回、协议/字段/流程分层、默认普通锚定波形和显式采集、多段按键、调试范围与整台试运行、同 profile 保存工程后直接匹配生产。以 [UI_BLUEPRINT.md](../../r1/product-design/UI_BLUEPRINT.md) B1～B13（尤其 B3～B12 的具体操作和 B13 的 R01～R14 连续操作单）作为本阶段唯一具体设计；D6、UX、S4 与 V1～V5 同步。样例及新体验交互为明确设计决定，不代表真实服务已接通。六批连续实施固定，Luna 不再承担产品组织决策。本次纯文档、静态审查与样本核算，不宣称运行任何新代码、浏览器、Windows 或工位；保留所有已有业务与验证证据。

| 活动项 | 直接实施 | 交付边界 |
|---|---|---|
| UI-0 独立框架 | [D6](../../r1/product-design/WEB_UI.md#d6)、[V1](UI_ITERATION.md#v1)：注入端口、独立 Review 构建、合成场景/存储、模块与实例、现代组件与停靠；替换旧巨型工作区 | 无 .NET/硬件依赖可启动，R01/R04/R13 和隔离验证 |
| UI-1 全局可操作 UI | [UI_BLUEPRINT](../../r1/product-design/UI_BLUEPRINT.md) B2～B13 实建与 [R01～R14](UI_ITERATION.md#v2)：完整工程与专业工具/TEST/生产/记录，含失败、保存重开和组合；沿 S0～S5 业务语义 | 连续完成全部可体验任务、Review All、正式前端/包排除；推送、回读、用户单一启动入口；状态 UI_REVIEW_READY / WAITING_OWNER_FEEDBACK 或如实标不足 |
| UI-2～UI-5 | 负责人实际体验，管理端综合反馈修订，Luna 连续落实每轮，检查关联模块 | 仅按真实反馈确定已接受体验，待反馈不自行通过 |
| Integration & Acceptance | 对照已确认 UI 接线，按 S6 和原软件/现场验证收敛 | 正式软件、Windows、工位和归档各分开；G5 NO-GO 直至真实条件完成 |

UI-0→UI-1 不等待组件确认或真实接线，不做第二套 HTML 演示或机械恢复旧布局。当前旧 UI_CHECKS 的精确宽度仅供旧测试复现，迁移相应测试以新任务规则为准。初始 UI 规则可按反馈重构；真实定义、执行、判据、记录和授权边界不变。组件使用 Ant Design 6、Dockview MIT、ECharts 6 与现有虚拟列表，版本本地核对锁定。按[反馈与证据](UI_ITERATION.md#v5)，每轮只在这里记录候选、实际完成任务、反馈、跨模块影响、未验及下一项。无真实反馈不得代填。当前用户反馈：整体 UI 组织不顺、旧方案影响大改，需要独立完整体验；尚无新候选体验确认。

**历史软件候选与新的 UI 体验等级分开。** 下方验证固定源码为 08b4ee4a64e32d182155fcd8a7cac57676415130；新增提交与本次设计都不能继承为已验。G2/G3/G4 未验，G5 NO-GO。禁止 Computer Use、桌面操作、正式 EXE 自动启动或真实硬件动作。

### 固定候选证据

- Windows .NET SDK 10.0.400、Node 24.14.1、npm 11.12.1。完整 Release 解决方案构建 0 错误、0 警告。8 个测试项目共 1597 通过，0 失败、0 跳过。前端类型检查、2 项单测和构建通过，43 项无头 Playwright 通过，另有 2 项性能检查通过。
- 性能样本为隔离的 1400 步 TEST 与小型波形。预热后 30 次选择的 DOM 提交 P95 为 29.5 ms，30 次波形预览到下一帧 P95 为 0.3 ms，拖动期间 0 次请求。35 次监视订阅均收到释放回执。测量不代表 Windows 屏幕呈现、真实采集或设备时延。
- 两个 Release 输出的 Web 清单均指向上述源码 SHA，构建 ID 为 `d6b3a1ee244c5d80e06042c2997bd7df60b765efb258ba1f8a8a8435b3ce6eaa`，清单内文件摘要核对无差异。原始日志位置和 EXE 摘要见操作单。
- 无头验证使用隔离工程及真实 C# 请求处理器，覆盖编辑、保存重开、结构与选区、草稿恢复、失效版本、只读记录、生产状态投影和布局。无头浏览器不证明 Windows WebView2 宿主实际启动。
- 原生页面仍提供实际受控执行；新网页的 TEST 预检、断点和生产状态展示未替代实体运行链路。按照 D3，受控操作与原生停止的现场验证完成前，不切换真实工位默认入口。

### W0～W8 接续

以下为历史证据索引，不决定当前实施顺序。

| 阶段 | 已实现和已验证范围 | 尚需验证 |
|---|---|---|
| W0 / W1 | 锁定前端依赖、双入口资源构建和摘要、隔离请求处理、真实 TEST 文件读写及宿主接线 | Windows WebView2 初始化、部署环境和故障恢复现场验证 |
| W2 / W3 | TEST 结构与多选编辑、跨用例复制、撤销重做、保存重开、映射、公共流程类型化调用、预检与断点；长文档分页和草稿恢复 | Windows 焦点、输入法、键鼠和真实运行授权 |
| W4 / W5 | DBC 编辑与编码预览、CAN 监视投影和手动配置、波形证据、A/B 拖动与多路标准、UDS/FLASH 离线配置、按键目录；编辑草稿隔离 | 真实 CAN、设备会话、采集、UDS 和烧录的获准现场验证 |
| W6 / W7 | 两端只读历史查询、详情和导出；生产状态投影、角色隔离及原生停止边界 | 真实工位扫码、执行、停止、恢复、归档和跨重启证据 |
| W8 | 同一产品 SHA 完成全量软件回归、资源摘要核对和离线操作单 | G2 人工窗口验收及 G3/G4 实物验证，完成前不作 G5 放行 |

### 迁移与回退

按完整工作区迁移，保留已验证的原生业务与物理安全边界。同一会话仅有一个文档和设备所有者。新宿主通过显式离线参数进入，重载不重发命令，原生停止不依赖网页。回退保留原生入口和原工程格式。真实工位默认路径在受控操作完成相应验证前保持不变。

[18 组端到端场景](#端到端验证场景)用于后续真实集成与验收，不作为本轮 UI 体验的真实设备前置条件。继续保留逐项证据边界。历史回执和本轮软件子测均不能推定完整场景通过。设计复看与 G2 分开。后续固定候选按操作单集中验收，实物场景另行授权。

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

当前第一门槛为 [UI-1](UI_ITERATION.md#v4) 的可操作体验候选，Review All、正式前端构建与隔离证据、真实反馈分别记录。下列 G1～G5 仅真实软件/工位交付阶段使用，模拟结果不计入。体验入口的交付项按 [操作单](ACCEPTANCE_RUNBOOK.md#当前-ui-体验操作单)核实。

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

