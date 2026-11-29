# AutoTest R1｜TEST 目录树、真实导航与 WAVE 多路标准准入整改（2026-11-29）

**源代码基线：** `R1@3d6dda0df8ce3fd18f8ffe656da55393713a4e46`。本记录承接 [12 生产源码整改](12_R1_PRODUCTION_SOURCE_RECOVERY_AND_NEXT_GATES_20261129.md)；上述提交与 12 的 `524c0f2` 为连续历史，不能据此把 12 的当时结论改成当时已具备。

**状态：** SOURCE_COMMITTED / STATIC_XAML_TAGS_CHECKED；没有在相同 SHA Windows WPF 编译、TEST 运行或 ECU/波形真机认证证据。**正式生产继续 NO-GO。**

## 一、本轮实际 R1 提交

| 提交 | 代码事实 | 验收边界 |
|---|---|---|
| [`34fdddf7`](https://github.com/ch3758134-prog/AutoTest/commit/34fdddf7fba3f16f689bdf4d82301457ea2bffa1) | 当前 TEST Schema 5：唯一 `Folders`（父子、位置、名称）与 `Packages`（独立调用、FolderId、Position、永久 Enabled），共同形成可验证的有序目录树；循环/悬空节点拒绝；生产 `AutomaticRunEntries` 从递归顺序过滤启用，用例编辑器真实编辑目录/移动用例/上下移动/重命名、自动保存；新增树形结构回归测试源码 | 不是旧格式兼容；旧 Schema 直接拒绝。WPF 控件仍需实测创建→保存→退出→重开、嵌套/重排、正式冻结 |
| [`e5a03c36`](https://github.com/ch3758134-prog/AutoTest/commit/e5a03c3628034477a24fccbeca945b8dc3c1548e) | Shell 工程 `ResourceNodes` 按同一实际目录与调用展开；工程计数、未关联用例、用例导航递归访问真实树 | 这仅是工程树适配器；用户看见的 ProjectExplorer 另见后续修复 |
| [`4a59e288`](https://github.com/ch3758134-prog/AutoTest/commit/4a59e2885007b2bbc49e2b70e953ad5e80ea78b9) | 外部 KEY 0x44 订阅期间缓存快照尚未建立的中断，连续两次 0x45 稳定快照后序号有序回放；不允许被新事件越过缓存 STOP | 需要实体 KEY 实测、主控按下极性与弹起验证、断线/中断延迟量测；不是硬件安全互锁 |
| [`b288e2c9`](https://github.com/ch3758134-prog/AutoTest/commit/b288e2c92a155f4dec0fbddfbb50f1489a569f7e) | `WaveReferenceCatalog.SaveStandard` 多路标准准入：共同 DBC 修订、同一时钟来源/质量、实际观测时间交叠，且每路交叠时间内至少 2 次有效数据；补不相容时钟/时间窗口测试源码 | **多路分组质量门槛 ≠ 跨信号联合 PASS/FAIL 判定**。HostArrival 不是物理同步时间 |
| [`b818dff6`](https://github.com/ch3758134-prog/AutoTest/commit/b818dff693afb213b6d3c9fba2efbd5818726f39) | 真正用户可见的 `ProjectExplorerView` 从扁平 ListBox 变为目录 TreeView；原搜索 Filter 改为节点高亮，不删目录，不重排；单击用例打开、F2 命令仍接入 | 编译/DPI/选中焦点/大用例树滚动需 Windows 验证 |
| [`3d6dda0d`](https://github.com/ch3758134-prog/AutoTest/commit/3d6dda0df8ce3fd18f8ffe656da55393713a4e46) | TEST 编辑器内部预检不再将“零个永久启用用例”描述为正式可运行工程 | 需要同 HEAD 测试执行证据 |

## 二、唯一 TEST 业务真值

- 工程一个 TEST 项目；唯一 Schema 5，不兼容此前试验格式。
- `Folders` 仅保存目录和次序，不包含可执行步骤；目录可以嵌套，但不会导致额外执行器。
- `Packages` 是 TEST 定义资产的调用实例：稳定 ItemId、源资产 ID、所属分类、相对次序、正式 Enabled。单个源用例可以多次调用，不复制步骤定义。
- 编辑器 `RunSelected` 仅控制临时真实调试集合，不会改变正式 Enabled；生产始终按文件树递归顺序运行全部 Enabled 实例。
- `TestProjectCodec.Validate` 阻止递归目录环、未接入根目录的节点、空 ID、重复 ID、无效位置、用例脱离目录引用等，从数据层避免 UI 树与执行树分叉。
- 项目左导航、编辑器树、工程显示与生产资源预检全部使用该数据对象，不额外设置方案/启用表/运行顺序。

## 三、已发现但没有伪称完成的工作

1. **TEST 完整产品 UX**：目录创建/嵌套/改名/上下/移动、用例移动已入编辑器源码；批量选择与移动、目录批量配置、列表大规模操作、删除/撤销、拖放、多开文档冲突与 DPI 实测未验收。正式启用/本次调试两个勾选应当经用户操作确认不混淆。
2. **公共流程真实执行**：可编辑可存储不等于 `CallPublicFlow` 已由唯一 TEST 解释器执行。当前仍有执行语义/变量作用域/失败策略的 P0/P1，不能因目录树完成而标绿。
3. **波形真实联合判定**：本次只关闭“非同一时间段多路数据可以冒充同一标准”的漏洞。跨通道事件起点、最大延迟、配套响应、组合 verdict、时钟不确定度、硬件采样标定与现场正常/故障正反例未完成。
4. **生产真机链**：合法扫码→夹具→实体 START/STOP→FLASH→所有 Enabled TEST→CAN/WAVE/RECORD→释放与下一台，仍必须用本 SHA 对应 EXE、真实主控固件、扫码枪和 ECU 证明。没有现场日志不得宣告交付。

## 四、最短后续 P0

- 将公共流程调用与真实 TEST 运行接通；严守变量传入/输出、递归/跳转边界、StepOccurrence 证据和跨用例周期任务。
- 生产失败处理继续/停止策略与可编辑 TEST DSL 一致；FLASH/设备异常必须终止，正常功能 FAIL 可受控继续并保留最终 FAIL。
- WAVE 产品级真实时序精度、采样缺口、同标准多通道响应关系、波形正反例与真实 RECORD 同源性验收。
- Windows 当前 R1 SHA 目标环境 Debug/Release 构建、树组件交互和同 SHA 的 MCU/ECU 现场验证；无构建即 SOURCE_CANDIDATE，而非 BUILD_PASS。

**严格禁止**：为研发旧格式增加新产品恢复/迁移入口；把模拟波形的测试源码当成真机判定通过；把多路参考存储当成多路联合时序规则。
