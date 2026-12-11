# AutoTest R1 · 发布证据台账（2026-12-11 源码推进记录）
> 本轮源码复核候选：R1@f12539f4f886f64be8c1c81cee50bdd6f7691a5d。**这仅是 GitHub 源码观察点，不是已编译或已验收版本。** 以下 NOT_RUN 表示没有拿到该 SHA 的可复核证据，不表示一定失败。禁止用旧 SHA 的成功、GitHub 提交、静态 XAML 或旧截图填充当前结果。

| Gate | 实际验收范围 | 此次审查证据 | 状态 |
|---|---|---|---|
| G0 · 源码树 | 研发分支、提交、11 项目、模块依赖、历史管理差异 | 已读 GitHub R1/PM/main、关键 csproj、执行/资源/记录源码 | SOURCE_REVIEWED |
| G1 · 本地 Release | 精确 SHA、`dotnet restore`、Release build、`dotnet test`、全部测试 | 只发现 `HOST/验收R1.cmd`、`verify-release.ps1` 等脚本，未见本 SHA Windows 实际执行结果 | **NOT_RUN** |
| G2 · 工程端 UI | 两 EXE 启动、工程/DBC/TEST/UDS/WAVE/FLASH/手动台架、长文本和 DPI | 用户先前报告过遮挡、操作闭环和波形数据问题；没有本 SHA 的全部窗口验收 | **NOT_RUN** |
| G3 · 真实工位 | 扫码、压紧、IGN、CAN RX、实体按键、FLASH ACK、TEST 与收尾 | 历史局部现场反馈，不是本 SHA 全流程成功/失败证据 | **NOT_RUN** |
| G4 · 记录/报告 | SQLite、CAN 原始日志、波形证据、HTML/ZIP、重启查询与数据完整性 | 有最新源码路径修复，但没有本 SHA 的实文件归档与读回清单 | **NOT_RUN** |
| G5 · 生产准出 | 正常 PASS、功能 FAIL、STOP、超时、断连、归档失败，全部可定位 | 缺完整同 SHA 工位/操作证据 | **NO-GO** |

## 12-11 源码实施与验证边界

本轮 R1 连续修改的实际范围：生产扫码恢复和关闭竞态；工程切换 TEST 与 ECU CAN 目标码率回滚；TEST 断点/运行到/单步/跳过的工程调试链路与生产隔离；生产真实步骤时间线的事件与事实归并；夹具 GPIO 终态回读先于 PASS 报告；连续 TEST 授权收尾；烧录 CAN1 独占租约释放；WAVE 多通道 A/B 真实采样判据；UDS 保活窗口关闭；跨保存根的正式 Inspection JSON/HTML 冲突识别；DBC 搜索缓存；资源库路径边界及 CAN 监视表头。

**源代码门禁修复**：`HOST/tools/Check-ProductConsistency.ps1` 曾仍查找已迁走的 Desktop 服务文件，并使用原生 WPF DataGrid 的表头属性判断 Syncfusion SfDataGrid。已经对齐实际 Application 文件位置、波形证据的传参/路径约束与 Syncfusion HeaderStyle，并增加相关 XAML 契约测试。GitHub 静态枚举得到源码 C# 356、测试 C# 155、XAML 56，符合脚本数量阈值；这不等于已在 Windows 执行整个脚本。

**下一条真实门禁**：本地 Codex 只同步 R1 精确 SHA，保留现有 `F:\AutoTest\Host` 的 ECU 工程、记录和配置，执行 `F:\AutoTest\Host\HOST\验收R1.cmd`；收集整段产品一致性检查、Restore、Release build、全部测试、两个 EXE 以及实际启动日志。任何失败以首次真实错误为准返回 R1 研发端修改，绝不由本地 Codex 改动业务源码或发布 PASS。随后执行实体扫码/夹具/IGN/CAN/烧录/TEST/报告全链路验证。

## 现场验证不能省略的完整链路

**成功**：扫码完整显示→唯一工程匹配→夹具/IGN→实际 ECU CAN 报文确认→烧录 ACK 真实进度/校验→所有有效用例→真实 WAVE/UDS/CAN 事实→工位收尾→终态 PASS→文件回读。

**功能 FAIL**：保留失败的用例、步骤、实际/期望和时间；按用例逻辑继续或中止，最终不能被剩余动作覆盖成 PASS。

**设备中断**：STOP、USB 断连、扫码冲突、主控会话变化、CAN 无响应各自展示真实第一原因与处理结果，不能显示不明自动中断。

**记录异常**：存储不可写应在物理动作前拒绝；中途磁盘/归档失败不能假装完整报告已经保存；历史跨目录可打开。

**UI**：至少 100% / 125% / 150% 缩放，两套 EXE 的所有主要操作页面、长工程名/资源名、DBC 多报文选择、CAN 监视表头和数据、波形采集与标准管理、TEST 步骤面板都可操作。

## 本地执行与提交记录模板

- 同步的 R1 SHA：`[待现场填写]`
- 目录：`F:\AutoTest\Host\HOST`
- Windows、.NET SDK 版本：`[待现场填写]`
- `HOST/验收R1.cmd`（含完整 consistency/Restore/Release/test）的退出码及日志路径：`[NOT_RUN]`
- 工程端 EXE 路径/启动时间/截图及问题：`[NOT_RUN]`
- 生产端 EXE 路径/启动时间/截图及问题：`[NOT_RUN]`
- 工位/主控固件/按键板固件/ECU 型号和测试用 HEX/DBC/TEST：`[NOT_RUN]`
- PASS/FAIL/STOP/断连等案例的 RunId、证据文件、关键输出：`[NOT_RUN]`
- 操作者现场验收结论：`[NOT_RUN]`

**判定规则**：G1～G4 缺证据时，不得将 G5 标记通过。当前计划与任务见 [18](18_R1_CONVERGENCE_EXECUTION_REGISTER_20261209.md)；现场结果填入本页并关联 [#88](https://github.com/ch3758134-prog/AutoTest/issues/88)。
