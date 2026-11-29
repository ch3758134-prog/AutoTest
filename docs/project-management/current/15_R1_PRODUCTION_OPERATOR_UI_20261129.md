# AutoTest R1｜生产检测操作终端专项重构（2026-11-29）

**生产源码基线：** `R1@ecdae2a4d62e1ffc6b18ea8c8e1d1422f15d7b96`。  
**交付判断：** SOURCE_COMMITTED / STATIC_XAML_TAGS_AND_BINDINGS_CHECKED；未在该 SHA 实际编译 WPF EXE、未现场实测扫描/主控/FLASH/TEST/报告；**RELEASE NO-GO**。

## 1. 为什么这次单独回到生产界面

前几轮以公共流程、TEST 调试、数据结构、WAVE 证据为重心，生产检测 UI 的实时操作与判读并未完整收口；数据链本身有不代表操作员看得到真实状态。

本轮核对了当前 `AutomaticTestHomeView.xaml`、ViewModel Run/Scanner/Catalog、`AutomaticTestPlanService`、`HardwareConnectionService.ProgramTestFlashAsync`、夹具 GPIO/ECU CAN 回执、FLASH 进度与测试结果事件，明确操作路径：

**每台只扫一个完整编号 → 自动匹配已有工程 → 夹具 1/2 压紧且新收到 ECU CAN 通信证据 → 等待实体 START → 本次真实 FLASH 完成且 APP 会话确认 → 按唯一 TEST 有序调用整组运行 → 夹具受控释放/未知态人工核查 → 完整报告与实际判决。**

无生产侧软件 START、方案二次启用、部署发布确认。调试工作区保留独立软件测试入口，不得混入产线自动流程。

## 2. R1 实施提交

- [`654e2e13`](https://github.com/ch3758134-prog/AutoTest/commit/654e2e137abe9be2b72a26a08e1f334d8312a273)：生产页面仍保持左侧真实 TEST 用例与步骤主视区；新增**仅针对已实际结束用例的进度**。右侧过程改成扫码/设备/夹具/实体 START/FLASH/TEST/报告；夹具阶段状态由真实请求、GPIO 读回及 ECU CAN 收帧更新，不宣称已感知机械到位。订阅已有 `HardwareConnectionService.EvidenceRecorded` `FLASH_PROGRESS ACK=/CHECKSUM_OK=/TOTAL=`，显示已应答传输字节、已验证字节和 ACK 比例；最终数值以 FlashExecutionResult 返回为准。不用计时进度或拟合百分比。新增现场 `OperatorEvents` 时间戳过程查看，自动滚动。报告、当前步骤、实际/期望数据保留。生产 TEST 预览树通过 `PublicFlowRuntimeExpander` 展示真实复用流程展开后的步骤，而非无法关联运行 StepId 的占位符；增补测试源文件。
- [`ecdae2a4`](https://github.com/ch3758134-prog/AutoTest/commit/ecdae2a4d62e1ffc6b18ea8c8e1d1422f15d7b96)：扫码失败时优先显示**当前扫码未检测**，而不是错误地为新扫码显示上一台生产 PASS；展示当前真实扫码原文，保留上一台独立归档。START 在实体按键就绪时提示“请按工位实体 START”，而不是任意时刻都声称在等待。正式生产软件 START 不显示；STOP 仅运行期间显示；报告按钮明确区分“上一台报告”。
- 视觉：浅色/白底、清晰的功能层级，无生产侧额外配置步骤。紧凑屏幕保留已有将右侧信息移至下方的自适应逻辑，左侧 TEST 列表仍占主位；修复后的 XAML 开闭标签以及主要绑定标识做了静态回读，并非 Windows 构建。

## 3. 本轮证据范围与剩余 P0

1. **尚无真实生产页面截图/Windows 构建**：需在 1366×768 @100/150% DPI 验证主视区、右侧滚动、START/STOP、扫码失败/切换 ECU/结束结果、事件自动滚动及长条码换行。
2. **烧录阶段/进度**：现在采用真实字节进度，不把 ACK 比例叫“刷写通过”；APP 复位确认、校验和固件会话仍由真实 FLASH 业务成功条件控制。后续可将现有 FLASH_STAGE 阶段划分为安全可显示的阶段历史。
3. **夹具机械到位**：GPIO 回读仅证明输出位，ECU CAN 收帧仅证明通信恢复，不替代机械位置传感器与防护联锁。未知态不能在页面显示成绿色合格。
4. **用例树与 RECORD**：新增公共流程展开的预览需以同一 SHA 与现场连续运行 StepId/StepOccurrence/实际测量核对；功能 FAIL 仍不得转换为整机 PASS。
5. **当前源代码与产品方向**：生产操作应是可读的工位终端，而不是工程编辑器或六个启动前配置页面。后续对失败原因、报告检索、波形证据和工位状态必须围绕真实操作员直接判读收敛。

**结论：** 本轮针对生产界面完成了源码整改和静态检查，**未证明运行后布局、WPF 编译、真实硬件或最终产线交付 PASS**。不得把该提交或此管理记录当作准出证据。
