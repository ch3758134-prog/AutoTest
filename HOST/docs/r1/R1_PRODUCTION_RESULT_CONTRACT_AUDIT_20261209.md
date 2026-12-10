# R1 生产检测：执行结果、真实证据与用例连续执行契约复审

日期：2026-12-09。范围：正式生产、工程整组测试共用的 TEST / RECORD / DBC / WAVE / UI 结果链路。

## 1. 真实故障，不以假设替代证据

用户上传本次生产检测的 inspection、test-records 和工程快照。编号尾号 00001；
正式执行顺序为准备、静态驻车、静态释放、熄火驻车（工程另有未纳入正式顺序的用例资源）。
烧录完成；首个「准备」用例 9/9 步执行完毕；CAN 信号 `Car_State` 实测值 6，
与期望 6 相同，执行器返回 `Passed`，无记录丢帧。最终 RECORD 却写入
`Inconclusive`，原因 `EVIDENCE_GATE_NOT_MET`，有效判定 1、被确认的判定 0；
生产连续执行未进入第二个用例，并走了中断收尾。**这不是已证明的 ECU 功能故障。**

根因：当前工程中 TEST 的信号映射描述的是 CAN ID / 信号 / 单位，不绑定独立
DBC 版本（AssetId 为空、revision 0、SHA 空）；真实运行使用当前工程绑定的
HydEPB DBC（资源 ID、revision 4、SHA 均存在），但历史 RECORD 校验把 TEST
映射中的历史 DBC 版本当作必需的严格身份，因而排斥同一运行中的正确观测。

## 2. 唯一业务规则

1. 一个 ECU 工程只有一份生效 DBC；TEST 引用其逻辑报文/信号，不能另外拥有
   一份历史资源身份。项目准备时检查当前工程 DBC 定义；实际执行时冻结工程快照。
2. 实测判定必须可追溯到当前运行的冻结工程资源、同一步骤发生实例、真实 CAN
   采样、信号 ID / 单位、时间与归档数据。不能因为修正历史版本冲突而关闭安全证据检查。
3. `WaveCheck` 是正式功能判定，与 `AssertSignal` 一样须进入最终证据判定。
   双电机/多通道波形必须保留并核验每路采集和比较证据，缺一路不允许发布 PASS。
4. 区分四个事实：步骤执行完成；功能判定通过/不通过/无结论；
   RECORD 证据核实结果；整机生产终态。不能把 RECORD 证据拒绝包装成
   “执行器找不到失败步骤”，也不能把所有完成动作直接说成 ECU PASS。
5. 普通功能 FAIL 原则上记录并继续安全的后续用例；设备、夹具、IGN、关键准备/
   收尾条件丢失或用例结果无法保证后续操作安全时停止，不靠“失败一律停止”。
   当前保守的 `Inconclusive` 阻断未在本轮放宽，以免错误放行 ECU；
   后续如调整，必须有明确的用例前置条件及全项目不放行聚合逻辑。
6. 生产现场必须显示检测位置、真实原因、完成数、后续未执行数与夹具/IGN 收尾状态，
   不可要求操作员打开 JSON 猜测原因。技术证据保存在记录中，UI 展示人能理解的原因。

## 3. 代码链路复核与本次改动

| 环节 | 检查结果 / 处理 |
|---|---|
| 工程资源预检 | `AutomaticTestResourceContract` 已验证当前 DBC 文件和信号；旧 TEST SHA 不应主导执行。保留。 |
| 执行器 | `RealRunCoordinator` 使用实时采样；`WaveCheck` 已属于成功/失败断言。保留并增加记录原因传递字段。 |
| RECORD 身份 | `RealTestRecordSession.MatchesFrozenJudgement` 改为比对 RunSnapshot 锁定资源和采样，继续比对信号、来源、单位。 |
| RECORD 波形 | `WaveCheck` 原来没有证据数组/证明类别，也未列入正式成功断言；现要求所有通道成对存储、归档、同发生实例。 |
| RECORD 数据模型 | `RunStepFact.Validate` 原只认 `WaveCompare` 两证据；现为 `WaveCheck` 识别最多 12 组、全部唯一、成对存在的待归档证据。 |
| 物理证据归档 | `RecordedRealRunEvidenceFinalizer` 已逐路验证 SHA、采集来源、运行/步骤实例和比较 PASS；保留，不降低门槛。 |
| 生产循环 | 正常 Passed 进入下一用例；普通 Failed 记不通过并在准备/收尾安全许可时继续。未知/异常继续保守中止。 |
| 生产 UI | 传递 RECORD 的 `FailureReason`；证据校验错误不再提示“执行器没有失败步骤”；异常即时显示在现场失败原因中。 |

本轮没有修改 MCU 固件、USB CAN 0x40/0x50～0x53、KEY_SIM 持续保持语义、
烧录协议和夹具动作顺序。已有工程、DBC、波形和用户数据未触碰。

## 4. 回归用例与验收边界

新增或扩展的源码契约测试：
- TEST 仅有逻辑信号映射、工程 DBC 冻结身份正确：正式 RECORD 可 PASS。
- CAN 样本对应的 DBC 不属于本次冻结工程：不得 PASS。
- `WaveCheck` 单通道一对已归档真实身份：正式 RECORD 可 PASS。
- `WaveCheck` 双通道两对全部已归档身份：正式 RECORD 可 PASS。
- `WaveCheck` 两路中缺少一个归档证据：不得 PASS。
- 同一用例的 CAN 信号判定即便通过，也不能替没有波形证据的 `WaveCheck` 签发 PASS。
- 已有拒绝错误 CAN ID、数据缺失、丢帧、字面量冒充有效 ECU 判定的测试保持。

**尚未完成的独立验收：** 当前环境无 Windows .NET SDK、WPF、实物 ECU。
回归测试已写入，但未实执行；不宣称 Windows Release 编译或硬件通过。
本地应在 `F:\AutoTest\Host\HOST` 先运行 `dotnet build AutoTest.sln -c Release`
与 `dotnet test AutoTest.sln -c Release --no-build`，再实测四个用例全部执行、
周期 CAN 跨用例保持、波形采集/判定、FAIL 与证据不足路径的保守阻断、
IGN/夹具正常收尾及报告一致性。

## 5. 后续结构性收敛边界

不新增平行的 TEST 结果存储、DBC 修订副本或“兼容历史”弹窗；
原始事实只由 TEST/真实采集产生，RECORD 对事实进行持久化与证据核实，
生产端只投影这套事实并按独立安全条件决定能否执行下一个用例。
单次 TEST、整组工程调试、生产端必须共用同一数据身份和判定规则。
后续需要在 Windows 实测之后复核 `Expect` 变量来源证明与
`Inconclusive` 的按依赖继续执行策略，不能将其笼统降级为 PASS/FAIL。
