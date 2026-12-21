# AutoTest · 自主研发试验

**`experiment/astra`**　从 [R1@042d179d](https://github.com/ch3758134-prog/AutoTest/commit/042d179da9a2bd5d1653b4e246427dcd7b9bd407) 分出。本次试验让后续研发依据已确定的产品需求自主作技术决策，主动发现并解决完整操作中的问题。成效取决于使用者能否更顺利地完成实际任务，研发能否在没有新截图的情况下发现遗漏并纠正。

| 阅读入口 | 用途 |
|---|---|
| [AGENTS.md](AGENTS.md) | 分支最高项目级研发规则。明确自主决策范围、选题顺序、重构、反例检查、自我纠正与停止条件 |
| [AutoTest 系统设计](docs/r1/product-design/AUTOTEST_SYSTEM.md) | 工程、工位、执行、专业工具、交互、异常、记录和交付之间的关系 |
| [场景与接续](docs/project-management/current/README.md) | 从这里恢复上次工作，执行首轮任务，查验证范围、证据索引和采纳条件 |

## 一份工程如何贯穿两套程序

```mermaid
flowchart TD
    A["工程端编辑与调试"] --> B["已保存的型号工程"]
    B --> C["生产扫码并唯一匹配"]
    C --> D["等待独立 START"]
    D --> E{"启动复核通过"}
    E -->|否| X["阻止执行并定位原因"]
    E -->|是| F["夹紧、IGN 与 ECU 就绪"]
    F -->|就绪| G["前置烧录与有序 TEST"]
    F -->|异常| H["受控收尾并保留异常首因"]
    G -->|结束或中止| H
    H --> I{"收尾、判定与证据满足结案要求"}
    I -->|是| J["正式 PASS 或 FAIL"]
    I -->|否| K["未完成及原因"]
    J --> L["历史回读与原始证据"]
    K --> L
    L -->|工程师定位与改进| A
```

## 交给 Luna

> 接管 ch3758134-prog/AutoTest 的 experiment/astra 分支。读取该分支 AGENTS.md、系统设计和当前接续点。现在进入研发实施，允许看代码和大改上位机。按真实缺口连续研究、实施、验证并更新接续点，直到达到候选条件或只剩无法替代的外部条件。只写试验分支。

首个框架提交只调整项目文档。后续实现与验证以试验分支的实际提交和证据为准。会话内连续推进，换会话按远端记录恢复。R1 保持独立，main 为受控交付基线。

## 工程范围

- `HOST/` 包含 .NET 10、WPF、Prism 上位机。工程开发使用 `AutoTest.Desktop.exe`，生产检测使用 `AutoTest.Production.exe`。
- `Main_Control/` 保存 MK20 主控板 Keil 固件，`Key_Sim/` 保存按键板固件。本试验不改固件。
- `HOST/tests/` 存放业务规则、工程文件与执行边界的回归测试。软件回归不能替代 ECU 实测。

## 本地验证参考

仅在形成明确的试验候选、确认受测版本和本机目录后使用以下构建入口。构建命令只覆盖两套应用，完整测试和工位验收见[场景页](docs/project-management/current/README.md)。

以下为原 R1 记录的仓库根目录构建方式，使用 .NET SDK 10.0.400。后续按受测提交复核。

```powershell
dotnet build HOST/src/AutoTest.Desktop/AutoTest.Desktop.csproj -c Release
dotnet build HOST/src/AutoTest.Production/AutoTest.Production.csproj -c Release
```

直接从各自的 `bin/Release/net10.0-windows/` 目录运行对应 EXE。不需要 Publish、CI 或额外的启动脚本。两个应用共享真实工位设备，不能同时占有主控。

## 工程数据

- `.autotest` 位于用户创建/打开的 ECU 工程根目录。TEST、DBC、FLASH、标准波形等是该工程资源，不保存在源码 `src/` 下。
- 本机工位的工程登记、设备和扫码绑定位于 `%LOCALAPPDATA%/AutoTest`。重新克隆源码不会清除这些个人数据，也不会修复已失效的外部工程路径。
- 不要将本地唯一的 ECU 工程、HEX、标准波形、检测记录和报告随源码目录一同删除。
