using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace AudioPlaybackConnectorPro
{
    public class TrayFlyoutForm : Form
    {
        private readonly BluetoothAudioManager _manager;
        private readonly Action _onExitRequested;
        private readonly Func<Rectangle> _getTrayIconRect;
        private readonly Timer _meterTimer;

        private struct HitZone
        {
            public Rectangle Bounds;
            public string Kind;
            public string TargetId;
            public string TargetName;
        }

        private readonly List<HitZone> _hitZones = new List<HitZone>();
        private string _hoverKey = "";
        private List<RenderEndpointInfo> _cachedRenders = new List<RenderEndpointInfo>();
        private bool _darkTheme = true;

        [DllImport("user32.dll")]
        private static extern uint GetDpiForWindow(IntPtr hwnd);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public TrayFlyoutForm(BluetoothAudioManager manager, Func<Rectangle> getTrayIconRect, Action onExitRequested)
        {
            _manager = manager;
            _getTrayIconRect = getTrayIconRect;
            _onExitRequested = onExitRequested;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true;

            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint, true);

            _meterTimer = new Timer();
            _meterTimer.Interval = 90;
            _meterTimer.Tick += (s, e) =>
            {
                if (Visible)
                {
                    RefreshLiveSnapshot();
                    Invalidate();
                }
            };

            _manager.StateUpdated += (s, e) =>
            {
                if (Visible)
                {
                    RecalculateSizeAndPosition(false);
                    Invalidate();
                }
            };

            Deactivate += (s, e) =>
            {
                HideFlyout();
            };

            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) HideFlyout();
            };

            MouseMove += OnSurfaceMouseMove;
            MouseLeave += (s, e) =>
            {
                if (_hoverKey != "")
                {
                    _hoverKey = "";
                    Cursor = Cursors.Default;
                    Invalidate();
                }
            };
            MouseClick += OnSurfaceMouseClick;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW
                cp.ClassStyle |= 0x00020000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyWin11WindowAttributes();
        }

        private void ApplyWin11WindowAttributes()
        {
            try
            {
                int cornerPref = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(Handle, 33, ref cornerPref, sizeof(int));
                int dark = _darkTheme ? 1 : 0;
                DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
            }
            catch
            {
            }
        }

        public float GetDpiScale()
        {
            try
            {
                if (IsHandleCreated)
                {
                    uint dpi = GetDpiForWindow(Handle);
                    if (dpi >= 72) return dpi / 96.0f;
                }
            }
            catch
            {
            }
            using (Graphics g = CreateGraphics())
            {
                return g.DpiX / 96.0f;
            }
        }

        public static bool IsSystemLightTheme()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v != null && Convert.ToInt32(v) == 1) return true;
                    }
                }
            }
            catch
            {
            }
            return false;
        }

        private void RefreshLiveSnapshot()
        {
            _cachedRenders = NativeAudio.GetActiveRenderEndpoints();
            foreach (var d in _manager.GetDevicesSnapshot())
            {
                if (d.IsAudioOpened && !d.IsBusy)
                {
                    d.LastHealth = NativeAudio.InspectSnkHealth(d.SnkEndpointId, d.SnkGuid, d.Name, false);
                }
            }
        }

        public void ToggleFlyout()
        {
            if (Visible)
            {
                HideFlyout();
            }
            else
            {
                ShowFlyout();
            }
        }

        public void ShowFlyout()
        {
            _darkTheme = !IsSystemLightTheme();
            ApplyWin11WindowAttributes();
            RefreshLiveSnapshot();
            RecalculateSizeAndPosition(true);
            Show();
            Activate();
            _meterTimer.Start();
            Invalidate();
        }

        public void HideFlyout()
        {
            _meterTimer.Stop();
            if (Visible) Hide();
        }

        private int S(float px, float scale)
        {
            return (int)Math.Round(px * scale);
        }

        private void RecalculateSizeAndPosition(bool reposition)
        {
            float s = GetDpiScale();
            int width = S(396, s);

            var phones = _manager.GetDevicesSnapshot();
            int phoneCount = Math.Max(1, phones.Count);
            int renderCount = Math.Max(1, _cachedRenders.Count);

            int height = S(16, s)   // top pad
                       + S(50, s)   // header
                       + S(26, s)   // section 1 title
                       + phoneCount * S(68, s) + S(8, s)
                       + S(26, s)   // section 2 title
                       + renderCount * S(42, s) + S(10, s)
                       + S(26, s)   // section 3 title
                       + 4 * S(34, s) + S(10, s)
                       + S(40, s)   // footer
                       + S(12, s);  // bottom pad

            if (!reposition)
            {
                int bottom = Bottom;
                int right = Right;
                Size = new Size(width, height);
                Location = new Point(right - width, bottom - height);
                return;
            }

            Rectangle iconRect = _getTrayIconRect != null ? _getTrayIconRect() : Rectangle.Empty;
            Point anchor = (iconRect.Width > 0 && iconRect.Height > 0)
                ? new Point(iconRect.Left + iconRect.Width / 2, iconRect.Top)
                : Cursor.Position;

            Screen scr = Screen.FromPoint(anchor);
            Rectangle wa = scr.WorkingArea;

            int x = anchor.X - width / 2;
            int y = wa.Bottom - height - S(10, s);

            if (x + width > wa.Right - S(10, s)) x = wa.Right - width - S(10, s);
            if (x < wa.Left + S(10, s)) x = wa.Left + S(10, s);
            if (y < wa.Top + S(10, s)) y = wa.Top + S(10, s);

            Bounds = new Rectangle(x, y, width, height);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float s = GetDpiScale();
            _hitZones.Clear();

            Color bgMain = _darkTheme ? Color.FromArgb(30, 32, 40) : Color.FromArgb(246, 248, 252);
            Color bgCard = _darkTheme ? Color.FromArgb(41, 44, 55) : Color.FromArgb(255, 255, 255);
            Color bgCardHover = _darkTheme ? Color.FromArgb(50, 54, 68) : Color.FromArgb(240, 244, 250);
            Color borderCol = _darkTheme ? Color.FromArgb(62, 67, 82) : Color.FromArgb(218, 224, 235);
            Color textPrimary = _darkTheme ? Color.FromArgb(244, 246, 250) : Color.FromArgb(24, 28, 36);
            Color textSecondary = _darkTheme ? Color.FromArgb(164, 172, 188) : Color.FromArgb(104, 114, 130);
            Color accent = Color.FromArgb(56, 132, 255);
            Color accentHover = Color.FromArgb(78, 148, 255);
            Color okGreen = Color.FromArgb(38, 198, 118);
            Color warnAmber = Color.FromArgb(245, 166, 35);
            Color dangerRed = Color.FromArgb(232, 82, 82);

            g.Clear(bgMain);
            using (Pen outerPen = new Pen(borderCol, 1f))
            {
                g.DrawRectangle(outerPen, 0, 0, Width - 1, Height - 1);
            }

            int padX = S(16, s);
            int contentW = Width - padX * 2;
            int y = S(14, s);

            using (Font fTitle = new Font("Microsoft YaHei UI", 11.0f, FontStyle.Bold, GraphicsUnit.Point))
            using (Font fSub = new Font("Microsoft YaHei UI", 8.2f, FontStyle.Regular, GraphicsUnit.Point))
            using (Font fSec = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold, GraphicsUnit.Point))
            using (Font fBody = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Regular, GraphicsUnit.Point))
            using (Font fBodyBold = new Font("Microsoft YaHei UI", 9.2f, FontStyle.Bold, GraphicsUnit.Point))
            using (Font fBtn = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold, GraphicsUnit.Point))
            {
                // === HEADER ===
                using (Brush bPri = new SolidBrush(textPrimary))
                using (Brush bSec = new SolidBrush(textSecondary))
                {
                    g.DrawString("蓝牙音频接收器", fTitle, bPri, padX, y);
                    int connCnt = _manager.ConnectedCount;
                    string subText = connCnt > 0
                        ? string.Format("已激活 {0} 台音源 · 实时防无声守护中", connCnt)
                        : "自动接管已开启 · 等待手机连入";
                    g.DrawString(subText, fSub, bSec, padX, y + S(24, s));
                }

                Rectangle repairBtn = new Rectangle(Width - padX - S(108, s), y + S(6, s), S(108, s), S(32, s));
                DrawPillButton(g, repairBtn, "一键修复无声", fBtn,
                    _hoverKey == "repair_all" ? accentHover : accent, Color.White, S(7, s));
                _hitZones.Add(new HitZone { Bounds = repairBtn, Kind = "repair_all" });

                y += S(52, s);

                // === SECTION 1: PHONES / TABLETS ===
                using (Brush bSec = new SolidBrush(textSecondary))
                {
                    g.DrawString("手机 / 平板蓝牙音源", fSec, bSec, padX + S(2, s), y);
                }
                y += S(22, s);

                var phones = _manager.GetDevicesSnapshot();
                if (phones.Count == 0)
                {
                    Rectangle emptyCard = new Rectangle(padX, y, contentW, S(62, s));
                    FillRoundRect(g, bgCard, emptyCard, S(8, s));
                    using (Brush bSec = new SolidBrush(textSecondary))
                    {
                        DrawCenteredLeftText(g, "尚未发现已配对手机，请先在系统蓝牙中配对手机", fBody, bSec,
                            new Rectangle(emptyCard.X + S(14, s), emptyCard.Y, emptyCard.Width - S(28, s), emptyCard.Height));
                    }
                    y += S(68, s);
                }
                else
                {
                    foreach (var p in phones)
                    {
                        Rectangle card = new Rectangle(padX, y, contentW, S(62, s));
                        FillRoundRect(g, bgCard, card, S(8, s));
                        DrawRoundRect(g, borderCol, card, S(8, s));

                        Color dotCol = textSecondary;
                        if (p.Phase == DevicePipePhase.ConnectedHealthy) dotCol = okGreen;
                        else if (p.Phase == DevicePipePhase.Connecting || p.Phase == DevicePipePhase.BluetoothOnly) dotCol = accent;
                        else if (p.Phase == DevicePipePhase.Healing) dotCol = warnAmber;
                        else if (p.Phase == DevicePipePhase.Error) dotCol = dangerRed;

                        using (Brush bDot = new SolidBrush(dotCol))
                        {
                            g.FillEllipse(bDot, card.X + S(12, s), card.Y + S(14, s), S(9, s), S(9, s));
                        }

                        int actionAreaW = p.IsAudioOpened ? S(118, s) : S(68, s);
                        int textMaxW = card.Width - S(30, s) - actionAreaW;

                        using (Brush bPri = new SolidBrush(textPrimary))
                        using (Brush bSub = new SolidBrush(p.Phase == DevicePipePhase.Healing ? warnAmber : textSecondary))
                        {
                            g.DrawString(p.Name, fBodyBold, bPri,
                                new RectangleF(card.X + S(27, s), card.Y + S(8, s), textMaxW, S(22, s)));
                            g.DrawString(p.StatusText, fSub, bSub,
                                new RectangleF(card.X + S(27, s), card.Y + S(29, s), textMaxW, S(18, s)));
                        }

                        // Live phone Bluetooth input peak bar when connected
                        if (p.IsAudioOpened)
                        {
                            float peak = p.LastHealth != null ? p.LastHealth.SnkInputPeak : 0f;
                            Rectangle meterBg = new Rectangle(card.X + S(28, s), card.Bottom - S(11, s), textMaxW - S(8, s), S(5, s));
                            DrawLevelBar(g, meterBg, peak, okGreen, _darkTheme);

                            Rectangle btnRefresh = new Rectangle(card.Right - S(116, s), card.Y + S(16, s), S(50, s), S(28, s));
                            string rKey = "refresh:" + p.Id;
                            DrawPillButton(g, btnRefresh, "重刷", fBtn,
                                _hoverKey == rKey ? (_darkTheme ? Color.FromArgb(68, 74, 92) : Color.FromArgb(224, 230, 242))
                                                  : (_darkTheme ? Color.FromArgb(55, 60, 75) : Color.FromArgb(234, 238, 246)),
                                textPrimary, S(6, s));
                            _hitZones.Add(new HitZone { Bounds = btnRefresh, Kind = "refresh_phone", TargetId = p.Id, TargetName = p.Name });

                            Rectangle btnDisc = new Rectangle(card.Right - S(60, s), card.Y + S(16, s), S(50, s), S(28, s));
                            string dKey = "disc:" + p.Id;
                            DrawPillButton(g, btnDisc, "断开", fBtn,
                                _hoverKey == dKey ? dangerRed : (_darkTheme ? Color.FromArgb(72, 46, 52) : Color.FromArgb(252, 232, 232)),
                                _hoverKey == dKey ? Color.White : dangerRed, S(6, s));
                            _hitZones.Add(new HitZone { Bounds = btnDisc, Kind = "disc_phone", TargetId = p.Id, TargetName = p.Name });
                        }
                        else
                        {
                            Rectangle btnConn = new Rectangle(card.Right - S(66, s), card.Y + S(16, s), S(56, s), S(28, s));
                            string cKey = "conn:" + p.Id;
                            string label = p.IsBusy ? "..." : "连接";
                            DrawPillButton(g, btnConn, label, fBtn,
                                _hoverKey == cKey ? accentHover : accent, Color.White, S(6, s));
                            if (!p.IsBusy)
                            {
                                _hitZones.Add(new HitZone { Bounds = btnConn, Kind = "conn_phone", TargetId = p.Id, TargetName = p.Name });
                            }
                        }

                        y += S(68, s);
                    }
                }

                y += S(6, s);

                // === SECTION 2: PC OUTPUT SPEAKERS / HEADSETS ===
                using (Brush bSec = new SolidBrush(textSecondary))
                {
                    g.DrawString("电脑播放输出设备（点击可直接切换扬声器/耳机）", fSec, bSec, padX + S(2, s), y);
                }
                y += S(22, s);

                if (_cachedRenders.Count == 0)
                {
                    Rectangle rCard = new Rectangle(padX, y, contentW, S(38, s));
                    FillRoundRect(g, bgCard, rCard, S(8, s));
                    using (Brush bWarn = new SolidBrush(warnAmber))
                    {
                        DrawCenteredLeftText(g, "未检测到活动播放设备，请检查音箱或耳机连接", fSub, bWarn,
                            new Rectangle(rCard.X + S(12, s), rCard.Y, rCard.Width - S(24, s), rCard.Height));
                    }
                    y += S(42, s);
                }
                else
                {
                    foreach (var r in _cachedRenders)
                    {
                        string rk = "render:" + r.Id;
                        Rectangle row = new Rectangle(padX, y, contentW, S(38, s));
                        FillRoundRect(g, _hoverKey == rk ? bgCardHover : bgCard, row, S(7, s));
                        if (r.IsDefault)
                        {
                            DrawRoundRect(g, accent, row, S(7, s));
                        }
                        else
                        {
                            DrawRoundRect(g, borderCol, row, S(7, s));
                        }

                        // Radio indicator
                        Rectangle radio = new Rectangle(row.X + S(11, s), row.Y + S(12, s), S(14, s), S(14, s));
                        using (Pen rp = new Pen(r.IsDefault ? accent : textSecondary, 1.6f))
                        {
                            g.DrawEllipse(rp, radio);
                        }
                        if (r.IsDefault)
                        {
                            using (Brush rb = new SolidBrush(accent))
                            {
                                g.FillEllipse(rb, radio.X + S(3, s), radio.Y + S(3, s), radio.Width - S(6, s), radio.Height - S(6, s));
                            }
                        }

                        // Volume / Mute pill on right
                        string volTxt = r.Muted ? "已静音" : string.Format("{0}%", (int)Math.Round(r.Volume * 100));
                        Rectangle volPill = new Rectangle(row.Right - S(60, s), row.Y + S(7, s), S(50, s), S(24, s));
                        string mk = "mute:" + r.Id;
                        Color volBg = r.Muted
                            ? dangerRed
                            : (_hoverKey == mk ? (_darkTheme ? Color.FromArgb(62, 68, 84) : Color.FromArgb(226, 232, 242))
                                               : (_darkTheme ? Color.FromArgb(50, 54, 66) : Color.FromArgb(236, 240, 248)));
                        DrawPillButton(g, volPill, volTxt, fSub, volBg, r.Muted ? Color.White : textPrimary, S(5, s));
                        _hitZones.Add(new HitZone { Bounds = volPill, Kind = "toggle_mute", TargetId = r.Id, TargetName = r.Name });

                        Rectangle clickSwitchZone = new Rectangle(row.X, row.Y, row.Width - S(64, s), row.Height);
                        _hitZones.Add(new HitZone { Bounds = clickSwitchZone, Kind = "switch_render", TargetId = r.Id, TargetName = r.Name });

                        int nameW = row.Width - S(34, s) - S(66, s);
                        using (Brush bName = new SolidBrush(textPrimary))
                        {
                            var sf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap, LineAlignment = StringAlignment.Center };
                            g.DrawString(r.Name, r.IsDefault ? fBodyBold : fBody, bName,
                                new RectangleF(row.X + S(31, s), row.Y, nameW, r.IsDefault ? row.Height - S(5, s) : row.Height), sf);
                        }

                        if (r.IsDefault)
                        {
                            Rectangle outBar = new Rectangle(row.X + S(32, s), row.Bottom - S(6, s), nameW - S(6, s), S(3, s));
                            DrawLevelBar(g, outBar, r.Peak, accent, _darkTheme);
                        }

                        y += S(42, s);
                    }
                }

                y += S(8, s);

                // === SECTION 3: GUARD SETTINGS ===
                using (Brush bSec = new SolidBrush(textSecondary))
                {
                    g.DrawString("自动化防无声守护设置", fSec, bSec, padX + S(2, s), y);
                }
                y += S(22, s);

                Rectangle settingsCard = new Rectangle(padX, y, contentW, 4 * S(34, s));
                FillRoundRect(g, bgCard, settingsCard, S(8, s));
                DrawRoundRect(g, borderCol, settingsCard, S(8, s));

                DrawToggleRow(g, new Rectangle(padX, y, contentW, S(34, s)),
                    "手机连上电脑蓝牙时自动接管音频", _manager.Settings.AutoConnectBluetooth, "opt_autoconn",
                    fBody, textPrimary, accent, borderCol, s);
                y += S(34, s);

                DrawToggleRow(g, new Rectangle(padX, y, contentW, S(34, s)),
                    "无声自愈 & 输出设备切换自动重刷", _manager.Settings.AutoHealSilent, "opt_autoheal",
                    fBody, textPrimary, accent, borderCol, s);
                y += S(34, s);

                DrawToggleRow(g, new Rectangle(padX, y, contentW, S(34, s)),
                    "启动软件时自动重连上次手机", _manager.Settings.Reconnect, "opt_reconnect",
                    fBody, textPrimary, accent, borderCol, s);
                y += S(34, s);

                DrawToggleRow(g, new Rectangle(padX, y, contentW, S(34, s)),
                    "跟随 Windows 开机自动后台启动", AppSettings.IsAutoStartEnabled(), "opt_autostart",
                    fBody, textPrimary, accent, borderCol, s);
                y += S(42, s);

                // === FOOTER ===
                string[] fLabels = new string[] { "刷新设备", "蓝牙设置", "音量合成器", "运行日志", "退出" };
                string[] fKinds = new string[] { "footer_refresh", "footer_btsettings", "footer_mixer", "footer_logs", "footer_exit" };
                int gap = S(6, s);
                int btnW = (contentW - gap * (fLabels.Length - 1)) / fLabels.Length;

                for (int i = 0; i < fLabels.Length; i++)
                {
                    Rectangle fb = new Rectangle(padX + i * (btnW + gap), y, btnW, S(30, s));
                    bool isExit = fKinds[i] == "footer_exit";
                    bool hov = _hoverKey == fKinds[i];
                    Color fbg = hov
                        ? (isExit ? dangerRed : (_darkTheme ? Color.FromArgb(58, 63, 78) : Color.FromArgb(226, 232, 242)))
                        : bgCard;
                    Color ffg = (hov && isExit) ? Color.White : (isExit ? dangerRed : textSecondary);
                    DrawPillButton(g, fb, fLabels[i], fSub, fbg, ffg, S(6, s));
                    DrawRoundRect(g, borderCol, fb, S(6, s));
                    _hitZones.Add(new HitZone { Bounds = fb, Kind = fKinds[i] });
                }
            }
        }

        private void DrawToggleRow(Graphics g, Rectangle row, string text, bool on, string kind,
            Font font, Color textCol, Color accent, Color offCol, float s)
        {
            using (Brush b = new SolidBrush(textCol))
            {
                DrawCenteredLeftText(g, text, font, b, new Rectangle(row.X + S(12, s), row.Y, row.Width - S(64, s), row.Height));
            }

            Rectangle sw = new Rectangle(row.Right - S(48, s), row.Y + (row.Height - S(20, s)) / 2, S(36, s), S(20, s));
            FillRoundRect(g, on ? accent : (_darkTheme ? Color.FromArgb(66, 70, 84) : Color.FromArgb(204, 210, 222)), sw, S(10, s));
            int knobD = S(14, s);
            int knobX = on ? (sw.Right - knobD - S(3, s)) : (sw.X + S(3, s));
            using (Brush kb = new SolidBrush(Color.White))
            {
                g.FillEllipse(kb, knobX, sw.Y + S(3, s), knobD, knobD);
            }

            _hitZones.Add(new HitZone { Bounds = row, Kind = kind });
        }

        private void DrawLevelBar(Graphics g, Rectangle bounds, float level, Color barColor, bool dark)
        {
            if (bounds.Width <= 4 || bounds.Height <= 1) return;
            Color track = dark ? Color.FromArgb(26, 28, 36) : Color.FromArgb(228, 233, 242);
            FillRoundRect(g, track, bounds, bounds.Height / 2);

            float clamped = Math.Max(0f, Math.Min(1f, level));
            if (clamped > 0.002f)
            {
                // Slight visual curve so quiet music is clearly visible
                float visual = (float)Math.Sqrt(clamped);
                int fillW = Math.Max(bounds.Height, (int)Math.Round(bounds.Width * visual));
                FillRoundRect(g, barColor, new Rectangle(bounds.X, bounds.Y, fillW, bounds.Height), bounds.Height / 2);
            }
        }

        private void DrawCenteredLeftText(Graphics g, string text, Font font, Brush brush, Rectangle rect)
        {
            var sf = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            g.DrawString(text, font, brush, rect, sf);
        }

        private void DrawPillButton(Graphics g, Rectangle rect, string text, Font font, Color bg, Color fg, int radius)
        {
            FillRoundRect(g, bg, rect, radius);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            using (Brush b = new SolidBrush(fg))
            {
                g.DrawString(text, font, b, rect, sf);
            }
        }

        private static GraphicsPath CreateRoundRectPath(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Min(Math.Min(r.Width, r.Height), Math.Max(2, radius * 2));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void FillRoundRect(Graphics g, Color color, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath path = CreateRoundRectPath(r, radius))
            using (Brush b = new SolidBrush(color))
            {
                g.FillPath(b, path);
            }
        }

        private static void DrawRoundRect(Graphics g, Color color, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            using (GraphicsPath path = CreateRoundRectPath(r, radius))
            using (Pen p = new Pen(color, 1f))
            {
                g.DrawPath(p, path);
            }
        }

        private string GetZoneHoverKey(HitZone z)
        {
            if (z.Kind == "refresh_phone") return "refresh:" + z.TargetId;
            if (z.Kind == "disc_phone") return "disc:" + z.TargetId;
            if (z.Kind == "conn_phone") return "conn:" + z.TargetId;
            if (z.Kind == "switch_render") return "render:" + z.TargetId;
            if (z.Kind == "toggle_mute") return "mute:" + z.TargetId;
            return z.Kind;
        }

        private void OnSurfaceMouseMove(object sender, MouseEventArgs e)
        {
            string found = "";
            for (int i = _hitZones.Count - 1; i >= 0; i--)
            {
                if (_hitZones[i].Bounds.Contains(e.Location))
                {
                    found = GetZoneHoverKey(_hitZones[i]);
                    break;
                }
            }
            if (found != _hoverKey)
            {
                _hoverKey = found;
                Cursor = string.IsNullOrEmpty(found) ? Cursors.Default : Cursors.Hand;
                Invalidate();
            }
        }

        private async void OnSurfaceMouseClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;

            HitZone hit = default(HitZone);
            bool matched = false;
            for (int i = _hitZones.Count - 1; i >= 0; i--)
            {
                if (_hitZones[i].Bounds.Contains(e.Location))
                {
                    hit = _hitZones[i];
                    matched = true;
                    break;
                }
            }
            if (!matched) return;

            switch (hit.Kind)
            {
                case "repair_all":
                    await _manager.RepairAllActiveAsync("点击一键修复无声", true);
                    break;

                case "conn_phone":
                    await _manager.ConnectDeviceAsync(hit.TargetId, "面板手动点击连接", true);
                    break;

                case "disc_phone":
                    _manager.DisconnectDevice(hit.TargetId, true);
                    break;

                case "refresh_phone":
                    await _manager.RepairDeviceAsync(hit.TargetId, "面板手动点击重刷通道", true);
                    break;

                case "switch_render":
                    await _manager.SwitchRenderDeviceAsync(hit.TargetId, hit.TargetName);
                    RefreshLiveSnapshot();
                    Invalidate();
                    break;

                case "toggle_mute":
                    NativeAudio.ToggleRenderEndpointMute(hit.TargetId);
                    RefreshLiveSnapshot();
                    Invalidate();
                    break;

                case "opt_autoconn":
                    _manager.Settings.AutoConnectBluetooth = !_manager.Settings.AutoConnectBluetooth;
                    _manager.Settings.Save();
                    Invalidate();
                    if (_manager.Settings.AutoConnectBluetooth)
                    {
                        await _manager.RepairAllActiveAsync("开启自动接管后立即扫描", false);
                    }
                    break;

                case "opt_autoheal":
                    _manager.Settings.AutoHealSilent = !_manager.Settings.AutoHealSilent;
                    _manager.Settings.Save();
                    Invalidate();
                    break;

                case "opt_reconnect":
                    _manager.Settings.Reconnect = !_manager.Settings.Reconnect;
                    _manager.PersistConnectedDevices();
                    Invalidate();
                    break;

                case "opt_autostart":
                    AppSettings.SetAutoStart(!AppSettings.IsAutoStartEnabled());
                    Invalidate();
                    break;

                case "footer_refresh":
                    await _manager.RefreshDeviceListAsync();
                    RefreshLiveSnapshot();
                    RecalculateSizeAndPosition(false);
                    Invalidate();
                    break;

                case "footer_btsettings":
                    HideFlyout();
                    try { Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }); } catch { }
                    break;

                case "footer_logs":
                    HideFlyout();
                    ShowLogsDialog(_manager);
                    break;

                case "footer_mixer":
                    HideFlyout();
                    try { Process.Start(new ProcessStartInfo("ms-settings:apps-volume") { UseShellExecute = true }); } catch { }
                    break;

                case "footer_exit":
                    HideFlyout();
                    if (_onExitRequested != null) _onExitRequested();
                    break;
            }
        }

        public static void ShowLogsDialog(BluetoothAudioManager manager)
        {
            var dlg = new Form
            {
                Text = "蓝牙音频接收器 · 运行与自愈诊断日志",
                Size = new Size(680, 440),
                StartPosition = FormStartPosition.CenterScreen,
                Font = new Font("Microsoft YaHei UI", 9f)
            };

            var txt = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(24, 26, 32),
                ForeColor = Color.FromArgb(230, 236, 244),
                Font = new Font("Consolas", 9.5f),
                Text = string.Join(Environment.NewLine, manager.GetLogsSnapshot())
            };
            txt.SelectionStart = txt.Text.Length;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            var btnCopy = new Button { Text = "复制全部日志", Width = 120, Dock = DockStyle.Right };
            btnCopy.Click += (s, e) =>
            {
                try
                {
                    Clipboard.SetText(txt.Text);
                    btnCopy.Text = "已复制!";
                }
                catch { }
            };

            bottom.Controls.Add(btnCopy);
            dlg.Controls.Add(txt);
            dlg.Controls.Add(bottom);
            dlg.Show();
        }
    }
}
