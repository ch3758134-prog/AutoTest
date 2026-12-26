# AutoTest 的一轮 UI 迭代

接手时依次读[双软件合同](project-management/UI-REBUILD-20261224.md)、[场景台账最后一轮](scenarios/SCENARIO_LEDGER.md)和本文，再按本轮操作路径看代码。产品意见由负责人给出。Codex 负责把反馈还原成操作、查找共因、设计、实现、验证和提交。反馈可以是一句话、一张图、一个新场景。无需负责人先写技术需求，不把系统设计转给后续执行者。

## 第一步，明确这次使用软件要办成什么

例如“在手动台架试出一套动作，想留在工程里反复用”。先复原起点和操作，区分“没有工程”“已有工程但没用例”“已有选中分支”“有未保存输入”“运行中”。写明用户先看到什么、改动什么、取消后留下什么、关闭重开后保留什么。识别同样路径的其它入口，再划定本批要改和不应改的模块。未经确认的新产品取舍单列。已有约定范围内的实现与自检由 Codex 连续完成。

| 变化 | 改动落点 | 同时查哪些边界 |
|---|---|---|
| 只改变某个操作顺序、入口、表单 | 对应应用的视图或已注册模块 | 同一动作的其它入口、取消、重进和失焦 |
| 新增可复用能力 | 在 features 定义模块和端口需求，先在 module-lab 装配，再按明确需要注册到产品 | 两个实例互不覆盖，视图关闭释放订阅，后台任务仍由会话持有 |
| 两个应用对同一动作或结果的含义变化 | contracts 的数据和行为、virtual 的确定性实现、应用如何消费结果 | 一次手动操作、测试快照、导出导入、整机检测、记录重开 |
| 增加设备或故障条件 | 虚拟服务与场景输入，界面只消费端口事件 | 正常、故障、停止、恢复、下一次运行，禁止在组件里伪造通过 |
| 只改变生产操作 | 生产装配、生产视图及必要的生产流程端口 | 工程入口不出现生产控制，进行中不可换产品，错误有可操作的退出路径 |

每轮按真实的新增场景扩展，不按页面数、测试数或 UI 得分排优先级。

## 第二步，找到可替换的实现位置

- 两个产品各自从 apps 下的 composition.ts 组装会话。工程软件向功能模块提供公开端口。生产软件只装入本机配置、检测、工程、记录与事件等所需接口。两个软件共享契约与服务实现，各有运行实例。工程进入生产走显式交换。
- 业务模块使用 packages/features/src/registry.ts。注册表归应用持有，禁止全局清空。注册时限定适用应用，创建时核对 scope 的应用类型，释放视图幂等。模块的订阅在挂载时建立，卸载时清理，不能在 React 渲染中起任务。关闭视图、停止任务、结束会话分别处理。
- 工程和实验环境复用 registerCoreModules 与 capabilityPorts。实验专用模块只在 module-lab 注册。双实例替换测试参考 tests/modules/CanFrameDeltaWorkbench.test.tsx。生产使用自己的操作界面，不能直接装入工程面板。注册表校验不代替服务端口内部的实例隔离验证。
- 先保留一条改动前能失败的最短路径，记录具体表现。将修复落到共因处。跑局部回归，再走相关产品入口。每个改动说明对相邻模块和另一个应用的影响。

## 第三步，按风险运行

在仓库根目录使用 Node 24 和 npm 11，首次执行 npm ci 并准备 Playwright Chromium。可用环境变量 PLAYWRIGHT_CHROMIUM_EXECUTABLE 指向已安装的 Chromium。保持 4301、4302、4303 端口空闲。

| 目的 | 命令 |
|---|---|
| 查看当前可执行路径 | `npm run ui:cycle -- list` |
| 应用装配和实验模块的隔离检查 | `npm run test:module` |
| 两个产品与双实例各走一条路径 | `npm run ui:cycle -- observe --group foundation --feedback "本轮反馈原话"` |
| 摩擦集中在保存和重开时 | `npm run ui:cycle -- observe --group project` |
| 检查会话与跨产品交换 | `npm run ui:cycle -- observe --group lifecycle` |
| 只跑一条，如 station、handoff、draft、exchange、isolation、load 或 visual | `npm run ui:cycle -- observe --group station` |
| 从空工程一路复现到不合格、修订、同件复检和下一件 | `npm run ui:cycle -- observe --group delivery` |
| 追加草稿恢复、已有工程交接、扫码改号停止验证 | `npm run ui:cycle -- observe --group release` |
| 全部浏览器流程 | `npm run ui:cycle -- observe --group all` |
| 完整仓库校验，另含类型、单元和模块 | `npm run verify` |

组名和精确入口在 scripts/ui-scenes.mjs。已映射路径只占台账的一部分。新增时在相应 spec 增加可复现测试，给它稳定且唯一的标题片段，登记 S 编号、需要启动的入口和匹配片段，纳入相关组。涉及两个产品的例子必须同时启动两端。不能仅凭关联一个 S 编号声称覆盖该编号全部分支。移除标题后应看到缺项。

## 第四步，比较和恢复

```powershell
npm run ui:cycle -- checkpoint --group foundation --feedback "中断前记录"
npm run ui:cycle -- resume --run <上次运行编号>
npm run ui:cycle -- compare --base <基线编号> --candidate <候选编号>
```

每次运行写入独立的 artifacts/ui/运行编号 目录。manifest.json 保存上次编号、反馈、源文件摘要、测试摘要、环境、阶段结果和逐项结果，构建和浏览器各有日志。浏览器保存截图，失败留 trace。中断后按当前工作树重新构建并从所选场景开头跑，保留原目录。不会恢复现场动作或覆盖上一轮。改了代码就重新跑，运行中变更输入按证据不完整处理。

比较时逐项看通过、失败、缺失或新增。检查组别、环境、测试摘要和用例集。条件不一致时只列变化，不下改善结论。无结果、漏项、跳过、构建失败、浏览器启动失败和中断均不能计为通过。对视觉布局还需看截图和实操，测试通过不代表负责人确认。工作区里有未提交改动时，用源文件摘要辨别具体版本。

## 第五步，交付和下一轮

同一轮把设计依据、受影响的场景、应用装配、自动验证、失败与恢复、未执行项和最短体验路径写回台账。同步 UI-Rebuild，确认远端 SHA 和文件树。提交可体验版本，明确区分浏览器虚拟、Windows 宿主、真实设备与用户体验结论。下次从负责人新反馈接续原场景，避免只对上次截图逐处修补。

本流程借鉴 [CanTo-o-l 的迭代规范](https://github.com/ch3758134-prog/CanTo-o-l/blob/fa61f936a45b8b172900f1d7268b23609f12d860/docs/UI-ITERATION.md)、[负责人参与方式](https://github.com/ch3758134-prog/CanTo-o-l/blob/fa61f936a45b8b172900f1d7268b23609f12d860/docs/UI-AUTONOMY.md)和该版本 ui/scripts/ui-cycle.mjs 的取证方式。AutoTest 的产品约定、场景目录与双应用边界独立维护。


## 同一条路径复查离线包

在工作树完成正常浏览器回归后，用 `npm run build:portable` 产出两个单文件。可在解压目录使用同一条 journey.spec.ts 验证。示例使用 PowerShell。

```powershell
$env:AUTOTEST_PORTABLE_DIR = (Resolve-Path .\dist\portable).Path
try {
  npx playwright test --project journey
} finally {
  Remove-Item Env:AUTOTEST_PORTABLE_DIR
}
```

该配置仍启动开发服务器供测试框架使用，两个页面实际访问的是指定目录的 file URL。常规 ui:cycle 使用本地预览服务，运行前清除该变量。离线包只收两份产品 HTML、使用说明、示例工程及版本信息。实验入口、现场数据、测试日志和真实驱动不随包交付。

## 无需用户本地环境的浏览器交接验证

日常从空白开始，工程和生产两个入口都由执行方打开。用 `npm run test:web` 构建和验证网页入口，检查同一浏览器中的显式交接、旧版复检、确认替换、独立重开和中止恢复。命令在 Chromium 中打开两个自包含产物并检查交接没有触发下载。发布前再在同源 HTTP 预览中实际点击两个独立入口，检验链接、同源存储和扫码。Windows 宿主及实物验收分开记录。

只构建时使用 `npm run build:web`。静态发布根目录取 `dist/web`。默认构建和离线包仍使用工程文件交接。服务端不保存、扫描或操作虚拟工位。
