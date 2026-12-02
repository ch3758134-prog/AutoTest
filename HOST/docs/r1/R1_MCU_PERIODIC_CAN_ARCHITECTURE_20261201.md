# AutoTest R1｜主控板自主周期 CAN：正式控制与停止语义

> **2026-12-02 上位机生命周期规则修正：** 通用 TEST 异常/取消、工程“停止执行”、手动台架关闭/工程切换都**不**再隐式停止 MCU 周期 CAN；只有显式“停止周期 CAN”、定义的有限持续时间、USB 断连或正式生产工艺中的明确停止动作会改变发送状态。具体以 [设备状态与 TEST 生命周期当前契约](R1_DEVICE_STATE_AND_TEST_LIFECYCLE_20261202.md) 为准。本文记录的是底层 MCU 协议和此前实现过程，旧停止行为说明已废弃。

日期：2026-12-01  
状态：**R1 源码重构已提交，尚无 Keil / Windows 编译、烧录、总线时序实测通过证据。**

## 一、现场确认的原问题与真实根因

此前 TEST 周期 CAN 虽然拥有主控 USB 0x50～0x53 指令，实际上绕过了它，每隔一个周期在 Windows 通过 USB 0x40 发 CAN。单独 TEST 用例执行结束必调 `ConfiguredStationActionPort.CleanupAsync` 取消定时任务；工程连续运行只有共享作用域才能保留任务，而 TEST Cleanup 内显式 `CanStopPeriodic` 又可在用例切换时终止它。之前修改 Windows 定时调度只是在错误架构上修补。

用户最新要求：**主控负责真实周期发送，启动后不因普通用例结束/切换/开发整组结束而停止；只能通过明确的停止要求、明确设置的有限持续时间、操作员 STOP 或 USB 物理断开触发停止。**

## 二、真实 USB 协议和 MCU 执行

| 命令 | MCU 操作 | 说明 |
|---|---|---|
| `0x50 SET_BROADCAST` | 原子更新整张周期帧表 | count=0..8；每帧16B：IDE(1)、ID(4LE)、period(2LE)、DLC(1)、DATA(8)，在运行中更新其它 ID 不停止、不重置原有调度 |
| `0x51 START` | 幂等启动 | 仅在有效帧表非空时可启动；运行中再 START 不重置其它帧 |
| `0x52 STOP` | 明确停止全部 | 停止并清除帧表；不能把普通 Cleanup 自动映射成该命令 |
| `0x53 STATUS` | 读运行状态及数量 | `[running,count]`，只读 |
| `0x54 READ_TABLE` | 读当前完整帧表 | 读取每 ID、周期与 DATA；用于核对真实已配置状态，老版本固件不支持时必须阻断新 TEST 周期功能 |
| `0x55 READ_COUNTERS` | 读每条任务 EAL_CAN_Send 返回计数 | `[count,(accepted4LE,busy4LE,error4LE)×N]`；统计 MCU 驱动接收发送请求，不是 CAN 控制器 TX complete，更不能证明 ECU 收到 |

- ECU CAN 固定主控 `ECU_CAN_PORT`（实体 J1 A12/A1）；KEY CAN 不受影响。
- TEST 周期定义：`periodMs=0` 单发；`20..60000` ms 为 MCU 周期发送；`durationMs=0` 无限保持到明确定义的停止，`durationMs>0` 是用户主动配置的到时单 ID 停止（上位机仅调度停止命令，不重复发送 CAN）。
- MCU 最多同时保持 8 个不同的标准/扩展帧 CAN ID；相同 ID 再次配置只替换该项，保持其他 ID 的周期时基。
- USB 不再处于枚举状态时 MCU 自行停止，这属于无法继续控制设备时的安全兜底。USB 掉线后不能据此虚构成功的停止回执。

## 三、HOST 绑定和权限

- `StationBroadcastProtocol` 是与 MCU 保持一致的原始数据编解码器。配置之前真实读回 0x53/0x54/0x55，更新后再次读回核对；不相信单次 USB ACK 或本地任务对象就宣称周期发送正常。
- `PhysicalCommandFence` 对 0x50/51/52 使用一次性、已审批的 TEST 授权。新增或修改的每个 ID 必须在 TEST 物理 CAN 白名单中；已在 MCU 活动表中且完全不变的其他条目才允许携带。失效后不能重复使用旧命令许可。
- `ConfiguredStationActionPort.WriteAsync` 周期发送只操作 MCU 的 0x50/51；移除此前的 Windows 定时 `SendPeriodicAsync`。通用 `RealRunCoordinator` 及 RECORD 不另起执行器。
- 显式 `CanStopPeriodic One` 用运行中原子 0x50 删除指定 ID；`All` 用 0x52。超时指定的单条停发采用单独的 0x50 减表许可，要求来源是 MCU 最近真实读回，不能在已撤销的 TEST 授权上伪造新输出。
- `ConfiguredStationActionPort.CleanupAsync` 正常完成仅撤销 TEST 上位机物理写入许可，不向 MCU 发送停止。用例功能 FAIL 也不会无故删除其他运行环境 CAN；人工 STOP/执行异常则受控停止全部广播。

## 四、生产、工程调试与物理收尾

- 工程开发：可以单独运行准备实例启动环境周期报文；该用例结束，MCU 仍持续发送。之后单独运行静态驻车仍可收到持续环境报文；不再强迫用户以整组运行维持任务。
- 调试页提供明确的「停止周期 CAN」按钮。用户主动点击，允许在 TEST 授权结束后发一次 0x52 STOP_ALL，并用 0x53/0x54/0x55 核对停止，不额外重新运行 TEST。
- 工程 TEST 的“停止执行”只结束步骤调度，功能 FAIL 或设备异常不会无故停止 MCU；生产工位的实体红色 STOP 由明确生产流程负责停发和工位收尾。
- 正式生产**整台 ECU 的完整检测流程结束**才明确执行 STOP_ALL，再进行 IGN OFF、夹具释放；普通 TEST 用例切换绝不停止。正式烧录必须先确认 MCU 无活动周期表，不悄悄停止或一边广播一边 FLASH。
- 此主控广播机制**不包含 KEY_SIM 20 Key**；不改变实体 KEY1 绿 START、KEY2 黄 PAUSE、KEY3 红 STOP 的定义。

## 五、验收口径（未完成）

1. **编译部署**：同一 R1 上先 Keil 编译/烧录新 Main_Control；再 Windows Release 编译上位机。旧固件没有 0x54/0x55，TEST 必须清楚报错，不能假装启用了 MCU 广播。
2. **单用例保持**：写入 0x160、65ms、持续0；用例结束后读取 MCU 状态为运行中，确认 0x55 `accepted` 持续增长；再单独运行另一个用例，原 0x160 不停止。
3. **多 ID 更新**：运行 0x160，再新增 0x280；确认原 0x160 统计连续增长，按 ID 停止 0x280 时 0x160 持续增长；更新某 ID DATA 不停止其他 ID。第9条应在写入前拒绝，原8条仍继续。
4. **异常与 STOP**：界面/实体 STOP 应显式触发0x52；人为 USB 拔出后 MCU 静默停止；重新连接必须重新确认输出状态。有限时长到期仅停止指定 ID。
5. **物理证据**：独立 CAN 分析仪接 ECU CAN A12/A1 记录实际 ID、DATA、周期与中断情况；MCU 的 `accepted` 计数不是物理总线发帧证明，不能用于放行真实 ECU。

上述测试未执行。源码静态检查、单元测试文件存在、真实 Keil/Windows 编译成功和台架验收是四种不同状态，禁止混淆。


## 六、生产调试显示与启动确认补充

- TEST 编辑器右侧三个互不混淆的观察入口：**ECU 接收**（主控真实 0x41 RX），**发送确认**（上位机一次性 0x40 的 USB ACK），**主控周期**（0x53/0x54/0x55 当前调度帧表、DATA、周期和每 ID 的 EAL_CAN_Send accepted 计数）。
- “主控周期”界面在被选中时每 1.5 秒主动读回 MCU，不向 USB 发重复 CAN 命令；每个 ID 一行。0x55 的 accepted 是驱动接受发送请求次数，不是外部总线实发帧数。
- 对 periodMs<=1000 的新周期报文，配置/启动/回读后等待至少约 3 个周期，再次读取主控计数。若该 ID 的 accepted 没有增长，TEST 启动必须报真实异常，不能使用“已配置运行”作为真实周期证明。
- 改变任何 ID 的配置，保持其他 MCU 周期帧运行与时间基；界面关闭、普通 TEST 用例结束、单独用例调试完成时均不会调用 0x52 STOP。显式停止按钮、红色 STOP 和生产整台闭环收尾等会发停止并进行回读。
- 上述仅为源码能力，尚未完成 Keil 编译、上位机 Windows 编译、主控烧录和外部 CAN 分析仪检查。旧版主控缺少 0x54/0x55 时新功能必须清晰失败，不得隐式降级 Windows 定时循环。
