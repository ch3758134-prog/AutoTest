# AutoTest R1｜周期 CAN 任务操作语义纵向重构
日期：2026-11-29
状态：R1 代码实现，尚未 Windows 编译或真机实测。

## 操作合同
- TEST 内“发送 CAN”周期为 0 代表单发；正周期、持续时间为 0 表示运行中保持，跨用例不自动释放。
- TEST 步骤分为“停止指定周期 CAN”与“停止全部周期 CAN”。指定任务使用 ECU CAN 的 CAN ID 与标准/扩展帧格式精确识别；其他发送任务继续。
- 更新同一 ID 的周期发送仍由原物理驱动撤销旧发送后再启动新发送，避免旧数据与新数据交错。
- 不存在或已经结束的周期任务不能假装停止成功；不支持单条停止的真实硬件适配器必须显式报错。
- 任务停止只证明本地主机停止发送，不能直接证明 ECU 接收或 DUT PASS；周期历史证据仍区分工作线程状态、USB ACK 与物理总线事实。
- 程序运行结束、实体 STOP 或异常清理沿用统一全部停止路径，不在普通用例切换时清理。
- 用户无需操作 worker、fence、lease 或任意内部 ID；由 CAN ID 与帧格式建立自然步骤操作。

## 改动交叉点
Authoring 的 StepDescriptorCatalog/CanFrameIdentifier 定义参数和范围，TEST 步骤窗使用选择性可读字段，RealRunCoordinator 使用明确接口，ConfiguredStationActionPort 只释放被选中的真实周期 worker 并留下 EXPLICIT_STOP_ONE 证据。对应单元测试源代码一起修订。

## 不得伪称已完成
本轮环境未提供 Windows dotnet 与 WPF，未运行测试、未启动界面，也没有 ECU/主控/分析仪证据。下一轮必须在 Windows 同时发两条 65ms 周期帧，只停止一条，独立 CAN 分析仪确认另一条仍存在并检查异常停止清理。

本纵切面属于全系统破坏性重构，不代表流程条件、公共流程真实调用、DBC、WAVE、生产父记录、物理 START/夹具、全窗口 UX 已经达到交付。
