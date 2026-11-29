# D19｜AutoTest R1 工程对象唯一性与废止旧格式恢复（2026-11-29）

**状态**：USER_CONFIRMED（用户明确要求）；SOURCE_EXISTS（R1 commit `69b3e2dd49d11c1366b714d18c2f4e458af7a3e0`）；BUILD_VERIFIED=NO_EVIDENCE；WPF_PRODUCT_ACCEPTED=NO；FIELD_VERIFIED=NOT_REQUIRED_FOR_SCHEMA / 整机 FIELD 仍未通过。

**权威**：用户在 2026-11-29 明确反对的是将研发过程中废弃的 TEST/工程结构继续当成用户可操作的“旧工程”、增加载入、弹窗解释、重建、恢复等业务能力。用户**允许研发格式破坏性变化**，不要求产品兼容历史试验数据；并授权 PM 直接在 R1 实施与项目治理同步清理。历史源码归档不是用户当前工程，不应混淆。

## 1. 当前产品合同

- 一个 ECU 工程由**一个业务入口**原子创建，自动包含唯一有序 TEST 和首个可编辑、但没有伪指令/伪检测结果的测试用例。完整用户操作不依赖开发者知道 TEST 项目表、Packages、SchemeVersion。
- 正式打开**先完整校验本版本工程结构**再修改全局 Current/最近工程/编辑工作区。旧/非法 Schema、未知不支持字段、TEST 用例资源缺失、引用断裂与资源内容 SHA 不一致均拒绝进入工作区。
- 不提供旧工程部分打开、重新解释、以新空 TEST 替换旧数据、人工重新加入用例的向导/弹窗。用户无需在工程首页做“工程格式维护”。
- 拒绝载入不等于删除数据。文件原样保留，给简短真实错误；非合格工程不会被标为可生产执行。运行时资源 SHA/DBC 指纹固定的正当检查仍保留。
- 所有正式编辑/自动保存沿用同一资源事务，资源修订与 SHA 在**提交成功时**更新，不得在“打开”阶段因文件实际字节改变自动篡改内存身份。技术文件版本仍可作为内部严格校验字段，不产生多套可见产品业务流程。
- 与工程格式无关的**现场状态异常、USB 断开、Flash 失败、生产中 STOP、草稿尚未完成、磁盘写失败**必须保有明确处理，不能把“删除旧格式兼容”误解为“取消真正需要的可靠性与物理安全”。

## 2. 直接拒绝而非迁移的研发纪律

先从产品对象、真实人机步骤和数据归属推导结构。重构改了 Schema 后，同时修改所有创建、编码、读回、编辑、运行冻结和生产载入的相同合同；原研发文件只作为历史档案，不开发新版本产品的对话式恢复。所有相关单元测试必须以当前有效结构重新建立测试资产，不得把空清单或旧 Format 的输入当成默认正常工程。

**反模式禁令：**
1. 为了保留某次研发试验创建兼容 JSON 字段/转换器/旧格式检测向导。
2. 由于局部系统不能读取旧测试顺序，给用户展示“重建项目并重新加入用例”。
3. 工程打开后自动修复 SHA/Revision 并伪装为有效资产。
4. 正常“新建 ECU 工程”需要先建立空壳，再由 Shell/测试编辑器二次创建 TEST 才能使用。
5. 在 UI 用额外的项目/测试方案启用与发布操作，补偿根模型不统一。

## 3. 本次源码实施与证据

R1 commit [`69b3e2dd`](https://github.com/ch3758134-prog/AutoTest/commit/69b3e2dd49d11c1366b714d18c2f4e458af7a3e0) 与后续 [`16076f3f`](https://github.com/ch3758134-prog/AutoTest/commit/16076f3f01a0eb5089ab964630b0b4646e0f0810)：
- 删除 `MainWindowViewModel.EngineeringRecovery.cs`，加入纯工程首页导航；删除工程首页恢复区和 TEST 重置服务方法。
- 新建工程统一经 `ProjectWorkspaceService.CreateAsync` 的同一个当前对象构造，Shell 不再二次创建初始 TEST。
- `OpenAsync` 在激活之前校验唯一 TEST、所有资源 SHA、当前 TEST 文档及有序引用；删除打开资源时隐式改 SHA/Revision 的分支。
- 收紧 `ProjectRepository` / `TestProjectCodec` / `TestDocumentCodec` 的当前 JSON 结构约束；增加旧结构与外部改动拒绝、当前切换不发生的测试源代码。
- 后续 `16076f3f` 删除 Shell 中在 TEST 缺失时再次创建 TEST 的实际分支，并将工作区 `CreateTestProjectAsync` 改为只返回当前唯一 TEST，找不到直接拒绝；不再创建第二个空白 TEST。相关回归断言已补。
- `f390c9bf` 删除重复的 `CreateReadyToEditAsync` 入口，并将创建、资源管理、DBC、TEST 编辑和有序执行测试中的历史“空工程资源库”假设同步调整为当前模型。测试源文件变更不等于测试运行通过。

**未验证**：没有同一 HEAD 下的 Windows .NET Debug/Release Build、WPF 动态布局、测试执行记录。代码提交不能代替正式用户操作或生产字段验收。

## 4. 继续推进的项目级工作包

- **PJ-02A**：Windows 当前 HEAD Build、项目创建/关闭/重启/切换/扫码跨工程读取测试，导出失败证据；本次源码仅候选。
- **PJ-02B**：继续清理历史入口与重复创建/配置路径，形成项目创建→用例编辑→资源绑定→调试→生产冻结唯一生命周期；删旧代码时保留真实 UDS/FLASH/CAN 后端。
- **PJ-02C**：从所有 UI 控件反查其业务动机、所操纵对象与真实执行闭环。无业务归属的开关、重建、迁移、发布、伪测试状态必须删，不做视觉层遮盖。
- **TS/PROJECT**：核对 TEST 的唯一有序调用、公共流程真实运行、条件节点、跨用例周期 CAN/KEY/变量及 RECORD 证据。
- **SCAN/FLASH/REPORT**：生产扫码只定位唯一当前工程和 DUT 身份；每次正式 FLASH、整组 TEST 与报告绑定同一检测事实。

## 5. 项目总协调约束

新决策主动改写 [00](00_DECISIONS_AND_SUPERSESSION.md) 与 [08](08_GOVERNANCE_AND_WORK_REGISTER.md) 的开发优先级，历史 2026-11-21 工程测试规格和 R1 源码快照只作为当时来源，不再回滚 D19。源码实施仅在 R1；正式管理记录仅在 Project_Management；main 不动，不新开产品实现分支，不主动触发 CI，不把 SOURCE_EXISTS 写成 BUILD_PASS 或 ECU_FIELD_PASS。
