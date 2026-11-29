# AutoTest R1｜IF 条件来源与用户动作统一设计/源码实施（2026-11-29）

## 业务裁决
一个 IF 应当表达“取得一次有效的状态值，然后选择 THEN 或 ELSE”，而不是“强制用户先添加 READ 步骤、设置暂存变量，再配置 IF”。在同一个真实 TEST 运行器内提供两条入口：

1. IF（已有变量）：选择前面的真实读取/计算产生的变量，保留上游来源检查和质量条件。
2. IF（DBC 信号）：直接搜索当前工程绑定的 DBC 信号，设置比较运算、比较值、读取超时及有效年龄。该 IF 执行时从真实 ECU CAN 获得下一帧信号观测，核对 DBC 资源指纹、信号 ID、单位和采样质量，只在有效时选择分支。

IF 的执行成功代表流程条件被计算，并不自动等于 DUT PASS。TRUE 走 THEN，FALSE 走 ELSE；NoFrame、Stale、LostFrames、DecodeError、Disconnected 或绑定改变造成 UNKNOWN 时两条分支都不运行，并阻止正常 TEST 后续动作。正式测试判定仍使用 AssertSignal / Expect；不能将 IF 当断言。

## 源码纵向一致性
- StepDescriptorCatalog：IF 增加 sourceKind/target/timeoutMs/maxAgeMs，保留不具 sourceKind 的既有变量 IF；动作清单同时列出“条件分支 IF/ELSE”和“根据 CAN 信号分支”。
- TestStepInspector：变量 IF 呈现上游变量/比较；DBC IF 呈现工程信号搜索/超时/数据年龄/比较；用户无需手动操作原始 target/sourceKind 字段。
- StepTreeValidator 与 TestVariableFlowValidator：仅变量 IF 要求上游赋值，DBC IF 必须有真实信号映射；非法信号/超时在工程检查前明确拒绝。
- TestRunStepScope：直接 DBC IF 的信号映射进入冻结资源闭包，单步/整个项目执行与资源验证一致。
- RealRunCoordinator：同一个 IF/ELSE 解释器真实读取信号；不引入第二套 DSL、虚拟执行器或 mock 信号；UNKNOWN 不走 ELSE。
- 更新纯源码单元测试，覆盖无先行 READ 的合法新建、缺资源拒绝、真实解释器判定分支、无信号不进入 ELSE。尚未 Windows 执行测试。

## 状态与下一步
仅声明源代码修改，未完成 Release 构建、WPF 启动或真机证据。当前 R1 还缺公共流程的真实调用栈、ELSE IF/WHEN/TRY/条件循环、DBC 完整批量合法编辑、联合波形判定、工位输入与父检测记录界面闭环。这些仍按 2026-11-27 全系统设计合同继续整改，不能因为两个纵向修复而声称产品已重做完成。
