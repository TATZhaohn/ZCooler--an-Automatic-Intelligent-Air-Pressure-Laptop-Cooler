# ZCooler · 智能笔记本风压式散热器

能够自动运行的智能笔记本风压式散热器，基于 ESP32 设计，通过经典蓝牙 SPP 与电脑通信，自动调节风扇转速与 RGB 灯效。本仓库开源电脑端控制软件与单片机程序，PCB 设计见 [嘉立创开源平台](https://oshwhub.com/tatzhao/bi-ji-ben-san-re-qi-2-0)，机械建模见 [Bamboo Lab MakerWorld](https://makerworld.com/zh/models/1800144-zcooler-zhi-neng-bi-ji-ben-feng-ya-shi-san-re-qi-2)，效果展示见 [B 站视频](https://www.bilibili.com/video/BV1M9aZz5Eke/)。

## ZCooler 2.0 · Windows 控制中心（试用版）

![设备概览](docs/screenshots/overview.png)

![风扇控制](docs/screenshots/fan.png)

![灯光控制](docs/screenshots/light.png)

![托盘菜单](docs/screenshots/tray.png)

2.0 重写了 Windows 控制端（WPF / .NET 10），新增原生 RFCOMM / COM 双传输、最高温控、阶梯 PWM 曲线、灯光颜色预览、场景规则、托盘与快捷键、运行诊断及导出。**原版 ESP32 V1.1 不需要刷机，协议不变。**

适用 Windows 10 2004（19041）及更新版本，建议 Windows 11。Standalone 内含 .NET 10；Lite 需另装 .NET 10 Desktop Runtime x64。完整解压至固定目录再运行 ZCooler.exe，不要单独拷贝 EXE。程序未签名，不会自行安装服务或修改固件。

发布包见 [Releases](https://github.com/TATZhaohn/ZCooler--an-Automatic-Intelligent-Air-Pressure-Laptop-Cooler/releases/tag/ZCooler-V2.0)：
- `ZCooler-2.0-Hover-Lite.zip`：轻量版，需装 .NET 10 Desktop Runtime x64
- `ZCooler-2.0-Hover-Standalone.zip`：独立版，内含 .NET 10
- `ZCooler-2.0-Hover-Source.zip`：源码包

### 首次使用

1. 退出旧软件，避免占用 SPP。如有旧版登录任务，先在旧版停用。首次迁移读取 `%APPDATA%\ZCooler\config.json`，不会覆盖旧文件。新偏好为同目录的 settings-v2.json 和 .bak；登录任务需自行重新启用。
2. 先看概览和运行诊断。部分 CPU 传感器需要管理员权限；无数据时先检查权限和硬件监控支持。不要为读取传感器而关闭系统安全保护。请先在低负载下验证温度读数、风扇和灯光，确认正常再开始高负载使用。
3. 设备连接 → 搜索设备，核对地址后连接，按 Windows 提示配对。如未发现，先通过 Windows 配对再搜索。必须收到有效 921 才算连接。系统配对失败、SPP 服务不可用时可先断开，再到高级连接选项选择 COM 兼容模式和传出端口。两方式互斥。自动连接需勾选，主动断开停止本次重试。同步总开关启用时，断连可能关闭散热器。
4. 首包采用设备的总开关、风扇模式、倍率及灯光模式，并下发 PC 保存的曲线、颜色和同步偏好。首次连接若设备关闭请手动开启。离线编辑的模式不覆盖首包，连接后可重新应用场景。风扇和灯光编辑点击应用后下发，实体按键优先；设置包无 ACK，界面显示目标而非已确认的真实 RPM。
5. 软件设置 → 启动与后台运行 → CPU / GPU 采集间隔：1、1.5、2（默认）、2.5、3 秒；应用后无需重启。前后台共用，温控与温度发送跟随采样。自动模式每次取 CPU、所有可用 GPU 核心的最高有效温度。单路失效用另一路；降档需低于档位边界至少 2°C 并保持 5 秒，升温立即响应；双路均失效约 5 秒请求 99.9°C。**这只请求最后一档，不能绕过关闭、手动模式或低档曲线。** 建议末档设置足够高。PC 卡死或失联没有新固件保护。温度灯效和调速共用控制温度。
6. 场景默认手动。添加进程、电源或时段规则后启用自动切换；高优先级先匹配，无匹配恢复手动配置。手动及实体调整暂停规则，可在场景页恢复。导出只包含场景库及规则。历史最多 30 分钟，日志最近 500 条，主动导出前请检查设备信息。软件设置可调整主题、登录启动和三组快捷键。退出请使用托盘菜单。

### 更新与协议

轻量化版：已连接、窗口显示或鼠标悬停托盘图标时使用设置的采集间隔。未连接且窗口隐藏或最小化时每 15 秒采集；移入图标时若距上次采样已达到设置间隔则立即请求采集，否则沿用剩余间隔。移开约 3 秒后恢复节能，重新显示或验证连接后唤醒。离线后台仍会访问显卡，不保证独显休眠。隐藏或最小化会释放概览和诊断页，重开时图表筛选及日志暂停状态恢复默认，采样历史保留。详细传感器信息在打开诊断页后的下一轮采样生成。

本次合并更新：WPF 控制中心、后台单次采样、最高温控、温度钳位、迟滞和失效处理；原生 RFCOMM / COM 双传输、首包校验、分帧、串行发送及退避重连；阶梯曲线、颜色预览、场景、托盘、快捷键、诊断及导出。无需新指令。

经典蓝牙 SPP。ASCII，每帧附一组 CRLF，下述长度不计换行：
- PC → ESP：`TATZ` + 3 位十分之一摄氏度（000–999），共 7 位。
- PC → ESP：`0921` + 同步1 + 总开关1 + 风扇模式1 + 倍率3 + 8×3 位百分比 + 灯光模式1 + R/G/B 各3，共44位。模式0–4；倍率000–200；曲线55至90°C每5°C一点；RGB 000–255。
- ESP → PC：`921` + 总开关1 + 风扇模式1 + 倍率3 + 灯光模式1，共9位。非周期心跳。连接后约500ms及实体操作时回传。

### 开发与验证

Windows x64，.NET 10 SDK 或兼容更新 SDK、NuGet。Visual Studio 可直接打开 ZCooler2/ZCooler.csproj。Core 为温控和采集，Link 为传输，Profiles 为配置和规则，Desktop 为系统集成；Hub 作为共享状态和命令入口，页面仍含交互代码，不是纯 MVVM。

```powershell
dotnet run --project ZCoolerTests
dotnet publish ZCooler2 -c Release -r win-x64 --self-contained true -o Standalone
dotnet publish ZCooler2 -c Release -r win-x64 --self-contained false -o Lite
dotnet Lite/ZCooler.dll --check-ui
```

本机 Release 编译 0 错误 0 警告。1,245 条自动断言通过，包括五档采集间隔保存与回退、 0–120°C 每 0.1°C 编码、异常温度、迟滞、保护恢复、协议、分帧、迁移、备份及规则。轻量版通过离屏渲染七页检查（无真实采样、配对或发送）。独立版已发布，Windows 报告启动被取消，未验证运行。

待真机逐项验收：两种连接下首包及状态同步；蓝牙关闭恢复、拔电重连、主动断开、待机恢复；五种风扇与五种灯光模式、实体旋钮及按键、八点曲线；多显卡休眠与温度功耗准确性；托盘、重复启动、热键冲突及登录任务；长期资源占用和电池影响。尚未实测，不承诺特定资源占用或掉线恢复时间。第三方依赖见项目包引用及对应上游许可。
