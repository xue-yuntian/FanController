using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace GpuFanController
{
    internal static class Program
    {
        // ASUS TUF FX608LM: fan 0 = CPU, fan 1 = GPU.
        private const int CpuFanIndex = 0;
        private const int GpuFanIndex = 1;
        private const string MutexName = "Global\\GpuFanController_FX608LM";

        private static readonly string AppDir =
            Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        private static readonly string DataDir = Path.Combine(AppDir, "data");
        private static readonly string StopFlagPath = Path.Combine(DataDir, "stop.flag");
        private static readonly string PauseFlagPath = Path.Combine(DataDir, "paused.flag");
        private static readonly string CleanFlagPath = Path.Combine(DataDir, "clean.flag");
        private static readonly string ArmedFlagPath = Path.Combine(DataDir, "armed.flag");
        private static readonly string ControllerLogPath = Path.Combine(DataDir, "controller.log");
        private static readonly string WatchdogLogPath = Path.Combine(DataDir, "watchdog.log");
        private static readonly string StatusPath = Path.Combine(DataDir, "status.txt");
        private static readonly string IoTestLogPath = Path.Combine(DataDir, "io-test.log");
        private static readonly string ConfigPath = Path.Combine(AppDir, "fan-curves.ini");

        private static bool _winIoInitialized;
        private static bool _fansControlled;
        private static bool _fanAutoRestored;
        private static volatile bool _stopRequested;
        private static bool _nvmlInitialized;
        private static IntPtr _nvmlDevice = IntPtr.Zero;
        private static string _csvPath;
        private static ConsoleCtrlDelegate _consoleCtrlHandler;

        private static readonly object ControlLock = new object();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDllDirectory(string lpPathName);

        [DllImport("AsusWinIO64.dll")]
        private static extern void InitializeWinIo();

        [DllImport("AsusWinIO64.dll")]
        private static extern void ShutdownWinIo();

        [DllImport("AsusWinIO64.dll")]
        private static extern int HealthyTable_FanCounts();

        [DllImport("AsusWinIO64.dll")]
        private static extern void HealthyTable_SetFanIndex(byte index);

        [DllImport("AsusWinIO64.dll")]
        private static extern int HealthyTable_FanRPM();

        [DllImport("AsusWinIO64.dll")]
        private static extern void HealthyTable_SetFanTestMode(char mode);

        [DllImport("AsusWinIO64.dll")]
        private static extern void HealthyTable_SetFanPwmDuty(short duty);

        [DllImport("AsusWinIO64.dll")]
        private static extern ulong Thermal_Read_Cpu_Temperature();

        [DllImport("nvml.dll")]
        private static extern int nvmlInit_v2();

        [DllImport("nvml.dll")]
        private static extern int nvmlShutdown();

        [DllImport("nvml.dll")]
        private static extern int nvmlDeviceGetCount_v2(out uint deviceCount);

        [DllImport("nvml.dll")]
        private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);

        [DllImport("nvml.dll")]
        private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensorType, out uint temperature);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetConsoleCtrlHandler(ConsoleCtrlDelegate handler, bool add);

        private delegate bool ConsoleCtrlDelegate(uint ctrlType);

        private static int Main(string[] args)
        {
            try
            {
                Directory.CreateDirectory(DataDir);
                if (args.Length > 0)
                {
                    string mode = args[0].ToLowerInvariant();
                    if (mode == "--watchdog")
                        return RunWatchdog(args);
                    if (mode == "--restore")
                        return RunRestore();
                    if (mode == "--probe")
                        return RunProbe();
                    if (mode == "--io-test")
                        return RunIoTest();
                    if (mode == "--help")
                    {
                        PrintUsage();
                        return 0;
                    }
                    if (mode == "--fixed")
                    {
                        if (args.Length < 2)
                        {
                            PrintUsage();
                            return 1;
                        }
                        int fixedPercent;
                        if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out fixedPercent))
                        {
                            PrintUsage();
                            return 1;
                        }
                        return RunController(fixedPercent);
                    }
                    PrintUsage();
                    return 1;
                }
                return RunController(-1);
            }
            catch (Exception ex)
            {
                SayErr("FATAL: " + ex.GetType().Name + ": " + ex.Message);
                WriteLog("FATAL: " + ex, ControllerLogPath);
                return 99;
            }
        }

        private static void PrintUsage()
        {
            Say("GpuFanController for ASUS TUF FX608LM");
            Say("  GpuFanController.exe                   Run the CPU+GPU temperature fan curves");
            Say("  GpuFanController.exe --fixed <15-100>  Run both fans at a fixed percentage (for testing)");
            Say("  GpuFanController.exe --probe           Print fan count and current RPM values");
            Say("  GpuFanController.exe --restore         Return both fans to automatic control");
            Say();
            Say("The program must run as administrator or SYSTEM.");
        }

        private static DateTime GetConfigFileStamp()
        {
            try
            {
                return File.Exists(ConfigPath) ? File.GetLastWriteTimeUtc(ConfigPath) : DateTime.MinValue;
            }
            catch
            {
                return DateTime.MinValue;
            }
        }

        private static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    if (identity.User != null && identity.User.IsWellKnown(WellKnownSidType.LocalSystemSid))
                        return true;
                    WindowsPrincipal principal = new WindowsPrincipal(identity);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSystemAccount()
        {
            try
            {
                using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                {
                    return identity.User != null && identity.User.IsWellKnown(WellKnownSidType.LocalSystemSid);
                }
            }
            catch
            {
                return false;
            }
        }

        private static string FindAsusDirectory()
        {
            string preferred =
                @"C:\Windows\System32\DriverStore\FileRepository\asussci2.inf_amd64_01a5341a45b84f7d\ASUSSystemAnalysis";
            if (File.Exists(Path.Combine(preferred, "AsusWinIO64.dll")))
                return preferred;

            string best = null;
            DateTime bestTime = DateTime.MinValue;
            try
            {
                string root = @"C:\Windows\System32\DriverStore\FileRepository";
                foreach (string dir in Directory.GetDirectories(root, "asussci2.inf_amd64_*"))
                {
                    string candidate = Path.Combine(dir, "ASUSSystemAnalysis");
                    string dll = Path.Combine(candidate, "AsusWinIO64.dll");
                    if (File.Exists(dll))
                    {
                        DateTime t = File.GetLastWriteTimeUtc(dll);
                        if (t > bestTime)
                        {
                            bestTime = t;
                            best = candidate;
                        }
                    }
                }
            }
            catch
            {
            }
            return best;
        }

        private static bool InitWinIo(out int fanCount)
        {
            fanCount = -1;
            string asusDir = FindAsusDirectory();
            if (asusDir == null)
            {
                SayErr("AsusWinIO64.dll was not found in the ASUS DriverStore.");
                return false;
            }
            SetDllDirectory(asusDir);
            InitializeWinIo();
            _winIoInitialized = true;
            fanCount = HealthyTable_FanCounts();
            if (fanCount < 0)
            {
                SayErr("ASUS fan interface returned an error (FanCounts=" + fanCount + ").");
                return false;
            }
            return true;
        }

        private static bool InitNvml()
        {
            try
            {
                if (nvmlInit_v2() != 0)
                    return false;
                uint count;
                if (nvmlDeviceGetCount_v2(out count) != 0 || count == 0)
                {
                    nvmlShutdown();
                    return false;
                }
                if (nvmlDeviceGetHandleByIndex_v2(0, out _nvmlDevice) != 0)
                {
                    nvmlShutdown();
                    _nvmlDevice = IntPtr.Zero;
                    return false;
                }
                _nvmlInitialized = true;
                return true;
            }
            catch (Exception ex)
            {
                SayErr("NVML error: " + ex.Message);
                return false;
            }
        }

        private static bool TryReadGpuTemp(out int tempC)
        {
            tempC = 0;
            if (!_nvmlInitialized)
                return false;
            try
            {
                uint t;
                if (nvmlDeviceGetTemperature(_nvmlDevice, 0, out t) != 0)
                    return false;
                if (t > 150)
                    return false;
                tempC = (int)t;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static ulong ReadCpuTempRaw()
        {
            try
            {
                return Thermal_Read_Cpu_Temperature();
            }
            catch
            {
                return 0;
            }
        }

        private static bool TryReadCpuTemp(out double tempC)
        {
            tempC = 0;
            ulong raw = ReadCpuTempRaw();
            if (raw == 0 || raw > 150)
                return false;
            tempC = raw;
            return true;
        }

        private static void SafeShutdownNvml()
        {
            if (_nvmlInitialized)
            {
                try
                {
                    nvmlShutdown();
                }
                catch
                {
                }
                _nvmlInitialized = false;
                _nvmlDevice = IntPtr.Zero;
            }
        }

        private static int Clamp(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static int PercentToByte(int percent)
        {
            percent = Clamp(percent, 0, 100);
            return Clamp((int)Math.Round(percent * 255.0 / 100.0, MidpointRounding.AwayFromZero), 0, 255);
        }

        private static int GetInitialDuty(FanCurve curve, double temp, double forceTemp, int minPercent)
        {
            if (temp >= forceTemp)
                return 100;
            return Clamp(curve.GetDuty(temp, minPercent, forceTemp), minPercent, 100);
        }

        private static int StepDuty(int current, int target, int maxUpPerSecond, int maxDownPerSecond,
            bool immediateUp)
        {
            if (target > current)
            {
                if (immediateUp)
                    return target;
                int nextUp = current + maxUpPerSecond;
                if (nextUp > target)
                    nextUp = target;
                return nextUp;
            }
            if (target < current)
            {
                int nextDown = current - maxDownPerSecond;
                if (nextDown < target)
                    nextDown = target;
                return nextDown;
            }
            return current;
        }

        private static void SetFanAuto(byte index)
        {
            HealthyTable_SetFanIndex(index);
            HealthyTable_SetFanTestMode((char)0);
            HealthyTable_SetFanPwmDuty(0);
        }

        private static int ReadFanRpm(byte index)
        {
            HealthyTable_SetFanIndex(index);
            int rpm = HealthyTable_FanRPM();
            HealthyTable_SetFanIndex((byte)GpuFanIndex);
            return rpm;
        }

        private static void EnableManualMode()
        {
            lock (ControlLock)
            {
                HealthyTable_SetFanIndex((byte)GpuFanIndex);
                HealthyTable_SetFanTestMode((char)1);
            }
        }

        private static void ApplyFanDuties(int cpuPercent, int gpuPercent)
        {
            lock (ControlLock)
            {
                if (_fanAutoRestored)
                    return;
                // Only write duties here. Re-entering SetFanTestMode(1) on every loop
                // briefly stops the CPU fan on this model. Manual mode is enabled once
                // at startup; from then on both duties are updated directly.
                HealthyTable_SetFanIndex((byte)GpuFanIndex);
                HealthyTable_SetFanPwmDuty((short)PercentToByte(gpuPercent));
                Thread.Sleep(15);
                HealthyTable_SetFanIndex((byte)CpuFanIndex);
                HealthyTable_SetFanPwmDuty((short)PercentToByte(cpuPercent));
                Thread.Sleep(15);
            }
        }

        private static void ForceBothFans100()
        {
            lock (ControlLock)
            {
                try
                {
                    HealthyTable_SetFanIndex((byte)GpuFanIndex);
                    HealthyTable_SetFanTestMode((char)1);
                    HealthyTable_SetFanPwmDuty(255);
                    Thread.Sleep(15);
                    HealthyTable_SetFanIndex((byte)CpuFanIndex);
                    HealthyTable_SetFanPwmDuty(255);
                    Thread.Sleep(15);
                }
                catch
                {
                }
            }
        }

        private static void RestoreFansAuto()
        {
            lock (ControlLock)
            {
                if (_fanAutoRestored)
                    return;
                if (_winIoInitialized && _fansControlled)
                {
                    try
                    {
                        SetFanAuto((byte)CpuFanIndex);
                        SetFanAuto((byte)GpuFanIndex);
                    }
                    catch
                    {
                    }
                }
                _fanAutoRestored = true;
            }
        }

        private static void SafeShutdownWinIo()
        {
            lock (ControlLock)
            {
                if (_winIoInitialized)
                {
                    try
                    {
                        ShutdownWinIo();
                    }
                    catch
                    {
                    }
                    _winIoInitialized = false;
                }
            }
        }

        private static void RestoreAndMarkClean()
        {
            RestoreFansAuto();
            try
            {
                Directory.CreateDirectory(DataDir);
                File.WriteAllText(CleanFlagPath, "CLEAN " + DateTime.Now.ToString("o"));
            }
            catch
            {
            }
        }

        private static bool OnConsoleCtrl(uint ctrlType)
        {
            if (ctrlType == 0 || ctrlType == 1)
            {
                _stopRequested = true;
                return true;
            }
            if (ctrlType == 2 || ctrlType == 5 || ctrlType == 6)
            {
                _stopRequested = true;
                RestoreAndMarkClean();
                return true;
            }
            return false;
        }

        private static int RunProbe()
        {
            if (!IsAdministrator())
            {
                SayErr("Administrator privileges are required.");
                return 5;
            }
            int fanCount;
            if (!InitWinIo(out fanCount))
            {
                SafeShutdownWinIo();
                return 3;
            }
            Say("Fan count: " + fanCount);
            for (byte i = 0; i < fanCount && i < 8; i++)
            {
                HealthyTable_SetFanIndex(i);
                Say("Fan " + i + ": " + HealthyTable_FanRPM() + " RPM");
            }
            double cpuTemp;
            if (TryReadCpuTemp(out cpuTemp))
                Say("CPU temperature: " + cpuTemp.ToString(CultureInfo.InvariantCulture) + " C");
            SafeShutdownWinIo();
            return 0;
        }

        private static void LogStep(string message, Stopwatch sw)
        {
            WriteLog(message + " (elapsed " + sw.ElapsedMilliseconds + " ms)", IoTestLogPath);
        }

        private static int RunIoTest()
        {
            if (!IsAdministrator())
            {
                SayErr("Administrator privileges are required.");
                return 5;
            }
            int fanCount;
            if (!InitWinIo(out fanCount))
            {
                SafeShutdownWinIo();
                return 3;
            }
            if (fanCount < 2)
            {
                SayErr("Fan 1 is not available.");
                SafeShutdownWinIo();
                return 3;
            }

            WriteLog("=== IO TEST START ===", IoTestLogPath);
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                sw.Restart();
                WriteLog("A: calling SetFanAuto(0)", IoTestLogPath);
                SetFanAuto((byte)CpuFanIndex);
                LogStep("A: SetFanAuto(0) returned", sw);
                sw.Restart();
                WriteLog("A: calling SetFanAuto(1)", IoTestLogPath);
                SetFanAuto((byte)GpuFanIndex);
                LogStep("A: SetFanAuto(1) returned", sw);
                Thread.Sleep(2000);

                int cpu0 = ReadFanRpm((byte)CpuFanIndex);
                int gpu0 = ReadFanRpm((byte)GpuFanIndex);
                WriteLog("Baseline: CPU fan " + cpu0 + " RPM, GPU fan " + gpu0 +
                         " RPM, CPU temp " + ReadCpuTempRaw(), IoTestLogPath);

                sw.Restart();
                WriteLog("B: calling SetFanIndex(1)", IoTestLogPath);
                HealthyTable_SetFanIndex((byte)GpuFanIndex);
                LogStep("B: SetFanIndex(1) returned", sw);
                sw.Restart();
                WriteLog("B: calling SetFanTestMode(1) for GPU", IoTestLogPath);
                HealthyTable_SetFanTestMode((char)1);
                LogStep("B: SetFanTestMode(1) for GPU returned", sw);
                sw.Restart();
                WriteLog("B: calling SetFanPwmDuty(77) for GPU", IoTestLogPath);
                HealthyTable_SetFanPwmDuty(77);
                LogStep("B: SetFanPwmDuty(77) for GPU returned", sw);
                Thread.Sleep(2000);
                int cpuAfterGpuMode = ReadFanRpm((byte)CpuFanIndex);
                WriteLog("After GPU test mode (30%): CPU fan " + cpuAfterGpuMode +
                         " RPM, CPU temp " + ReadCpuTempRaw(), IoTestLogPath);

                sw.Restart();
                WriteLog("C: calling SetFanIndex(0)", IoTestLogPath);
                HealthyTable_SetFanIndex((byte)CpuFanIndex);
                LogStep("C: SetFanIndex(0) returned", sw);
                sw.Restart();
                WriteLog("C: calling SetFanPwmDuty(76) for CPU WITHOUT SetFanTestMode", IoTestLogPath);
                HealthyTable_SetFanPwmDuty(76);
                LogStep("C: SetFanPwmDuty(76) for CPU returned", sw);
                Thread.Sleep(2000);
                int cpuAfterCpuDuty = ReadFanRpm((byte)CpuFanIndex);
                WriteLog("After CPU duty 76 without CPU SetFanTestMode: CPU fan " + cpuAfterCpuDuty +
                         " RPM, CPU temp " + ReadCpuTempRaw(), IoTestLogPath);
            }
            catch (Exception ex)
            {
                WriteLog("IO TEST ERROR: " + ex, IoTestLogPath);
            }
            finally
            {
                sw.Restart();
                try
                {
                    SetFanAuto((byte)CpuFanIndex);
                    SetFanAuto((byte)GpuFanIndex);
                }
                catch (Exception ex)
                {
                    WriteLog("Restore error: " + ex.Message, IoTestLogPath);
                }
                LogStep("Restored both fans automatic", sw);
                Thread.Sleep(2000);
                WriteLog("Final: CPU fan " + ReadFanRpm((byte)CpuFanIndex) + " RPM, GPU fan " +
                         ReadFanRpm((byte)GpuFanIndex) + " RPM", IoTestLogPath);
                WriteLog("=== IO TEST DONE ===", IoTestLogPath);
            }
            SafeShutdownWinIo();
            return 0;
        }

        private static int RunRestore()
        {
            if (!IsAdministrator())
            {
                SayErr("Administrator privileges are required.");
                return 5;
            }
            int fanCount;
            if (!InitWinIo(out fanCount))
            {
                SafeShutdownWinIo();
                return 3;
            }
            Say("Fan count: " + fanCount);
            if (fanCount >= 2)
            {
                try
                {
                    SetFanAuto((byte)CpuFanIndex);
                    SetFanAuto((byte)GpuFanIndex);
                    Thread.Sleep(1500);
                    int cpuRpm = ReadFanRpm((byte)CpuFanIndex);
                    int gpuRpm = ReadFanRpm((byte)GpuFanIndex);
                    WriteLog("Restore executed. CPU fan " + cpuRpm + " RPM, GPU fan " + gpuRpm + " RPM.",
                        ControllerLogPath);
                    Say("Both fans returned to automatic control. CPU fan " + cpuRpm + " RPM.");
                }
                catch (Exception ex)
                {
                    WriteLog("Restore exception: " + ex.Message, ControllerLogPath);
                }
            }
            else
            {
                SayErr("Fan 1 is not available; nothing to restore.");
                WriteLog("Restore requested but fan count is " + fanCount + ".", ControllerLogPath);
            }
            SafeShutdownWinIo();
            return 0;
        }

        private static Process StartWatchdog()
        {
            string exe = Assembly.GetExecutingAssembly().Location;
            string arguments = string.Format(
                CultureInfo.InvariantCulture,
                "--watchdog {0} \"{1}\" \"{2}\" \"{3}\"",
                Process.GetCurrentProcess().Id, CleanFlagPath, ArmedFlagPath, WatchdogLogPath);
            ProcessStartInfo info = new ProcessStartInfo();
            info.FileName = exe;
            info.Arguments = arguments;
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            info.WorkingDirectory = AppDir;
            return Process.Start(info);
        }

        private static int RunWatchdog(string[] args)
        {
            if (args.Length < 5)
                return 1;

            int parentPid;
            if (!int.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out parentPid))
                return 1;

            string cleanFlag = args[2];
            string armedFlag = args[3];
            string logPath = args[4];
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
            }
            catch
            {
            }
            WriteLog("Watchdog started for controller PID " + parentPid, logPath);

            try
            {
                Process parent = Process.GetProcessById(parentPid);
                parent.WaitForExit();
            }
            catch (ArgumentException)
            {
                // Parent already exited.
            }
            catch (Exception ex)
            {
                WriteLog("Watchdog wait error: " + ex.Message, logPath);
            }

            bool clean = File.Exists(cleanFlag);
            bool armed = File.Exists(armedFlag);
            WriteLog("Parent exited. clean=" + clean + ", armed=" + armed, logPath);
            if (clean || !armed)
            {
                WriteLog("No fail-safe action required.", logPath);
                return 0;
            }

            WriteLog("Controller exited unexpectedly while armed. Forcing both fans to 100%.", logPath);
            try
            {
                int fanCount;
                if (!InitWinIo(out fanCount) || fanCount < 2)
                {
                    WriteLog("Watchdog could not access fan interface.", logPath);
                }
                else
                {
                    ForceBothFans100();
                    SafeShutdownWinIo();
                    WriteLog("Both fans forced to 100% and left in manual test mode.", logPath);
                }
            }
            catch (Exception ex)
            {
                WriteLog("Watchdog fail-safe error: " + ex, logPath);
            }

            if (!IsSystemAccount())
            {
                MessageBoxW(IntPtr.Zero,
                    "The fan controller stopped unexpectedly.\r\n\r\nBoth fans have been forced to 100% for safety.\r\n\r\nRun Restore-GpuFanAuto.cmd as administrator, or reboot, to restore automatic fan control.",
                    "Fan Controller", 0x00050030);
            }
            else
            {
                WriteLog("SYSTEM watchdog alert: both fans left at 100%; run Restore-GpuFanAuto.cmd or reboot.", logPath);
            }
            return 0;
        }

        private static int RunController(int fixedPercent)
        {
            try
            {
                Console.Title = "CPU + GPU Fan Controller - FX608LM";
            }
            catch
            {
            }
            Say("CPU + GPU Fan Controller for ASUS TUF FX608LM");
            Say("Uses the same ASUS EC fan-test interface as the MyASUS fan diagnostic.");
            Say();

            if (!IsAdministrator())
            {
                SayErr("Administrator privileges are required. Start the exe as administrator or SYSTEM.");
                return 5;
            }

            FanControlConfig config = null;
            if (fixedPercent < 0)
            {
                string configError;
                config = FanControlConfig.Load(ConfigPath, out configError);
                if (config == null)
                {
                    SayErr("Fan curve configuration error: " + configError);
                    WriteLog("Fan curve configuration error: " + configError, ControllerLogPath);
                    WriteLog("Controller aborted before touching fan control.", ControllerLogPath);
                    return 3;
                }
                Say("Loaded fan curves from " + ConfigPath);
                WriteLog("Loaded fan curves from " + ConfigPath, ControllerLogPath);
            }
            else
            {
                config = FanControlConfig.CreateDefault();
            }
            DateTime configStamp = GetConfigFileStamp();

            bool createdNew;
            using (Mutex mutex = new Mutex(true, MutexName, out createdNew))
            {
                if (!createdNew)
                {
                    SayErr("Another Fan Controller instance is already running.");
                    return 4;
                }

                try
                {
                    TryDelete(StopFlagPath);
                    TryDelete(CleanFlagPath);
                    TryDelete(ArmedFlagPath);
                    WriteLog("Controller starting (fixedPercent=" + fixedPercent + ").", ControllerLogPath);

                    int fanCount = -1;
                    DateTime initDeadline = DateTime.UtcNow.AddMinutes(3);
                    while (!InitWinIo(out fanCount))
                    {
                        if (DateTime.UtcNow >= initDeadline)
                        {
                            SayErr("Cannot access the ASUS fan interface. Aborting.");
                            WriteLog("Cannot access the ASUS fan interface after retries. Aborting.", ControllerLogPath);
                            return 3;
                        }
                        SafeShutdownWinIo();
                        WriteLog("ASUS fan interface not ready; retrying.", ControllerLogPath);
                        Thread.Sleep(5000);
                    }

                    Say("Fan count: " + fanCount);
                    WriteLog("Fan count: " + fanCount, ControllerLogPath);
                    if (fanCount < 2)
                    {
                        SayErr("CPU/GPU fan channels are not both available. Aborting without changing fan control.");
                        WriteLog("Fan count < 2; aborting without changing fan control.", ControllerLogPath);
                        return 3;
                    }

                    HealthyTable_SetFanIndex((byte)CpuFanIndex);
                    int cpuFanStart = HealthyTable_FanRPM();
                    HealthyTable_SetFanIndex((byte)GpuFanIndex);
                    int gpuFanStart = HealthyTable_FanRPM();
                    Say("Baseline: CPU fan " + cpuFanStart + " RPM, GPU fan " + gpuFanStart + " RPM.");
                    Say("  (GPU tachometer is faulty on this machine; it normally reads 0 even while spinning.)");
                    WriteLog("Baseline CPU fan " + cpuFanStart + " RPM, GPU fan " + gpuFanStart + " RPM.", ControllerLogPath);

                    DateTime nvmlDeadline = DateTime.UtcNow.AddSeconds(60);
                    while (!InitNvml())
                    {
                        if (DateTime.UtcNow >= nvmlDeadline)
                        {
                            SayErr("NVML could not be initialised. Aborting.");
                            WriteLog("NVML initialisation failed; aborting.", ControllerLogPath);
                            return 3;
                        }
                        SafeShutdownNvml();
                        Thread.Sleep(3000);
                    }

                    int gpuTemp;
                    DateTime gpuDeadline = DateTime.UtcNow.AddSeconds(60);
                    while (!TryReadGpuTemp(out gpuTemp))
                    {
                        if (DateTime.UtcNow >= gpuDeadline)
                        {
                            SayErr("Could not read GPU temperature. Aborting.");
                            WriteLog("Could not read GPU temperature; aborting.", ControllerLogPath);
                            return 3;
                        }
                        Thread.Sleep(1000);
                    }

                    double cpuTemp;
                    DateTime cpuDeadline = DateTime.UtcNow.AddSeconds(60);
                    while (!TryReadCpuTemp(out cpuTemp))
                    {
                        if (DateTime.UtcNow >= cpuDeadline)
                        {
                            SayErr("Could not read CPU temperature. Aborting.");
                            WriteLog("Could not read CPU temperature; aborting.", ControllerLogPath);
                            return 3;
                        }
                        Thread.Sleep(1000);
                    }
                    WriteLog("Initial temperatures: CPU " + cpuTemp.ToString(CultureInfo.InvariantCulture) +
                             " C, GPU " + gpuTemp + " C.", ControllerLogPath);

                    Say();
                    if (fixedPercent >= 0)
                    {
                        fixedPercent = Clamp(fixedPercent, 15, 100);
                        Say("Mode: fixed " + fixedPercent + "% on both fans.");
                    }
                    else
                    {
                        Say("Mode: CPU and GPU temperature curves from " + ConfigPath);
                        Say("  CPU: " + DescribeCurve(config.Cpu) + " (force 100% at " +
                            config.CpuForce100Temp.ToString(CultureInfo.InvariantCulture) + " C)");
                        Say("  GPU: " + DescribeCurve(config.Gpu) + " (force 100% at " +
                            config.GpuForce100Temp.ToString(CultureInfo.InvariantCulture) + " C)");
                        Say("  Minimum duty: " + config.MinPercent + "%. Downward step: " +
                            config.DownStepPercent + "%/s.");
                    }
                    Say("Current temperatures: CPU " + cpuTemp.ToString("0", CultureInfo.InvariantCulture) +
                        " C, GPU " + gpuTemp + " C.");
                    Say();

                    Process watchdog = StartWatchdog();
                    if (watchdog == null)
                    {
                        SayErr("Could not start the safety watchdog. Aborting.");
                        WriteLog("Could not start watchdog; aborting.", ControllerLogPath);
                        return 6;
                    }
                    Thread.Sleep(500);
                    if (watchdog.HasExited)
                    {
                        SayErr("The safety watchdog exited immediately. Aborting.");
                        WriteLog("Watchdog exited immediately; aborting.", ControllerLogPath);
                        return 6;
                    }
                    WriteLog("Watchdog started, PID " + watchdog.Id, ControllerLogPath);

                    bool paused = File.Exists(PauseFlagPath);
                    int cpuPercent = 0;
                    int gpuPercent = 0;
                    if (paused)
                    {
                        // Make sure a stale manual-mode state cannot survive a restart while paused.
                        _fansControlled = true;
                        RestoreFansAuto();
                        WriteLog("Controller started paused; both fans left to EC automatic control.", ControllerLogPath);
                        Say("Controller started paused; both fans are under EC automatic control.");
                        Say("Use the tray window switch to resume.");
                    }
                    else
                    {
                        // Arm before touching the EC fan-test mode.
                        File.WriteAllText(ArmedFlagPath, "ARMED " + DateTime.Now.ToString("o"));

                        if (fixedPercent >= 0)
                        {
                            cpuPercent = fixedPercent;
                            gpuPercent = fixedPercent;
                        }
                        else
                        {
                            cpuPercent = GetInitialDuty(config.Cpu, cpuTemp, config.CpuForce100Temp, config.MinPercent);
                            gpuPercent = GetInitialDuty(config.Gpu, gpuTemp, config.GpuForce100Temp, config.MinPercent);
                        }

                        _fansControlled = true;
                        _fanAutoRestored = false;
                        EnableManualMode();
                        Thread.Sleep(1000);
                        ApplyFanDuties(cpuPercent, gpuPercent);
                        WriteLog("Fan control applied: CPU " + cpuPercent + "%, GPU " + gpuPercent + "%.", ControllerLogPath);

                        Say("Both fans are now controlled by this program through the ASUS EC test mode.");
                        Say("Run Stop-GpuFanControl.cmd or create data\\stop.flag to stop and restore automatic control.");
                        Say("If this process dies unexpectedly, the watchdog forces both fans to 100%.");
                    }
                    Say();

                    _csvPath = Path.Combine(DataDir, "session_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv");
                    WriteCsv(cpuTemp, gpuTemp, cpuPercent, gpuPercent, cpuFanStart, gpuFanStart,
                        paused ? "paused" : (fixedPercent >= 0 ? "fixed" : "curve"));

                    _stopRequested = false;
                    if (Environment.UserInteractive)
                    {
                        try
                        {
                            Console.CancelKeyPress += delegate(object sender, ConsoleCancelEventArgs e)
                            {
                                e.Cancel = true;
                                _stopRequested = true;
                            };
                            _consoleCtrlHandler = new ConsoleCtrlDelegate(OnConsoleCtrl);
                            SetConsoleCtrlHandler(_consoleCtrlHandler, true);
                        }
                        catch
                        {
                        }
                    }

                    int gpuFailCount = 0;
                    int cpuFailCount = 0;
                    int cpuFanLowCount = 0;
                    bool emergency = false;
                    DateTime nextCpuRead = DateTime.UtcNow;
                    int cpuFanRpm = cpuFanStart;
                    int gpuFanRpm = gpuFanStart;
                    int currentCpuPercent = cpuPercent;
                    int currentGpuPercent = gpuPercent;
                    DateTime lastLoopUtc = DateTime.UtcNow;
                    DateTime cpuStallIgnoreUntil = DateTime.UtcNow.AddSeconds(20);
                    int cpuFanRecoveryCount = 0;

                    while (!_stopRequested)
                    {
                        if (File.Exists(StopFlagPath))
                        {
                            Say("Stop flag detected.");
                            break;
                        }

                        DateTime loopStartedUtc = DateTime.UtcNow;
                        bool resumedFromSleep = (loopStartedUtc - lastLoopUtc).TotalSeconds > 15.0;
                        lastLoopUtc = loopStartedUtc;

                        DateTime currentConfigStamp = GetConfigFileStamp();
                        if (currentConfigStamp != configStamp)
                        {
                            if (currentConfigStamp == DateTime.MinValue)
                            {
                                configStamp = currentConfigStamp;
                                WriteLog("Fan curve file is missing; keeping previous curves.", ControllerLogPath);
                            }
                            else
                            {
                                string reloadError;
                                FanControlConfig reloaded = FanControlConfig.Load(ConfigPath, out reloadError);
                                configStamp = currentConfigStamp;
                                if (reloaded != null)
                                {
                                    config = reloaded;
                                    WriteLog("Fan curves reloaded from config file.", ControllerLogPath);
                                }
                                else
                                {
                                    WriteLog("Fan curve reload failed: " + reloadError +
                                             " (keeping previous curves).", ControllerLogPath);
                                }
                            }
                        }

                        int gpuTempNow;
                        bool gpuOk = TryReadGpuTemp(out gpuTempNow);
                        double cpuTempNow;
                        bool cpuOk = TryReadCpuTemp(out cpuTempNow);

                        if (gpuOk)
                        {
                            gpuTemp = gpuTempNow;
                            gpuFailCount = 0;
                        }
                        else
                        {
                            gpuFailCount++;
                            if (gpuFailCount == 1)
                                WriteLog("GPU temperature read failed.", ControllerLogPath);
                        }

                        if (cpuOk)
                        {
                            cpuTemp = cpuTempNow;
                            cpuFailCount = 0;
                        }
                        else
                        {
                            cpuFailCount++;
                            if (cpuFailCount == 1)
                                WriteLog("CPU temperature read failed.", ControllerLogPath);
                        }

                        bool pauseRequested = File.Exists(PauseFlagPath);
                        bool controlReenabledThisLoop = false;
                        if (pauseRequested != paused)
                        {
                            if (pauseRequested)
                            {
                                RestoreFansAuto();
                                TryDelete(ArmedFlagPath);
                                currentCpuPercent = 0;
                                currentGpuPercent = 0;
                                cpuFanLowCount = 0;
                                cpuFanRecoveryCount = 0;
                                emergency = false;
                                paused = true;
                                WriteLog("Controller paused; both fans returned to EC automatic control.", ControllerLogPath);
                            }
                            else
                            {
                                // Arm before re-entering the EC manual fan-test mode.
                                File.WriteAllText(ArmedFlagPath, "ARMED " + DateTime.Now.ToString("o"));
                                _fansControlled = true;
                                _fanAutoRestored = false;
                                EnableManualMode();
                                Thread.Sleep(1000);
                                if (fixedPercent >= 0)
                                {
                                    currentCpuPercent = fixedPercent;
                                    currentGpuPercent = fixedPercent;
                                }
                                else
                                {
                                    currentCpuPercent = GetInitialDuty(config.Cpu, cpuTemp,
                                        config.CpuForce100Temp, config.MinPercent);
                                    currentGpuPercent = GetInitialDuty(config.Gpu, gpuTemp,
                                        config.GpuForce100Temp, config.MinPercent);
                                }
                                ApplyFanDuties(currentCpuPercent, currentGpuPercent);
                                cpuFanLowCount = 0;
                                cpuFanRecoveryCount = 0;
                                cpuFailCount = 0;
                                gpuFailCount = 0;
                                cpuStallIgnoreUntil = DateTime.UtcNow.AddSeconds(20);
                                emergency = false;
                                paused = false;
                                controlReenabledThisLoop = true;
                                WriteLog("Controller resumed; fan curves re-enabled.", ControllerLogPath);
                            }
                        }

                        if (resumedFromSleep && !paused && !controlReenabledThisLoop)
                        {
                            // Sleep/resume can leave the EC in automatic mode. Re-enter
                            // manual mode before the CPU tach can be mistaken for a stall.
                            WriteLog("Resume detected; re-entering manual fan control.", ControllerLogPath);
                            _fansControlled = true;
                            _fanAutoRestored = false;
                            EnableManualMode();
                            Thread.Sleep(1000);
                            if (fixedPercent >= 0)
                            {
                                currentCpuPercent = fixedPercent;
                                currentGpuPercent = fixedPercent;
                            }
                            else
                            {
                                currentCpuPercent = GetInitialDuty(config.Cpu, cpuTemp,
                                    config.CpuForce100Temp, config.MinPercent);
                                currentGpuPercent = GetInitialDuty(config.Gpu, gpuTemp,
                                    config.GpuForce100Temp, config.MinPercent);
                            }
                            ApplyFanDuties(currentCpuPercent, currentGpuPercent);
                            cpuFanLowCount = 0;
                            cpuFanRecoveryCount = 0;
                            cpuFailCount = 0;
                            gpuFailCount = 0;
                            cpuStallIgnoreUntil = DateTime.UtcNow.AddSeconds(20);
                        }

                        bool sensorFault = gpuFailCount >= 3 || cpuFailCount >= 3;
                        int targetCpu = 0;
                        int targetGpu = 0;

                        if (!paused)
                        {
                            if (sensorFault)
                            {
                                targetCpu = 100;
                                targetGpu = 100;
                                if (gpuFailCount == 3 || cpuFailCount == 3)
                                    WriteLog("Temperature sensor unavailable; forcing both fans to 100%.", ControllerLogPath);
                            }
                            else if (fixedPercent >= 0)
                            {
                                targetCpu = fixedPercent;
                                targetGpu = fixedPercent;
                                if (cpuOk && cpuTemp >= config.CpuForce100Temp)
                                    targetCpu = 100;
                                if (gpuOk && gpuTemp >= config.GpuForce100Temp)
                                    targetGpu = 100;
                            }
                            else
                            {
                                targetCpu = cpuTemp >= config.CpuForce100Temp
                                    ? 100
                                    : config.Cpu.GetDuty(cpuTemp, config.MinPercent,
                                        config.CpuForce100Temp);
                                targetGpu = gpuTemp >= config.GpuForce100Temp
                                    ? 100
                                    : config.Gpu.GetDuty(gpuTemp, config.MinPercent,
                                        config.GpuForce100Temp);
                            }

                            if (emergency)
                            {
                                targetCpu = 100;
                                targetGpu = 100;
                            }

                            bool immediateBoth = sensorFault || emergency;
                            // The right endpoint is now an ordinary 100% curve point,
                            // so reaching the full-speed temperature uses the configured
                            // up-rate instead of jumping there. Sensor failures and the
                            // CPU stall emergency still bypass the rate limit.
                            bool immediateCpuUp = immediateBoth;
                            bool immediateGpuUp = immediateBoth;
                            currentCpuPercent = StepDuty(currentCpuPercent, targetCpu,
                                config.UpStepPercent, config.DownStepPercent, immediateCpuUp);
                            currentGpuPercent = StepDuty(currentGpuPercent, targetGpu,
                                config.UpStepPercent, config.DownStepPercent, immediateGpuUp);
                            ApplyFanDuties(currentCpuPercent, currentGpuPercent);
                        }

                        if (DateTime.UtcNow >= nextCpuRead)
                        {
                            try
                            {
                                HealthyTable_SetFanIndex((byte)CpuFanIndex);
                                cpuFanRpm = HealthyTable_FanRPM();
                                HealthyTable_SetFanIndex((byte)GpuFanIndex);
                                gpuFanRpm = HealthyTable_FanRPM();
                            }
                            catch
                            {
                            }
                            nextCpuRead = DateTime.UtcNow.AddSeconds(5);

                            if (!paused)
                            {
                                if (emergency)
                                {
                                    cpuFanLowCount = 0;
                                    if (cpuOk && cpuFanRpm >= 300)
                                    {
                                        cpuFanRecoveryCount++;
                                        if (cpuFanRecoveryCount >= 3)
                                        {
                                            emergency = false;
                                            cpuFanRecoveryCount = 0;
                                            WriteLog("CPU fan RPM recovered; clearing emergency fan override.",
                                                ControllerLogPath);
                                        }
                                    }
                                    else
                                    {
                                        cpuFanRecoveryCount = 0;
                                    }
                                }
                                else if (DateTime.UtcNow < cpuStallIgnoreUntil)
                                {
                                    cpuFanLowCount = 0;
                                    cpuFanRecoveryCount = 0;
                                }
                                else
                                {
                                    cpuFanRecoveryCount = 0;
                                    if (cpuOk && cpuTemp > 45 && currentCpuPercent >= 20 && cpuFanRpm < 300)
                                        cpuFanLowCount++;
                                    else
                                        cpuFanLowCount = 0;

                                    if (cpuFanLowCount >= 3)
                                    {
                                        emergency = true;
                                        WriteLog("CPU fan RPM did not respond to the commanded duty; forcing both fans to 100%.",
                                            ControllerLogPath);
                                        ForceBothFans100();
                                        currentCpuPercent = 100;
                                        currentGpuPercent = 100;
                                    }
                                }
                            }
                            else
                            {
                                cpuFanLowCount = 0;
                                cpuFanRecoveryCount = 0;
                            }

                            WriteCsv(cpuTemp, gpuTemp, currentCpuPercent, currentGpuPercent, cpuFanRpm, gpuFanRpm,
                                paused ? "paused" : (emergency ? "emergency" : (fixedPercent >= 0 ? "fixed" : "curve")));
                        }

                        Say(string.Format(
                            CultureInfo.InvariantCulture,
                            "[{0}] CPU {1} C -> {2}% | GPU {3} C -> {4}% | CPU fan {5} RPM | GPU fan {6} RPM{7}",
                            DateTime.Now.ToString("HH:mm:ss"),
                            cpuOk ? cpuTemp.ToString("0", CultureInfo.InvariantCulture) : "n/a",
                            currentCpuPercent,
                            gpuOk ? gpuTemp.ToString(CultureInfo.InvariantCulture) : "n/a",
                            currentGpuPercent, cpuFanRpm, gpuFanRpm,
                            paused ? " | PAUSED" :
                                (emergency ? " | EMERGENCY" : (sensorFault ? " | SENSOR FAULT" : ""))));

                        try
                        {
                            File.WriteAllText(StatusPath, string.Format(
                                CultureInfo.InvariantCulture,
                                "{0} cpu_temp_c={1} gpu_temp_c={2} cpu_duty_percent={3} gpu_duty_percent={4} cpu_fan_rpm={5} gpu_fan_rpm={6} emergency={7} paused={8}",
                                DateTime.Now.ToString("o"),
                                cpuOk ? cpuTemp.ToString("0", CultureInfo.InvariantCulture) : "n/a",
                                gpuOk ? gpuTemp.ToString(CultureInfo.InvariantCulture) : "n/a",
                                currentCpuPercent, currentGpuPercent, cpuFanRpm, gpuFanRpm, emergency, paused));
                        }
                        catch
                        {
                        }

                        Thread.Sleep(1000);
                    }

                    Say("Stopping and restoring automatic fan control...");
                    RestoreAndMarkClean();
                    WriteLog("Controller stopped cleanly.", ControllerLogPath);
                    Say("Automatic fan control restored.");
                    return 0;
                }
                finally
                {
                    RestoreAndMarkClean();
                    SafeShutdownWinIo();
                    SafeShutdownNvml();
                    WriteLog("Controller process exiting.", ControllerLogPath);
                }
            }
        }

        private static string DescribeCurve(FanCurve curve)
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < curve.Points.Count; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                sb.Append(curve.Points[i].Temperature.ToString(CultureInfo.InvariantCulture));
                sb.Append("C=");
                sb.Append(curve.Points[i].DutyPercent);
                sb.Append("%");
            }
            return sb.ToString();
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }

        private static void Say()
        {
            try
            {
                Console.WriteLine();
            }
            catch
            {
            }
        }

        private static void Say(string text)
        {
            try
            {
                Console.WriteLine(text);
            }
            catch
            {
            }
        }

        private static void SayErr(string text)
        {
            try
            {
                Console.Error.WriteLine(text);
            }
            catch
            {
            }
        }

        private static void WriteLog(string message, string logPath)
        {
            try
            {
                File.AppendAllText(logPath,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
            }
            catch
            {
            }
        }

        private static void WriteCsv(double cpuTemp, int gpuTemp, int cpuPercent, int gpuPercent,
            int cpuFanRpm, int gpuFanRpm, string note)
        {
            try
            {
                if (_csvPath == null)
                    return;
                if (!File.Exists(_csvPath))
                {
                    File.WriteAllText(_csvPath,
                        "timestamp,cpu_temp_c,gpu_temp_c,cpu_duty_percent,gpu_duty_percent,cpu_fan_rpm,gpu_fan_rpm,note" +
                        Environment.NewLine);
                }
                string line = string.Format(
                    CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5},{6},{7}",
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
                    cpuTemp.ToString("0", CultureInfo.InvariantCulture), gpuTemp, cpuPercent, gpuPercent,
                    cpuFanRpm, gpuFanRpm, note);
                File.AppendAllText(_csvPath, line + Environment.NewLine);
            }
            catch
            {
            }
        }
    }
}
