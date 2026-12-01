# R1｜TEST 编辑器全部步骤“未支持”故障根因与整改（2026-11-30）

## 现象与复现范围

现场使用升级后的 R1 可正常打开 HydEPB 工程并显示测试用例的步骤、目标、KEY 组合与 CAN 数据，但选择“驻车按键”等步骤点击编辑后，出现：

> 步骤编辑器不支持当前操作类型：Write（驻车按键）。

该文字来自 R1 的 `TestEditorViewModel.EditParametersCommand`，而不是旧包迁移弹窗；同类故障覆盖 RAW CAN、DBC CAN、KEY，不能通过反复修改 TEST JSON / 资源哈希解决。

## 代码因果链（核心）

1. `TestEditorViewModel` 用的是注入的 `TestAuthoringUseCases`，并调用 `ResolveEditingAction(step, mappings)`。
2. `TestAuthoringUseCases` 旧代码同时公开无参和 `(StepDescriptorCatalog, PlanCompiler)` 两个构造函数。
3. 无参构造明确调用 `StepDescriptorCatalog.Builtins()`；双参数构造允许外部注入**空的** `new StepDescriptorCatalog()`。此前 `PrismRegistration.RegisterSingleton<TestAuthoringUseCases>()` 没有指定使用哪一个。
4. `Prism.DryIoc` 对反射构造的选择可能走双参数路径。此时 `_catalog.Actions` 不包含 `Write`；动作解析返回 null，进入“步骤编辑器不支持”报错。但 UI 步骤表格另行从 `StepDescriptorCatalog.Builtins()` 读取完整步骤类型，仍能正常显示“驻车按键”。
5. 原有单元测试使用 `new TestAuthoringUseCases()`，始终走无参构造，因此可以全部通过却不能证明 WPF 注入服务的初始化正确。这是**容器装配与业务能力目录不一致**的问题，不是用户工程格式。

运行时没有保存当时实际注入构造的原始追踪；上面第 4 点是与现象及代码分歧吻合的根因机制。后续以实际 DryIoc 回归与 Windows 启动复测确认。

## 已实施的修复

- 将 `TestAuthoringUseCases` 改为**唯一公开无参构造**，在构造函数内部始终加载内置 `StepDescriptorCatalog.Builtins()`，并将同一目录交给 `PlanCompiler`，杜绝容器注入空目录。
- 构造时对整个受支持 TEST 类型进行检查：如果某个步骤有执行定义，却没有对应的编辑动作，就立即报出真实的“TEST 操作目录未完整初始化”错误，不允许启动后表现为数十个不能编辑的步骤。特别检查 CAN / KEY / IGN 三种 `Write` 操作。
- 保留此前统一的 `StepEditingActionResolver`，用步骤持久化 `Type + target mapping.Kind` 恢复真实编辑语义，不能依赖中文标签或新增步骤阶段的临时 action key。
- `HOST/tests/AutoTest.Desktop.Tests/Testing/TestAuthoringContainerRegistrationTests.cs` 直接通过 DryIoc 容器反射构造服务，并检验 `Write` 下 CAN/KEY/IGN 的编辑支持；同时断言该服务只有一个公开无参构造。此前仅直接 `new` 的测试无法覆盖这一点。

## 验证边界与本地复测

当前仅完成 GitHub R1 源码更新与静态逻辑核查；**没有**在此执行 Windows WPF 编译、DryIoc 测试套件或实机验证，不得标记正式 PASS。

在安全退出 AutoTest、无设备输出运行的条件下，本机执行：

```powershell
git switch R1
git pull --ff-only origin R1
powershell -ExecutionPolicy Bypass -File .\HOST\tools\Start-R1-Release.ps1
```

检查真实构建标识（窗口标题旁 `构建 <MVID>` 是程序集标识而非 Git commit SHA），然后：

1. 继续打开现有 HydEPB 工程，不再重复改变 JSON。
2. 双击“驻车按键”：应打开 KEY_SIM 20 Key 按键编辑器，保留原组合、持续时间。
3. 双击 `0x18FF5027`：应打开 CAN 编辑器，保留扩展 ID、8B DATA、65ms 周期。
4. 检查单击选择、双击编辑、修改后保存、关闭重新打开，及新增 CAN/KEY/IGN 编辑操作。
5. 对任意一个测试用例执行仅编辑和预检，不经用户授权不运行真实 FLASH/TEST。

## 产品设计约束

一个 TEST 步骤不能因为“有类型、有 JSON、有行显示”就被认定为完整能力。必须保障**创建 → 编辑 → 保存 → 再打开 → 预检 → 执行 → 记录**使用同一权威业务操作目录。任何 DI 对服务、目录或编译器的初始化分歧都是系统缺陷，不应要求用户改工程包规避。
