# AutoTest ECU 工程入口恢复（离线）

当 `.autotest` 工程入口发生意外字节替换（例如变成 `INDX`）时，不要重建空工程，也不要覆盖原文件。工程中的 TEST、DBC、FLOW、FLASH、WAVE 可能仍在各自目录中。

## 一次运行

退出 AutoTest，从仓库根目录执行：

```bat
dotnet run --project HOST\tools\AutoTest.ProjectRecovery\AutoTest.ProjectRecovery.csproj -c Release -- "F:\你的工程目录\HydEPB_绿通.autotest"
```

也可让本地 Codex 按这一命令执行。工具只读原工程，自动尝试：

1. 使用同目录的有效工程清单或 `.autotest-history` 中的最后有效版本，并核对所有现存资源字节的 SHA256、TEST 顺序和真实用例。
2. 找不到有效清单时，从 `TEST/正式执行顺序.testproject.json`、`TEST/用例/*.test.json` 和实际工程资源重新建立一个工程索引。优先采用正式 TEST 已保存的用例 AssetId 以及实际资源的固定 SHA/Revision；出现多义对应则终止，绝不猜测替换。
3. 恢复成功时，创建原目录旁的 `AutoTest_工程恢复_时间戳\工程名\工程名.autotest`。所有资源复制并重新核对，**不会改写原工程**。

若原工程目录内缺少 TEST 或固定引用所需资源，工具不会生成一个虚假的“完整测试通过”工程。它会显示缺失原因，此时应找回其他文件或历史版本。

恢复后先在**工程开发端**打开新入口并人工核对 TEST、DBC、FLASH、WAVE，之后才进行现场烧录和完整生产试运行。恢复工程不会自动认为设备已经实测通过。

## 未来工程保存保护

R1 现在每次更改有效 `.autotest` 之前保留上一版本于 `.autotest-history`。这不能追溯恢复功能加入之前已经损坏的字节，但以后可以直接使用历史清单恢复。
