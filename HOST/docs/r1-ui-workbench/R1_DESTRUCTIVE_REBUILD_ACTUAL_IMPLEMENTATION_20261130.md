# AutoTest R1｜真实 ECU 工位与工程组织破坏性重构（2026-11-30）

实施范围：`ch3758134-prog/AutoTest` 的 `R1`。用户亲自判断工程是否可用，软件不管理“调试完成”“批准”“发布”状态。以下为**已提交源码的设计与实现事实**，不是 Windows 编译或真机验收报告。

## 1. 用户确认的唯一真实生产工艺

1. 真实扫码枪获得完整 ECU 编号；固定标记仅匹配一份已保存的 ECU 工程，直接加载工程自己的 TEST、DBC、波形、公共流程、固件及原生 FLASH 配置。**扫码阶段绝不发夹具、IGN、FLASH 或 TEST 写命令。**
2. 工程和必需资源能够读取时，显示完整编号和工程，**等待一次 START**：真实主控实体 KEY 或界面 START，先到者生效，记录真实来源，不允许双重触发。
3. START 后实际下发夹具1、夹具2压紧；再发送 **IGN ON** 并核对 MCU GPIO；从此以后等待 ECU CAN1 新收到的真实报文，以该用户明确判据确认本工位功能就绪。GPIO 及 CAN 反馈不等于独立机械位置传感器。
4. 用当前工程原生配置真实 FLASH；只在烧录真实完成后执行完整有序 TEST。项目级同一个执行器保留周期 CAN、KEY_SIM 的保持语义、IGN 和变量，WAVE 使用当前工程绑定标准。
5. 真实测试结束或失败退出后，条件允许时先 IGN OFF、再按反序受控释放夹具。主控/IGN/夹具状态不明时如实报告 UNKNOWN 并要求现场核查，不把异常机械状态写成正常完成。每台 ECU 首测和复测分别形成父级 Inspection、FLASH/TEST/WAVE/CAN 子证据与真实报告。
6. 扫码只是识别，不是 START；运行中收到其他扫码或扫码枪断开，不能改变当前 DUT 身份，亦不得擅自触发新检测。

## 2. 工程、工具、工位与执行职责

- ECU 工程持续自动保存唯一 TEST 顺序、原生 FLASH 参数与固件、当前 DBC、标准波形与公共流程。工程师决定何时单步调试、完整调试或拿去生产；不要求扫码才能编辑 TEST、调试 CAN/UDS、FLASH 或波形。
- 工位保存串口扫码枪配置、固定夹具及实体 START/STOP 接线、**型号标记→稳定 ECU ProjectId/保存位置**。型号路由绝不指向包 SHA、HEX、某次保存版本或另一份测试方案。工程修改后正常新检测读取现有保存内容，不要求重新绑定扫码。
- 工程开发中的“用当前工程检测”与生产首页直接打开 `project.autotest-project.json` 都使用同一份工程；跨电脑 `.atpkg` 仅是工程文件传递，不作为普通生产的发布入口。
- 生产启动时读取一次当前工程需要的资源；实际执行时要求它们在本次运行中保持一致。检查只是执行正确性的必要条件，不是人工审批系统。

## 3. 已实施的关键源码

| 行为 | 具体修改 |
| --- | --- |
| 扫码到真实工程 | 新 `Projects/StationEcuProjectRegistry.cs`（稳定工程 ID、路径、工位型号表、原子保存），重写 `Shell/AutomaticTestHomeViewModel.Catalog.cs`，删除旧 `Projects/ProductionProjectCatalog.cs` 及其 SHA 版本库界面 |
| 工位扫码维护 | 新 `Shell/StationBarcodeBindingsWindow.xaml[.cs]`，只维护标记与工程的关系；已知标记不可被别的工程静默重绑 |
| 工程直接用于生产 | 修改 `Shell/MainWindowViewModel.Production.cs`：工程不安装、不发布，生产直接打开保存的文件；工程自动保存与生产扫码关系独立 |
| START 与身份 | 新 `Shell/AutomaticTestHomeViewModel.PendingStart.cs` 在待机时监听 MCU 实体 START，UI/实体一次 START 竞争互斥；`Shell/AutomaticTestHomeViewModel.Scanner.cs` 处理重复扫码、运行时误扫和扫码枪断开 |
| 真正物理工艺 | `Shell/AutomaticTestHomeViewModel.Run.cs` 删除压夹具后的第二次 START，建立 START→夹具→IGN ON→新 ECU CAN→FLASH→完整 TEST→IGN OFF/受控释放 |
| 工作区与工程资源 | 延续已实施的工程/工位编辑上下文隔离、四工作区；`Shell/MainWindowViewModel.EngineeringSetup.cs` 现在显示扫码标记关系而非“已安装多少工程包版本” |
| 结果归档 | 保留父级 `ProductionInspectionArchive`、实测 HTML/JSON、子级 TEST RECORD、CAN 时间线、真实 WAVE/FLASH 证据；未归档或异常不能出现正式 PASS |
| 单元回归 | 重写 `HOST/tests/AutoTest.Desktop.Tests/Projects/ProductionCatalogRoutingTests.cs` 的新工程身份、保存更新、型号不串台、工程搬迁和首次标记等文件级测试；不声称模拟真机 |

## 4. 仍然必须完成的验证与边界

**未运行 Windows WPF Release 构建，也未在真实 TestCtr/扫码枪/ECU/夹具上执行。** 当前环境只能读取 GitHub 源码，完成实际修改和静态检查，不能声称编译/实机 PASS。

Windows 本地首先应按 `HOST/tools/Start-R1-Release.ps1` 编译；之后依次实际观察：
- 扫码只更新身份与 TEST 展示，绝不能压夹具或点亮 IGN；
- 实体 START 和界面 START 均仅启动一次，顺序严格是两夹具 GPIO → IGN ON → ECU CAN1 新帧 → 真实 FLASH → 连续 TEST；
- 真实 STOP、ECU CAN 超时、FLASH 失败、波形不确定、USB 断开、IGN OFF/释放异常的事实与收尾记录；
- 修改 EPB 工程后仍可用原 `EPB` 标记，扫码 EHB 自动选择另一工程；重复扫码、重扫不同编号、断开扫码枪时当前 ECU 身份不串台；
- 父级 Inspection 能查到各次独立检测及其实际 TEST、FLASH、CAN、波形和 HTML 报告。

除已确认的代码链路外，DBC/波形编辑器、专业 FLASH/UDS、设备调试及整体 WPF UX **本轮不宣称已逐项现场验收**。不能把旧的工程库/发布逻辑或旧扫码即压夹工艺重新引回。

## 5. 补充实现：工程完整试运行与生产共用物理工艺（2026-11-30）

本轮直接改 `R1`，不新增分支，不改变 `main`，也没有启动 CI。具体实现提交：

- `909b0047`：纠正工程完整试运行缺少 **IGN ON** 的执行分歧。现在工程整组实测和正式生产都遵循 **压紧夹具 1/2 → IGN ON → 等待新 ECU CAN1 帧 → 原生 FLASH → 完整连续 TEST → IGN OFF → 反序释放夹具**。以同一个冻结的 FLASH/TEST 与主控 USB 权限执行，不建立第二份“试运行流程”。只有正式生产入口创建正式 Inspection PASS/FAIL；工程试运行的实际证据独立留存，不计入生产批次。
- `9c68849b`、`c6d311d0`：工程编辑器保存或重载计划时，**不再直接取消已开始的冻结运行**。本次仍使用 START 前核对的快照；运行、设备收尾和记录归档结束后，才恢复最新工程内容供下一台使用。
- `75113a08`：实体 **STOP** 的监听延续到受控 IGN OFF/夹具释放阶段。STOP 若在 TEST 完成后、物理收尾尚未完成时到达，继续必要的受控收尾，但本次不再发布正常生产 PASS/FAIL。
- `b0bc7a25`：工程全组窗口明确命名为“完整生产流程试运行”，START 提示列出实际物理动作及其非正式生产报告身份。

### 此次修改针对的真实缺陷

此前 `AutomaticTestHomeViewModel.Run.cs` 存在 `if (formalProduction)` 限制 IGN ON，且 `AuthorizeStationFixtureRunAsync(..., allowIgn: formalProduction)` 对工程试运行禁用 IGN USB 权限。这不是文字问题：工程完整试运行会执行烧录/TEST，却没有与正式生产一致的 IGN 工艺。现已将物理动作和运行身份分离，工程入口实际授权同一真实 IGN 操作，区别只在正式 Inspection 归档身份。

此外，`AutomaticTestHomeViewModel.cs` 的 `OnPlanChanged` / `OnEngineeringProjectChanged` 此前将编辑消息误认为运行中的设备错误而要求 STOP；现将这类消息延期处理。真正硬件断连、真实 STOP、CAN 超时、FLASH/TEST 错误仍按原有执行器与硬件保护中止或保留 UNKNOWN，不得混淆。

### 明确的验收边界

此项为 **GitHub 源码已提交、静态核对**。当前执行环境没有 Windows WPF 编译器或实体 TestCtr/ECU/夹具，**没有**取得 Release 编译、UI 启动或真机 PASS 证据；上一轮 `e9b80855` 对进度条 OneWay XAML 绑定的启动崩溃修复同样尚待本机实测复核。

本机按既有 `HOST/tools/Start-R1-Release.ps1` 执行一次构建与启动，并以真实工位比较两种入口：

1. 工程完整试运行：本次真实扫码 → 确认 → 夹具 1/2 → IGN ON 回读 → IGN 后新 CAN1 → FLASH → 完整 TEST → IGN OFF → 释放。验证不进入生产 PASS/FAIL 统计，报告能独立查询。
2. 正式生产：扫码匹配 → 等待实体/界面 START → 同一真实物理工艺 → 仅当真实功能判定、收尾和归档全部成立时 PASS。
3. 有线实体 STOP：FLASH 中、TEST 中、IGN OFF/夹具释放收尾阶段分别核查；任何中断不能形成正常 PASS，机械动作状态不能用 USB ACK 或 ECU CAN 冒充。
4. 同一工程真实执行期间更新编辑器资源：本次冻住、不断跑；运行结束读取最新保存工程，新扫描才能创建下次快照，旧用例结果不串入新 ECU。

本轮不宣称已完成 DBC、波形、多型号切换、真实 ECU 诊断全部功能或 Windows 整体 UI 验收；必须继续依实际系统运行事实闭合。

