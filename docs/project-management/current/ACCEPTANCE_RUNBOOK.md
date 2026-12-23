# AutoTest 集中验收操作单

## 当前 UI 体验操作单

本轮 UI-0/1 待实施，当前没有新的可体验构建或可核实启动路径。Luna 完成后在本节原地补产品源码/体验构建 ID、实际可启动命令（目标 HOST/tools/Start-UiReview.cmd）、实际测试 profile、R01～R14 结果、已知限制。负责人只需自行打开体验入口，从示例/空项目和模拟连接开始，体验专业工具→TEST→独立生产→结果回查，直接反馈组织、布局及操作问题。只使用模拟场景，不连接外设。详见 [R01～R14](UI_ITERATION.md#v2) 与 [反馈闭环](UI_ITERATION.md#v5)。体验通过由负责人确认，非 G1/G2/G3/G4。以下既有操作单仅供原版本回退和历史证据，当前不启动正式程序。

## WebView2 离线软件候选

固定产品源码 [08b4ee4a64e32d182155fcd8a7cac57676415130](https://github.com/ch3758134-prog/AutoTest/commit/08b4ee4a64e32d182155fcd8a7cac57676415130)。本机完成 Release 及无头软件验证。**G2/G3/G4 尚未批准，G5 为 NO-GO。** 正式程序默认保留原生工位入口。文档提交可晚于产品 SHA，复现时须核对源码版本及清单。

### 软件证据

- Windows SDK 10.0.400、Node 24.14.1、npm 11.12.1。执行 `HOST/tools/Verify-WebUi.ps1 -Scope Full`，全解决方案 Release 0 错误、0 警告，1597 项 .NET 测试通过，0 失败、0 跳过。前端类型检查、2 项单测、构建和 43 项无头 Playwright 测试通过。
- 覆盖真实 C# 请求处理器与隔离文件的编辑、保存重开、失效拒绝、草稿恢复、CAN 只读投影、历史查询与生产状态展示。波形 A/B 拖动预览仅在释放后读取原始数据；多路标准核对 DBC、时钟与共同观测区间，无重叠反例被拒绝。运行预检和状态展示不能证明实体执行通过。浏览器页面恢复已测试，Windows WebView2 进程故障恢复尚未实测。
- 性能检查由 `npm run test:perf` 执行并包含在 Full 中。隔离 1400 步 TEST 的 30 次有效选择 DOM 提交 P95 为 29.5 ms；30 次波形预览到下一帧 P95 为 0.3 ms，拖动期间 0 次请求。35 次监视订阅均收到释放回执。数据规模和无头测量不能证明真实屏幕呈现或工位性能。
- 全量日志 `%TEMP%\astra-fixed-08b4ee4a-full.log`，逐命令日志和构建输出在 `%TEMP%\AutoTest-WebUi-2e5d641c79a74eb6a2b0be979c31432f`。这些是本机临时证据，迁移机器时需重新构建。
- 两端 Web 清单的 sourceRevision 均为上述 SHA，buildId 为 `d6b3a1ee244c5d80e06042c2997bd7df60b765efb258ba1f8a8a8435b3ce6eaa`，逐文件 SHA-256 核对无差异。
- 本机工程端 EXE 位于上述临时输出的 `build\bin\AutoTest.Desktop\release\AutoTest.Desktop.exe`，SHA-256 `FB27B4EF7287F2213CF5E1DC4A7D603FF0519AE30CE8197F3F8FAE75D5566295`。
- 本机生产端 EXE 位于同一输出的 `build\bin\AutoTest.Production\release\AutoTest.Production.exe`，SHA-256 `0DE471A6EDEE44EEE168DE2C15ACD97B03661EAA69FD4411072DC1C6BF525C86`。

### 负责人离线窗口验收

由负责人在具备 WebView2 Runtime 的 Windows 上执行。只使用隔离工程副本。两个参数同时存在时才进入 Web 审查路径；离线模式不连接设备。以下命令使用本机已核验的输出，临时文件不存在时先在指定产品 SHA 的干净检出中重新运行验证。重建后的资源构建 ID 和 EXE 摘要可能随提交或构建环境变化，应重新核对清单。

~~~powershell
$build = Join-Path $env:TEMP 'AutoTest-WebUi-2e5d641c79a74eb6a2b0be979c31432f\build\bin'
& "$build\AutoTest.Desktop\release\AutoTest.Desktop.exe" --offline-ui-review --web-ui-review
& "$build\AutoTest.Production\release\AutoTest.Production.exe" --offline-ui-review --web-ui-review
~~~

可在两个终端分别启动。核对工作区模式和构建标识，使用获准工程及记录副本。禁止把原生默认入口的运行结果归给 Web 宿主。

### G2 检查

1. 工程端在隔离副本连续编辑、保存、撤销、关闭重开，核对测试用例、嵌套步骤、参数、映射、公共流程和预检。检查长名称、中文输入法、键鼠焦点及 100%、125%、150% 缩放。
2. 核对 DBC 编辑、CAN 监视、波形证据、UDS/FLASH 配置、按键与手动 CAN 草稿，以及只读记录详情和导出。检查页面恢复时不重发操作，未确认输入有提示。
3. 生产端核对离线状态、启动禁用、记录入口和原生停止区域。真实 WebView2 窗口、故障恢复和实际输入体验仍待负责人确认。
4. 记录场景、输入、预期、实际及复现步骤。真实运行、受控操作和工位恢复尚未由新网页路径替代；在对应现场证据完成前保留原生默认入口。

### G3 / G4 与回退

由负责人另行批准真实工位与硬件操作，按[18 组场景](README.md#端到端验证场景)核对授权、采集、执行、停止、收尾和归档。不得在生产中强造危险故障。保留原工程、记录与配置的备份及版本信息；回退使用原生入口与原工程格式。软件回归、窗口验收和硬件验收分别签署。

## 原生 WPF 历史候选

以下为 [8d0b0146 的原操作单](https://github.com/ch3758134-prog/AutoTest/blob/8d0b0146ad78f4f6182d674d9a67511ff91c2f2c/docs/project-management/current/ACCEPTANCE_RUNBOOK.md)原始范围。保留用于对照，只适用于当时构建。不得将旧命令作为当前研发指令执行。

### 固定版本与边界

产品源码候选：38bb870247c8e35eb51a5cb2230c48e081d5fb6e。以下路径是本次 Windows 研发机的 Release 输出；在其他机器请按相同仓库相对路径定位。完整构建与测试证据见[接续页](README.md)。先在仓库根目录核对 HEAD 和工作树，再核对两个 EXE 的修改时间及同目录 DLL。文档提交可使 HEAD 前进，产品文件必须与候选一致。

- 工程端：HOST/src/AutoTest.Desktop/bin/Release/net10.0-windows/AutoTest.Desktop.exe
- 生产端：HOST/src/AutoTest.Production/bin/Release/net10.0-windows/AutoTest.Production.exe
- 本机仓库：上述命令中的 $root（仓库根目录）
- 隔离目录：%TEMP%/AutoTest-Astra-Review-38bb870（目前为空）。仅放获准用于验收的工程副本，保留副本的配套资源。没有副本时先检查空工程操作，记录真实工程场景未验。
- 两端均使用显式 --offline-ui-review。该模式禁用实体设备访问，工程端不读取或写入操作者的最近工程设置。不要省略参数。以下命令在仓库根目录的 PowerShell 中由负责人执行。

~~~powershell
$root = (Get-Location).Path
& "$root/HOST/src/AutoTest.Desktop/bin/Release/net10.0-windows/AutoTest.Desktop.exe" --offline-ui-review
& "$root/HOST/src/AutoTest.Production/bin/Release/net10.0-windows/AutoTest.Production.exe" --offline-ui-review
~~~

可分别在两个终端执行。离线模式不用于真实生产执行。真实工位由负责人另行批准和安排，不能凭离线结果放行。

### 工程端 · G2

1. 新建隔离工程，绑定副本中的 DBC、TEST 和标准资源。保存、关闭、重开，核对资源版本、调用顺序和缺失资源提示。
2. 在两个用例中编辑嵌套步骤，多选复制、撤销重做，核对身份和层级。创建两次公共流程调用，检查选择固定版本；尝试循环引用应被拒绝。带参数公共流程目前不能执行，输入输出映射尚未实现。
3. 操作步骤属性后切换选区、关闭页签和退出，确认草稿提示与保存结果。核对 CAN 表格列宽、属性浮窗、滚动和隐藏恢复。按 100%、125%、150% 缩放、窄窗和长名称检查遮挡、焦点、键盘与鼠标。
4. 检查运行和停止入口的预检解释，不发实体命令。记录实际动作、期望、结果和复现路径。

### 生产端 · G2

1. 使用隔离副本核对待扫码、START 禁用、用例清单、记录和历史入口。核对无资源、无有效判定、目录不可写等提示。离线模式不操作实体 START、IGN、夹具或 CAN。
2. 检查历史查询与导出只读；仅使用获准的记录副本。没有副本时记录跨重启历史检索未验。

### 真实工位 · G3/G4

由负责人另行安排授权工位、确认线束和安全条件后，按[场景表](README.md#端到端验证场景)逐项记录正常、功能失败、人工 STOP、断连、烧录失败、无数据、收尾异常和复检。关联同一检测身份、版本、原始 CAN、波形、数据库、报告与归档。不得为取证在生产工位强造危险故障。

### 回执

每项记录候选 SHA、程序路径、场景编号、输入条件、操作、实际结果、证据位置和未验原因。未完成关键场景时保持 G5 NO-GO；软件测试、视觉操作和物理证据分别记录。
