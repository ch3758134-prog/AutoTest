# AutoTest · 工程开发与生产检测

`experiment/astra` 从 [R1@042d179d](https://github.com/ch3758134-prog/AutoTest/commit/042d179da9a2bd5d1653b4e246427dcd7b9bd407) 分出。工程师在 Desktop 配置型号工程、调试并复盘，操作员在 Production 扫码、启动、查看结果。两端共用执行与记录规则。

| 我需要 | 从这里开始 |
|---|---|
| 接续日常研发 | [AGENTS.md](AGENTS.md) → [当前任务与证据](docs/project-management/current/README.md#当前接续点) → 按编号读对应段落 |
| 明确产品范围与两端操作 | [产品定义](docs/r1/product-design/AUTOTEST_SYSTEM.md) |
| 决定哪个模块负责、数据怎样关联 | [系统模型与架构](docs/r1/product-design/ARCHITECTURE.md) |
| 核对用例、生产、设备的具体预期 | [工程与交互](docs/r1/product-design/ENGINEERING_TEST.md) · [工位与记录](docs/r1/product-design/STATION_RECORDS.md) · [专业工具](docs/r1/product-design/DEVICE_TOOLS.md) |
| 了解旧结论为何调整、谁做决定、怎样衔接 R1 | [项目管理](docs/project-management/README.md) |
| 编译、回归、提交验收 | [Windows 上位机](HOST/README.md) · [集中验收](docs/project-management/current/README.md#收敛验收和回退) |

## 一份工程如何贯穿两套程序

```mermaid
flowchart TD
    A["工程端编辑与调试"] --> B["已保存的型号工程"]
    B --> C{"扫码并唯一匹配，准备有效"}
    C -->|否| X["阻止执行并定位原因"]
    C -->|是| D["等待独立 START"]
    D --> E{"启动复核通过"}
    E -->|否| X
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

## 给命令行研发端的接续指令

> 继续 experiment/astra，只做命令行研发。先保全原工作树的所有修改，取回并核对远端 AGENTS.md 和当前接续点，无损同步。按首个未完成任务连续实施、回归、提交、推送并回读，直到同一版本可集中验收。不要接管桌面或连接真实工位。

## 工程范围

- `HOST/` 包含 .NET 10、WPF、Prism 上位机。工程开发使用 `AutoTest.Desktop.exe`，生产检测使用 `AutoTest.Production.exe`。
- `Main_Control/` 保存 MK20 主控板 Keil 固件，`Key_Sim/` 保存按键板固件。本试验不改固件。
- `HOST/tests/` 存放业务规则、工程文件与执行边界的回归测试。软件回归不能替代 ECU 实测。

## 工程数据

- `.autotest` 位于用户创建/打开的 ECU 工程根目录。TEST、DBC、FLASH、标准波形等是该工程资源，不保存在源码 `src/` 下。
- 本机工位的工程登记、设备和扫码绑定位于 `%LOCALAPPDATA%/AutoTest`。重新克隆源码不会清除这些个人数据，也不会修复已失效的外部工程路径。
- 不要将本地唯一的 ECU 工程、HEX、标准波形、检测记录和报告随源码目录一同删除。
