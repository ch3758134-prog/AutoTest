# AutoTest 试验分支 · 场景与接续

[研发规则](../../../AGENTS.md) · [系统设计](../../r1/product-design/AUTOTEST_SYSTEM.md) · [试验提交历史](https://github.com/ch3758134-prog/AutoTest/commits/experiment/astra)

## 当前接续点

**当前源码候选。** [`6120e6003bdb87700f2968cec2083ddb1daf4cb9`](https://github.com/ch3758134-prog/AutoTest/commit/6120e6003bdb87700f2968cec2083ddb1daf4cb9) 位于 `experiment/astra`，远端回读与本地 SHA 一致。基于 [R1@042d179da9a2bd5d1653b4e246427dcd7b9bd407](https://github.com/ch3758134-prog/AutoTest/commit/042d179da9a2bd5d1653b4e246427dcd7b9bd407)。本轮没有修改 `R1`、`main`、固件或现场工程数据。

**2026-12-21 Release 验证。** 在 Windows 工作树对 `HOST\AutoTest.sln` 执行 Restore、Release Build 和完整 Tests。Restore 与 Build 成功，Build 为 0 warning、0 error。全量测试 1560/1560 通过，0 失败：Testing 136、Devices 155、Specialists 185、Projects 117、Records 114、Contracts 5、Desktop 625、Application 223。日志为 `%TEMP%\AutoTest-astra-ui-fix-restore-final2-20261221.log`、`%TEMP%\AutoTest-astra-ui-fix-release-build-final2-20261221.log`、`%TEMP%\AutoTest-astra-ui-fix-solution-tests-final2-20261221.log`。Desktop 新增的测试覆盖 Syncfusion TreeGrid 列宽枚举、CAN 面板宽度下限及拖动后重新应用布局。

**截图问题与根因。** 用户提供的错误日志显示当时实际运行路径是 `E:\AutoTest\Host\Host\src\AutoTest.Production\bin\Release\net10.0-windows\AutoTest.Desktop.exe`，其 MVID 为 `99d5fc08-f139-4d10-9ee6-264b23680bf7`，文件修改时间为 2026-12-11。异常为 `AutoLastColumnFill is not a valid value for TreeColumnSizer`，调用栈进入 `TestEditorView.InitializeComponent()`。E 盘当前源码也仍在 `TestEditorView.xaml` 将 TreeGrid 的 `ColumnSizer` 设为不受支持的值。本候选改为 Syncfusion `TreeColumnSizer.AutoFillColumn`，并通过真实枚举解析回归测试。窄 CAN 栏的来源也有证据：E 盘 `MainWindow.xaml` 允许该列 `MinWidth=0`，拖动完成后直接保存 `ActualWidth`；本候选在拖动后重新执行布局分配，可读宽度下限为 320 DIP，空间不足时暂时收起而保留用户的显示请求。

`AutoTest.LabLinkGui` 与 `AutoTest.HardwareDebug` 不在 `AutoTest.sln`。两者分别另行 Release Build，均 0 warning、0 error。HardwareDebug 项目首次 `--no-restore` 因自身缺少 `project.assets.json` 返回 NETSDK1004；随后只 restore 了该项目，重试通过。日志：`%TEMP%\AutoTest-Astra-Restore-final-20261221-042726.log`、`%TEMP%\AutoTest-Astra-ReleaseBuild-final-20261221-042604.log`、`%TEMP%\AutoTest-Astra-Solution-tests-final-20261221-042641.log`、`%TEMP%\AutoTest-Astra-LabLinkGui-Release-candidate-20261221-042227.log`、`%TEMP%\AutoTest-Astra-HardwareDebug-Restore-20261221-042249.log`、`%TEMP%\AutoTest-Astra-HardwareDebug-Release-candidate-20261221-042321.log`。

**验证边界。** Release 与自动化测试已验证，但本轮没有完成本候选的真实桌面视觉验收。当前 Codex 用户配置没有 `SYNCFUSION_LICENSE_KEY`，`%LOCALAPPDATA%\AutoTest\syncfusion-license.txt` 也不存在；`CommunityUiLicense.Register()` 因而在创建 Desktop shell 前拒绝启动，不能据此宣称窗口检查通过。用户提供的截图则是 E 盘旧 EXE 的运行证据。未操作 USB、CAN、ECU、扫码、夹具或烧录；软件测试不能替代现场证据。固件命令对照仅读取已提交的 Main_Control 源码 HEAD `92642b89bbfad85956ada0540c689f342931ac8a`，没有改动该工作树。

**接续动作。** 下一项是取得个人 Syncfusion Community License 后，在同一 SHA 启动 Desktop，验证 TEST 编辑器能够真实加载、TreeGrid 展示及 CAN 分隔条最小宽度；随后核对项目首页和独立工具窗口。当前未执行真实 USB、CAN、ECU、扫码、夹具或烧录。试验分支不得自动合入 R1 或 main。

## 怎样恢复而不重复劳动

本节约定长期不变。上方“当前接续点”由后续研发在有效结论变化时**原地替换**。保留最近验证的产品提交、场景范围及正反例、未消除风险与证据缺口、下一项能直接做的动作和理由。关键改动把场景编号、原行为、改动原因、真实检查和未验项写入业务提交。接续点引用已存在的产品提交，不引用尚未生成的自身提交。

- **恢复**　用接续点对应的 SHA 对比最新 HEAD。若中途有未登记的业务提交，先核对实际变更，恢复已做工作，继续未完部分。没有变化的结论直接复用。上游 R1 的新提交只能作为比较依据，不自动合并。
- **覆盖**　下表最后一列只放简短的证据索引。相同提交覆盖多行可共用引用。空白“—”表示本分支尚未观察。每行区分“静态已查、缺陷已定位、修复待跑、自动测试、Windows 操作、台架实测”及实际结果，可并列。通过必须注明覆盖哪一种输入，不能以正例抵销反例。新证据推翻旧结论时标出待复核范围，历史留在 Git。
- **变更传播**　工程身份变化重查 E、P1、P2、H2。设备会话变化重查 P、T、H1。报告变化重查 P4～P6、H、U1。交互变化回到对应业务路径和 U1、U2。按实际依赖补充，纯文档更新不要求重做无关测试。
- **没有进展时**　若重复读同一资料却无法产生不同判断，改用另一个入口或一条能排除解释的观测。只剩外部条件的事项集中列出确切候选、缺少的信号和预期分歧，避免反复要求用户跑同一轮。

## 端到端验证场景

每行必须能回答两个问题。正常操作如何被确认？条件改变后，系统最容易在哪里给出错误答案？表内描述验证范围，已有能力经核对后保留。证据栏仅索引试验观察，不改变 R1 正式工作状态。

**当前候选的场景覆盖口径。** `6120e60` 的全量自动化套件及下列代表性测试类均已通过，但本轮没有完整执行任何一条 E/P/T/H/U 端到端场景。表中测试类仅证明其自动化子条件，不能推定窗口操作、连续流程或实物结果通过。`未端到端` 是本候选的明确验证缺口。

| 编号 | 用真实对象完成的任务 | 必查反例与判定 | 证据 |
|---|---|---|---|
| E1 | 新建或打开 HydEPB，绑定 DBC、公共流程、波形、烧录与 TEST，保存后重开 | 同一用例被调用两次，定义数、调用数、标准数分别正确。缺资源指向具体引用，不能显示成正常空工程 | 自动子测：ProjectCompositionContracts / ProjectResourceManagement / ProjectDbcCurrentUse；端到端未跑 |
| E2 | 复制到另一工程，替换 DBC 或标准，修改并撤销 | 同名异物、外部修改、写入失败、自动保存期间切换。原工程不被改变，失败保留草稿，执行不读错版 | 自动子测：ProjectResourceManagement / ProjectWorkspaceChangeClassifier / WaveStandardAuthoring；端到端未跑 |
| E3 | 多选结构化步骤跨用例粘贴，提取公共流程，配置参数、变量、条件、选择与循环 | 引用冲突、嵌套块、零次循环、重复调用。拒绝非法依赖，独立复制不相互改写，单次撤销恢复完整结构 | 自动子测：FrozenStepEditorInteraction / TestStepReuse / AuthoringAndRuntime；跨用例 UI 未跑 |
| E4 | 运行到、断点、单步、跳过、暂停恢复，再跑完整工程 | 未到达分支、准备失败、停止后重入。跳过不计通过，准备成功不计功能通过，调试选择不污染生产 | 自动子测：RealExecution / PlanCompiler / ContinuousProjectRun；WPF 调试交互未跑 |
| P1 | 用已绑定 COM 和 HID 分别扫码，完整原文立即可见、唯一匹配并等待启动 | 无匹配、多匹配、失效路径、残帧、键盘、同路径重连、无效新码及旧回调。不得保留错误启动许可 | 自动子测：StationBarcodeMatcher / HidBarcodeFrame / ScanIdentityPolicy / SerialBarcodeFrameDecoder；实物扫描未跑 |
| P2 | 充分准备后以实体键或软件 START 启动，确认同一工程和当次实物 | 记录位置不可写、无可达判定、扫码后工程改变、重复 START、运行中扫码。拒绝无效启动且不重复致动 | 自动子测：ProductionBarcodeContract / ProductionCatalogRouting / ProductionOperatorViewContract；真实 START 未跑 |
| P3 | 检查夹具、IGN、ECU CAN1 新帧、前置烧录实进度和校验 | 旧帧、CAN0、发送 ACK、超时、校验失败、烧录中 STOP。错误对象不得进入后续阶段 | 自动子测：EcuCanFixtureFeedback / DeviceDiagnosticSession / PhysicalCan1FlashFence；USB/CAN/电气未测 |
| P4 | 全部调用依次执行，跟随当前步骤。合格和真实功能失败各有原始数据 | 准备成功而无有效判定、失败后后续操作成功、波形无数据。不能覆盖失败或误报 PASS | 自动子测：RealTestRecordSession / InspectionRunFacts；真实整台流程未跑 |
| P5 | 分阶段检查暂停、恢复、红键及软件停止，验证已执行和未执行部分 | 停止与最后回执同时发生、USB 断开、记录写入失败。首因区分人工与故障，一次受控收尾，不补跑普通步骤 | 自动子测：ProductionInterruptionPresentation / StationActuationRecoveryStore / OperatorReceiptWriter；实体 STOP 未跑 |
| P6 | 收尾确认后重新扫码做下一台及同编号复检 | 周期停止未确认、夹具状态未知、重启后残留、旧设备迟到响应。未满足恢复条件不得放行，复检重新烧录并独立归档 | 自动子测：ProductionCatalogRouting / ProductionIdentityIsolation / OperatorReceiptWriter；跨重启复检未跑 |
| T1 | DBC 搜索编辑和实时解码，同一报文在 TEST、手动台架发送，在监视器查看并离线回放 | 大量 ID、相同名称、删除信号、旧帧以及回放切实时。核对原始字节、物理值、方向、次数和来源 | 自动子测：DbcWorkbench / DbcEditorWorkflow / UnifiedCanInteraction / LiveDbcSignalDecoder；真实 CAN 与回放连续流程未跑 |
| T2 | 周期 CAN 和 KEY_SIM 跨普通用例与窗口保持，明确停止指定周期任务 | 无关 ID 不受影响。工程停止与生产整台收尾分开。设备断开不推断输出，旧操作不得落到新连接 | 自动子测：PeriodicCanDeadline / ManualCanBatchFence / PhysicalTestRunFence / KeyActionCatalog；实物发送未跑 |
| T3 | UDS 多请求序列保存重开，独立及生产烧录核对配置、固件和回执 | NRC、超时、分帧缺失、通道占用、取消、重连及校验失败。无串应答、无遗留占用、无敏感数据泄漏 | 自动子测：IsoTpUds / UdsLiveSequenceContract / UdsDiagnosticFence / PhysicalCan1FlashFence；ECU 诊断和烧录未跑 |
| T4 | 多路电流采集、离零至回零截取、手调 A/B、保存多标准、关闭重开、TEST 整体判定 | 静止伴随通道、弱动作、尖峰、起点已非零、尾部不回零、无数据。保留原迹和相对时间，不以截取替代判定 | 自动子测：WaveFeatureAnalysis / WaveComparator / WaveCropStore / WaveAnalysisConfig / WaveCheckScope；实测波形未跑 |
| H1 | 从一次检测回读各实例、原始 CAN、波形、数据库、JSON、HTML 和 ZIP | 磁盘故障、关键帧丢失、附件损坏、终态标记缺失。只允许保留可证明的结论，禁止伪完整 | 自动子测：ProductionInspectionArchive / OperatorReceiptWriter / RunRecordContract / RealTestRecordSession；现场归档未跑 |
| H2 | 连续两台及复检后换存储目录、重启、检索并导出旧报告 | 相同条码不同运行、重名文件、工程后来被编辑、导出失败。各次证据独立，原件和旧导出不被破坏 | 自动子测：InspectionOutputStorage / RunRecordContract / OperationTraceAndExport；真实跨重启检索未跑 |
| U1 | 两个程序分别完成各自主任务，覆盖 100%、125%、150% 缩放、窄窗、长中文与长条码 | 按实际窗口核查关键数据、浮窗、键鼠、焦点、回退、当前步骤、停止入口与错误定位。不能靠截图局部美化判通过 | 自动子测：R1ProductWorkflowContracts / StandaloneProductionHost / TableHeaderLayoutContract；未启动窗口，缩放与视觉未测 |
| U2 | 大量用例连续编辑，CAN 持续刷新时调试、切页，长波形拖动，查询导出历史 | 观察输入反馈、卡顿、订阅释放、旧结果晚到和证据丢失。对比同一设备、数据规模和动作，不用主观流畅度代替测量 | 没有受控 UI/负载实测；订阅、时序单元测试只覆盖子条件 |

## 用一组因果对照检查方法是否有效

以“用例已经跑完，屏幕却显示中断”为例。以下为推演，不能写入证据栏。固定工程、编号和用例顺序，分别改变一个条件。

| 变化 | 观察点 | 能排除的错误判断 |
|---|---|---|
| 正常结束，收尾和证据均完整 | 最后一步、功能判定、收尾回读、归档完成和最终画面的先后顺序 | 末步一结束就先亮绿灯 |
| 仅一个功能实测值超限，其余完成 | 实测值及阈值跟随同一步骤进入历史和报告 | 把真实 FAIL 写成操作者中止 |
| 最后一步后归档未能提交 | 显示执行已结束、归档未完成，保全已写证据 | 按通过用例数直接发布 PASS，或把归档错误算作 ECU 故障 |
| 操作员 STOP 与末次回执相邻 | 查本次会话的停止生效时刻、终态提交边界及收尾事实 | 被晚到回执改写终态，或把正常结束后的按键追记为本次中止 |

若旧检查只比对“用例总数和通过数”，后三种情况无法被可靠解释。改进应落在判定、界面、归档与重启回读的同一行为回归中。再用“监视器刷新慢”和“正式接收确实丢帧”做第二组对照，检验是否仍在混淆显示、事实与结论。若只改标签或两个例子得到同一笼统结果，继续追查。

## 试验有没有价值

以分叉点和试验候选做同任务比较，保持输入工程、设备、缩放、操作起点和结束条件可比。对正常生产、跨用例编辑、异常定位各保留一组结果。优先复用有版本的现有证据，不要求用户为了对比重复操作实物。

| 要回答的问题 | 比较方法 |
|---|---|
| 产品改善了吗 | 记录任务能否完成、额外确认和跨页次数、是否需要重新选择或录入、能否从结果定位原始数据，以及同条件下的耗时或反馈延迟 |
| 是否付出新的代价 | 查错件、误动作、假通过、数据丢失、旧工程不可用、主路径变长、资源占用及回退成本。关键风险不能被其他项抵销 |
| 方法是否能接续 | 下次只凭分支入口能否说清上次成果与未验项，是否避免重做，是否主动发现未由用户点名的同类缺陷，新增回归能否识别原错误 |
| 是否值得保留大改 | 明确哪些用户任务或失效模式得到可复核改善，哪些未改善、退化或缺乏对照。无收益且增加负担的部分撤回或简化，原始依据留在 Git |

只有静态依据时限于描述结构变化与推断，不填写操作耗时、现场通过率或自评分。不能取得基线时写“缺对照”。全产品的改动不靠平均分放行。

## 收敛、验收和回退

1. **源码候选。** 首批 18 组及后续新增的关键场景均有可追溯的实际入口、结论或明确外部验证缺口。可在研发端解决的严重问题已处理，受影响消费者和旧路径已核对，必要回归已准备。仍有可做工作就继续，不因尚未统一编译而停止。
2. **集中验证。** 达到候选条件后一次给出试验分支、完整受测 SHA、改动范围、资产保护、操作顺序和取证要求。本地 Codex 仅同步指定版本、Windows Release 构建、全部自动测试、双 EXE 分别启动并反馈。研发端先确认现有验证入口不会切回 R1。保留本地工程、设备设置和记录，不覆盖原工作区，不要求逐提交构建。首个真实错误由研发端修复并评估影响。
3. **真实工位和记录。** 负责人按既有现场授权与安全条件安排验证。按同一候选保留真实设备和输入版本、操作、预期、观测、运行身份及可追溯的脱敏证据。覆盖正常、功能失败、人工 STOP、断连、烧录失败、无数据、收尾异常、归档失败和重启回读。没有可控条件的故障不在生产工位强造。未验证项如实保留。
4. **采纳。** 对照 G1 构建与测试、G2 双程序与界面、G3 工位、G4 记录、G5 综合准出。没有同一候选的有效证据或尚有严重问题，不能宣布交付。提交变化后说明哪些证据受影响。负责人明确接受试验结果与决定是否回迁是两个决定，不自动合并。
5. **回退。** 试验不采纳时 R1 仍可独立使用。试验若变更数据格式，先在隔离副本验证升级失败与旧版回读，保留原始资产和原配置。代码回退不能自动恢复设备或数据。后续获准回迁时按业务差异选择改动，在目标基线复核，不带入试验专用权限和入口。

## 与 R1 管理体系的关系

- [原 R1 入口](https://github.com/ch3758134-prog/AutoTest/blob/042d179da9a2bd5d1653b4e246427dcd7b9bd407/AGENTS.md) 和 [原管理索引](https://github.com/ch3758134-prog/AutoTest/blob/042d179da9a2bd5d1653b4e246427dcd7b9bd407/docs/project-management/current/README.md) 记录了分叉时的产品行为和管理边界。实际业务依据还包括 [交互设计](../../../HOST/docs/r1/R1_PRODUCT_INTERACTION_AUDIT_20261210.md)、[波形工作台](../../../HOST/docs/r1/R1_WAVE_WORKBENCH_FULL_PRODUCT_AUDIT_20261209.md)、[主控 CAN 约定](../../../HOST/docs/r1/R1_USB_CAN_PERIODIC_SIMPLE_20261202.md) 和 [现场验收范围](../../../HOST/docs/r1/R1_WINDOWS_FIELD_ACCEPTANCE_20261209.md)。旧日期结论和个别样例数量只适用于原条件。
- 此分支继承的 [M2](PROJECT_MANAGEMENT.json)、[结构](PROJECT_STRUCTURE.json) 和 [项目认识](PROJECT_VIEW.json) 仍指向 R1，只作分叉时的只读依据。正式进度查 [R1 现行 M2](https://github.com/ch3758134-prog/AutoTest/blob/R1/docs/project-management/current/PROJECT_MANAGEMENT.json)。不要将试验注册为 R1 的管理写入源、另建一份正式台账、同步 Issue 状态或以本页覆盖正式接受。
- 对应关系沿用 C0 治理、C1 执行、C2 工程资源、C3 生产、C4 记录、C5 交互、C6 工具、C7 联合验收。E 主要涉及 C1/C2/C5，P 涉及 C1/C3/C4，T 涉及 C2/C6，H 涉及 C4，U 横跨 C5 与所有操作。分支成果以提交和证据定位，正式接受另行处理。
