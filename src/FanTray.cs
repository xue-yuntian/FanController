using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using GpuFanController;

namespace FanTrayUI
{
    internal static class Program
    {
        private const string ShowEventName = "Local\\FanCurveTrayShow";

        [STAThread]
        private static void Main(string[] args)
        {
            bool showWindow = args.Length > 0 && args[0] == "--open";
            using (EventWaitHandle showEvent = new EventWaitHandle(
                false, EventResetMode.ManualReset, ShowEventName))
            {
                bool createdNew;
                using (Mutex mutex = new Mutex(true, "Local\\FanCurveTray", out createdNew))
                {
                    if (!createdNew)
                    {
                        if (showWindow)
                            showEvent.Set();
                        return;
                    }
                    try
                    {
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                        {
                            Log("UI thread exception: " + e.Exception);
                            MessageBox.Show("风扇曲线界面出错：\r\n" + e.Exception.Message,
                                "风扇曲线", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        };
                        AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                        {
                            Log("Unhandled exception: " + e.ExceptionObject);
                        };
                        Application.Run(new TrayContext(showWindow, showEvent));
                    }
                    catch (Exception ex)
                    {
                        Log("Startup exception: " + ex);
                        MessageBox.Show("风扇托盘程序启动失败：\r\n" + ex.Message,
                            "风扇曲线", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
        }

        internal static string AppDir
        {
            get { return Path.GetDirectoryName(Application.ExecutablePath); }
        }

        internal static void Log(string message)
        {
            try
            {
                string dir = Path.Combine(AppDir, "data");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "tray.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + message + Environment.NewLine);
            }
            catch
            {
            }
        }
    }

    internal sealed class TrayContext : ApplicationContext
    {
        private readonly NotifyIcon _notify;
        private readonly ContextMenuStrip _menu;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _controllerItem;
        private readonly CurveForm _form;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Icon _trayIcon;
        private readonly Icon _trayIconGray;
        private readonly Icon _trayIconRed;
        private bool _controllerRunning;
        private bool _controllerPaused;
        private bool _controllerRequestedPaused;
        private bool _controllerPending;

        public TrayContext(bool showWindow, EventWaitHandle showEvent)
        {
            _trayIcon = LoadTrayIcon("fan.ico", null);
            _trayIconGray = LoadTrayIcon("fan-gray.ico", _trayIcon);
            _trayIconRed = LoadTrayIcon("fan-red.ico", _trayIcon);
            _form = new CurveForm();
            _form.PrepareForShow();
            _form.ControllerSwitchChanged += delegate { UpdateStatus(); };
            _form.Icon = _trayIcon;
            _menu = new ContextMenuStrip();
            _menu.Opening += delegate { UpdateStatus(); };
            ToolStripMenuItem open = new ToolStripMenuItem("调整风扇曲线");
            open.Click += delegate { ShowForm(); };
            _menu.Items.Add(open);

            _statusItem = new ToolStripMenuItem("控制器状态读取中...");
            _statusItem.Enabled = false;
            _menu.Items.Add(_statusItem);

            ToolStripMenuItem refresh = new ToolStripMenuItem("刷新状态");
            refresh.Click += delegate { UpdateStatus(); };
            _menu.Items.Add(refresh);
            _menu.Items.Add(new ToolStripSeparator());

            _controllerItem = new ToolStripMenuItem("控制器开关");
            _controllerItem.Enabled = false;
            _controllerItem.Click += delegate { ToggleControllerFromMenu(); };
            _menu.Items.Add(_controllerItem);

            _notify = new NotifyIcon();
            _notify.Icon = _trayIcon;
            _notify.Text = "风扇曲线";
            _notify.ContextMenuStrip = _menu;
            _notify.Visible = true;
            _notify.MouseClick += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                    ToggleControllerFromMenu();
            };

            _timer = new System.Windows.Forms.Timer();
            _timer.Interval = 500;
            _timer.Tick += delegate { UpdateStatus(); };
            _timer.Start();
            UpdateStatus();

            Thread showThread = new Thread(delegate()
            {
                while (true)
                {
                    try
                    {
                        if (!showEvent.WaitOne())
                            continue;
                        showEvent.Reset();
                        if (_form != null && !_form.IsDisposed)
                            _form.BeginInvoke(new Action(ShowForm));
                    }
                    catch
                    {
                        break;
                    }
                }
            });
            showThread.IsBackground = true;
            showThread.Start();

            if (showWindow)
                ShowForm();
        }

        private static Icon LoadTrayIcon(string fileName, Icon fallback)
        {
            try
            {
                string iconPath = Path.Combine(Program.AppDir, fileName);
                if (File.Exists(iconPath))
                    return new Icon(iconPath);
                if (fallback != null)
                    return fallback;
                Icon embedded = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (embedded != null)
                    return embedded;
            }
            catch
            {
            }
            return fallback ?? SystemIcons.Application;
        }

        private void ShowForm()
        {
            if (_form == null || _form.IsDisposed)
                return;
            if (!_form.Visible)
                _form.Show();
            if (_form.WindowState == FormWindowState.Minimized)
                _form.WindowState = FormWindowState.Normal;
            _form.Activate();
            _form.BringToFront();
        }

        private void UpdateStatus()
        {
            try
            {
                bool running = Process.GetProcessesByName("GpuFanController").Length > 0;
                string dataDir = Path.Combine(Program.AppDir, "data");
                bool requestedPaused = File.Exists(Path.Combine(dataDir, "paused.flag"));
                if (!running)
                {
                    ApplyControllerVisuals(false, false, requestedPaused, false);
                    _statusItem.Text = "控制器未运行（当前由 EC 自动控制）";
                    _notify.Text = "风扇曲线 - 控制器未运行";
                    _form.SyncControllerState(false, requestedPaused, false);
                    return;
                }

                string statusFile = Path.Combine(dataDir, "status.txt");
                if (!File.Exists(statusFile))
                {
                    ApplyControllerVisuals(true, requestedPaused, requestedPaused, false);
                    _statusItem.Text = "控制器运行中（等待状态文件）";
                    _notify.Text = "风扇曲线";
                    _form.SyncControllerState(true, requestedPaused, false);
                    return;
                }

                string text = ReadStatusFile(statusFile);
                Dictionary<string, string> values = ParseStatus(text);
                string cpuTemp = Value(values, "cpu_temp_c");
                string cpuDuty = Value(values, "cpu_duty_percent");
                string gpuTemp = Value(values, "gpu_temp_c");
                string gpuDuty = Value(values, "gpu_duty_percent");
                bool paused = string.Equals(Value(values, "paused"), "True",
                    StringComparison.OrdinalIgnoreCase);
                bool pending = paused != requestedPaused;
                ApplyControllerVisuals(true, paused, requestedPaused, pending);
                _form.SyncControllerState(true, requestedPaused, pending);
                if (pending)
                {
                    _statusItem.Text = "正在切换控制器... | CPU " + cpuTemp + "°C | GPU " + gpuTemp + "°C";
                    _notify.Text = "风扇曲线 - 正在切换控制器...";
                }
                else if (paused)
                {
                    _statusItem.Text = "已暂停（EC自动） | CPU " + cpuTemp + "°C | GPU " + gpuTemp + "°C";
                    _notify.Text = "风扇曲线 - 已暂停（EC自动）";
                }
                else
                {
                    _statusItem.Text = "运行中 | CPU " + cpuTemp + "°C " + cpuDuty + "% | GPU " +
                                       gpuTemp + "°C " + gpuDuty + "%";
                    _notify.Text = "CPU " + cpuTemp + "C " + cpuDuty + "% | GPU " + gpuTemp + "C " + gpuDuty + "%";
                }
            }
            catch (Exception ex)
            {
                Program.Log("UpdateStatus: " + ex.Message);
            }
        }

        private void ApplyControllerVisuals(bool running, bool paused, bool requestedPaused, bool pending)
        {
            _controllerRunning = running;
            _controllerPaused = running && paused;
            _controllerRequestedPaused = requestedPaused;
            _controllerPending = running && pending;
            _controllerItem.Enabled = running;
            _controllerItem.Checked = running && !requestedPaused;
            Icon icon;
            if (!running)
                icon = _trayIconGray;
            else if (pending)
                icon = _trayIconRed;
            else if (paused)
                icon = _trayIconGray;
            else
                icon = _trayIcon;
            _notify.Icon = icon;
            _form.Icon = icon;
        }

        private void ToggleControllerFromMenu()
        {
            if (!_controllerRunning)
                return;
            try
            {
                string dataDir = Path.Combine(Program.AppDir, "data");
                Directory.CreateDirectory(dataDir);
                string pausePath = Path.Combine(dataDir, "paused.flag");
                bool targetPaused = !File.Exists(pausePath);
                if (targetPaused)
                    File.WriteAllText(pausePath, "paused");
                else
                    File.Delete(pausePath);
                UpdateStatus();
            }
            catch (Exception ex)
            {
                Program.Log("ToggleControllerFromMenu: " + ex);
                MessageBox.Show("切换控制器失败：\r\n" + ex.Message, "风扇曲线",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string ReadStatusFile(string path)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete))
            using (StreamReader reader = new StreamReader(stream))
            {
                return reader.ReadToEnd();
            }
        }

        private static string Value(Dictionary<string, string> values, string key)
        {
            string value;
            if (values.TryGetValue(key, out value) && value.Length > 0)
                return value;
            return "?";
        }

        private static Dictionary<string, string> ParseStatus(string text)
        {
            Dictionary<string, string> values = new Dictionary<string, string>();
            string[] parts = text.Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string part in parts)
            {
                int eq = part.IndexOf('=');
                if (eq > 0 && eq < part.Length - 1)
                    values[part.Substring(0, eq)] = part.Substring(eq + 1);
            }
            return values;
        }

        private void ExitApplication()
        {
            _timer.Stop();
            _notify.Visible = false;
            _notify.Dispose();
            _form.CloseForExit();
            _trayIcon.Dispose();
            if (!ReferenceEquals(_trayIconGray, _trayIcon))
                _trayIconGray.Dispose();
            if (!ReferenceEquals(_trayIconRed, _trayIcon))
                _trayIconRed.Dispose();
            ExitThread();
        }
    }

    internal sealed class CurveForm : Form
    {
        private readonly string _appDir;
        private readonly string _configPath;
        private readonly Label _statusLabel;
        private readonly NumericUpDown _minPercentBox;
        private readonly NumericUpDown _upStepBox;
        private readonly NumericUpDown _downStepBox;
        private readonly NumericUpDown _cpuForceBox;
        private readonly NumericUpDown _gpuForceBox;
        private readonly CurveEditor _cpuEditor;
        private readonly CurveEditor _gpuEditor;
        private readonly CheckBox _controllerSwitch;
        private FanControlConfig _config;
        private bool _allowClose;
        private bool _updatingControllerSwitch;
        private bool _controllerSyncInitialized;
        private bool _syncedControllerRunning;
        private bool _syncedControllerPaused;
        private bool _syncedControllerPending;

        public event Action ControllerSwitchChanged;

        public void PrepareForShow()
        {
            if (Handle == IntPtr.Zero)
                return;
        }

        public CurveForm()
        {
            _appDir = Program.AppDir;
            _configPath = Path.Combine(_appDir, "fan-curves.ini");

            Text = "风扇曲线设置";
            ClientSize = new Size(920, 720);
            MinimumSize = new Size(760, 620);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            Icon = SystemIcons.Application;

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 112f));

            TabControl tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            TabPage cpuPage = new TabPage("CPU 风扇");
            TabPage gpuPage = new TabPage("GPU 风扇");
            _cpuEditor = new CurveEditor("CPU 风扇", Color.FromArgb(220, 70, 50));
            _gpuEditor = new CurveEditor("GPU 风扇", Color.FromArgb(0, 120, 215));
            _cpuEditor.Dock = DockStyle.Fill;
            _gpuEditor.Dock = DockStyle.Fill;
            cpuPage.Controls.Add(_cpuEditor);
            gpuPage.Controls.Add(_gpuEditor);
            tabs.TabPages.Add(cpuPage);
            tabs.TabPages.Add(gpuPage);

            TableLayoutPanel footer = new TableLayoutPanel();
            footer.Dock = DockStyle.Fill;
            footer.ColumnCount = 1;
            footer.RowCount = 2;
            footer.RowStyles.Add(new RowStyle(SizeType.Absolute, 40f));
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            footer.Padding = new Padding(4);

            FlowLayoutPanel safety = new FlowLayoutPanel();
            safety.Dock = DockStyle.Fill;
            safety.WrapContents = false;
            safety.FlowDirection = FlowDirection.LeftToRight;
            _minPercentBox = MakeNumeric(0, 100, 60);
            _upStepBox = MakeNumeric(1, 100, 55);
            _downStepBox = MakeNumeric(1, 100, 55);
            _cpuForceBox = MakeNumeric(60, 110, 55);
            _gpuForceBox = MakeNumeric(60, 110, 55);
            safety.Controls.Add(MakeLabel("最低%:"));
            safety.Controls.Add(_minPercentBox);
            safety.Controls.Add(MakeLabel("上升%/秒:"));
            safety.Controls.Add(_upStepBox);
            safety.Controls.Add(MakeLabel("下降%/秒:"));
            safety.Controls.Add(_downStepBox);
            safety.Controls.Add(MakeLabel("CPU 满速温度(°C):"));
            safety.Controls.Add(_cpuForceBox);
            safety.Controls.Add(MakeLabel("GPU 满速温度(°C):"));
            safety.Controls.Add(_gpuForceBox);
            _cpuForceBox.ValueChanged += delegate { UpdateChartRanges(); };
            _gpuForceBox.ValueChanged += delegate { UpdateChartRanges(); };

            FlowLayoutPanel buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Fill;
            buttons.WrapContents = false;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            Button apply = new Button();
            apply.Text = "应用（立即生效）";
            apply.AutoSize = true;
            apply.Click += delegate { ApplyConfig(); };
            Button reload = new Button();
            reload.Text = "重新载入";
            reload.AutoSize = true;
            reload.Click += delegate { LoadConfig(); };
            Button close = new Button();
            close.Text = "关闭";
            close.AutoSize = true;
            close.Click += delegate { Hide(); };
            _statusLabel = new Label();
            _statusLabel.AutoSize = true;
            _statusLabel.Text = "修改后点击应用，控制器会在约 1 秒内热加载，无需停止。";
            _statusLabel.Padding = new Padding(8, 6, 0, 0);
            buttons.Controls.Add(apply);
            buttons.Controls.Add(reload);
            buttons.Controls.Add(close);
            buttons.Controls.Add(_statusLabel);

            footer.Controls.Add(safety, 0, 0);
            footer.Controls.Add(buttons, 0, 1);

            FlowLayoutPanel controllerBar = new FlowLayoutPanel();
            controllerBar.Dock = DockStyle.Fill;
            controllerBar.WrapContents = false;
            controllerBar.FlowDirection = FlowDirection.LeftToRight;
            _controllerSwitch = new CheckBox();
            _controllerSwitch.AutoSize = true;
            _controllerSwitch.Text = "控制器：开启";
            _controllerSwitch.Checked = true;
            _controllerSwitch.CheckedChanged += delegate { OnControllerSwitchChanged(); };
            Label switchHint = new Label();
            switchHint.AutoSize = true;
            switchHint.Text = "关闭后交回 EC 自动控制（控制器进程保留）";
            switchHint.ForeColor = Color.FromArgb(100, 100, 100);
            switchHint.Padding = new Padding(8, 6, 0, 0);
            controllerBar.Controls.Add(_controllerSwitch);
            controllerBar.Controls.Add(switchHint);

            root.Controls.Add(controllerBar, 0, 0);
            root.Controls.Add(tabs, 0, 1);
            root.Controls.Add(footer, 0, 2);
            Controls.Add(root);

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    Hide();
                }
            };

            LoadConfig();
            _updatingControllerSwitch = true;
            _controllerSwitch.Checked = !File.Exists(Path.Combine(_appDir, "data", "paused.flag"));
            _updatingControllerSwitch = false;
            UpdateControllerSwitchText();
        }

        private static NumericUpDown MakeNumeric(int min, int max, int width)
        {
            NumericUpDown box = new NumericUpDown();
            box.Minimum = min;
            box.Maximum = max;
            box.DecimalPlaces = 0;
            box.Width = width;
            box.Increment = 1;
            return box;
        }

        private static Label MakeLabel(string text)
        {
            Label label = new Label();
            label.Text = text;
            label.AutoSize = true;
            label.Padding = new Padding(4, 6, 0, 0);
            return label;
        }

        private void LoadConfig()
        {
            string error;
            FanControlConfig config = FanControlConfig.Load(_configPath, out error);
            if (config == null)
            {
                MessageBox.Show(this, "配置文件无效，未载入：\r\n" + error,
                    "风扇曲线", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _config = config;
            _cpuEditor.SetCurve(_config.Cpu);
            _gpuEditor.SetCurve(_config.Gpu);
            SetNumeric(_minPercentBox, _config.MinPercent);
            SetNumeric(_upStepBox, _config.UpStepPercent);
            SetNumeric(_downStepBox, _config.DownStepPercent);
            SetNumeric(_cpuForceBox, (int)Math.Round(_config.CpuForce100Temp));
            SetNumeric(_gpuForceBox, (int)Math.Round(_config.GpuForce100Temp));
            UpdateChartRanges();
            _statusLabel.Text = "已载入 " + _configPath;
        }

        private void OnControllerSwitchChanged()
        {
            if (_updatingControllerSwitch)
                return;
            UpdateControllerSwitchText();
            try
            {
                string dataDir = Path.Combine(_appDir, "data");
                Directory.CreateDirectory(dataDir);
                string pausePath = Path.Combine(dataDir, "paused.flag");
                if (_controllerSwitch.Checked)
                {
                    if (File.Exists(pausePath))
                        File.Delete(pausePath);
                    _statusLabel.Text = "正在恢复控制器...";
                }
                else
                {
                    File.WriteAllText(pausePath, "paused");
                    _statusLabel.Text = "正在暂停控制器，交回 EC 自动控制...";
                }
                if (ControllerSwitchChanged != null)
                    ControllerSwitchChanged();
            }
            catch (Exception ex)
            {
                _updatingControllerSwitch = true;
                _controllerSwitch.Checked = !_controllerSwitch.Checked;
                _updatingControllerSwitch = false;
                UpdateControllerSwitchText();
                MessageBox.Show(this, "切换控制器失败：\r\n" + ex.Message, "风扇曲线",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateControllerSwitchText()
        {
            _controllerSwitch.Text = _controllerSwitch.Checked
                ? "控制器：开启"
                : "控制器：关闭（EC自动）";
        }

        public void SyncControllerState(bool running, bool requestedPaused, bool pending)
        {
            bool changed = !_controllerSyncInitialized ||
                           running != _syncedControllerRunning ||
                           (running && (requestedPaused != _syncedControllerPaused ||
                                        pending != _syncedControllerPending));
            _updatingControllerSwitch = true;
            try
            {
                if (!running)
                {
                    _controllerSwitch.Enabled = false;
                    _controllerSwitch.Checked = false;
                    _controllerSwitch.Text = "控制器：未运行";
                }
                else
                {
                    _controllerSwitch.Enabled = true;
                    _controllerSwitch.Checked = !requestedPaused;
                    _controllerSwitch.Text = requestedPaused ? "控制器：关闭（EC自动）" : "控制器：开启";
                }
            }
            finally
            {
                _updatingControllerSwitch = false;
                _controllerSyncInitialized = true;
                _syncedControllerRunning = running;
                _syncedControllerPaused = running && requestedPaused;
                _syncedControllerPending = running && pending;
            }

            if (changed)
            {
                if (!running)
                    _statusLabel.Text = "控制器未运行（当前由 EC 自动控制）。";
                else if (pending)
                    _statusLabel.Text = "正在切换控制器...";
                else if (requestedPaused)
                    _statusLabel.Text = "控制器已暂停（EC 自动控制）。";
                else
                    _statusLabel.Text = "控制器已开启。";
            }
        }

        private static void SetNumeric(NumericUpDown box, int value)
        {
            if (value < box.Minimum)
                value = (int)box.Minimum;
            if (value > box.Maximum)
                value = (int)box.Maximum;
            box.Value = value;
        }

        private void UpdateChartRanges()
        {
            if (_cpuEditor == null || _gpuEditor == null)
                return;
            _cpuEditor.SetXAxisBounds(30.0, (double)_cpuForceBox.Value);
            _gpuEditor.SetXAxisBounds(30.0, (double)_gpuForceBox.Value);
        }

        private string BuildConfigText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("# Fan controller configuration (developed for ASUS TUF FX608LM)");
            sb.AppendLine("# Edited from the tray editor. The controller hot-reloads this file.");
            sb.AppendLine("# Curve format: temperature_C = PWM duty percent. 0% allows the fan to stop.");
            sb.AppendLine("# up/down step: maximum PWM duty change per second (percent points/sec).");
            sb.AppendLine("# cpu_force_100 / gpu_force_100 are TEMPERATURE thresholds in C;");
            sb.AppendLine("# the curve's right endpoint is automatically 100% at that temperature,");
            sb.AppendLine("# interpolating from the previous point. At/above it the target stays 100%.");
            sb.AppendLine("# They are not 100 degrees C.");
            sb.AppendLine();
            sb.AppendLine("[Cpu]");
            foreach (FanCurvePoint point in _config.Cpu.Points)
            {
                sb.AppendLine(point.Temperature.ToString("0.##", CultureInfo.InvariantCulture) + "=" +
                              point.DutyPercent.ToString(CultureInfo.InvariantCulture));
            }
            sb.AppendLine();
            sb.AppendLine("[Gpu]");
            foreach (FanCurvePoint point in _config.Gpu.Points)
            {
                sb.AppendLine(point.Temperature.ToString("0.##", CultureInfo.InvariantCulture) + "=" +
                              point.DutyPercent.ToString(CultureInfo.InvariantCulture));
            }
            sb.AppendLine();
            sb.AppendLine("[Safety]");
            sb.AppendLine("min_percent=" + _config.MinPercent.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("up_step_percent=" + _config.UpStepPercent.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("down_step_percent=" + _config.DownStepPercent.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("cpu_force_100=" + _config.CpuForce100Temp.ToString("0.##", CultureInfo.InvariantCulture));
            sb.AppendLine("gpu_force_100=" + _config.GpuForce100Temp.ToString("0.##", CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        private void ApplyConfig()
        {
            if (_config == null)
            {
                MessageBox.Show(this, "尚未载入有效配置。", "风扇曲线",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _config.MinPercent = (int)_minPercentBox.Value;
            _config.UpStepPercent = (int)_upStepBox.Value;
            _config.DownStepPercent = (int)_downStepBox.Value;
            _config.CpuForce100Temp = (double)_cpuForceBox.Value;
            _config.GpuForce100Temp = (double)_gpuForceBox.Value;

            string text = BuildConfigText();
            string tempPath = _configPath + ".tmp";
            try
            {
                File.WriteAllText(tempPath, text, new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "写入临时配置失败：\r\n" + ex.Message, "风扇曲线",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            string error;
            FanControlConfig check = FanControlConfig.Load(tempPath, out error);
            if (check == null)
            {
                TryDelete(tempPath);
                MessageBox.Show(this, "配置未通过校验，未应用：\r\n" + error, "风扇曲线",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            bool replaced = false;
            Exception lastError = null;
            for (int attempt = 0; attempt < 12 && !replaced; attempt++)
            {
                try
                {
                    if (File.Exists(_configPath))
                        File.Replace(tempPath, _configPath, null);
                    else
                        File.Move(tempPath, _configPath);
                    replaced = true;
                }
                catch (IOException ex)
                {
                    lastError = ex;
                    System.Threading.Thread.Sleep(80);
                }
                catch (UnauthorizedAccessException ex)
                {
                    lastError = ex;
                    System.Threading.Thread.Sleep(80);
                }
            }
            if (!replaced)
            {
                try
                {
                    File.Copy(tempPath, _configPath, true);
                    TryDelete(tempPath);
                    replaced = true;
                }
                catch (Exception ex)
                {
                    lastError = ex;
                }
            }
            if (!replaced)
            {
                TryDelete(tempPath);
                MessageBox.Show(this, "写入配置文件失败：\r\n" +
                    (lastError == null ? "未知错误" : lastError.Message), "风扇曲线",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            _statusLabel.Text = "已应用；控制器会在约 1 秒内热加载。";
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

        public void CloseForExit()
        {
            _allowClose = true;
            if (!IsDisposed)
                Close();
        }
    }

    internal sealed class CurveEditor : UserControl
    {
        private readonly CurveCanvas _canvas;
        private readonly NumericUpDown _tempBox;
        private readonly NumericUpDown _dutyBox;
        private readonly Button _deleteButton;
        private FanCurve _curve;
        private bool _syncing;

        public CurveEditor(string title, Color color)
        {
            Dock = DockStyle.Fill;
            BackColor = Color.White;
            _canvas = new CurveCanvas(color);
            _canvas.Dock = DockStyle.Fill;
            _canvas.SelectionChanged += delegate { SyncBoxes(); };
            _canvas.PointChanged += delegate { SyncBoxes(); };

            _tempBox = new NumericUpDown();
            _tempBox.Minimum = 30;
            _tempBox.Maximum = 100;
            _tempBox.DecimalPlaces = 0;
            _tempBox.Width = 64;
            _tempBox.Enabled = false;
            _tempBox.ValueChanged += delegate
            {
                if (_syncing) return;
                PushSelectedBoxValues();
            };

            _dutyBox = new NumericUpDown();
            _dutyBox.Minimum = 0;
            _dutyBox.Maximum = 100;
            _dutyBox.DecimalPlaces = 0;
            _dutyBox.Width = 64;
            _dutyBox.Enabled = false;
            _dutyBox.ValueChanged += delegate
            {
                if (_syncing) return;
                PushSelectedBoxValues();
            };

            _deleteButton = new Button();
            _deleteButton.AutoSize = true;
            _deleteButton.Text = "删除选中点";
            _deleteButton.Enabled = false;
            _deleteButton.Click += delegate
            {
                string message;
                if (!_canvas.DeleteSelected(out message) && !string.IsNullOrEmpty(message))
                    MessageBox.Show(message, "风扇曲线", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            Label titleLabel = new Label();
            titleLabel.Text = title + "（点击曲线添加节点；拖动调整；0% = 允许停转；右端满速温度自动为 100% 端点）";
            titleLabel.Dock = DockStyle.Fill;
            titleLabel.TextAlign = ContentAlignment.MiddleLeft;
            titleLabel.Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
            titleLabel.Padding = new Padding(4, 0, 0, 0);

            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));

            FlowLayoutPanel bottom = new FlowLayoutPanel();
            bottom.Dock = DockStyle.Fill;
            bottom.WrapContents = false;
            bottom.FlowDirection = FlowDirection.LeftToRight;
            Label tempLabel = new Label();
            tempLabel.Text = "选中点：温度";
            tempLabel.AutoSize = true;
            tempLabel.Padding = new Padding(4, 8, 0, 0);
            Label dutyLabel = new Label();
            dutyLabel.Text = "占空比";
            dutyLabel.AutoSize = true;
            dutyLabel.Padding = new Padding(4, 8, 0, 0);
            Label suffix = new Label();
            suffix.Text = "%";
            suffix.AutoSize = true;
            suffix.Padding = new Padding(0, 8, 0, 0);
            bottom.Controls.Add(tempLabel);
            bottom.Controls.Add(_tempBox);
            bottom.Controls.Add(dutyLabel);
            bottom.Controls.Add(_dutyBox);
            bottom.Controls.Add(suffix);
            bottom.Controls.Add(_deleteButton);

            root.Controls.Add(titleLabel, 0, 0);
            root.Controls.Add(_canvas, 0, 1);
            root.Controls.Add(bottom, 0, 2);
            Controls.Add(root);
        }

        public FanCurve Curve
        {
            get { return _curve; }
        }

        public void SetCurve(FanCurve curve)
        {
            _curve = curve;
            _canvas.SetCurve(curve);
            SyncBoxes();
        }

        public void SetXAxisBounds(double min, double max)
        {
            int minTemp = (int)Math.Ceiling(min);
            int maxTemp = (int)Math.Floor(max) - 1;
            if (maxTemp < minTemp)
                maxTemp = minTemp;
            _syncing = true;
            _tempBox.Minimum = minTemp;
            _tempBox.Maximum = maxTemp;
            _syncing = false;
            _canvas.SetXAxisBounds(min, max);
            SyncBoxes();
        }

        private void SyncBoxes()
        {
            _syncing = true;
            int index = _canvas.SelectedIndex;
            bool hasSelection = _curve != null && index >= 0 && index < _curve.Points.Count;
            _tempBox.Enabled = hasSelection;
            _dutyBox.Enabled = hasSelection;
            _deleteButton.Enabled = hasSelection;
            if (hasSelection)
            {
                FanCurvePoint point = _curve.Points[index];
                _tempBox.Value = ClampValue((int)Math.Round(point.Temperature),
                    (int)_tempBox.Minimum, (int)_tempBox.Maximum);
                _dutyBox.Value = ClampValue(point.DutyPercent, 0, 100);
            }
            _syncing = false;
        }

        private void PushSelectedBoxValues()
        {
            if (_curve == null)
                return;
            _canvas.SetSelectedPoint((int)_tempBox.Value, (int)_dutyBox.Value);
        }

        private static int ClampValue(int value, int min, int max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    internal sealed class CurveCanvas : Panel
    {
        private readonly Color _lineColor;
        private FanCurve _curve;
        private int _selected = -1;
        private bool _dragging;
        private double _xMin = 30.0;
        private double _xMax = 100.0;

        public event EventHandler SelectionChanged;
        public event EventHandler PointChanged;

        public CurveCanvas(Color lineColor)
        {
            _lineColor = lineColor;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.White;
            Cursor = Cursors.Cross;
        }

        public int SelectedIndex
        {
            get { return _selected; }
        }

        public FanCurve Curve
        {
            get { return _curve; }
        }

        public void SetCurve(FanCurve curve)
        {
            _curve = curve;
            _selected = FindFirstVisibleIndex();
            Invalidate();
            OnSelectionChanged();
        }

        public void SetXAxisBounds(double min, double max)
        {
            if (max <= min + 1.0)
                max = min + 2.0;
            _xMin = min;
            _xMax = max;
            if (_curve != null && _selected >= 0 && _selected < _curve.Points.Count &&
                !IsVisible(_curve.Points[_selected]))
            {
                _selected = FindFirstVisibleIndex();
            }
            Invalidate();
            OnSelectionChanged();
        }

        private bool IsVisible(FanCurvePoint point)
        {
            return point != null &&
                   point.Temperature >= _xMin - 0.0001 &&
                   point.Temperature < _xMax - 0.0001;
        }

        private int CountPointsBelowMax()
        {
            if (_curve == null)
                return 0;
            int count = 0;
            while (count < _curve.Points.Count &&
                   _curve.Points[count].Temperature < _xMax - 0.0001)
            {
                count++;
            }
            return count;
        }

        private int FindFirstVisibleIndex()
        {
            if (_curve == null)
                return -1;
            for (int i = 0; i < _curve.Points.Count; i++)
            {
                if (IsVisible(_curve.Points[i]))
                    return i;
            }
            return -1;
        }

        private Rectangle PlotRectangle()
        {
            int left = 46;
            int top = 24;
            int right = 18;
            int bottom = 30;
            int w = Math.Max(40, ClientSize.Width - left - right);
            int h = Math.Max(40, ClientSize.Height - top - bottom);
            return new Rectangle(left, top, w, h);
        }

        private PointF DataToPixel(double temperature, double duty, Rectangle plot)
        {
            double range = _xMax - _xMin;
            if (range < 0.001)
                range = 1.0;
            float x = plot.Left + (float)((temperature - _xMin) / range * plot.Width);
            float y = plot.Bottom - (float)(duty / 100.0 * plot.Height);
            return new PointF(x, y);
        }

        private void PixelToData(int x, int y, Rectangle plot, out int temperature, out int duty)
        {
            double range = _xMax - _xMin;
            if (range < 0.001)
                range = 1.0;
            double t = _xMin + (x - plot.Left) * range / plot.Width;
            double d = (plot.Bottom - y) * 100.0 / plot.Height;
            temperature = (int)Math.Round(t);
            duty = (int)Math.Round(d);
            if (temperature < (int)Math.Ceiling(_xMin)) temperature = (int)Math.Ceiling(_xMin);
            if (temperature > (int)Math.Floor(_xMax)) temperature = (int)Math.Floor(_xMax);
            if (duty < 0) duty = 0;
            if (duty > 100) duty = 100;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle plot = PlotRectangle();
            using (Font font = new Font("Segoe UI", 8f))
            using (SolidBrush labelBrush = new SolidBrush(Color.FromArgb(80, 80, 80)))
            using (Pen gridPen = new Pen(Color.FromArgb(225, 225, 225)))
            using (Pen axisPen = new Pen(Color.FromArgb(160, 160, 160)))
            using (StringFormat centerFormat = new StringFormat())
            {
                centerFormat.Alignment = StringAlignment.Center;
                centerFormat.LineAlignment = StringAlignment.Near;

                double firstGrid = Math.Ceiling(_xMin / 10.0) * 10.0;
                for (double temp = firstGrid; temp < _xMax - 0.001; temp += 10.0)
                {
                    if (temp <= _xMin + 0.001)
                        continue;
                    float x = DataToPixel(temp, 0, plot).X;
                    g.DrawLine(gridPen, x, plot.Top, x, plot.Bottom);
                }
                foreach (double temp in BuildXLabels(plot))
                {
                    float x = DataToPixel(temp, 0, plot).X;
                    g.DrawString(temp.ToString("0", CultureInfo.InvariantCulture), font, labelBrush,
                        x, plot.Bottom + 4, centerFormat);
                }

                for (int duty = 0; duty <= 100; duty += 20)
                {
                    int y = plot.Bottom - (int)Math.Round(plot.Height * duty / 100.0);
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    g.DrawString(duty + "%", font, labelBrush, 4, y - 8);
                }
                g.DrawRectangle(axisPen, plot.Left, plot.Top, plot.Width, plot.Height);
                g.DrawString("温度 °C", font, labelBrush, plot.Left + plot.Width / 2 - 20, plot.Bottom + 16);

                if (_curve != null && _curve.Points.Count > 0)
                {
                    int belowCount = CountPointsBelowMax();
                    List<PointF> line = new List<PointF>();
                    if (belowCount == 0)
                    {
                        line.Add(DataToPixel(_xMin, 100.0, plot));
                        line.Add(DataToPixel(_xMax, 100.0, plot));
                    }
                    else
                    {
                        if (_curve.Points[0].Temperature > _xMin)
                            line.Add(DataToPixel(_xMin, _curve.Points[0].DutyPercent, plot));
                        for (int i = 0; i < belowCount; i++)
                            line.Add(DataToPixel(_curve.Points[i].Temperature, _curve.Points[i].DutyPercent, plot));
                        line.Add(DataToPixel(_xMax, 100.0, plot));
                    }

                    GraphicsState state = g.Save();
                    g.SetClip(plot);
                    using (Pen curvePen = new Pen(_lineColor, 2.2f))
                        g.DrawLines(curvePen, line.ToArray());
                    g.Restore(state);

                    // The right endpoint is an automatic fixed 100% point.
                    PointF endpoint = DataToPixel(_xMax, 100.0, plot);
                    using (SolidBrush autoFill = new SolidBrush(Color.FromArgb(210, 120, 0)))
                    using (Pen autoBorder = new Pen(Color.White, 1.5f))
                    {
                        float radius = 4.5f;
                        g.FillEllipse(autoFill, endpoint.X - radius, endpoint.Y - radius,
                            radius * 2, radius * 2);
                        g.DrawEllipse(autoBorder, endpoint.X - radius, endpoint.Y - radius,
                            radius * 2, radius * 2);
                    }

                    for (int i = 0; i < _curve.Points.Count; i++)
                    {
                        if (!IsVisible(_curve.Points[i]))
                            continue;
                        FanCurvePoint p = _curve.Points[i];
                        PointF pt = DataToPixel(p.Temperature, p.DutyPercent, plot);
                        float radius = (i == _selected) ? 6.5f : 4.5f;
                        using (SolidBrush fill = new SolidBrush(i == _selected ? Color.Gold : _lineColor))
                        using (Pen border = new Pen(Color.White, 1.5f))
                        {
                            g.FillEllipse(fill, pt.X - radius, pt.Y - radius, radius * 2, radius * 2);
                            g.DrawEllipse(border, pt.X - radius, pt.Y - radius, radius * 2, radius * 2);
                        }
                    }
                }
            }
        }

        private List<double> BuildXLabels(Rectangle plot)
        {
            List<double> labels = new List<double>();
            labels.Add(_xMin);
            double start = Math.Ceiling((_xMin + 0.001) / 20.0) * 20.0;
            for (double temp = start; temp < _xMax - 0.001; temp += 20.0)
            {
                if (temp <= _xMin + 0.001)
                    continue;
                labels.Add(temp);
            }
            float maxX = DataToPixel(_xMax, 0, plot).X;
            while (labels.Count > 1)
            {
                float lastX = DataToPixel(labels[labels.Count - 1], 0, plot).X;
                if (maxX - lastX < 30f)
                    labels.RemoveAt(labels.Count - 1);
                else
                    break;
            }
            labels.Add(_xMax);
            return labels;
        }

        private double EvaluateCurve(double temperature)
        {
            if (_curve == null || _curve.Points.Count == 0)
                return 0;
            if (temperature >= _xMax - 0.0001)
                return 100.0;

            int belowCount = CountPointsBelowMax();
            if (belowCount == 0)
                return 100.0;

            List<FanCurvePoint> points = _curve.Points;
            if (temperature <= points[0].Temperature)
                return points[0].DutyPercent;

            for (int i = 0; i < belowCount; i++)
            {
                double nextTemp = i + 1 < belowCount
                    ? points[i + 1].Temperature
                    : _xMax;
                double nextDuty = i + 1 < belowCount
                    ? points[i + 1].DutyPercent
                    : 100.0;
                if (temperature <= nextTemp)
                {
                    double span = nextTemp - points[i].Temperature;
                    if (span <= 0.0001)
                        return points[i].DutyPercent;
                    double ratio = (temperature - points[i].Temperature) / span;
                    return points[i].DutyPercent +
                           ratio * (nextDuty - points[i].DutyPercent);
                }
            }
            return 100.0;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left)
                return;
            int index = FindNearestPoint(e.X, e.Y);
            if (index >= 0)
            {
                _selected = index;
                _dragging = true;
                Invalidate();
                OnSelectionChanged();
                return;
            }
            string message;
            if (TryAddPointAtCurve(e.X, e.Y, out message))
            {
                _dragging = true;
                return;
            }
            if (!string.IsNullOrEmpty(message))
            {
                MessageBox.Show(message, "风扇曲线", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _selected = -1;
            _dragging = false;
            Invalidate();
            OnSelectionChanged();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging || e.Button != MouseButtons.Left || _curve == null || _selected < 0)
                return;
            Rectangle plot = PlotRectangle();
            int temp;
            int duty;
            PixelToData(e.X, e.Y, plot, out temp, out duty);
            SetSelectedPointInternal(temp, duty, true);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
        }

        public void SetSelectedPoint(int temperature, int duty)
        {
            if (_curve == null || _selected < 0)
                return;
            bool changed = SetSelectedPointInternal(temperature, duty, false);
            if (changed)
            {
                Invalidate();
                OnPointChanged();
            }
        }

        private bool SetSelectedPointInternal(int temperature, int duty, bool notify)
        {
            if (_curve == null || _selected < 0 || _selected >= _curve.Points.Count)
                return false;
            int boundMin = (int)Math.Ceiling(_xMin);
            int boundMax = (int)Math.Floor(_xMax) - 1;
            int minTemp = _selected == 0
                ? boundMin
                : (int)Math.Ceiling(_curve.Points[_selected - 1].Temperature) + 1;
            int maxTemp = _selected == _curve.Points.Count - 1
                ? boundMax
                : (int)Math.Floor(_curve.Points[_selected + 1].Temperature) - 1;
            if (minTemp < boundMin) minTemp = boundMin;
            if (maxTemp > boundMax) maxTemp = boundMax;
            int minDuty = _selected == 0 ? 0 : _curve.Points[_selected - 1].DutyPercent;
            int maxDuty = _selected == _curve.Points.Count - 1 ? 100 : _curve.Points[_selected + 1].DutyPercent;
            if (minTemp > maxTemp || minDuty > maxDuty)
                return false;
            if (temperature < minTemp) temperature = minTemp;
            if (temperature > maxTemp) temperature = maxTemp;
            if (duty < minDuty) duty = minDuty;
            if (duty > maxDuty) duty = maxDuty;
            FanCurvePoint point = _curve.Points[_selected];
            if ((int)Math.Round(point.Temperature) == temperature && point.DutyPercent == duty)
                return false;
            point.Temperature = temperature;
            point.DutyPercent = duty;
            if (notify)
            {
                Invalidate();
                OnPointChanged();
            }
            return true;
        }

        private int FindNearestPoint(int x, int y)
        {
            if (_curve == null || _curve.Points.Count == 0)
                return -1;
            Rectangle plot = PlotRectangle();
            int best = -1;
            float bestDist = 10f * 10f;
            for (int i = 0; i < _curve.Points.Count; i++)
            {
                if (!IsVisible(_curve.Points[i]))
                    continue;
                PointF pt = DataToPixel(_curve.Points[i].Temperature, _curve.Points[i].DutyPercent, plot);
                float dx = pt.X - x;
                float dy = pt.Y - y;
                float dist = dx * dx + dy * dy;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = i;
                }
            }
            return best;
        }

        private bool TryAddPointAtCurve(int mouseX, int mouseY, out string message)
        {
            message = null;
            if (_curve == null || _curve.Points.Count < 2)
                return false;
            Rectangle plot = PlotRectangle();
            if (!plot.Contains(mouseX, mouseY))
                return false;
            double range = _xMax - _xMin;
            if (range < 0.001)
                return false;
            double rawTemp = _xMin + (mouseX - plot.Left) * range / plot.Width;
            if (rawTemp < _xMin) rawTemp = _xMin;
            if (rawTemp > _xMax) rawTemp = _xMax;

            double curveDuty = EvaluateCurve(rawTemp);
            PointF curvePoint = DataToPixel(rawTemp, curveDuty, plot);
            if (Math.Abs(curvePoint.Y - mouseY) > 14.0)
                return false;

            int minTemp = (int)Math.Ceiling(_xMin);
            int maxTemp = (int)Math.Floor(_xMax) - 1;
            int newTemp = (int)Math.Round(rawTemp);
            if (newTemp < minTemp) newTemp = minTemp;
            if (newTemp > maxTemp) newTemp = maxTemp;

            if (_curve.Points.Count >= 32)
            {
                message = "最多只能有 32 个点。";
                return false;
            }

            int nearest = -1;
            double nearestDistance = double.MaxValue;
            for (int i = 0; i < _curve.Points.Count; i++)
            {
                double distance = Math.Abs(_curve.Points[i].Temperature - newTemp);
                if (distance < nearestDistance)
                {
                    nearestDistance = distance;
                    nearest = i;
                }
            }
            if (nearest >= 0 && nearestDistance <= 1.0)
            {
                _selected = nearest;
                Invalidate();
                OnSelectionChanged();
                return true;
            }

            int newDuty = (int)Math.Round(EvaluateCurve(newTemp));
            if (newDuty < 0) newDuty = 0;
            if (newDuty > 100) newDuty = 100;
            int insertIndex = 0;
            while (insertIndex < _curve.Points.Count &&
                   _curve.Points[insertIndex].Temperature < newTemp)
            {
                insertIndex++;
            }
            FanCurvePoint point = new FanCurvePoint();
            point.Temperature = newTemp;
            point.DutyPercent = newDuty;
            _curve.Points.Insert(insertIndex, point);
            _selected = insertIndex;
            Invalidate();
            OnSelectionChanged();
            return true;
        }

        public bool DeleteSelected(out string message)
        {
            message = null;
            if (_curve == null || _selected < 0 || _selected >= _curve.Points.Count)
                return false;
            if (_curve.Points.Count <= 2)
            {
                message = "至少保留两个节点。";
                return false;
            }
            _curve.Points.RemoveAt(_selected);
            _selected = FindFirstVisibleIndex();
            Invalidate();
            OnSelectionChanged();
            return true;
        }

        private void OnSelectionChanged()
        {
            EventHandler handler = SelectionChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        private void OnPointChanged()
        {
            EventHandler handler = PointChanged;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }
    }
}
