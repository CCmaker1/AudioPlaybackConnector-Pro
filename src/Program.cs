using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("AudioPlaybackConnector")]
[assembly: AssemblyDescription("Bluetooth A2DP Sink Audio Connector (Enhanced Auto-Heal Edition)")]
[assembly: AssemblyCompany("AudioPlaybackConnector Pro")]
[assembly: AssemblyProduct("AudioPlaybackConnector")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

namespace AudioPlaybackConnectorPro
{
    internal static class Program
    {
        public static uint WM_SHOW_FLYOUT;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);

        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4
                SetProcessDpiAwarenessContext(new IntPtr(-4));
            }
            catch
            {
            }

            WM_SHOW_FLYOUT = RegisterWindowMessage("AudioPlaybackConnector_Pro_ShowFlyout_v2");

            bool createdNew;
            using (var mutex = new Mutex(true, @"Local\AudioPlaybackConnector_Pro_SingleInstance", out createdNew))
            {
                if (!createdNew)
                {
                    // Already running in system tray -> wake up existing instance to show control flyout!
                    PostMessage(new IntPtr(0xFFFF), WM_SHOW_FLYOUT, IntPtr.Zero, IntPtr.Zero);
                    return;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());

                using (var host = new TrayApplicationHost())
                {
                    Application.Run(host);
                }
            }
        }
    }

    internal sealed class TrayApplicationHost : ApplicationContext
    {
        private readonly MessageWindow _msgWindow;
        private readonly NotifyIcon _notifyIcon;
        private readonly ContextMenuStrip _contextMenu;
        private readonly BluetoothAudioManager _manager;
        private readonly TrayFlyoutForm _flyout;
        private Icon _currentDynamicIcon;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NOTIFYICONIDENTIFIER
        {
            public uint cbSize;
            public IntPtr hWnd;
            public uint uID;
            public Guid guidItem;
        }

        [DllImport("shell32.dll")]
        private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr hIcon);

        private sealed class MessageWindow : NativeWindow, IDisposable
        {
            public event Action ShowFlyoutMessageReceived;
            public event Action ThemeChanged;

            public MessageWindow()
            {
                CreateHandle(new CreateParams
                {
                    Caption = "AudioPlaybackConnectorMsgHost",
                    Style = 0,
                    ExStyle = 0x00000080
                });
            }

            protected override void WndProc(ref Message m)
            {
                if (Program.WM_SHOW_FLYOUT != 0 && m.Msg == (int)Program.WM_SHOW_FLYOUT)
                {
                    if (ShowFlyoutMessageReceived != null) ShowFlyoutMessageReceived();
                    return;
                }
                if (m.Msg == 0x001A) // WM_SETTINGCHANGE
                {
                    if (ThemeChanged != null) ThemeChanged();
                }
                base.WndProc(ref m);
            }

            public void Dispose()
            {
                if (Handle != IntPtr.Zero) DestroyHandle();
            }
        }

        public TrayApplicationHost()
        {
            _msgWindow = new MessageWindow();
            _manager = new BluetoothAudioManager(_msgWindow.Handle);
            _contextMenu = new ContextMenuStrip();
            _contextMenu.Font = new Font("Microsoft YaHei UI", 9f);
            _contextMenu.Opening += OnContextMenuOpening;

            _notifyIcon = new NotifyIcon
            {
                ContextMenuStrip = _contextMenu,
                Text = "蓝牙音频接收器 · 正在初始化...",
                Visible = true
            };

            _flyout = new TrayFlyoutForm(_manager, GetNotifyIconRect, ExitCleanly);
            var forceHandle = _flyout.Handle;

            _notifyIcon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    _flyout.ToggleFlyout();
                }
            };
            _notifyIcon.DoubleClick += (s, e) =>
            {
                _flyout.ShowFlyout();
            };

            _msgWindow.ShowFlyoutMessageReceived += () =>
            {
                _flyout.ShowFlyout();
            };
            _msgWindow.ThemeChanged += UpdateTrayVisuals;

            _manager.StateUpdated += (s, e) => UpdateTrayVisuals();
            UpdateTrayVisuals();

            var initTask = _manager.InitializeAsync();
        }

        private Rectangle GetNotifyIconRect()
        {
            try
            {
                FieldInfo windowField = typeof(NotifyIcon).GetField("window", BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo idField = typeof(NotifyIcon).GetField("id", BindingFlags.NonPublic | BindingFlags.Instance);
                if (windowField != null && idField != null)
                {
                    NativeWindow nw = windowField.GetValue(_notifyIcon) as NativeWindow;
                    int id = (int)idField.GetValue(_notifyIcon);
                    if (nw != null && nw.Handle != IntPtr.Zero)
                    {
                        var niid = new NOTIFYICONIDENTIFIER
                        {
                            cbSize = (uint)Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER)),
                            hWnd = nw.Handle,
                            uID = (uint)id,
                            guidItem = Guid.Empty
                        };
                        RECT r;
                        if (Shell_NotifyIconGetRect(ref niid, out r) == 0)
                        {
                            return new Rectangle(r.left, r.top, r.right - r.left, r.bottom - r.top);
                        }
                    }
                }
            }
            catch
            {
            }
            return new Rectangle(Cursor.Position, new Size(24, 24));
        }

        private static bool IsTaskbarLightTheme()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("SystemUsesLightTheme");
                        if (v != null && Convert.ToInt32(v) == 1) return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private Icon RenderTrayIcon(bool lightTaskbar, int connectedCount, bool healing)
        {
            int sz = Math.Max(32, SystemInformation.SmallIconSize.Width * 2);
            using (Bitmap bmp = new Bitmap(sz, sz))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                Color runeCol = lightTaskbar ? Color.FromArgb(28, 32, 40) : Color.FromArgb(245, 248, 255);
                float penW = Math.Max(2.0f, sz * 0.082f);

                // Draw crisp Bluetooth rune + sound wave arc
                float cx = sz * 0.42f;
                float top = sz * 0.14f;
                float bot = sz * 0.86f;
                float mid = (top + bot) * 0.5f;
                float rw = sz * 0.22f;

                using (Pen p = new Pen(runeCol, penW))
                {
                    p.StartCap = LineCap.Round;
                    p.EndCap = LineCap.Round;
                    p.LineJoin = LineJoin.Round;

                    PointF[] pts = new PointF[]
                    {
                        new PointF(cx - rw * 0.85f, mid - rw * 0.8f),
                        new PointF(cx + rw, mid + rw * 0.85f),
                        new PointF(cx, bot),
                        new PointF(cx, top),
                        new PointF(cx + rw, mid - rw * 0.85f),
                        new PointF(cx - rw * 0.85f, mid + rw * 0.8f)
                    };
                    g.DrawLines(p, pts);

                    // Sound wave arc on right
                    RectangleF arcRect = new RectangleF(sz * 0.46f, sz * 0.27f, sz * 0.36f, sz * 0.46f);
                    g.DrawArc(p, arcRect, -48f, 96f);
                }

                // Status badge dot in bottom-right corner
                if (connectedCount > 0 || healing)
                {
                    float dotD = sz * 0.30f;
                    float dx = sz - dotD - 1f;
                    float dy = sz - dotD - 1f;
                    Color badge = healing ? Color.FromArgb(245, 166, 35) : Color.FromArgb(38, 206, 118);
                    using (Brush bgRing = new SolidBrush(lightTaskbar ? Color.White : Color.FromArgb(24, 26, 32)))
                    using (Brush fgDot = new SolidBrush(badge))
                    {
                        g.FillEllipse(bgRing, dx - 1.5f, dy - 1.5f, dotD + 3f, dotD + 3f);
                        g.FillEllipse(fgDot, dx, dy, dotD, dotD);
                    }
                }

                IntPtr hIcon = bmp.GetHicon();
                Icon cloned = (Icon)Icon.FromHandle(hIcon).Clone();
                DestroyIcon(hIcon);
                return cloned;
            }
        }

        private void UpdateTrayVisuals()
        {
            int connected = _manager.ConnectedCount;
            bool healing = _manager.AnyHealing;

            Icon newIcon = RenderTrayIcon(IsTaskbarLightTheme(), connected, healing);
            Icon oldIcon = _currentDynamicIcon;
            _currentDynamicIcon = newIcon;
            _notifyIcon.Icon = newIcon;
            if (oldIcon != null)
            {
                try { oldIcon.Dispose(); } catch { }
            }

            string tip;
            if (connected > 0)
            {
                string phoneName = "";
                string outName = "";
                foreach (var d in _manager.GetDevicesSnapshot())
                {
                    if (d.IsAudioOpened)
                    {
                        phoneName = d.Name;
                        if (d.LastHealth != null) outName = d.LastHealth.DefaultRenderName;
                        break;
                    }
                }
                tip = string.IsNullOrEmpty(outName)
                    ? string.Format("蓝牙音频: 已连 {0}", phoneName)
                    : string.Format("已连 {0} -> {1}", phoneName, outName);
            }
            else if (healing)
            {
                tip = "蓝牙音频接收器 · 正在激活/修复通道...";
            }
            else
            {
                tip = "蓝牙音频接收器 · 自动监听待机中";
            }

            if (tip.Length >= 63) tip = tip.Substring(0, 62);
            _notifyIcon.Text = tip;
        }

        private void OnContextMenuOpening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            _contextMenu.Items.Clear();

            var openPanelItem = new ToolStripMenuItem("打开蓝牙音频控制台") { Font = new Font(_contextMenu.Font, FontStyle.Bold) };
            openPanelItem.Click += (s, a) => _flyout.ShowFlyout();
            _contextMenu.Items.Add(openPanelItem);

            var repairItem = new ToolStripMenuItem("一键修复无声（重刷音频通道）");
            repairItem.Click += async (s, a) => await _manager.RepairAllActiveAsync("右键菜单一键修复无声", true);
            _contextMenu.Items.Add(repairItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            var phones = _manager.GetDevicesSnapshot();
            if (phones.Count == 0)
            {
                _contextMenu.Items.Add(new ToolStripMenuItem("(无已配对手机)") { Enabled = false });
            }
            else
            {
                foreach (var p in phones)
                {
                    string capturedId = p.Id;
                    bool isOpen = p.IsAudioOpened;
                    var item = new ToolStripMenuItem(string.Format("{0}  ({1})", p.Name, p.StatusText))
                    {
                        Checked = isOpen
                    };
                    item.Click += async (s, a) =>
                    {
                        if (isOpen) _manager.DisconnectDevice(capturedId, true);
                        else await _manager.ConnectDeviceAsync(capturedId, "右键菜单手动连接", true);
                    };
                    _contextMenu.Items.Add(item);
                }
            }

            _contextMenu.Items.Add(new ToolStripSeparator());

            var renderMenu = new ToolStripMenuItem("切换电脑播放设备");
            foreach (var r in NativeAudio.GetActiveRenderEndpoints())
            {
                string rid = r.Id;
                string rname = r.Name;
                var rItem = new ToolStripMenuItem(string.Format("{0} ({1}%)", r.Name, (int)Math.Round(r.Volume * 100)))
                {
                    Checked = r.IsDefault
                };
                rItem.Click += async (s, a) => await _manager.SwitchRenderDeviceAsync(rid, rname);
                renderMenu.DropDownItems.Add(rItem);
            }
            _contextMenu.Items.Add(renderMenu);

            var autoConnItem = new ToolStripMenuItem("手机连上蓝牙自动接管音频") { Checked = _manager.Settings.AutoConnectBluetooth };
            autoConnItem.Click += (s, a) =>
            {
                _manager.Settings.AutoConnectBluetooth = !_manager.Settings.AutoConnectBluetooth;
                _manager.Settings.Save();
            };
            _contextMenu.Items.Add(autoConnItem);

            var autoHealItem = new ToolStripMenuItem("无声自愈 & 输出切换自动重刷") { Checked = _manager.Settings.AutoHealSilent };
            autoHealItem.Click += (s, a) =>
            {
                _manager.Settings.AutoHealSilent = !_manager.Settings.AutoHealSilent;
                _manager.Settings.Save();
            };
            _contextMenu.Items.Add(autoHealItem);

            var autoStartItem = new ToolStripMenuItem("开机自动后台启动") { Checked = AppSettings.IsAutoStartEnabled() };
            autoStartItem.Click += (s, a) => AppSettings.SetAutoStart(!AppSettings.IsAutoStartEnabled());
            _contextMenu.Items.Add(autoStartItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            var btSettings = new ToolStripMenuItem("打开系统蓝牙设置");
            btSettings.Click += (s, a) =>
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
            };
            _contextMenu.Items.Add(btSettings);

            var logItem = new ToolStripMenuItem("查看运行诊断日志...");
            logItem.Click += (s, a) => TrayFlyoutForm.ShowLogsDialog(_manager);
            _contextMenu.Items.Add(logItem);

            var exitItem = new ToolStripMenuItem("退出");
            exitItem.Click += (s, a) => ExitCleanly();
            _contextMenu.Items.Add(exitItem);
        }

        private void ExitCleanly()
        {
            _flyout.HideFlyout();
            _notifyIcon.Visible = false;
            _manager.Dispose();
            _flyout.Dispose();
            _notifyIcon.Dispose();
            _msgWindow.Dispose();
            ExitThread();
        }
    }
}
