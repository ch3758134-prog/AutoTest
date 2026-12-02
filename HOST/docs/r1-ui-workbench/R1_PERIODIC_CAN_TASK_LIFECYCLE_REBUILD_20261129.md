# AutoTest R1｜周期 CAN 任务操作语义纵向重构


> **历史实现记录：2026-12-01 已被 MCU 自主周期 CAN 重构取代。** 本文所述 Windows `0x40` 定时 worker、独立用例结束停止、USB ACK 周期计数等，不再代表当前 R1 运行行为。请以 [MCU 主控周期 CAN 当前方案](../r1/R1_MCU_PERIODIC_CAN_ARCHITECTURE_20261201.md) 为准。真实编译及台架验收尚未完成。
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


## 2026-12-01｜TEST 编辑器中周期 CAN 的运行入口与右侧监视

- **已实施 UI 入口修正**：TEST 编辑器突出“整组 TEST…”并跳转到唯一 TEST 顺序；“单独运行用例”仍独立授权、独立归档并在结束后停止自己的周期任务，不跨下一次单独调试。TEST 顺序内“连续运行所选”才会对所选有序用例共用 `ProjectExecutionSession` 与 `ConfiguredStationActionPort`，因此周期为正且 `durationMs=0` 的任务可以跨用例继续。生产整组运行沿用相同共享机制。
- **已有真实停止语义不变**：各用例的 Cleanup 若含 `CanStopPeriodic`，仍执行显式停止；`durationMs>0` 到时停止；同通道/ID/帧格式再次启动会替换旧任务；整组运行结束、设备故障或操作员 STOP 会清理发送。上述停止必须从真实 TEST 源码、用例边界记录及 USB ACK 证据判断，不能静默忽略。
- **右侧 TEST CAN 监视**：不再重复滚动逐帧列表；使用原始真实 RX/TX-ACK 的 UI 副本按 `(通道, 标准/扩展, 方向, CAN ID)` 汇总为固定行，更新最新 DATA、最后时间和 UI 样本次数。按数值 CAN ID 排序，同 ID 不同时序来源不会混在一起。完整逐帧原始 CAN 事实与 RECORD 仍保留在原采集/日志路径。
- **仍须实测**：执行“准备”用例发送 `0x160`，周期 65ms、持续 0；下一用例等待 1s 并判定 ECU 报文，前一用例 Cleanup 不得包含停止该周期任务的步骤；通过一次“连续运行所选”启动。检查项目 `PeriodicCaseBoundaries`、源任务 `StopReason`、USB ACK 与独立 CAN 分析仪真实发帧时间戳。两次单独点击“运行用例”不属于跨用例运行验收路径。
