# AutoTest R1 · 波形工作台全产品审查与收敛设计（2026-12-09）

> 状态：R1 真实源码静态审查；本次未修改波形业务源码、主控固件或 USB/CAN 协议。尚无 Windows WPF 实际排版和真实 ECU 验收，本报告不冒充已通过实测。审查代码基线 `a007be1f885bc0e862566cc7f88e881fa9896be5`。

## 1. 业务目标

AutoTest 是 ECU 工程调试与生产检测产品；WAVE 处理的是当前工程 DBC 信号随 CAN 采样时间形成的序列，而不是模拟示波器原始电气波形。必须让工程师从「选一个或多个 DBC 信号 →（可选）预设 KEY/CAN/IGN 动作 → 实际采集 → 查看自动零点到零点截取并用 A/B 调整 → 命名、保存标准 → 在 TEST 步骤直接选标准、选采集起点、调整整体/时间/峰值规则 → 运行自动判定 → 查看原始及分析证据」形成明确、可回访的闭环。

标准波形、真实采集、TEST 参数和单次比较结果是四种不同业务对象。TEST 绑定工程标准（且在单次执行中冻结）。原始采集不因调整、创建标准、删除索引而被改写。用户不应面对内部资源代次、算法 SHA 或审计细节。

## 2. P0：功能闭环或用户信任缺陷（源码确认）

### W-01 「比较分析」按钮使比较操作区消失
- `WaveWorkbenchWindow.xaml.cs` 的 `ShowComparison_Click` 设置 `_isCaptureTask=false`，同时展开 `CompareSettings`。
- 但是 `UpdateWaveVisualFocus` 将 `WaveResultPanel` 显示条件固定为 `!busy && _isCaptureTask && SelectedSession != null`。
- `WaveWorkbenchWindow.xaml` 的参考选择、阈值、执行比较按钮都放在这个被隐藏的面板里。
- 真实路径：点顶部「比较分析」，页面能打开原始记录栏，却无法操作比较参数和执行按钮。

### W-02 历史录波无法自然执行“重新截取并保存标准”
- 同次采集选择列表在右侧 `WaveEvidenceTabs`，但 `WaveResultPanel` 仍要求 `_isCaptureTask=true`。
- `ShowHistory_Click` 设置 false；`ShowCaptureHome_Click` 尝试回采集模式时把 `SelectedSession=null`；因此不具备用户可理解的历史回访/重新保存路径。
- `GoSaveStandard_Click`、`ShowLatestCapture_Click` 有方法但未连接到工作台 XAML。标准保存与历史读取没有统一的对象操作。

### W-03 TEST 的 WaveCheck 无特征规则时不能保存默认“整体波形判定”
- `TestStepInspector.xaml.cs:1902` 无条件执行 `WaveFeatureRules.Serialize(WaveRuleItems...)`。
- `WaveFeatureRules.Validate` 要求 1～32 条；新建或普通整体波形比较时 `InitializeWaveRules` 可能保持零规则，而 `WaveCheckScope` 的 runtime contract 明确支持没有 featureRules、只用 per-channel tolerances 的整体比较。
- 因此独立特征规则并非可选；它意外变成了保存所有 WaveCheck 的必填项。必须恢复两种模式各自合法的保存合同。

### W-04 工作台强制单通道，与标准和生产判定系统冲突
- `WaveAcquisitionSignalPickerDialog.xaml.cs` `MaxSignals=1`；
  `WaveWorkbenchViewModel.Acquisition.cs` `ApplyAcquisitionSignalSelection` 与 `SaveAcquisitionCase`、`CanRunAcquisition` 要求恰好一条；
  `WaveWorkbenchViewModel.Capture.cs` `Tracks.Count == 1`、`_sessionSeries.Count == 1`；
  `WaveWorkbenchViewModel.Crop.cs` 的 A/B 修改也要求单通道。
- 反观 `WaveStandardAuthoringService`、`WaveCheckScope`、`ConfiguredWavePort`、RECORD 已支持 1～12 路。最终用户无法从波形主界面创建左右电机同步多通道标准。必须统一数量、共同 UTC 时间轴、逐路检查数据质量，而不是仅把单选框改成多选框。

### W-05 “参考”曲线可能来自实测自身，而非外部标准
- `WaveWorkbenchViewModel.Workspace.cs:GetPlotLanes` 在 `_sessionSeries.Count>0` 且容差有效时设置 `Reference=points`，即与当前实测同一组点。
- `WaveWorkbenchWindow.xaml.cs:RenderWave` 将 `lane.Reference` 绘制成虚线并标为「参考」，还显示容差带。
- 这样容易制造“已经和独立标准叠加”错觉。必须把「采样范围预览」和「实际参考波形」分开，绝不能自比较冠名参考。

### W-06 离线比较结论不展示
- `CompareSelectedAsync` 计算 `ComparisonSummary` / `ComparisonTone`，包含覆盖率、RMSE、最大偏差、超差持续时间。
- `WaveWorkbenchWindow.xaml` 未使用 `ComparisonSummary` 或 `ComparisonTone` 绑定；因此即使通过其他路径执行分析，结果区仍不能自然直观看到结论、原因和指标。

## 3. P1：业务语义、数据与体验一致性

### W-07 成组历史质量状态错误
`WaveWorkbenchViewModel.Workspace.cs:DataQuality` 仅依赖 `_series`，但 `LoadSessionAsync` 将 `_sessionSeries` 填入后把 `_series=null`。用户看到实际波形但质量文字可能写成「暂无已打开的历史记录」或旧值，且没有对应属性通知。应基于当前显示的真实数据源统一质量投影。

### W-08 特征规则和整体比较的参数语义混用
`TestStepInspector.xaml` 总是显示容差、shiftMs、durationToleranceMs、gapMs、特征规则。 `RealRunCoordinator` 只要有非空 featureRules 就调用 `JudgeFeaturesAsync(checkId, featureRulesJson, gapMs)`，该路径未传入步骤的独立 shift/durationTolerance/tolerances，实际使用规则自己的参数或不同算法。必须按判定模式只展示真实生效参数；对于多通道峰值/活动时长规则，还须明确每路独立阈值，而当前 `WaveFeatureRule` 不含通道选择字段。

### W-09 自动截取预览与正式 TEST 判定可用性不等价
`WaveCropAnalysis.Suggest` 只处理单通道且要求基线、三次连续采样、末端回零；`BuildCrop` 找不到时允许退回完整采样并保存标准。正式 `SelectForTest` 在找不到可靠零点活动时直接返回 NO_DATA / FAIL / INCONCLUSIVE，不会进行全范围比较。结果可能是同一真实样本能保存标准却无法满足自动 TEST 截取前提。需要明确「标准是否适合本项目自动采集策略」，保留原始波形但提前给工程师可操作的原因，不在生产现场才发现。

### W-10 状态管理混乱，四个顶部模式被一个 bool 控制
`WaveWorkbenchWindow.xaml.cs` 使用 `_isCaptureTask` 代表“采集 vs 其他全部”，其他模式实际只是 `WaveEvidenceTabs` 的切换，导致比较、历史、标准互相覆盖可见条件。应统一为 `WaveWorkspaceMode(Capture,History,Standards,Analyze)` 和独立 `CaptureState`，让导航、保存、右侧属性和中心画图有明确投影。

### W-11 标准管理不是标准管理页面
`ShowStandards_Click` 仍将大部分可用空间保留给图表，列表只在固定 335px 栏；该栏内每个标准展开三个横排按钮、通道列表，缺少搜索、标准详情、方便的预览/替换确认；独立档案模式仍显示“当前工程标准”，管理按钮禁用但原因不直观。

### W-12 已实现的发布功能没有主界面操作入口
`WaveWorkbenchViewModel.Capture.cs` 有 `ApplyStandardRulesCommand` 和 `SaveReferenceCommand`，但 `WaveWorkbenchWindow.xaml` 没有绑定对应命令。不能以 ViewModel 中有代码，认定用户已经可以执行。应淘汰无用户价值的孤立入口，TEST 判据回归 TEST Inspector 的明确配置流程。

### W-13 动作执行过程中用户看不到充分的动作序列
`UpdateWaveVisualFocus` 将左侧采集配置在 `busy` 时整个隐藏；对于可选自动动作流程，界面以一个状态句代替已执行、当前、待执行动作。应提供紧凑的实时动作步骤与采集状态，不重新引入满屏协议和工程说明。

### W-14 同工程 DBC 变更时波形目录刷新条件不充分
`WaveWorkbenchViewModel.cs:ProjectChanged` 因 manifest 路径相同直接 return，从而不刷新可选 DBC 信号；这能保护当前图表，却不能保证保存 DBC 后信号目录已经更新。需要基于资源内容版本变化更新选择器和信号绑定，采集中禁止悄然变更，不将工程 autosave 当作切换工程。

### W-15 历史档案管理缺少真实可检索性
`ReadSessionIndex` 只取最近 200 条，会静默忽略无效 session 文件；波形证据列表只取最近 500 条并在读取错误时静默跳过。没有按产品/信号/标准/采集时间/状态检索，错误文件也缺少业务上可理解的反馈。资源数据不会凭 UI 没显示就变成不存在。

## 4. 整体产品决策（禁止局部加补丁）

1. **业务对象合一**：CaptureSession（真实原始记录、1～12 路信号，共同采集窗口）、CropSelection（A/B，共同时间轴，自动建议 + 人工修订）、WaveStandard（命名、通道、版本和来源）、TestWaveCriteria（整体匹配为基础，时间/峰值作为可选独立判据）、WaveComparisonOutcome（PASS/FAIL/无法判定 + 原因、指标和证据）。
2. **工作台按任务分区**：采集（信号→可选动作→实时曲线→A/B→保存）；历史（搜索列表+详情+可再次标定/保存）；标准（列表+详情+多通道预览+重命名/替换/删除，引用安全）；比较（实测/参考明确配对+叠加+指标+保存结论）。
3. **TEST 只绑定标准和判定条件**：采集起点、最大采样时间、整体容差、时间偏移/时长、峰值和统计可编辑；独立附加规则可空，按通道显示各自阈值；避免功能在「标准波形」和「TEST配置」重复发布。
4. **状态统一**：窗口 mode 枚举，真实 recorder lifecycle，工程/DBC 绑定身份，选中对象与焦点不因标签切换丢失；保留真实数据及保存后的 A/B；异常、无数据、无波形参考或不完整采集原因从源头传到当前任务位置。
5. **图表可信**：真实/参考不同笔触、标签/图例可见，无真实参考就不画“参考”；必须显示数据质量、采样间隔/Gap、游标量测，时间轴与多轨并列清晰。CAN host-arrival 不是精密硬件时钟。
6. **先契约再换 UI**：一致的单/多通道采集、标准和 TEST 结果，之后一次性替换窗口状态和页面布局，移除旧路径、冗余事件与开发残留，不增加兼容弹窗或平行资源表。

## 5. 实施与验收顺序

- P0-A：修复 WaveCheck 空特征规则保存、比较模式操作区显示及结果展示；清除自参考叠加；恢复历史会话任意时刻“截取→保存为标准”。
- P0-B：采集、标准、TEST 统一 1～12 通道合同，左右电机同次记录、共同 A/B、每路数据质量、失败时归档不误判。
- P1-C：统一模式/视图状态、标准管理完整页面、TEST 判定模式与参数有效性；合并或删除不被使用的旧命令入口。
- P1-D：完整回归：启动/关闭与 USB 断连；DBC 修改；采集/停止；自动动作和KEY保持；自动截取/手动 A/B；历史会话再编辑；跨标准多通道、重名/替换、被 TEST 引用的标准禁止误删除；直观比较结果；波形 Step 保存+再打开；有效/不足/失败判定；连续生产整组结果和报告一致。
- Final Windows：不同 DPI 和窗口大小下视觉排版、鼠标 A/B 精调、海量 DBC 信号查找、长时间 CAN 采样绘图、真实制动钳机械负载采集和已知正确/错误波形试验。单元与静态验证不能替代此步。

## 6. 现状评价

不是“底层缺乏波形算法”，而是当前 UI 和业务契约没有完成成熟产品的闭环。以当前源码静态评估：波形底层具备可复用基础，但界面任务闭环、标准管理、跨界面一致性未达到可交付水平。先收敛同一业务对象和用户操作，再做视觉统一，避免一边修某页、一边将用户必经路径关掉。以上为事实性代码审查；打分不代表未经实测的合格认证。
