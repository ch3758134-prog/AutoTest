# Astra 集中验收操作单

## 固定版本与边界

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

## 工程端 · G2

1. 新建隔离工程，绑定副本中的 DBC、TEST 和标准资源。保存、关闭、重开，核对资源版本、调用顺序和缺失资源提示。
2. 在两个用例中编辑嵌套步骤，多选复制、撤销重做，核对身份和层级。创建两次公共流程调用，检查选择固定版本；尝试循环引用应被拒绝。带参数公共流程目前不能执行，输入输出映射尚未实现。
3. 操作步骤属性后切换选区、关闭页签和退出，确认草稿提示与保存结果。核对 CAN 表格列宽、属性浮窗、滚动和隐藏恢复。按 100%、125%、150% 缩放、窄窗和长名称检查遮挡、焦点、键盘与鼠标。
4. 检查运行和停止入口的预检解释，不发实体命令。记录实际动作、期望、结果和复现路径。

## 生产端 · G2

1. 使用隔离副本核对待扫码、START 禁用、用例清单、记录和历史入口。核对无资源、无有效判定、目录不可写等提示。离线模式不操作实体 START、IGN、夹具或 CAN。
2. 检查历史查询与导出只读；仅使用获准的记录副本。没有副本时记录跨重启历史检索未验。

## 真实工位 · G3/G4

由负责人另行安排授权工位、确认线束和安全条件后，按[场景表](README.md#端到端验证场景)逐项记录正常、功能失败、人工 STOP、断连、烧录失败、无数据、收尾异常和复检。关联同一检测身份、版本、原始 CAN、波形、数据库、报告与归档。不得为取证在生产工位强造危险故障。

## 回执

每项记录候选 SHA、程序路径、场景编号、输入条件、操作、实际结果、证据位置和未验原因。未完成关键场景时保持 G5 NO-GO；软件测试、视觉操作和物理证据分别记录。
