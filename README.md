# Fan Controller

<img src="assets/fan.png" width="96" align="right" alt="Fan icon">

An unofficial, temperature-curve fan controller for ASUS TUF laptops, developed on an **ASUS TUF Gaming F16 FX608LM**.

It takes over the ASUS embedded-controller (EC) fan interface, drives both fans from CPU/GPU temperature curves, and provides a tray curve editor that applies changes without stopping the controller.

[English](README.md) | [简体中文](README.zh-CN.md)

> [!WARNING]
> This is unofficial software. It is not affiliated with, endorsed by, or supported by ASUSTeK Computer Inc.
> It writes directly to the EC fan interface and can stop fans when a curve or `min_percent` is set to 0%.
> Use at your own risk. Read the [Safety](#safety) and [Limitations](#known-limitations) sections first.

**Platform:** Windows 10/11 x64 · **Runtime:** .NET Framework 4.x · **License:** MIT · **Version:** 1.0.0

## Why this exists

On the FX608LM, the GPU fan tachometer reports 0 RPM even while the fan is spinning. Online reports indicate this is a model-wide issue. Conventional fixes have not resolved it, and ASUS's own fan diagnostic returns `HW_FAN_07`. Existing fan utilities therefore could not verify or close the loop on GPU fan speed.

This controller works around that by driving the EC's PWM duty directly. Because the ASUS fan-test interface switches the whole EC into manual mode, taking over only the GPU fan also stops CPU fan control. The controller therefore controls **both** fans together.

## Compatibility and non-ASUS brands

**Non-ASUS laptops are not supported.** The hardware layer calls exports from ASUS's `AsusWinIO64.dll` and assumes the ASUS fan-test interface, fan indices (0 = CPU, 1 = GPU), and ASUS CPU temperature method. Other brands (Dell, Lenovo, HP, Acer, MSI, etc.) use different EC interfaces and need a different hardware backend.

Other **ASUS** models *may* work if they expose the same `AsusWinIO64.dll` fan interface and two-fan EC layout, but this project has only been tested on the FX608LM. Treat other ASUS models as experimental.

The curve logic, tray editor, watchdog, and configuration parser are portable; only the hardware-access layer in `src/Program.cs` is ASUS-specific.

## Requirements

- Windows 10/11 x64.
- .NET Framework 4.x installed.
- ASUS System Control Interface / ASUS drivers installed, with `AsusWinIO64.dll` present in the driver store.
- NVIDIA graphics driver with `nvml.dll` for GPU temperature readings.
- Administrator rights for installation. The controller itself must run as **SYSTEM**; a normal elevated administrator cannot open the ASUS fan interface (`FanCounts` returns -1).
- For building: PowerShell and the .NET Framework C# compiler (`csc.exe`). No Visual Studio or NuGet packages are required.

The program does **not** redistribute `AsusWinIO64.dll` or any ASUS binaries. It uses the copy already installed by ASUS.

## Features

- CPU and GPU temperature curves with linear interpolation.
- Optional low-temperature stop zones (`0%` duty).
- Configurable maximum rate of change per second for both fan spin-up and spin-down.
- Tray editor with draggable curve points, numeric editing, add/remove points, and live reload.
- Tray controller switch: left-click the tray icon to pause/resume curve control without UAC. The icon is colored while active, grayscale while paused, and red while a switch request is pending.
- Headless SYSTEM controller with a watchdog process and fail-safe behavior.
- Controller starts at boot; tray editor starts at login.
- Sensor-failure and CPU-fan-stall safety overrides, plus configurable full-speed curve endpoints at 100%.
- No installer framework, no external .NET libraries, no telemetry.

## Build

Requirements: Windows, PowerShell, .NET Framework 4.x.

```powershell
git clone https://github.com/xue-yuntian/FanController.git
cd FanController
.\build.ps1
```

The build script compiles with the installed .NET Framework `csc.exe` and writes a ready-to-run folder to `dist/`.

```powershell
.\build.ps1 -Clean
```

Use `-Clean` to remove the old `dist/` directory first. The GitHub Actions workflow in `.github/workflows/build.yml` runs the same build and uploads `dist/` as an artifact.

The build output (`dist/`) is generated and is intentionally ignored by Git.

## Install

Use a prebuilt package from the [GitHub Releases](https://github.com/xue-yuntian/FanController/releases) page, or build from source and use the `dist/` folder.

```powershell
.\build.ps1
cd dist
.\Install-GpuFanControl.cmd
```

1. Extract/copy the files to a permanent location, for example `C:\Tools\GpuFanController`.
   **Do not move the folder after installing**; the scheduled tasks store its absolute path.
2. Run `Install-GpuFanControl.cmd` from that folder (or run `install-controller-task.ps1` directly).
   The installer requests elevation and then:
   - registers the `GpuFanController` SYSTEM task and the manual `GpuFanControllerRestore` task;
   - copies `fan-curves.example.ini` to `fan-curves.ini` if no config exists;
   - starts the controller;
   - creates a `Fan Controller` shortcut in the current user's Startup folder for the tray editor.
3. Start `FanTray.exe` once, or sign out and back in. The tray editor will then start automatically at login.
4. Click the fan icon in the notification-area overflow (the `^` button) to open the editor.

The controller starts at boot with about a one-minute delay. The tray editor runs at normal user privilege and is separate from the SYSTEM controller.

Logs are written under `data/`: `install-log.txt`, `controller.log`, `watchdog.log`, `status.txt`, and `session_*.csv`.

## Using the tray editor

- Left-click the fan icon to toggle the controller switch (colored while active, grayscale while paused). This does **not** open the window. To open **风扇曲线设置** (Fan Curve Settings), right-click and choose **调整风扇曲线**, or use the desktop shortcut. The menu also has current status and **控制器开关** (Controller switch); there is no Exit Tray item.
- The top switch, left-click, and right-click **控制器开关** all pause/resume curve control with one click. The controller process stays running, and no UAC prompt is needed. Off returns both fans to EC automatic control and disarms the watchdog; on re-enters manual mode. The tray and window icons are colored while active, grayscale while paused, and red while a switch request is pending (usually 1–3 seconds).
- Use the **CPU 风扇** / **GPU 风扇** tabs. Click directly on the curve to insert a point at that temperature (the point starts on the current curve; drag it afterward to shape it). Drag existing points, or select one and use the numeric temperature/duty fields. `删除选中点` removes the selected point (2–32 points per curve).
- The safety row controls minimum duty, maximum upward/downward change per second, and the CPU/GPU full-speed temperatures.
- Click **应用（立即生效）** (Apply). The controller hot-reloads the new file in about one second; **you do not stop the controller**.
- The config is validated before it is written. If validation fails, nothing is applied and the old curves remain active.
- Closing the window only hides it. The tray app has no Exit Tray command; it ends when you sign out or terminate the process. Use the controller switch to pause/resume fan control.
- `FanTray.exe --open` launches the tray app with the editor open.
- The tray editor UI is currently in Chinese. Localization contributions are welcome.

### Chart range

The horizontal axis starts at **30°C** and ends at the current fan's **full-speed temperature** (the CPU or GPU value in the safety row).

- Changing the full-speed temperature updates the chart range immediately and moves the automatic right endpoint; the new value is written when you click Apply.
- The right end is an automatic fixed **100% endpoint** at the full-speed temperature. The curve interpolates from the last stored point below that temperature to this endpoint, so there is no vertical jump. At/above the full-speed temperature the target remains 100%.
- Curve points below 30°C or at/above the full-speed temperature remain in `fan-curves.ini`, but they are not drawn and cannot be dragged. Raise or lower the full-speed temperature to bring a hidden point back into view.
- The orange endpoint is automatic and cannot be dragged or deleted. The editable point temperature range is 30°C through one degree below the full-speed temperature.

### "Full-speed temperature" terminology

`cpu_force_100` and `gpu_force_100` are **temperature thresholds in °C**, not "100 degrees C".

They are also the curve's automatic right endpoint: `gpu_force_100=84` puts a fixed 100% point at 84°C, and the GPU curve interpolates into it. At or above 84°C the target remains 100%. The UI labels these fields as "满速温度" (full-speed temperature).

## Configuration

See [config/fan-curves.example.ini](config/fan-curves.example.ini) for a complete example. The installer copies it to `fan-curves.ini` if needed.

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

- `[Cpu]` and `[Gpu]` are required. Each needs 2–32 `temperature=duty` points.
- Temperatures must be strictly increasing; duty values must be non-decreasing; both are expressed as whole percentages in the example.
- `min_percent` (0–100): minimum PWM duty. `0` allows the corresponding fan to stop.
- `up_step_percent` (1–100): maximum duty increase per second, in percentage points. Default `10`.
- `down_step_percent` (1–100): maximum duty decrease per second. Default `2`.
- `cpu_force_100`, `gpu_force_100` (60–110): temperature of each curve's automatic 100% right endpoint. The curve interpolates into it, and the target remains 100% at/above it. They are temperatures, not 100°C settings.
- The controller hot-reloads `fan-curves.ini` when its timestamp changes. Invalid files are rejected and the current curves remain active.
- The tray editor validates the file with the same parser before writing it.

## How it works

- The controller runs as a SYSTEM scheduled task, because the ASUS fan-interface exports require SYSTEM rights.
- It uses ASUS's `AsusWinIO64.dll` exports:
  `InitializeWinIo`, `ShutdownWinIo`, `HealthyTable_FanCounts`, `HealthyTable_SetFanIndex`, `HealthyTable_FanRPM`, `HealthyTable_SetFanTestMode`, `HealthyTable_SetFanPwmDuty`, and `Thermal_Read_Cpu_Temperature`.
- It enters manual mode once through the GPU fan index. Enabling the CPU test mode blocks for about 30 seconds, so the controller does not call it per loop; it sets both fans' PWM duties directly after entering manual mode.
- CPU temperature comes from the ASUS DLL. GPU temperature comes from NVIDIA NVML (`nvml.dll`).
- On this model, GPU fan tach feedback is broken (reads 0), so GPU control is open-loop PWM. CPU fan tach is working and is used for stall detection.
- A child watchdog process monitors the controller. If the controller exits unexpectedly, the watchdog drives both fans to 100%. A clean exit returns both fans to EC automatic control.
- The tray app is a normal user-session WinForms application. It writes `fan-curves.ini`; the controller polls the file and reloads it.

### Control loop and safety behavior

The controller runs a roughly one-second control loop. Target duties come from the curves and safety rules. For normal temperature changes, upward and downward duty changes are rate-limited, including the climb into the automatic 100% right endpoint. Sensor-failure and CPU-fan-stall overrides are applied immediately.

- CPU fan stall guard: if commanded duty is at least 20%, CPU temperature is above 45°C, and the CPU fan reads below 300 RPM for three consecutive samples (about 15 seconds), both fans are forced to 100%. The emergency override clears automatically after the CPU tach reports at least 300 RPM for three consecutive samples. No stall check runs during the 20-second grace period after startup, resume from sleep, or manual-mode re-entry.
- Sensor failure: if CPU or GPU temperature readings fail three times, both fans are forced to 100%.
- Full-speed endpoints: the curve's right endpoint is automatically 100% at `cpu_force_100` or `gpu_force_100`. The target reaches 100% along the curve and respects the normal upward rate limit; there is no extra jump at the threshold.
- Emergency/watchdog: an abnormal controller exit triggers 100% on both fans; a clean exit returns EC automatic control.
- CPU fan tach can briefly read 0 for a few seconds while manual mode is first entered. If it recovers, this is expected; if it remains low, the stall guard and watchdog take over.

## Known limitations

- Only tested on the ASUS TUF FX608LM. Other ASUS models are untested. **Other brands are not supported.**
- The controller assumes two fans and fan 0 = CPU / fan 1 = GPU.
- Do not run MyASUS fan diagnostics or Armoury Crate manual fan modes while the controller is active; they can conflict with EC manual mode. Armoury Crate performance modes may remain in use, but they change CPU/GPU power and therefore temperatures.
- Sleep/resume can reset the EC manual mode. The controller detects a long pause in its loop and re-enters manual mode after resume, with a 20-second stall-guard grace period. If curves still do not respond, click the Controller switch off and on, or stop and restart the controller (or use `Restore` and `Start`).
- If both the controller and watchdog are forcibly terminated, the fans may remain at their last duty or in manual mode. Run `Restore-GpuFanAuto.cmd` or reboot.
- The tray editor is Chinese-only at v1.0.0.
- The folder must not be moved after installation; re-run the installer if you move it.
- This software is not a substitute for the laptop's firmware thermal protection. Use at your own risk, especially with 0% stop zones.

## Stop, restore, and uninstall

From the installed folder:

- Tray **控制器开关** (Controller switch), left-click the tray icon, or the switch at the top of the editor: pause/resume curve control without stopping the controller process. Off returns both fans to EC automatic control; on resumes the curves.
- `Stop-GpuFanControl.cmd` — cleanly stop the controller; both fans return to EC automatic control and the controller process exits.
- `Restore-GpuFanAuto.cmd` — run the restore task (`GpuFanController.exe --restore`) to return both fans to automatic control.
- `Disable-GpuFanAutoStart.cmd` — disable the boot-time scheduled task; the current controller process is not stopped.
- `Uninstall-GpuFanControl.cmd` — stop the controller, restore automatic control, remove both scheduled tasks, remove the Startup shortcut, and stop the tray process. It does not delete the folder or your config/logs; delete the folder manually after checking that the tray is gone.

The installer and uninstaller self-elevate through UAC.

## Advanced command line

Run these from a folder containing `GpuFanController.exe`. The controller requires administrator or SYSTEM privileges; in practice, the ASUS fan interface may still require SYSTEM, so the normal supported mode is the SYSTEM scheduled task.

```text
GpuFanController.exe                    Run the CPU+GPU temperature curves
GpuFanController.exe --fixed <15-100>   Run both fans at a fixed percentage (testing)
GpuFanController.exe --probe            Print fan count and current RPM values
GpuFanController.exe --restore          Return both fans to automatic control
GpuFanController.exe --help             Show usage
```

Additional modes such as `--io-test` and `--watchdog` exist for diagnostics and are used internally; see `src/Program.cs`.

## Project layout

```text
FanController/
├─ build.ps1                     Build both executables into dist/
├─ config/
│  └─ fan-curves.example.ini     Example configuration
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
│  ├─ Program.cs                 Headless controller, watchdog, safety logic
│  ├─ FanConfig.cs               Config parser, validation, curves
│  ├─ FanTray.cs                 Tray app and curve editor
│  ├─ AssemblyInfo.cs
│  └─ app.manifest               requireAdministrator for the controller
├─ assets/
│  ├─ fan.ico                    Exe and tray icon
│  ├─ fan.png                    README image
│  └─ make_fan_icon.py           Optional Pillow icon generator
├─ .github/workflows/build.yml   CI build
├─ QUICKSTART.txt
├─ LICENSE
└─ README.md / README.zh-CN.md
```

The generated `dist/` directory contains the built executables and flattened runtime files. It is not committed.

## Troubleshooting

- **Controller is not running:** check `data/install-log.txt` and Task Scheduler entry `GpuFanController`. The controller log is `data/controller.log`.
- **`AsusWinIO64.dll` not found:** install/update ASUS System Control Interface or ASUS drivers for your model.
- **NVML / GPU temperature errors:** update the NVIDIA driver; `nvml.dll` must be available.
- **Tray icon missing:** click the `^` overflow button. Re-run `FanTray.exe`; the tray app also starts at login through the Startup shortcut.
- **Changes do not apply:** click **应用（立即生效）**. Check `data/controller.log` for a reload message and verify `fan-curves.ini` is in the same folder as the executables.
- **Fan stopped unexpectedly:** check the low-temperature curve values and `min_percent`. Set `min_percent=20` or remove 0% points to disable stop zones, then run `Restore-GpuFanAuto.cmd`.
- **Fans stuck at a fixed speed:** run `Restore-GpuFanAuto.cmd`; if that fails, reboot.

## Contributing

Issues and pull requests are welcome. Please include:

- laptop model, BIOS/ASUS driver versions, and Windows version;
- relevant `data/controller.log` / `data/watchdog.log` lines (remove personal information);
- the `fan-curves.ini` values if the problem is curve-related.

Please test safety-related changes carefully. A pull request that changes the hardware access layer should explain how it was validated.

## Credits and disclaimer

- ASUS System Control Interface and `AsusWinIO64.dll` are provided by ASUSTeK; this project does not redistribute them.
- NVIDIA NVML is provided by the installed NVIDIA driver.
- ASUS, TUF, and related marks are trademarks of ASUSTeK Computer Inc. This project is not affiliated with or endorsed by ASUSTeK.

The software is provided under the MIT License. See [LICENSE](LICENSE). It is provided "as is", without warranty of any kind. You are responsible for any hardware, thermal, or warranty consequences of running it.
