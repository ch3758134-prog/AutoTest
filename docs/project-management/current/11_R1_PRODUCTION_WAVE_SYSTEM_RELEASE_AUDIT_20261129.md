# AutoTest R1｜正式生产检测 + WAVE 全链源代码审查与 NO-GO（2026-11-29）

- **受审源码唯一基线**：`R1@f390c9bfa943d208593a073f83149e5efb8b77bc`。
- **产品合同**：同分支正式管理基线 `00/02/03/04`，含 D19；管理快照不取代当天实际源码。
- **结论**：**PRODUCT RELEASE NO-GO**。正式检测主链有大量真实代码，但存在状态顺序、实体输入、TEST 数据模型、工位配置、报告与计数的可证实冲突。当前证据等级 SOURCE_EXISTS/STATIC_TRACE_REVIEW；没有本 HEAD 的 Windows Build、WPF 操作、真实 ECU/扫码枪/夹具/波形的 FIELD_VERIFIED_EXACT_CASE 记录。
- 本文是管理审查，不为修复旧工程而增加产品恢复功能、不新建产品开发分支、不改 main、不用 mock 作为真机通过证据。

## 一、审查方法与状态

对真实产品路径逐节点核对：扫码 COM → 编码识别/型号工程 → 不可变生产资源包/配置冻结 → 工位夹具 → 实体 START/STOP → 前置 FLASH → 持续 TEST（CAN/DBC/UDS/KEY/WAVE）→ 失败/中止 → RECORD/CAN 原始证据/波形事实 → 单台报告/批量统计 → 释放/待扫码。逐一读取具体实现、对照 PM 业务合同及同仓测试源码，区分 **已连接的调用**、**仅实现的模块**、**行为不符**、**必须硬件实测**。

判定等级：
- `SOURCE_PATH`：确认源码有实际接入，但不代表编译或硬件成功；
- `SOURCE_GAP`：存在业务逻辑缺项/明显数据模型不符；
- `SOURCE_CONFLICT`：已读源码明确与用户批准的时序/语义冲突；
- `FIELD_PENDING`：没有指定工位/主控固件/真实 ECU 成功与失败证据；
- `NO-GO`：任何 P0 未解决或同 SHA Windows/真机证据缺失，都不得声称正式生产交付。

## 二、逐模块矩阵（源码事实，不伪造运行结果）

| 模块 | 查明的真实能力 | 关键问题 | 结论 |
|---|---|---|---|
| ECU 工程/格式 | 单当前 Schema；严格打开/用例/资源 SHA；研发格式迁移向导已删除 | 仍需 Windows 创建、重启、扫码切工程回归 | SOURCE_PATH / BUILD_PENDING |
| 扫码枪 | COM 自动发现/连接；真实原文显示；固定标记-编号解析、唯一标记路由 | 型号、未知/错误扫描实物回归缺；旧 PASS 画面被无效扫码清除（详见 P1） | SOURCE_PATH + P1 |
| 安装工程库 | 工程原生 Flash/TEST/DBC/WAVE 资源归档安装、文件 SHA 检查及型号匹配 | 仍存在“确认生产工程→安装快照→工程库”额外日常入口，应与简化工作流复核，不能作为逐台操作 | SOURCE_PATH / UX GAP |
| 工位夹具 | 主控 USB 0x18 GPIO 输出，0x19 回读；压紧后等待新 ECU CAN 帧 | `StationFixtureExecutionPlan.From` 不读取可选夹具/先后顺序/极性，始终两路压紧、反序释放；CAN 通信不等于机械位置；配置含 NOT_WIRED | **P0 SOURCE_CONFLICT** |
| 实体 START/STOP | 主控 USB 异步 0x44 实体 KEY 事件与初始读取已实现，手动台架订阅 | **生产 VM 未订阅物理 KEY**；仍由软件 Start/Stop 发起；STOP 中断正式 Flash/TEST 的物理入口未连 | **P0 SOURCE_GAP** |
| 生产状态机 | 从软件 Start 内先夹具/CAN、再 FLASH、再 TEST、收尾、父记录 | **扫码没有自动夹紧**，也没有夹紧后 WAIT_PHYSICAL_START；与已批准 SCAN→CLAMP→PHYSICAL START→FLASH 顺序冲突 | **P0 SOURCE_CONFLICT** |
| FLASH | 每次完整启动前真实调 `ProgramTestFlashAsync`；固件和算法 SHA/波特率/写租约；Erase FF00、0x34、0x36、0x37、FF01 校验、Reset、APP 10 03 | 没有同 HEAD 真机完成证据；APP 50 03 证明会话响应，**不证明刷入正确软件身份/版本**；故障中断必须验证 | SOURCE_PATH / FIELD_PENDING |
| TEST 用例组织 | 唯一有序 `TestProjectDocument.Packages`、同一执行器、StepOccurrence | 用例持久化结构只有调用 ID/AssetId/名称，**无分类目录、无独立 Enabled**；生产执行全部 Packages 而非“全部已启用树用例” | **P0 SOURCE_CONFLICT** |
| 跨用例 TEST/CAN | `ProjectExecutionSession` 单设备授权，CAN 周期任务跨用例保留；按用例记录 PASS/FAIL、共享变量；DBC 真实读写可检查缺帧 | 周期频率/线程与物理总线未硬件测量；KEY 状态/设备 STOP/异常断开连续性缺实测 | SOURCE_PATH / FIELD_PENDING |
| 流程控制与失败策略 | IF/SWITCH/LOOP、读/断言、无数据 fail-closed；已有自动继续记录逻辑 | 生产普通功能 FAIL 的后续用例继续规则部分写在外层 `Run.cs` / TEST 工作台，尚非全部由可编辑 TEST 决定；公共流程真实跨用例调用闭环需核对 | P1 SOURCE_GAP |
| 波形采集 | 真实 ECU CAN→DBC 解码信号→质量带时间序列；多轨同步观察与多个采集会话；可保存成组参考 | **主要是主机接收时间**，不是硬件同步采样；没有模拟电压/电流独立采样输入；成组记录不等于跨信号联合同步判据 | SOURCE_PATH / FIELD_PENDING |
| 波形比较算法 | Linear、StepHold，两组观测真实节点集合、尖峰/短脉冲覆盖、时间移位、绝对/相对容差、时长/覆盖率/丢样/终态检查；相同 DBC 身份+单位 | HostArrival 默认可按非精密判据判断，不能认证严格动态响应时间；算法阈值要以 ECU 采样周期/控制逻辑实测标定 | SOURCE_PATH / CRITERION_PENDING |
| 波形生产接入 | 正式 WaveCompare 仅允许已复核 WAVE Profile；USB 硬件动作前检查配置/标准波形；缺数据 INCONCLUSIVE、不假 PASS | `WaveProfile` 逐单信号判定，不存在明确验证过的多路联合时序合格判据；缺指定真实正反例和不同波特率测量 | SOURCE_PATH / FIELD_PENDING |
| 波形证据 | `WaveEvidenceCodec.Verify` 重新比较波形与批准参考；SHA sidecar、capture+comparison 关联归档；缺失不升级 PASS | TEST runtime `ConfiguredWavePort` 源 Evidence 的 Run/Step 标记与 StepOccurrence 后关联的跨层完整性仍需端到端读回验证 | SOURCE_PATH / FIELD_PENDING |
| 原始 CAN & 测试记录 | `RealRunEvidenceRecorder` 采集实际 RX/设备操作、截断计数；`RealTestRecordSession` 每个 StepOccurrence 实际值/预期/证据；缺失/丢帧记录影响正式 PASS | 连续全程 TX/RX 质量、容量和 FLASH 期间原帧完整性需分析仪与记录实测；尚非逐条全链硬件验收 | SOURCE_PATH / FIELD_PENDING |
| 单次报告 | 每次扫码后独立父 Inspection JSON/HTML，逐用例 RunId/HTML，SQLite 详报表，失败/中止有状态 | HTML PASS 先写入，再保存最终父 JSON，缺单次不可分割终态提交；证据和家长报告位于不同路径，历史追溯需实测 | **P0/P1 RECORD GAP** |
| 批量统计 | 站点按天扫描父 Inspection；SQLite 有 distinct DUT 查询 | 前端“今日检测 X 台”实际上按 **Inspection 尝试次数**统计，不是唯一 DUT；缺独立完成的批量报告及复检口径 | **P1 SOURCE_CONFLICT** |
| UI 主路径 | 生产页扫码原文、运行阶段、FLASH/TEST 状态、CASE+Step、报告入口；工程工具分区 | 软件 Start 依赖 PC，旧 PASS 不等到下一有效扫描；当前配置与额外安装工程库步骤需要统一用户操作模型 | **P0/P1 UX** |

## 三、阻断证据 / 精确源文件

### P0-01 状态机顺序错误（产品核心）
- `HOST/src/AutoTest.Desktop/Shell/AutomaticTestHomeViewModel.Scanner.cs` `OnCompleteBarcodeReceived` 与 `...Catalog.cs` `InspectCatalogBarcodeAsync`：匹配后仅保存 `_prepared`，不压夹具，提示可开始检测。
- `HOST/src/AutoTest.Desktop/Shell/AutomaticTestHomeView.xaml` 第 93 行：软件“开始检测” `RequestSoftwareStartCommand`。
- `HOST/src/AutoTest.Desktop/Shell/AutomaticTestHomeViewModel.Run.cs`：仅在 Start 请求后压夹具→CAN 反馈→FLASH→TEST。批准时序是：扫完自动压紧→就绪→等待实体 START→FLASH+TEST。
- `HOST/src/AutoTest.Desktop/Hardware/HardwareConnectionService.cs` `ExternalKeyObserved` 已有，`ManualBenchExternalKeys.cs` 订阅，仅证明手动台架监看存在；未发现生产 VM 订阅和实体 STOP 驱动。
- 收敛条件：一个工位状态机唯一入口处理扫码、夹具/等待、实体 KEY 有效边沿和停止事件；运行中重复触发/USB 断开/错误按键要有工位回执。

### P0-02 夹具配置不影响实际输出计划
- `HOST/src/AutoTest.Desktop/Projects/StationFixtureExecutionPlan.cs` 的 `From` 无条件构造 clamp1+clamp2 high press/reverse release，始终 `0x03` mask。
- `HOST/src/AutoTest.Desktop/Projects/StationDeviceConfiguration.cs` 同时保留 `UseClamp1/2`、`AutoClampEnabled`、`FirstClamp`、`ClampXPressHigh`；未被该计划采用。`StationFixtureExecutionPlanTests.HistoricalOptionalFlagsCannotSuppressActualFixture` 还将这种行为定为当前测试合同。
- 若硬件确实只能固定两路同序极性，则**删除用户可见的无效配置并按真实板固定物理合同**；否则使配置真实决定命令并用物理分析确认。不能 UI 允许任意选择、实际总是执行两路。
- MCU GPIO 和 ECU CAN 反馈不能单独证明机械位置/互锁。用户已确认的到位判据与真实机械安全边界要由工位实测限定，禁止臆造传感器。

### P0-03 测试树数据模型未达到业务合同
- `HOST/src/AutoTest.Testing/Authoring/TestProjectDocument.cs` `TestProjectEntry` 仅 ItemId/PackageAssetId/DisplayName，`AutomaticRunEntries()=>Packages`；没有目录与 Enabled。
- `HOST/src/AutoTest.Desktop/Projects/AutomaticTestResourceContract.cs` 全序解析；`Run.cs` 全用例迭代。开发的 `TestProjectPackageRow.RunSelected` 仅临时测试选择。
- 必须破坏性统一“工程树目录/用例定义/项目调用实例/正式启用状态”，正式执行只遍历已启用叶子，不额外设置生产方案。

### P0-04 报告不可分割完成条件
- `HOST/src/AutoTest.Desktop/Shell/AutomaticTestHomeViewModel.Run.cs`：先保存某一状态的父 JSON / HTML，然后再次写终态 JSON；若后一次写失败可能保留带 PASS 标题的 HTML，但未有最终持久化 PASS 父记录。
- 需单一不可分割终态提交或明确的最终 COMMITTED 指示，展示/导出永远只使用有验证回执的终态；文件无法写入必须显示未完成而非合格。

### P1-01 后续失败策略
- `AutomaticTestHomeViewModel.Run.cs` 功能 FAIL 的继续策略主要由固定 `anyFunctionalFail`/guard 分支决定；TEST 脚本控制与工程整体继续/终止/诊断需统一，前置失败/丢数据/Stop 的底层物理边界不得撤销。

### P1-02 历史结果、统计与去重
- `AutomaticTestHomeViewModel.Catalog.cs` 在 `ResolveAsync` 前清掉 `_productionVerdict`、旧 `_activeRunBarcode`；无效扫码也可能清除上一台 PASS。
- `ProductionInspectionArchive.ReadDay` 按 `VerificationId` 去重，输出“今日检测 X 台”，重复扫码会增加“台”；不能视为 distinct DUT。应同时报告唯一 ECU 与尝试次数，且不再用 CASE Run 数代替台数。

## 四、WAVE 单独技术审查

### 源码优势（不能忽视已有真实技术）
1. **真实采集路径**：`HardwareConnectionService` 实际 USB ECU CAN → `LiveDbcSignalService` 真正基于资源指纹绑定 DBC → `WaveCaptureService` 有界采样/来源质量 → `WaveEvidenceStore` SHA 归档；波形显示与判定分离。
2. **多轨能力**：`WaveWorkbenchViewModel.Capture.cs` 可同时开始多路真实 CAN/DBC 观测和波形采集，`WaveReferenceCatalog.SaveStandard` 能保存多路参考组合（最多 32 通道）；单路参考与成组参考可回读。
3. **比较器不是纯曲线显示**：`WaveComparator` 联合参考与 DUT 时间节点、检查短尖峰/短错误阶跃、不允许缺样插值造 PASS，支持容差、相对误差、最大越限时长、覆盖率、时移与阶跃保持。
4. **质量/身份控制**：`WaveTimeQuality` 拒绝 gap/overflow/clock mix/non-monotonic/invalid evidence；DBC signal+版本+单位、参考 SHA、ReviewCriteria hash、批准算法版本在执行前冻结。`WaveCompare` 只在 Pass/Fail 中构成正式断言，NoData/INCONCLUSIVE 禁止 PASS。
5. **证据闭合候选**：`WaveEvidenceCodec.Verify` 重新计算比较结论；`RecordedRealRunEvidenceFinalizer` 收集两个波形证据 ID 并检查 SHA 和比较状态。

### 不能宣称已具备
- **真实时序精度**：当前 `LiveDbcSignalService.OpenAsync` 使用 `TimePoint.FromHostArrival`；不是设备硬件同步采样。默认非精密比较可以根据主机时间 PASS，但不能用于未经测量标定的毫秒级真实物理动作延迟。设 `RequireSynchronizedHardwareTime` 会拒绝 HostArrival，正确但也意味着硬件时间还没接好。
- **多路联合判定**：保存“标准波形组”不等于已实现多信号间的共同事件触发、跨通道延时、因果关系、组内一致性及整组 PASS 聚合。当前正式 Profile 主要单 DBC Signal，需要工程业务规则决定是否增加原生联合判据。
- **物理测量种类**：上述 Wave 是 CAN/DBC 信号时间序列，不是独立的 ECU 模拟电压/电流采样仪器；不能对外声称后者。
- **真机算法正确性**：`HOST/tests/AutoTest.Specialists.Tests/WaveComparatorTests.cs`、`Wave/WaveLabAnalysisTests.cs`、`WaveCompareContractTests.cs` 有回放/构造的 PASS/FAIL/短尖峰/阶跃丢失/时间质量和资源签名测试源代码，但不存在同 HEAD 的真实健康 ECU + 故障 ECU、不同 CAN 负载/抖动/断连/长时间采样下的闭环误判率及时间误差证据。
- **报告同源性**：需从生产父 Inspection → CaseAttempt → StepOccurrence → WaveEvidence Capture+Comparison、实际参考 SHA 做端到端回读，确认每次复检独立。

WAVE 专项结论：**算法/证据实现有实质基础，SOURCE_CANDIDATE；生产正确性 FIELD_UNVERIFIED。** 不应将它归零、再建 mock，也不得用“算法代码存在”作为 RELEASE_PASS。

## 五、保留真实技术 / 不得倒退

- 扫码原文先显示、型号/包 SHA 闭包、工位会话 epoch、单物理 TEST 作用域、跨用例周期 CAN、真实 ISO-TP/UDS/Flash ACK/校验、无数据不能 PASS、WAVE 真实样本质量和证据重算、RECORD 独立 StepOccurrence / Immutable 原始证据及磁盘失败 INCOMPLETE。
- 对比源码测试含 `FixedStationAlwaysPressesBothInOrderAndReleasesInReverse`、`WaveComparatorTests.StepHold_CatchesShortWrongStateBetweenReferenceSamples`、`RealTestRecordSessionTests` 等；这些**只有测试实现可见**，没有本 SHA 实际运行结果。
- “反旧工程兼容”D19 保持；发现真业务缺口要破坏性改变当前模型，并同步移除旧服务/测试，不能增加一个新的重建向导或第二套引擎。

## 六、闭环退出条件（逐级证明，而不是提交数）

### Gate A：业务模型和用户路径
1. 新建 ECU 工程 → DBC/TEST/WAVE 标准/原生 Flash 编辑与自动保存 → 绑定 → 实时调试运行，退出后再开相同结果；失败草稿不会产生可执行资源。
2. 唯一 TEST 目录树，持久 Enabled 不等于临时 Selected；公共流程、条件/循环、变量、跨用例 CAN/KEY、失败处置共用真实执行器。
3. 扫码一条码含型号+唯一身份，同型号无额外设置/已知异型号切换/未知拒绝；无“每台导入工程/发布/选择 TEST”的手工操作。
4. **扫描成功即夹具请求、夹具功能就绪后等真实 START，真实 STOP 实时取消后续步骤，绝不能将软件按钮冒充实体确认。**

### Gate B：单台物理正常与异常验收
5. 真主控+真实 ECU+扫码枪+夹具，确认压紧/释放输出电平、实际气路动作和可接受的到位/释放证明；不同夹具配置项要么删除要么真实生效；实测 CAN0 KEY/ECU CAN1。
6. 每次正式生产含同号复检都走真实前置 FLASH；真实失败不执行 TEST；绝对不以 APP 50 03 假装软件 DID/身份验证。
7. 连续整组 TEST 的 PASS、功能 FAIL 后诊断、硬件断连、实体 STOP、FLASH 中断和异常收尾，设备状态明确且有独立 Inspection 证据。
8. 完整真实 CAN/DBC 与周期帧在外部分析仪上核对；跨用例周期保持、单项停止、KEY_SIM 最后组合保持及异常处理。

### Gate C：WAVE 与报告
9. WAVE 真实采集“正常/异常/缺帧/时间抖动/状态毛刺/短周期信号”，确认连续采样容量与时间域，并逐项比对参考；对精密时序指标必须有硬件时间证据或明确不支持，不能用主机接收时间填补。
10. 生产 WaveCompare 的 Profile+Reference SHA、算法修订、实际 Capture+Comparison 双证据与 StepOccurrence/RunId 完整回读；若业务需要跨通道事件关系，则必须实现和真机验收联合规则。
11. 一台 PASS、功能 FAIL、FLASH FAIL、中止、同号复测分别产父记录、子用例记录、可核实原始附件和稳定报告；终态原子化，不允许“孤儿 PASS HTML”。
12. 同一 DUT 两次尝试统计为 1 台/2 次；批量固定报表按已确认口径能由原始 Inspection 重算，不以 CASE 数代替。

### Gate D：部署和用户准出
13. **同一个 R1 SHA** 在 Windows Debug/Release 编译、关联单测、WPF 100%/150% DPI、扫码/实体键/工具退出/重启、目标 Main_Control 固件和 ECU 全链现场通过。
14. 将每次测试的板卡/FW/ECU/CASE/日期/原始日志/数据库与报告实际路径关联到精确 Git SHA；未完成任何 Gate 不写 PASS。
15. 正式准出由现场验收后人工明确确认；R1 HEAD 更新本身永远不是验收证据。

## 七、管理优先级与责任

- **P0 串行收敛**：PRODUCTION 状态机 + 实体 START/STOP + CLAMP 真实计划（DEVICE/HW+UI+SCAN）；TEST 持久目录/Enabled/共享执行器（PROJECT/TEST）；RECORD 父结论与报告不可分割终态（RECORD/UI）。
- **P1 并行**：WAVE 生产参考/时间质量与真实正反例（WAVE+TEST/RECORD）；扫码结果保持与唯一 ECU 统计（SCAN/RECORD/UI）；真实 CAN 的周期物理证据、外层 FAIL 处置（TEST/DEVICE）。
- **P2 产品打磨**：工程库安装入口、资源选择/DBC/波形设置 UI 自然操作、清除无意义技术说明、批量报告格式。
- 任何已验证的主控/CanTool/ISO-TP/CAN/DBC/WAVE 技术实现保留、从业务入口根部重构；先纠正对象、状态和真实调用，再调 UI。

**最终裁决：正式生产检测未形成已验收完整闭环，NO-GO。R1 源码有相当多“具备实现基础”的模块，但 P0 不应被一个主观总分掩盖。**
