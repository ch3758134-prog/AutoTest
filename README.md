# AutoTest UI-Rebuild

An isolated, virtual-only candidate containing two independent applications: Engineering and Production. It is not the formal AutoTest production software and has no real USB, CAN, UDS, FLASH, ECU, scanner, fixture, firmware, production database, or legacy project-format integration.

## 在线虚拟体验

工程调试与生产检测使用独立页面、独立工位状态及独立记录。私有预览部署根路径提供工程调试，`/production/` 提供生产检测。无需本地开发机。浏览器里可以直接新建空工程，也可点“打开示例”载入一份可编辑的 EPB-08 工程。示例包含八个用例、演示固件名称和虚拟期望值，不含预制结果。再次打开保留已保存的修改。

- 在整程试跑窗口点“交给生产”，将这次导出的工程放入同一浏览器、同一站点的独立交换区。仅保留每个工程最后一次明确发出的版本。
- 在生产检测点“接收工程”，选择接收的版本。工位已有旧版时需再确认更新。保存草稿、继续编辑、关闭工程调试均不会自动更新生产工位。
- 示例工程的工位标记为 `EPB-08`，测试完整编号为 `EPB-08-20261226-0001`。按 START 执行全程。扫码仅负责匹配工程。
- 项目和记录保存在各自浏览器空间。隐私窗口、不同浏览器和设备之间不共享工程、扫码设置及历史记录。清理站点数据会移除这些内容。跨设备仍可显式导出或导入工程文件。

### 先在工位上试报文

直接打开工程调试，连接虚拟工位。左侧每行能独立单发、启动或停止周期，勾选多行可依次单发或批量启停。点一行，在下方编辑完整字节，DLC 随有效字节数变化。有 DBC 时可按 ID、报文名或信号名查找。选择报文会调整帧格式和长度，已有字节按顺序保留，不足补零。发送之前检查 DATA。

中间点 K1、K2，右边按 ID 看 CAN1 的 0x321。再点相应按键或点“释放全部按键”解除。监控可按通道、方向和 ID 或 DATA 筛选。选择原始帧或聚合行会固定所选时刻的字节。“复制到发送区”只追加草稿。暂停显示时后台仍收发，清屏后可从历史回看。拖分隔条调宽，右上角可收起控制区。

运行时左表保持原值，编辑区可改值、试单发。点“应用并重启”只重启该行。顶部“停止全部周期”在切换页面后仍可用。“单发加入测试”保存一条发送动作，手动周期和当前工位状态不随工程带到生产。

在测试编排选发送步骤，点“在收发中试调”。试好后点“写回步骤草稿”，原步骤的期望响应保留。点“展开 CAN 观察”，可把与该步骤同通道、同 ID、同帧格式的一条 RX 填为期望。请依据产品规范核对后再应用并保存，实测字节本身不能证明产品合格。

### 连发环境报文，按键看电流，生成用例

在在线版选择“双电机示例”后打开“收发”，或使用站点的 `?example=EPB-25&view=can` 入口。保留已有工程和发送行。工位默认断开，加载报文不会启动发送。

1. 在左下角“载入周期组”选择“双电机示例 · 3 条”。也可以自己添加任意多行，修改通道、ID、字节和周期。连接工位，点“启动勾选 3”。右侧切到“按 ID”看 CAN1 标准帧 0x321。
2. 右下“环境报文”默认使用正在发送的所有手动周期。需要让另一组报文继续独立运行时，先取消它们在试调组内的勾选。组外报文不会写入用例。
3. 选择左电机电流，点“按键采集并判定”。它先开采集，按下 K1，600 ms 后释放，再用工程中已有参考和偏差判定。点峰值 RX 回看实际报文。返回实时，选右电机电流，再试一次 K2。选错时可以移除单次试调，保留原始采集。中间的工位按键仍可独立按住与释放。
4. 点“停止本组周期”，再点“生成用例”。也可以从生成窗口一次完成停发和保存。核对环境字节、顺序、按键与判据，选择新建或加入当前用例。试调结果不会写成期望值。换工程、保存新修订或刷新网页前请先生成用例，试调列表只保留在本次会话、当前工程修订下。
5. 在测试编排选中“环境报文”可逐条编辑。整程试跑后交给生产，查看整次检测记录中的各帧发送次数和两路电流曲线。要回台架重试，可在“载入周期组”选择保存的用例，已有相同帧和周期会被勾选，其余行保留。

已有用例也可直接在发送列表勾选后点“周期加入测试”，选“将本用例其余步骤移入组内”。也能从空组开始逐个插入步骤，或去波形页建立第一份参考再加入。空组无法交给生产。手动任务与用例占用同一通道、帧格式和 ID 时先停对应手动任务。程序只停止本组创建的任务，“停止全部周期”会同时中断正在用这组报文的测试。

此处的示例 ID、字节、时长和电流是虚拟工位的试验输入。电流由按键和虚拟样件产生，未模拟真实控制器对环境帧内容的联锁条件。周期次数取自实际虚拟 TX，网页调度不保证硬件时序。

### 双电机电流检测

在线工程调试中的“双电机示例”打开 EPB-21。它来自本轮从空白界面实际导出的工程，只调整了三个显示名称。包含通信与按键反馈、左电机电流、右电机电流共三项八步。工程保存了 DBC、参考样本和判据，不含任何历史检测结果。打开同一工程会保留已保存的修改。

1. 点“整程试跑”，运行后点“交给生产”。在同一浏览器的生产检测里点“接收工程”，接收 EPB-21 并保存扫码标记 `EPB-21`。
2. 输入 `EPB-21-0001`，回车匹配再按 START。完整流程会准备夹具和 IGN、确认 ECU 响应、模拟烧录、执行三项检测、复位并记录。
3. 点“下一件”，选择“左侧无电流”。输入 `EPB-21-0002`，回车再按 START。点击不合格原因看实测和参考。选“正常样件”，点“复检本件”再按 START。两次检测应各有一份整次记录。下一件默认回到正常样件。

### 在现有工程上继续修改

在“双电机示例”旁展开菜单，可打开三项版 EPB-21 或五项版 EPB-25。网页地址加 `?example=EPB-25` 直达五项版，首次打开才创建，之后打开已保存的同一工程。两个示例有独立的工程身份和扫码标记。EPB-25 是从原始样例生成的体验副本，未预置检测结果。已有 EPB-21 要沿原扫码标记更新时，直接编辑原工程。

1. 在检测顺序选中“左电机电流”。点“从用例新增”，每行输入一个名称，批量追加。复制后的比较步骤自动关联本用例的采集。选中采集步骤可将 K1 改成 K1 + K2，再点“应用并保存”。
2. 在“波形判据”对照用例、动作、信号和参考峰值。单独改每项的允许偏差，或筛选同一信号后统一填入。高亮行在确认保存后一起生效，可一次撤销。超过五个用例时可以搜索用例、步骤和信号。
3. 在 DBC 选择 EPB_Motor，把 Mot_L_current 的 Factor 从 0.01 改为 0.012。点“更新工程 DBC”。默认保留参考值。仅当确认需要按原始码值重新标定时勾选换算，核对峰值由 8.6 A 变为 10.32 A。修改单位或位布局时，原绑定需要重新建立。显式期望值和允许偏差不自动换算。
4. 整程试跑后再次交给生产。接收方查看更新，核对新增用例、系数、峰值及允许偏差。取消时原工程和待启动状态不变。更新后原扫码标记仍有效，重新扫码才能启动。历史记录保留当时的输入和判定结果。

复跑网页场景可执行 `npm run build:web` 后运行 `npx playwright test -c playwright.web.config.ts evolve`。工程副本隔离、保留参考值和换算后的对照见 `tests/modules/evolution.test.ts`。

### 自己建一份

1. 连接虚拟工位。在 DBC 页点“追加虚拟电机信号 · 0x321”，再点“载入 / 重新解析”。也可以自己编辑两路 Intel 无符号 16 位电流，起始位为 0 和 16，系数 0.01 A，偏移 0。标准帧 ID 的 DBC 十进制值为 801。
2. 在收发页选 CAN1 标准帧 702，发送 `10 21 00 00 00 00 00 00`，本虚拟设备回 `50 21 00 00 00 00 00 00`。可先试周期发送，停止周期后把帧加入第一个用例并填写期望响应。在 DBC 页选报文和信号，可直接把当前 RX 读数作为期望加入用例。运行时只从该用例开始后收到的匹配帧取值。
3. 在手动台架选 K1，试按、释放，再将按键动作和释放动作加入用例，分别勾选核对反馈。按键选择和反馈状态分开，释放后取消勾选全部按键，才会把释放动作加入用例。
4. 在波形页选择 `Mot_L_current` 和 K1，点“按键采集 600 ms”。也可先开始本组采集，切换到台架手动触发，等动作结束后释放，回波形页停止并“截取电流段”。核对峰值和 A/B 区间，填写每路允许差，保存参考。点“另建用例并加入”生成采集和比较两步。右侧改选 `Mot_R_current` 和 K2。
5. 在测试编排里可以改动作或本步骤的允许偏差。复用同一参考的其他步骤不随之改变。用“检测设置”选择演示固件，再整程试跑。虚拟设备曲线、故障样件及数值只为练习操作和验证判定链使用。

## 离线方式，从空工程到第一件

用 Node 24 安装锁定依赖，运行 `npm run build:portable`。在常规 Edge 或 Chrome 窗口中打开 `dist/portable/工程调试.html` 和 `dist/portable/生产检测.html`。两份文件各自包含应用和绘图组件，使用浏览器本地存储。重要工程请导出，移动文件或更换浏览器后本地数据可能不可见。

1. 在工程调试新建 EPB-A，首个用例填“唤醒响应”。插入默认 CAN 发送，期望响应填 `51 20 00 32 00 00 00 00`，应用并保存。
2. 新增“按键复位”，插入 KEY 按键动作，全部释放并勾选核对按键反馈。保存后，在检测设置中开启每次完整检测前烧录，使用演示固件。
3. 整程试跑，展开失败项，点“修改此步”，按当前虚拟响应把首字节改为 `50`，保存并重跑。通过后点“导出给生产”。该示例的值只适用于默认虚拟帧。
4. 生产检测导入刚导出的工程，点“设置扫码标记”并保存 EPB-A。输入 `EPB-A-0001` 后回车，确认顺序再按 START。复检需再次按 START。下一件清除上一件的选择，已完成的记录可独立查看和导出。

虚拟烧录只模拟任务，选择固件仅记录文件名和目标。此阶段不要求试跑合格才允许导出，便于把同一故障带到独立的生产入口复现。演示工程不代表真实产品合格标准。

## Iteration entry point

Read the [iteration guide](docs/UI-ITERATION.md) and [scenario ledger](docs/scenarios/SCENARIO_LEDGER.md). Run `npm run ui:cycle -- list` to see focused paths, then `npm run ui:cycle -- observe --group foundation` for one path in each application and the isolation lab.

## Try the current UI-Rebuild branch

Start Engineering with no project. Edit a frame and select **将当前帧加入测试**. Create the project and first case together. Return through **打开收发**, change the data and add another frame. Reopen the project to compare the two steps. A virtual connection is only needed for sending. To try Production, import a compatible exported test project, map a scan marker in **工位设置**, then match a code and start. Changing the code requires a new match.

See the [scenario ledger](docs/scenarios/SCENARIO_LEDGER.md) for current evidence and open paths. Windows evidence below applies to an earlier revision.

## Start the two Windows applications

Requirements are Node.js 24, npm 11, .NET 10, and the evergreen WebView2 Runtime.

From this repository root, use one of the independent launchers:

```powershell
.\Start-Engineering.cmd
.\Start-Production.cmd
```

Each launcher builds its own web bundle and opens its own WPF/WebView2 host. The hosts use separate WebView2 user-data directories under `%LOCALAPPDATA%\AutoTest\UI-Rebuild\engineering` and `%LOCALAPPDATA%\AutoTest\UI-Rebuild\production`.

Browser development and verification:

```powershell
npm ci
npm run start:engineering
npm run start:production
npm run start:module-lab
npm run verify
```

`module-lab` is a developer-only instance isolation and load-test environment. It is not included in either product entry point.

## Previous Windows verification on 2026-12-24

- Source root commit: `e8c7624698b346f49fb3c99736cb5c11da303746` is a genuine parentless root on local `UI-Rebuild`; implementation and verification updates are ordinary descendants.
- That round’s full `npm run verify` passed boundary and TypeScript checks, 31 unit tests across 7 files, 2 module tests, all three Vite production builds, and 39 Playwright tests.
- Additional Engineering E2E cases prove IF branches, SWITCH cases and LOOP bodies can be edited independently and survive save/reopen; unapplied inspector drafts survive browser reload and can be discarded back to saved values; changes made after a run starts affect only the next input snapshot; CAN frame copy/delete, eight-case ordering and save/reopen, CAN ID filtering, raw/aggregate observation, two periodic tasks, per-task stop and stop-all work through the public service. Stopping an active test archives an interrupted result, and retry creates a separate run record. Adding a case while its save is pending no longer loses a subsequently typed case name.
- Production E2E coverage exercises preparation timeout, preflash verification failure, successful preflash followed by ordered cases, operator stop, and unexpected link loss during a TEST wait. Link loss stops the active case, leaves subsequent cases pending, preserves the cause in the aggregate record, and never presents PASS. The successful preflash path exposed and fixed a terminal progress snapshot bug that left the UI at 90% after the task completed.
- Wave capture now has a validated v1 JSON archive export/import path for raw samples. A Playwright path runs three isolated groups, verifies CAN1 samples do not bleed into the CAN0 group, saves/compares an explicit A/B reference, exports the raw archive, reloads the UI, imports the archive into the new virtual session, and rejects malformed metadata. Another path keeps waveform capture alive while switching to an Engineering project and running CAN send/wait steps, and verifies samples link back to actual virtual RX frames. Runtime tests prove test-stop interruption plus independent retry history. UDS module-lab E2E covers timeout, partial response, and an explicitly expected negative response. Flash module-lab E2E covers completed, injected verification failure, and operator-requested stop with manual virtual time.
- The developer-only module lab now has an independently registered read-only CAN frame-delta capability. It compares two recorded raw frames, uses the scoped public CAN port, keeps two instances isolated, and leaves an existing periodic task running when the view is closed. It is not exposed as an Engineering tool or TEST action.
- A module-lab screenshot of the comparison result was visually reviewed at 1366x768. Moving the result above the raw-frame table keeps the selected byte delta visible before scrolling. The screenshot is `test-results/visual/module-lab-can-frame-delta-verified-1366x768.png` and is ignored local evidence.
- `hosts/windows/AutoTest.Engineering/AutoTest.Engineering.csproj` Release build completed with 0 warnings and 0 errors.
- `hosts/windows/AutoTest.Production/AutoTest.Production.csproj` Release build completed with 0 warnings and 0 errors.
- After the T7 changes, both Release hosts were rebuilt and started from their exact output directories. Engineering PID 9292 showed `AutoTest · 工程调试` and Production PID 31688 showed `AutoTest · 生产检测`; both had nonzero window handles and reported responsive. EXE and DLL SHA-256 values are in the runtime log below, and the packaged Vite assets match the current builds. They retain separate WebView2 profiles under `%LOCALAPPDATA%\AutoTest\UI-Rebuild\engineering|production`.
- Browser viewport checks and screenshots cover 1366x768, 1920x1080, and 2560x1440. The 1366x768 Engineering home, test editor, and Production screen were visually inspected. This does not cover Windows display scaling or all interactive visual states.
- That round’s full module-lab 100,000-frame public-port test completed in 24.07 s, retaining 100,000 of 100,001 total sequence numbers. Its reported JavaScript heap delta was 107.5 MiB; earlier measurements varied, so this is not a stable memory bound. These are local virtual load measurements, not CAN hardware throughput claims.
- Vite reports minified chunks above 500 kB in all three app builds. The warning is retained as a performance gap rather than hidden by changing the threshold.

Full verification log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\verify-t7-can-frame-delta-final.log`.
Engineering host log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\AutoTest.Engineering-release-t7-retry.log`.
Production host log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\AutoTest.Production-release-t7-retry.log`.
Windows runtime log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\windows-runtime-t7.log`.
Packaged WebView2 asset parity log: `C:\Users\ming\AppData\Local\AutoTest\UI-Rebuild-Verification\host-asset-parity-t7.log`.
Browser screenshots: `test-results/visual/` (ignored local evidence, not committed).

## Current boundary

The UI and deterministic virtual runtime are usable for the evidenced paths, but the complete S01-S20 operating contract is not yet closed. The detailed gaps are in [the scenario ledger](docs/scenarios/SCENARIO_LEDGER.md). In particular, representative external DBC boundaries, full multi-signal/time-axis waveform comparisons, diagnostic history reuse, editor stop/crash recovery, production ambiguity/missing-dependency recovery, long-session recovery, and Windows scaling/interactive visual review remain open. Do not infer formal production readiness or physical behavior from these virtual results.
