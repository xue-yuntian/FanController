# Fan Controller

<img src="assets/fan.png" width="96" align="right" alt="风扇图标">

一个**非官方**的温度曲线风扇控制器，主要为 **ASUS TUF Gaming F16 FX608LM** 开发。

它通过 ASUS 嵌入式控制器（EC）的风扇接口接管两个风扇，按 CPU/GPU 温度曲线控制 PWM 占空比，并提供一个托盘曲线编辑器；修改配置后无需停止控制器即可热加载。

[English](README.md) | [简体中文](README.zh-CN.md)

> [!WARNING]
> 这是非官方软件，与 ASUSTeK Computer Inc. 没有关联，也未获得其认可或支持。
> 它直接写入 EC 风扇接口；如果把曲线或 `min_percent` 设为 0%，风扇会停转。
> 使用风险由你自行承担。请先阅读[安全保护](#安全保护)和[已知限制](#已知限制)。

**平台：** Windows 10/11 x64 · **运行时：** .NET Framework 4.x · **许可证：** MIT · **版本：** 1.0.0

## 为什么有这个项目

在 FX608LM 上，即使 GPU 风扇在转，GPU 风扇测速也始终返回 0 RPM。根据网上已有反馈来看，这是该型号的通病。各种常规方式均未解决，ASUS 自带的风扇诊断返回 `HW_FAN_07`。因此常见的风扇工具无法读取或闭环控制 GPU 风扇。

本程序改为直接写 EC 的 PWM 占空比。ASUS 的风扇测试接口会切换整个 EC 的手动模式，所以只接管 GPU 风扇会同时让 CPU 风扇失去自动控制。因此程序必须同时接管 **CPU 和 GPU 两个风扇**。

## 兼容性：能不能用在别的品牌

**不能用于非 ASUS 品牌。** 硬件访问层调用了 ASUS 的 `AsusWinIO64.dll` 导出函数，依赖 ASUS 风扇测试接口、风扇索引（本机为 0 = CPU、1 = GPU）以及 ASUS 的 CPU 温度读取接口。Dell、Lenovo、HP、Acer、MSI 等其他品牌使用不同的 EC 接口，需要另写硬件后端。

其他 **ASUS** 型号如果也提供相同的 `AsusWinIO64.dll` 风扇接口和双风扇 EC 布局，*可能*可以运行，但本项目只在 FX608LM 上验证过；其他 ASUS 型号请视为实验性支持。

曲线逻辑、托盘编辑器、watchdog 和配置解析是通用的；只有 `src/Program.cs` 里的硬件访问层是 ASUS 专用的。

## 环境要求

- Windows 10/11 x64。
- 已安装 .NET Framework 4.x。
- 已安装 ASUS System Control Interface / ASUS 驱动，驱动仓库中存在 `AsusWinIO64.dll`。
- 已安装 NVIDIA 显卡驱动，并提供 `nvml.dll` 用于读取 GPU 温度。
- 安装需要管理员权限。控制器本身必须以 **SYSTEM** 权限运行；普通管理员权限调用 ASUS 风扇接口会失败（`FanCounts` 返回 -1）。
- 编译需要 PowerShell 和 .NET Framework 自带的 `csc.exe`，不需要 Visual Studio 或 NuGet。

本项目**不重新分发** `AsusWinIO64.dll` 或任何 ASUS 二进制文件，只使用系统里已经安装的那一份。

## 功能

- CPU 和 GPU 两条温度曲线，点之间线性插值。
- 支持低温停转区（占空比 0%）。
- 可配置每秒最大上升/下降速率，避免风扇跳变。
- 托盘编辑器：拖动曲线节点、数值输入、增删节点、应用后热加载。
- 托盘控制器开关：左键点击托盘图标即可暂停/恢复曲线控制，无需 UAC；开启时图标为彩色，暂停时为黑白，切换期间为红色。
- 以 SYSTEM 权限运行的无界面控制器，带 watchdog 和故障保护。
- 控制器开机自启动；托盘编辑器登录后自启动。
- 支持可配置的满速温度 100% 曲线端点，以及温度传感器失效、CPU 风扇堵转保护。
- 不依赖安装框架、第三方 .NET 库或遥测服务。

## 编译

要求：Windows、PowerShell、.NET Framework 4.x。

```powershell
git clone https://github.com/xue-yuntian/FanController.git
cd FanController
.\build.ps1
```

编译脚本使用系统自带的 .NET Framework `csc.exe`，把可运行文件输出到 `dist/`。

```powershell
.\build.ps1 -Clean
```

`-Clean` 会先删除旧的 `dist/`。`.github/workflows/build.yml` 会在推送时执行同样的编译，并把 `dist/` 作为 artifact 上传。

`dist/` 是生成目录，不提交到 Git。

## 安装

使用 [GitHub Releases](https://github.com/xue-yuntian/FanController/releases) 里的预编译包，或者自己编译后使用 `dist/`。

```powershell
.\build.ps1
cd dist
.\Install-GpuFanControl.cmd
```

1. 把文件解压/复制到一个永久位置，例如 `C:\Tools\GpuFanController`。
   **安装后不要移动这个目录**，因为计划任务保存的是绝对路径。
2. 在该目录运行 `Install-GpuFanControl.cmd`（或直接运行 `install-controller-task.ps1`）。
   安装程序会自动请求管理员权限，然后：
   - 注册 SYSTEM 计划任务 `GpuFanController` 和手动恢复任务 `GpuFanControllerRestore`；
   - 如果还没有 `fan-curves.ini`，把 `fan-curves.example.ini` 复制成 `fan-curves.ini`；
   - 启动控制器；
   - 在当前用户的“启动”文件夹创建 `Fan Controller` 快捷方式，用于托盘编辑器登录后自启动。
3. 运行一次 `FanTray.exe`，或者注销后重新登录；之后托盘程序会随登录自动启动。
4. 点击任务栏右下角通知区域**展开栏**（^）里的小风扇图标，打开曲线编辑器。

控制器在开机后约 1 分钟启动。托盘编辑器以普通用户权限运行，和 SYSTEM 控制器是独立进程。

日志位于 `data/`：`install-log.txt`、`controller.log`、`watchdog.log`、`status.txt`、`session_*.csv`。

## 使用托盘编辑器

- 左键点击小风扇图标直接切换控制器开关（开启时彩色，暂停时黑白），**不会打开窗口**。要打开“风扇曲线设置”，请右键点击图标并选择 **“调整风扇曲线”**，或使用桌面快捷方式。右键菜单还可以查看状态，并有 **“控制器开关”**；右键菜单没有“退出托盘”。
- 窗口顶部开关、左键点击和右键“控制器开关”都只需点一下即可暂停/恢复曲线控制。控制器进程保持运行，不需要 UAC。关闭后两个风扇交回 EC 自动控制并解除 watchdog 武装；再次开启会重新进入手动模式。开启时托盘和窗口图标为**彩色**，暂停时为**黑白**，切换期间（通常 1–3 秒）会显示**红色**。
- 在“CPU 风扇 / GPU 风扇”页签里，直接在曲线上点击即可在该温度处插入节点（新节点先落在当前曲线上，随后可拖动调整）；也可以拖动已有圆点，或选中后用底部数字框精确输入温度/占空比。`删除选中点` 删除选中节点（每条曲线 2–32 个点）。
- 底部安全设置可调整最低占空比、上升/下降速率，以及 CPU/GPU 的满速温度。
- 点 **“应用（立即生效）”**。控制器会在约 1 秒内热加载，**不需要停止控制器**。
- 应用前会校验配置；校验失败不会写入，继续使用旧曲线。
- 关闭窗口只是隐藏；托盘程序没有“退出托盘”菜单项，会在注销或进程被结束时退出。要暂停/恢复风扇控制请用控制器开关。
- `FanTray.exe --open` 可以在启动托盘程序时直接打开编辑窗口。
- 当前托盘界面是中文；欢迎提交本地化改进。

### 图表范围

横轴左端固定为 **30°C**，右端是当前风扇的**满速温度**（即底部 CPU/GPU 满速温度输入框的值）。

- 修改满速温度会立即调整图表范围并移动右端自动端点；点“应用”后才写回配置。
- 右端在满速温度处自动生成一个固定 **100% 端点**。曲线从它左侧最后一个普通节点线性插值到该端点，不会出现垂直跳变；达到或超过满速温度后目标保持 100%。
- 低于 30°C 或达到/高于满速温度的曲线节点仍保留在 `fan-curves.ini` 中，只是图上不显示、不能拖动；调整满速温度后节点会重新出现。
- 橙色端点是自动点，不能拖动或删除；普通节点的温度输入范围是 30°C 到满速温度前 1°C。

### “满速温度”的含义

`cpu_force_100` 和 `gpu_force_100` 是**温度阈值（°C）**，不是“100 摄氏度”。

它们同时也是曲线右端的自动端点：`gpu_force_100=84` 表示 GPU 曲线在 84°C 处固定为 100%，曲线从左侧节点插值到该点；达到或超过 84°C 后目标保持 100%。界面把它们显示为“满速温度”。

## 配置

完整示例见 [config/fan-curves.example.ini](config/fan-curves.example.ini)。安装脚本在缺少配置时会把它复制成 `fan-curves.ini`。

```ini
[Cpu]
35=0
45=5
50=10
55=25
60=30
65=35
70=45
75=60
80=80
85=100

[Gpu]
35=0
45=10
50=20
55=30
60=40
65=50
70=65
75=80
80=100

[Safety]
min_percent=0
up_step_percent=10
down_step_percent=2
cpu_force_100=92
gpu_force_100=84
```

- `[Cpu]`、`[Gpu]` 两段必须存在，每段 2–32 个 `温度=占空比` 点。
- 温度必须严格递增；占空比必须随温度不降低；示例中均为整数百分比。
- `min_percent`（0–100）：最低占空比。设为 `0` 时允许对应风扇停转。
- `up_step_percent`（1–100）：每秒最多升高多少个百分点，默认 `10`。
- `down_step_percent`（1–100）：每秒最多降低多少个百分点，默认 `2`。
- `cpu_force_100`、`gpu_force_100`（60–110）：对应曲线自动 100% 右端点的温度。曲线会插值到该端点，达到或超过后目标保持 100%。**它们是温度阈值，不是 100°C 设置。**
- 控制器发现 `fan-curves.ini` 时间戳变化时会热加载；无效配置会被拒绝，并继续使用当前曲线。
- 托盘编辑器写入前会使用同一套配置解析器校验。

## 工作原理

- 控制器以 SYSTEM 计划任务运行，因为 ASUS 风扇接口导出函数需要 SYSTEM 权限。
- 使用 ASUS `AsusWinIO64.dll` 的导出函数：
  `InitializeWinIo`、`ShutdownWinIo`、`HealthyTable_FanCounts`、`HealthyTable_SetFanIndex`、`HealthyTable_FanRPM`、`HealthyTable_SetFanTestMode`、`HealthyTable_SetFanPwmDuty`、`Thermal_Read_Cpu_Temperature`。
- 控制器通过 GPU 风扇索引进入一次手动模式。调用 CPU 测试模式会阻塞约 30 秒，因此不能在每轮控制中调用；进入手动模式后直接写两个风扇的 PWM 占空比。
- CPU 温度来自 ASUS DLL；GPU 温度来自 NVIDIA NVML（`nvml.dll`）。
- 本型号 GPU 风扇测速坏了（读 0），所以 GPU 风扇是开环 PWM 控制；CPU 风扇测速正常，用于堵转检测。
- 控制器会启动 watchdog 子进程。如果控制器异常退出，watchdog 会把两个风扇强制到 100%；正常退出则把两个风扇交回 EC 自动控制。
- 托盘程序是普通用户会话里的 WinForms 程序，负责写 `fan-curves.ini`；控制器轮询文件并热加载。

### 控制循环与安全行为

控制器大约每秒执行一轮控制。目标占空比来自曲线和安全规则；正常温度变化会受上升/下降速率限制，包括爬升到自动 100% 右端点的过程。温度传感器失效和 CPU 风扇堵转保护会立即生效。

- CPU 风扇堵转：命令占空比至少 20%、CPU 温度高于 45°C、连续 3 次采样（约 15 秒）CPU 风扇转速低于 300 RPM 时，两个风扇强制到 100%。之后如果 CPU 测速连续 3 次恢复（>=300 RPM），会自动清除 emergency 状态并回到曲线。刚启动、睡眠唤醒或重新进入手动模式后约 20 秒内不执行堵转判定。
- 温度传感器连续 3 次读取失败时，两个风扇强制到 100%。
- 满速温度端点：曲线右端在 `cpu_force_100` 或 `gpu_force_100` 处自动为 100%，目标沿曲线按正常上升速率到达，不会在阈值处额外跳变。
- 控制器异常退出时 watchdog 强制 100%；正常退出恢复 EC 自动控制。
- 刚进入手动模式时 CPU 风扇转速可能会短暂读 0 几秒钟，随后恢复；如果持续偏低，会触发堵转保护和 watchdog。

## 已知限制

- 只在 ASUS TUF FX608LM 上测试过。其他 ASUS 型号未验证，**其他品牌不支持**。
- 程序假设有两个风扇，并且 0 = CPU、1 = GPU。
- 控制器运行时不要运行 MyASUS 风扇诊断，也不要在奥创里切换手动风扇曲线，否则可能和 EC 手动模式冲突。奥创的性能模式可以继续使用，但它会改变 CPU/GPU 功耗和温度。
- 睡眠/唤醒可能会重置 EC 手动模式。控制器会检测到循环长时间停顿，并在唤醒后自动重新进入手动模式，同时保留约 20 秒的堵转判定宽限。如果曲线仍不生效，请把控制器开关关一次再开，或停止再启动控制器，或使用 Restore/Start。
- 如果控制器和 watchdog 同时被强制结束，风扇可能停留在最后一次占空比或保持手动模式；此时运行 `Restore-GpuFanAuto.cmd` 或重启电脑。
- 当前托盘界面只有中文。
- 安装后不要移动目录；移动后请重新运行安装程序。
- 这不是固件热保护的替代品。尤其是使用 0% 停转区时，请自行承担风险。

## 停止、恢复与卸载

在安装目录中：

- 托盘 **“控制器开关”**、左键点击托盘图标，或编辑器顶部开关：暂停/恢复曲线控制，不停止控制器进程。关闭时两个风扇交回 EC 自动控制；开启时继续按曲线运行。
- `Stop-GpuFanControl.cmd`：正常停止控制器，两个风扇交回 EC 自动控制并退出控制器进程。
- `Restore-GpuFanAuto.cmd`：运行恢复任务（`GpuFanController.exe --restore`），把两个风扇交回自动控制。
- `Disable-GpuFanAutoStart.cmd`：禁用开机自启任务；不会停止当前正在运行的控制器进程。
- `Uninstall-GpuFanControl.cmd`：停止控制器、恢复自动控制、删除两个计划任务和“启动”快捷方式，并停止托盘进程。它不会删除文件夹或你的配置/日志；确认托盘消失后可手动删除目录。

安装和卸载脚本都会通过 UAC 提权。

## 高级命令行

在包含 `GpuFanController.exe` 的目录中运行。控制器需要管理员或 SYSTEM 权限；但 ASUS 风扇接口实际上可能仍要求 SYSTEM，所以日常使用应以 SYSTEM 计划任务为准。

```text
GpuFanController.exe                    按 CPU+GPU 温度曲线运行
GpuFanController.exe --fixed <15-100>   两个风扇固定占空比（测试用）
GpuFanController.exe --probe            打印风扇数量和当前 RPM
GpuFanController.exe --restore          两个风扇恢复自动控制
GpuFanController.exe --help             显示用法
```

另外还有 `--io-test`、`--watchdog` 等诊断/内部模式，详见 `src/Program.cs`。

## 项目结构

```text
FanController/
├─ build.ps1                     编译两个 exe 到 dist/
├─ config/
│  └─ fan-curves.example.ini     配置示例
├─ scripts/
│  ├─ Install-GpuFanControl.cmd
│  ├─ install-controller-task.ps1
│  ├─ Start-GpuFanControl.cmd
│  ├─ Stop-GpuFanControl.cmd
│  ├─ Restore-GpuFanAuto.cmd
│  ├─ Disable-GpuFanAutoStart.cmd
│  ├─ Uninstall-GpuFanControl.cmd
│  └─ Uninstall-GpuFanControl.ps1
├─ src/
│  ├─ Program.cs                 无界面控制器、watchdog、安全逻辑
│  ├─ FanConfig.cs               配置解析、校验、曲线
│  ├─ FanTray.cs                 托盘图标与曲线编辑器
│  ├─ AssemblyInfo.cs
│  └─ app.manifest               控制器 requireAdministrator 清单
├─ assets/
│  ├─ fan.ico                    exe 和托盘图标
│  ├─ fan.png                    README 图片
│  └─ make_fan_icon.py           可选：用 Pillow 重新生成图标
├─ .github/workflows/build.yml   CI 编译
├─ QUICKSTART.txt
├─ LICENSE
└─ README.md / README.zh-CN.md
```

编译生成的 `dist/` 目录包含两个 exe 和扁平化后的运行时脚本/配置示例；它不提交到 Git。

## 故障排查

- **控制器没有运行：** 查看 `data/install-log.txt` 和任务计划里的 `GpuFanController`；控制器日志是 `data/controller.log`。
- **找不到 `AsusWinIO64.dll`：** 安装/更新适合你机型的 ASUS System Control Interface 或 ASUS 驱动。
- **NVML / GPU 温度错误：** 更新 NVIDIA 驱动，确认系统里有 `nvml.dll`。
- **托盘图标不见了：** 点右下角 `^` 展开栏；也可以重新运行 `FanTray.exe`。托盘程序也会通过“启动”快捷方式随登录启动。
- **改曲线没生效：** 确认点击了“应用（立即生效）”；查看 `data/controller.log` 是否有 reload 记录；确认 `fan-curves.ini` 和 exe 在同一目录。
- **风扇意外停转：** 检查低温曲线和 `min_percent`。把 `min_percent` 改为 20 或删除 0% 点可关闭停转区，然后运行 `Restore-GpuFanAuto.cmd`。
- **风扇卡在固定转速：** 运行 `Restore-GpuFanAuto.cmd`；如果无效，重启电脑。

## 参与贡献

欢迎提交 Issue 和 Pull Request。请附上：

- 笔记本型号、BIOS/ASUS 驱动版本和 Windows 版本；
- 相关的 `data/controller.log` / `data/watchdog.log` 行（请删掉个人信息）；
- 如果是曲线问题，附上 `fan-curves.ini`。

修改安全相关逻辑时请谨慎测试；如果改动硬件访问层，请在 PR 中说明验证方式。

## 致谢与免责声明

- ASUS System Control Interface 和 `AsusWinIO64.dll` 由 ASUSTeK 提供，本项目不重新分发它们。
- NVIDIA NVML 由已安装的 NVIDIA 驱动提供。
- ASUS、TUF 及相关标识是 ASUSTeK Computer Inc. 的商标。本项目与 ASUSTeK 没有关联，也未获得其认可或支持。

本项目采用 MIT 许可证，详见 [LICENSE](LICENSE)。软件按“原样”提供，不附带任何担保。使用本软件造成的硬件、散热或保修后果由你自行承担。
