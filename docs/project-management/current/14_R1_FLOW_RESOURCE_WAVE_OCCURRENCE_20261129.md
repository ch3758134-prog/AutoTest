# AutoTest R1｜公共流程真实执行、工程引用删除保护及 WAVE 执行实例证据（2026-11-29）

**管理状态**：SOURCE_COMMITTED / NO WINDOWS BUILD EVIDENCE / NO REAL ECU FIELD EVIDENCE / RELEASE NO-GO。  
**从 R1 `3d6dda0d` 到 `3a35b255`：** 三项破坏性代码重构均已合入唯一 R1。此文承接 [13 TEST 树和 WAVE 多路标准](13_R1_TEST_TREE_WAVE_GROUP_UI_REBUILD_20261129.md)，原报告结论保持当时历史，不因后续提交自动改写为旧版本通过。

## 1. 可确认的源码实施

### R1 `dea877b67b01ba0c63570437513029157b284e66`：公共流程复用接入单一 TEST 执行器

- 测试用例步骤选择器提供 `CallPublicFlow`，Inspector 使用固定 `flowAssetId/flowRevision/flowSha` 资源选择，不显示三项让用户手工修复的技术字段。
- `PublicFlowRuntimeExpander` 在 PlanCompiler/设备资源授权前递归读取当前 ECU 工程保存的公共流程、检查本地资源版本与 SHA、参数声明、循环引用与深度上限；将无参数公共流程展开为同一真实 TEST 的 Sequence/StepNode，非第二套真实执行器。
- 每个复用调用拥有确定且不同的 StepId、局部变量/映射/采集键；重复执行不默默共享数据。复用调用的来源 SHA 冻结在扩展步骤中，REAL RECORD 会记录实际来源。
- 无法被正确展开的调用在运行前拒绝；`PlanCompiler` 直接拒绝任何未展开 `CallPublicFlow`。`PublicFlowCodec` 当前格式严格解析；编辑保存前使用 `PublicFlowGraphValidator` 校验递归引用。
- 当前**只有无参数流程实现真实执行**。已经声明输入/输出参数但没有正式绑定方式的流程明确拒绝。公共流程编辑器不能生成自己无法编辑/保存的嵌套调用：不额外曝光损坏的动作入口。
- 新增公共流程重复调用、真实映射隔离、引用修订/文件 SHA 改变、参数流程拒绝等**单测源代码**，**没有测试执行 PASS 记录**。

### R1 `3be3ea5aa485d7d5de70de9e384c647c2d929454`：工程资源删除的真实引用闭包

- `RemoveAssetReferenceAsync` 读取当前持久 TEST 项目顺序、TEST Mappings/CallPublicFlow、公共流程 References/Mappings、WAVE DBC/参考绑定及原生 FLASH Firmware 引用；所有资源指纹由工程清单核验。
- 在一个写事务中执行移除前依赖校验；不再仅凭 `ProjectDefinition.Dependencies` 判断。唯一 TEST 根与被真实运行关系占用的用例/流程/DBC/WAVE/固件资源不允许产生孤儿引用。
- 无独立的兼容/恢复业务。移除失败应由用户正常解除引用后重新操作，不能绕过约束。附有源代码回归测试。

### R1 `3a35b255cbafe8cc9d42130fdf49c4e970ec8db9`：真实 TEST WAVE 步骤与执行实例关联

- WAVE 运行证据使用唯一当前 `EvidenceSchemaVersion = 2`，与独立参考波形资源格式分离；增加实际 `StepOccurrenceId`。
- `RealRunCoordinator` 在 WaveStart/WaveStop/WaveAnalyze/WaveCompare 绑定真实 StepId + StepOccurrenceId；采集证据写入 WaveStart 身份，比较证据写入 WaveCompare 身份，共同绑定真实 RunId。
- `WaveEvidenceStore.Read` 允许同一次运行的采集和比较有不同真实步骤身份，但仍验证数据字节、SHA/参考源/重新计算比较、共同 RunId。
- RECORD 最终归档核对每份波形文件身份与本次真实步骤事实对应，WaveCompare PASS 必须有准确的 Capture+Comparison 两证据。重复循环执行也不能把以前一个 StepOccurrence 的数据冒充本次。
- 附有异步骤/异 StepOccurrence 证据仍可验证的回放单测源代码，**尚无运行结果，更无 ECU 真实结果**。

## 2. 项目经理不可越过的剩余阻断

1. **公共流程正式参数化**：Typed inputs/outputs、调用点绑定、变量作用域与质量传递、循环/嵌套调用可审查、完整 Inspector 保存与回读、正式前置并行验证；目前仍是 P0 功能缺口。
2. **WAVE 多路联合行为**：当前多路同窗口保存已具备源代码，但跨通道动作触发/延时/联锁与整体 Verdict 尚未实现正式 TEST 规则，也没有真实硬件时间精度证据。 HostArrival 不能直接认证物理延迟。
3. **生产故障策略**：整组脚本功能 FAIL 后外层继续/停止仍有代码策略，尚未由同一可编辑 TEST 业务决定；STOP/USB 中断/FLASH 异常不可随意继续。
4. **用户操作完整路径**：WPF 100/150% DPI、TEST 目录和公共流程编辑器、新工程及扫码/夹具/实体键/FLASH/TEST/记录/报告需要相同 R1 HEAD 的 Windows 构建+真实硬件验收；无实际输出不得标记 PASS。
5. **全面日志/报告**：生产检查主记录 → 子用例 RunId/CaseAttemptId → StepOccurrence → CAN/UDS/KEY/WAVE 内容和 SHA → HTML/JSON marker，需硬件真实证据与异常写盘测试证明。

## 3. 后续推进

先完成当前模型中剩余的公共流程参数绑定与执行质量合同，再为真实 WAVE 多路联合响应判定选定可解释的准入时间域和误差边界。不能将旧模型兼容、另一套执行器、额外调试方案或无源证据视为产品功能。正式产品准出仍为 **NO-GO**。
