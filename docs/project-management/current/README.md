# AutoTest 试验分支的工作与证据

[执行规则](../../../AGENTS.md) · [设计决策与来源](../README.md) · [架构](../../r1/product-design/ARCHITECTURE.md) · [分支历史](https://github.com/ch3758134-prog/AutoTest/commits/experiment/astra)

## 当前接续点

**当前接续为尚未取得完整证据的 E1–E4、P5/P6、H2、T3/T4 和 U1/U2。** 按下表顺序处理可独立验证的部分；完整场景仍以同一次执行的证据为准。最新已发布回执 [0bef71da](https://github.com/ch3758134-prog/AutoTest/commit/0bef71da329a85e9e25586f030e2fd3867db156f) 已回读。本轮全量 Release 0 错误、0 警告，1,588 项通过、0 失败、0 跳过。生产准出仍为 NO-GO。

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

以上是离线子条件，不能代表整组场景通过。已按资源图和 STA 测试检查窗口构造及布局，禁止桌面自动化或主动启动 EXE。负责人按集中验收清单核对真实交互、窗口缩放与实物。下一步按顺序核对尚可离线验证的阻断，再交付固定候选和现场操作单。

| 对象 | 可信的已知事实 | 不可继承的结论 |
|---|---|---|
| [96377ada](https://github.com/ch3758134-prog/AutoTest/commit/96377ada5f18e0c1c8829a22ce4f5b54832a3c70) | 恢复原基点 8715cde5 的本地改动并合入管理更新。原生 DataGrid、可见行选区恢复、离线启动设置隔离。Release 0/0，Desktop 625/625 | 真实窗口交互和 DPI 仍待负责人验收。离线测试不能证明实际工位行为 |
| 远端历史候选 [08938369](https://github.com/ch3758134-prog/AutoTest/commit/08938369ce6bce4c57ddfd972966c0cf4377bc88) | [当时回执](https://github.com/ch3758134-prog/AutoTest/blob/67e4ae917a27d84ceff207c59bcccae921c75acd/docs/project-management/current/README.md) 记录 1,560 项通过。下表是这一版的子条件索引 | 不代表任何整组验收通过。后续纯管理提交不增加产品能力。旧盘 R1 或同名 EXE 不得混入对照 |

**原工作树不在场时。** 先查远端后续提交是否已含这份改动，若已包含，改用对应产品提交继续。若仍只在原机，不得把当前克隆的干净状态写成“本地修改已清理”。保留第 0 项，先做不与在途文件冲突的独立工作。没有原件证据时不宣布替换完成。

### 下一项怎么选

先处理有证据的错件或误动作、不能停止、假通过、丢工程或丢证据，再处理阻断主路径的错误。其余按下表顺序。并列先选能消除多个入口共同根因的项，再按编号。每次只推进一条有明确出口的业务路径。已满足且有证据的子项直接复用。编号链接打开详细行为，下面的场景表给出相应回归线索。

| 顺序与依据 | 按顺序完成的工作 | 能转下一项的依据 |
|---|---|---|
| 0　[U1](../../r1/product-design/ENGINEERING_TEST.md#u1) | 原工作树先按 AGENTS 保全差异，核对工程和生产启动依赖、许可、原生树表及主题。沿实际资源和命令查多选、层级、双击与滚轮边界，复查 CAN 栏 320 DIP 和隐藏恢复 | 无桌面检查通过，依赖变更覆盖两个 EXE 和受影响测试。记录哪些仍需真人操作。提交本地有效改动、推送回读。不得修复桌面工具错误 267 或要求提供密钥作为前置 |
| 1　[E1](../../r1/product-design/ENGINEERING_TEST.md#e1) → E2 → E3 → E4 | 用一份隔离工程建立 K 的 A/B 两次调用、每次两轮的判定 S。应用再取消一次编辑，跨用例复制、撤销、保存、释放会话、从磁盘重开。独立核对保存失败和外部修改 | 两个独立调用、引用和层级不漂移，调试只选 B 后生产计划仍为 A、B。命令与计划一致。计划不能证明实际观测。验证失败不损原件 |
| 2　[P1](../../r1/product-design/STATION_RECORDS.md#p1) → P2 → P3 | 同一工程核对登记、完整码、准备与首个动作许可。反例依次改变扫码代次、工程版本、记录位置、重复 START、新旧帧和烧录校验 | 经真实校验入口核对每个阻断及界面原因，过期准备不能授权新动作。仅验证可无设备执行的部分，记录真实链路缺口 |
| 3　[P4](../../r1/product-design/STATION_RECORDS.md#p4) → P5 → P6 → H1 → H2 | 追同一次执行到归档与历史。比较有效超限、末步前后 STOP、证据写入失败和收尾未确认。用允许使用的真实历史副本核对多根、复检、损坏与重启 | 首因、功能事实、未执行数、收尾和保存分别一致。旧报告可读，无双重结案。若没有相应原件，写具体缺口并继续独立工作 |
| 4　[T1](../../r1/product-design/DEVICE_TOOLS.md#t1) → T2 → T3 → T4 → [U2](../../r1/product-design/ENGINEERING_TEST.md#u2) | 对照工具、TEST、生产和历史解释同一份 DBC、CAN、KEY、UDS、烧录与波形输入。检查旧连接、旧到期事件、缺一路证据，测同输入下的重复解析和订阅释放 | 保存重开、来源隔离、权限、数据质量和失败解释一致。文件回读只记离线依据，保留实际负载、设备与键鼠验收项 |
| 5　[集中验收](#收敛验收和回退) | 复核两个 EXE 的业务入口、资源、依赖和离线隔离，固定候选做完整构建回归 | 逐项给实际证据、剩余外部缺口、两端路径和一次验收操作单。尚有能独立修复的阻断就返回对应项 |

**更新这个接续点。** 接手时核对最新远端、未推送提交与工作树。若已有后续成果，先按差异恢复进度。仅在当前项、重要证据、结论或阻断变化时原地更新顶部和相关证据格，队列顺序长期保留。不可只把“已读文档”填成完成。仅剩外部条件的子项可让后续工作先行，原缺口保持未验。无须每次提交后再提交一份仅含新 HEAD 的文档。

### 每次结束留下什么

接续点只需保留“已推送的产品提交、场景及正反例结果、外部缺口、下一动作”。在途文件与已推送成果分开。建议回执一行写清一件事，例如“E1 在同一工程重开后 A/B 顺序保持，写入失败仍能读到旧版。尚未核对键盘焦点。下一步用同名不同内容标准检查 E2。”这是格式示例，不计作执行结果。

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

[固定候选集中验收操作单](ACCEPTANCE_RUNBOOK.md)

| 阶段 | 证据和负责人 |
|---|---|
| G1 软件 | Windows 研发端在固定产品 SHA 执行 [Release 和完整回归](../../../HOST/README.md)。解决已知可修复阻断，完成可离线集成的路径和两端接线，逐项列出软件结果和所缺外部证据。仅此时可写“待集中验收” |
| G2 交互 | 负责人用同一构建集中看两程序。工程端新建、编辑、多选、撤销、重开、长名、属性浮窗、CAN 拖动和恢复。生产端待扫码、START 禁用、清单与历史。覆盖实际键鼠、缩放、窄窗与连续操作 |
| G3 工位 | 负责人另行安排获准工位。正常、功能失败、人工 STOP、断连、烧录失败、无数据、收尾异常和复检均关联真实输入、设备版本和检测身份。禁止为取得样本在生产工位强造危险故障 |
| G4 记录 | 按同一次真实检测查原始 CAN、波形、数据库、各报告、归档失败及重启回读。确认运行身份、首因、数据和结论一致。可先做离线检查，不替代现场证据 |
| G5 综合准出 | 负责人按同一候选和全部 18 组证据决定。无证据或仍有关键阻断保持 NO-GO。接受试验、授权回迁与正式发布分别决定 |

**只交一份验收操作单。** 给出产品 SHA、实际两个 EXE 绝对路径、经核实的离线启动方式和副本位置。按工程端、生产端、另行安排的真实工位列出动作、期望与反馈定位。不要让负责人整理资料或排查版本。只凭旧路径、未知开关或默认启动可能接触设备时，不交作离线验收。

**回退。** 试验不采纳时保留独立 R1。格式变化先用隔离副本核验升级失败、原件可读和回退限制。回退用可追溯的逆向提交，不改写历史，不假设自动恢复实物或数据。若后续获准回迁，在目标基线上复核差异，不带入试验专属权限。正式管理关系见[管理入口](../README.md)。
