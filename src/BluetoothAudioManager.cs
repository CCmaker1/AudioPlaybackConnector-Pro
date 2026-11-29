using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Media.Audio;

namespace AudioPlaybackConnectorPro
{
    internal static class WinRtExt
    {
        public static Task<T> AsTask<T>(this IAsyncOperation<T> op)
        {
            var tcs = new TaskCompletionSource<T>();
            op.Completed = (info, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Completed) tcs.TrySetResult(info.GetResults());
                    else if (status == AsyncStatus.Canceled) tcs.TrySetCanceled();
                    else tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT 异步调用失败"));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };
            return tcs.Task;
        }

        public static Task AsTask(this IAsyncAction op)
        {
            var tcs = new TaskCompletionSource<bool>();
            op.Completed = (info, status) =>
            {
                try
                {
                    if (status == AsyncStatus.Completed) tcs.TrySetResult(true);
                    else if (status == AsyncStatus.Canceled) tcs.TrySetCanceled();
                    else tcs.TrySetException(info.ErrorCode ?? new Exception("WinRT 异步调用失败"));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            };
            return tcs.Task;
        }
    }

    public enum DevicePipePhase
    {
        Disconnected = 0,
        BluetoothOnly = 1,
        Connecting = 2,
        ConnectedHealthy = 3,
        Healing = 4,
        Error = 5
    }

    public class ManagedPhoneDevice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public Guid ContainerId { get; set; }
        public ulong BluetoothAddress { get; set; }
        public string SnkEndpointId { get; set; }
        public string SnkGuid { get; set; }

        public DeviceInformation DeviceInfo { get; set; }
        public BluetoothDevice BtDevice { get; set; }
        public AudioPlaybackConnection Connection { get; set; }

        public DevicePipePhase Phase { get; set; }
        public string StatusText { get; set; }
        public bool IsBusy { get; set; }
        public bool ManuallyDisconnected { get; set; }

        public DateTime ConnectedSinceUtc { get; set; }
        public DateTime LastAutoAttemptUtc { get; set; }
        public DateTime LastAutoHealUtc { get; set; }
        public int BrokenSessionTicks { get; set; }
        public int SilentStreamTicks { get; set; }

        public SnkAudioHealth LastHealth { get; set; }

        public bool IsBluetoothOnline
        {
            get
            {
                try
                {
                    return BtDevice != null && BtDevice.ConnectionStatus == BluetoothConnectionStatus.Connected;
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool IsAudioOpened
        {
            get
            {
                try
                {
                    return Connection != null && Connection.State == AudioPlaybackConnectionState.Opened;
                }
                catch
                {
                    return false;
                }
            }
        }

        public ManagedPhoneDevice()
        {
            Phase = DevicePipePhase.Disconnected;
            StatusText = "未连接";
            ConnectedSinceUtc = DateTime.MinValue;
            LastAutoAttemptUtc = DateTime.MinValue;
            LastAutoHealUtc = DateTime.MinValue;
            LastHealth = new SnkAudioHealth();
        }
    }

    public class BluetoothAudioManager : IDisposable
    {
        private readonly SynchronizationContext _uiCtx;
        private readonly Dictionary<string, ManagedPhoneDevice> _devices;
        private readonly List<string> _logs;
        private System.Windows.Forms.Timer _watchdogTimer;
        private IDisposable _renderWatcher;
        private int _renderChangeSeq;
        private IntPtr _ownerHwnd;
        private string _lastDefaultRenderId;
        private bool _disposed;
        private bool _renderRebindPending;

        public AppSettings Settings { get; private set; }
        public event EventHandler StateUpdated;

        [ComImport, Guid("3E68D4BD-7135-4D10-8018-9FB6D9F33FA1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IInitializeWithWindow
        {
            void Initialize(IntPtr hwnd);
        }

        public BluetoothAudioManager(IntPtr ownerHwnd)
        {
            _ownerHwnd = ownerHwnd;
            _uiCtx = SynchronizationContext.Current ?? new System.Windows.Forms.WindowsFormsSynchronizationContext();
            _devices = new Dictionary<string, ManagedPhoneDevice>(StringComparer.OrdinalIgnoreCase);
            _logs = new List<string>();
            _lastDefaultRenderId = "";

            Settings = AppSettings.Load();
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        public IList<ManagedPhoneDevice> GetDevicesSnapshot()
        {
            var list = new List<ManagedPhoneDevice>(_devices.Values);
            list.Sort((a, b) =>
            {
                int pa = (a.IsAudioOpened ? 2 : (a.IsBluetoothOnline ? 1 : 0));
                int pb = (b.IsAudioOpened ? 2 : (b.IsBluetoothOnline ? 1 : 0));
                if (pa != pb) return pb.CompareTo(pa);
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        public IList<string> GetLogsSnapshot()
        {
            return new List<string>(_logs);
        }

        public int ConnectedCount
        {
            get
            {
                int c = 0;
                foreach (var d in _devices.Values)
                {
                    if (d.IsAudioOpened) c++;
                }
                return c;
            }
        }

        public bool AnyHealing
        {
            get
            {
                foreach (var d in _devices.Values)
                {
                    if (d.Phase == DevicePipePhase.Healing || d.Phase == DevicePipePhase.Connecting) return true;
                }
                return false;
            }
        }

        public void Log(string message)
        {
            string line = string.Format("[{0:HH:mm:ss}] {1}", DateTime.Now, message);
            _logs.Add(line);
            if (_logs.Count > 250)
            {
                _logs.RemoveAt(0);
            }
            RaiseStateUpdated();
        }

        private void PostToUi(Action action)
        {
            if (_disposed) return;
            _uiCtx.Post(_ =>
            {
                if (!_disposed)
                {
                    try { action(); } catch { }
                }
            }, null);
        }

        private void RaiseStateUpdated()
        {
            var handler = StateUpdated;
            if (handler != null)
            {
                try { handler(this, EventArgs.Empty); } catch { }
            }
        }

        public async Task InitializeAsync()
        {
            Log("蓝牙音频优化引擎已启动");
            await RefreshDeviceListAsync();

            var initialHealth = NativeAudio.InspectSnkHealth(null, null, null, false);
            _lastDefaultRenderId = initialHealth.DefaultRenderId ?? "";
            if (!string.IsNullOrEmpty(initialHealth.DefaultRenderName))
            {
                Log("当前电脑默认输出: " + initialHealth.DefaultRenderName);
            }

            // 1. Auto-connect any phone whose Bluetooth is ALREADY connected right now
            var connectedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (Settings.AutoConnectBluetooth)
            {
                foreach (var d in _devices.Values)
                {
                    if (d.IsBluetoothOnline)
                    {
                        connectedTargets.Add(d.Id);
                    }
                }
            }

            // 2. Also include saved lastDevices if Reconnect on start is enabled
            if (Settings.Reconnect && Settings.LastDevices != null)
            {
                foreach (string id in Settings.LastDevices)
                {
                    if (_devices.ContainsKey(id))
                    {
                        connectedTargets.Add(id);
                    }
                }
            }

            foreach (string targetId in connectedTargets)
            {
                var dev = _devices[targetId];
                if (dev.IsBluetoothOnline || Settings.Reconnect)
                {
                    var ignore = ConnectDeviceAsync(targetId, dev.IsBluetoothOnline ? "启动检测到手机蓝牙在线，自动接管" : "启动自动重连上次设备", false);
                }
            }

            _watchdogTimer = new System.Windows.Forms.Timer();
            _watchdogTimer.Interval = 2500;
            _watchdogTimer.Tick += OnWatchdogTick;
            _watchdogTimer.Start();

            _renderWatcher = NativeAudio.SubscribeRenderEndpointChanges(evInfo =>
            {
                PostToUi(() => OnRealtimeRenderEndpointEvent(evInfo));
            });
        }

        private async void OnRealtimeRenderEndpointEvent(string evInfo)
        {
            if (_disposed) return;
            int seq = ++_renderChangeSeq;
            RaiseStateUpdated();

            if (!Settings.AutoHealSilent || ConnectedCount == 0) return;

            // Debounce rapid wireless dongle resets (e.g. State 4 -> State 1 within 1.3s)
            await Task.Delay(1400);
            if (_disposed || seq != _renderChangeSeq) return;

            var baseHealth = NativeAudio.InspectSnkHealth(null, null, null, false);
            _lastDefaultRenderId = baseHealth.DefaultRenderId ?? "";
            Log(string.Format("检测到电脑播放设备状态变动 ({0})，校验并重绑蓝牙音频流...",
                string.IsNullOrEmpty(baseHealth.DefaultRenderName) ? evInfo : baseHealth.DefaultRenderName));

            foreach (var d in GetDevicesSnapshot())
            {
                if (d.IsAudioOpened && !d.IsBusy)
                {
                    await RepairDeviceAsync(d.Id, "电脑播放设备变动/重连后自动重刷音频通道", false);
                }
            }
        }

        public async Task RefreshDeviceListAsync()
        {
            try
            {
                string selector = AudioPlaybackConnection.GetDeviceSelector();
                string[] props = new string[]
                {
                    "System.Devices.ContainerId",
                    "System.DeviceInterface.Bluetooth.DeviceAddress"
                };

                var found = await DeviceInformation.FindAllAsync(selector, props).AsTask();
                var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var di in found)
                {
                    seenIds.Add(di.Id);
                    ManagedPhoneDevice entry;
                    if (!_devices.TryGetValue(di.Id, out entry))
                    {
                        entry = new ManagedPhoneDevice
                        {
                            Id = di.Id,
                            Name = di.Name,
                            DeviceInfo = di
                        };

                        if (di.Properties.ContainsKey("System.Devices.ContainerId") && di.Properties["System.Devices.ContainerId"] != null)
                        {
                            Guid cid;
                            if (Guid.TryParse(di.Properties["System.Devices.ContainerId"].ToString(), out cid))
                            {
                                entry.ContainerId = cid;
                            }
                        }

                        if (di.Properties.ContainsKey("System.DeviceInterface.Bluetooth.DeviceAddress") && di.Properties["System.DeviceInterface.Bluetooth.DeviceAddress"] != null)
                        {
                            ulong addr;
                            if (ulong.TryParse(di.Properties["System.DeviceInterface.Bluetooth.DeviceAddress"].ToString(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out addr))
                            {
                                entry.BluetoothAddress = addr;
                            }
                        }

                        string snkId, snkGuid;
                        if (NativeAudio.FindSnkCaptureEndpoint(entry.ContainerId, entry.Name, out snkId, out snkGuid))
                        {
                            entry.SnkEndpointId = snkId;
                            entry.SnkGuid = snkGuid;
                        }

                        if (entry.BluetoothAddress != 0)
                        {
                            try
                            {
                                var btd = await BluetoothDevice.FromBluetoothAddressAsync(entry.BluetoothAddress).AsTask();
                                if (btd != null)
                                {
                                    entry.BtDevice = btd;
                                    string capturedId = entry.Id;
                                    btd.ConnectionStatusChanged += (sender, args) =>
                                    {
                                        PostToUi(() => OnBluetoothConnectionStatusChanged(capturedId));
                                    };
                                }
                            }
                            catch
                            {
                            }
                        }

                        UpdateIdleStatusText(entry);
                        _devices[di.Id] = entry;
                    }
                    else
                    {
                        entry.Name = di.Name;
                        entry.DeviceInfo = di;
                        if (string.IsNullOrEmpty(entry.SnkEndpointId))
                        {
                            string snkId, snkGuid;
                            if (NativeAudio.FindSnkCaptureEndpoint(entry.ContainerId, entry.Name, out snkId, out snkGuid))
                            {
                                entry.SnkEndpointId = snkId;
                                entry.SnkGuid = snkGuid;
                            }
                        }
                    }
                }

                // Remove unpaired devices that are not connected
                var toRemove = new List<string>();
                foreach (var kv in _devices)
                {
                    if (!seenIds.Contains(kv.Key) && !kv.Value.IsAudioOpened && !kv.Value.IsBusy)
                    {
                        toRemove.Add(kv.Key);
                    }
                }
                foreach (string id in toRemove)
                {
                    CleanupDeviceEntry(_devices[id]);
                    _devices.Remove(id);
                }

                RaiseStateUpdated();
            }
            catch (Exception ex)
            {
                Log("刷新蓝牙设备列表异常: " + ex.Message);
            }
        }

        private void UpdateIdleStatusText(ManagedPhoneDevice entry)
        {
            if (entry.IsAudioOpened)
            {
                entry.Phase = DevicePipePhase.ConnectedHealthy;
                entry.StatusText = "已连接 · 音频通道正常";
            }
            else if (entry.IsBluetoothOnline)
            {
                entry.Phase = DevicePipePhase.BluetoothOnly;
                entry.StatusText = entry.ManuallyDisconnected ? "蓝牙已连 · 已手动断开音频" : "蓝牙已连 · 待激活音频通道";
            }
            else
            {
                entry.Phase = DevicePipePhase.Disconnected;
                entry.StatusText = "未连接";
            }
        }

        private async void OnBluetoothConnectionStatusChanged(string deviceId)
        {
            ManagedPhoneDevice entry;
            if (!_devices.TryGetValue(deviceId, out entry)) return;

            bool btOnline = entry.IsBluetoothOnline;
            if (!btOnline)
            {
                // Phone disconnected Bluetooth -> clear manual suppression so next time phone connects it auto-takes-over!
                entry.ManuallyDisconnected = false;
                entry.BrokenSessionTicks = 0;
                entry.SilentStreamTicks = 0;
                if (!entry.IsBusy && !entry.IsAudioOpened)
                {
                    UpdateIdleStatusText(entry);
                    RaiseStateUpdated();
                }
                Log("手机蓝牙已断开: " + entry.Name);
                return;
            }

            Log("检测到手机蓝牙连入电脑: " + entry.Name);
            UpdateIdleStatusText(entry);
            RaiseStateUpdated();

            if (Settings.AutoConnectBluetooth && !entry.ManuallyDisconnected && !entry.IsAudioOpened && !entry.IsBusy)
            {
                // Allow Android/iOS SDP + AVRCP + HFP handshake to settle before opening A2DP Sink
                await Task.Delay(950);
                if (_disposed) return;
                if (entry.IsBluetoothOnline && !entry.ManuallyDisconnected && !entry.IsAudioOpened && !entry.IsBusy)
                {
                    await ConnectDeviceAsync(deviceId, "手机连入蓝牙自动接管", false);
                }
            }
        }

        public async Task ConnectDeviceAsync(string deviceId, string reason, bool isManualAction)
        {
            ManagedPhoneDevice entry;
            if (!_devices.TryGetValue(deviceId, out entry)) return;
            if (entry.IsBusy) return;

            if (isManualAction)
            {
                entry.ManuallyDisconnected = false;
            }

            entry.IsBusy = true;
            entry.LastAutoAttemptUtc = DateTime.UtcNow;
            entry.Phase = DevicePipePhase.Connecting;
            entry.StatusText = "正在建立音频通道...";
            Log(string.Format("开始连接 [{0}] ({1})", entry.Name, reason));
            RaiseStateUpdated();

            try
            {
                CloseConnectionSafe(entry);
                await Task.Delay(200);

                // Refresh SNK endpoint mapping if newly created
                if (string.IsNullOrEmpty(entry.SnkEndpointId))
                {
                    string snkId, snkGuid;
                    if (NativeAudio.FindSnkCaptureEndpoint(entry.ContainerId, entry.Name, out snkId, out snkGuid))
                    {
                        entry.SnkEndpointId = snkId;
                        entry.SnkGuid = snkGuid;
                    }
                }

                int maxAttempts = isManualAction ? 3 : 2;
                string lastErr = "连接失败";
                bool openedOk = false;

                for (int attempt = 1; attempt <= maxAttempts; attempt++)
                {
                    if (_disposed) return;
                    if (attempt > 1)
                    {
                        entry.StatusText = string.Format("正在重试激活通道 ({0}/{1})...", attempt, maxAttempts);
                        RaiseStateUpdated();
                        await Task.Delay(850 * attempt);
                    }

                    AudioPlaybackConnection conn = null;
                    try
                    {
                        conn = AudioPlaybackConnection.TryCreateFromId(entry.Id);
                        if (conn == null)
                        {
                            lastErr = "系统无法创建音频连接对象";
                            continue;
                        }

                        entry.Connection = conn;
                        BindConnectionStateChanged(entry, conn);

                        await conn.StartAsync().AsTask();
                        var openResult = await conn.OpenAsync().AsTask();

                        if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.Success)
                        {
                            openedOk = true;
                            break;
                        }
                        else if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.RequestTimedOut)
                        {
                            lastErr = "连接超时（请确认手机在附近且蓝牙已开启）";
                        }
                        else if (openResult.Status == AudioPlaybackConnectionOpenResultStatus.DeniedBySystem)
                        {
                            lastErr = "系统拒绝打开通道，稍后自动重试";
                        }
                        else
                        {
                            Exception ext = openResult.ExtendedError;
                            lastErr = ext != null ? ("握手未就绪: " + ext.Message) : "蓝牙音频握手未完成";
                        }
                    }
                    catch (Exception ex)
                    {
                        lastErr = ex.Message;
                    }

                    CloseConnectionSafe(entry);
                }

                if (!openedOk)
                {
                    entry.Phase = entry.IsBluetoothOnline ? DevicePipePhase.BluetoothOnly : DevicePipePhase.Error;
                    entry.StatusText = isManualAction ? ("连接失败: " + lastErr) : (entry.IsBluetoothOnline ? "蓝牙已连 · 待重试音频" : "未连接");
                    Log(string.Format("[{0}] 未能打开音频通道: {1}", entry.Name, lastErr));
                    RaiseStateUpdated();
                    return;
                }

                // Post-open verification: confirm Windows Audiosrv actually activated SNK & created forwarding session!
                entry.StatusText = "已连通 · 正在校验电脑发声通道...";
                RaiseStateUpdated();
                await Task.Delay(1100);

                if (string.IsNullOrEmpty(entry.SnkEndpointId))
                {
                    string snkId, snkGuid;
                    if (NativeAudio.FindSnkCaptureEndpoint(entry.ContainerId, entry.Name, out snkId, out snkGuid))
                    {
                        entry.SnkEndpointId = snkId;
                        entry.SnkGuid = snkGuid;
                    }
                }

                var health = NativeAudio.InspectSnkHealth(entry.SnkEndpointId, entry.SnkGuid, entry.Name, true);
                entry.LastHealth = health;

                bool pipeBroken = (!string.IsNullOrEmpty(health.DefaultRenderId)) &&
                                  ((!string.IsNullOrEmpty(entry.SnkEndpointId) && !health.SnkEndpointActive) || !health.ForwardSessionActive);

                if (pipeBroken && Settings.AutoHealSilent)
                {
                    entry.Phase = DevicePipePhase.Healing;
                    entry.StatusText = "检测到假连接无声，正在自动重刷音频流...";
                    Log(string.Format("[{0}] 首次握手出现“已连接但无转发流” (SNK={1}, 转发={2})，执行自动重刷...",
                        entry.Name, health.SnkEndpointActive, health.ForwardSessionActive));
                    RaiseStateUpdated();

                    CloseConnectionSafe(entry);
                    await Task.Delay(650);

                    var conn2 = AudioPlaybackConnection.TryCreateFromId(entry.Id);
                    if (conn2 != null)
                    {
                        entry.Connection = conn2;
                        BindConnectionStateChanged(entry, conn2);
                        await conn2.StartAsync().AsTask();
                        var res2 = await conn2.OpenAsync().AsTask();
                        if (res2.Status == AudioPlaybackConnectionOpenResultStatus.Success)
                        {
                            await Task.Delay(900);
                            health = NativeAudio.InspectSnkHealth(entry.SnkEndpointId, entry.SnkGuid, entry.Name, true);
                            entry.LastHealth = health;
                        }
                    }
                }

                if (entry.IsAudioOpened)
                {
                    entry.ConnectedSinceUtc = DateTime.UtcNow;
                    entry.BrokenSessionTicks = 0;
                    entry.SilentStreamTicks = 0;
                    entry.Phase = DevicePipePhase.ConnectedHealthy;
                    entry.StatusText = health.ForwardSessionActive
                        ? "已连接 · 音频通道正常"
                        : "已连接 · 等待音频流";

                    PersistConnectedDevices();
                    Log(string.Format("[{0}] 蓝牙音频通道已就绪 -> 输出至: {1}",
                        entry.Name,
                        string.IsNullOrEmpty(health.DefaultRenderName) ? "(系统默认设备)" : health.DefaultRenderName));
                }
                else
                {
                    UpdateIdleStatusText(entry);
                }
            }
            finally
            {
                entry.IsBusy = false;
                RaiseStateUpdated();
            }
        }

        private void BindConnectionStateChanged(ManagedPhoneDevice entry, AudioPlaybackConnection conn)
        {
            conn.StateChanged += (sender, args) =>
            {
                PostToUi(() =>
                {
                    // Guard against stale closed connection events wiping out a newly re-opened connection!
                    if (!ReferenceEquals(entry.Connection, sender))
                    {
                        try { sender.Dispose(); } catch { }
                        return;
                    }

                    if (sender.State == AudioPlaybackConnectionState.Closed)
                    {
                        entry.Connection = null;
                        try { sender.Dispose(); } catch { }
                        UpdateIdleStatusText(entry);
                        Log(string.Format("[{0}] 音频流已关闭", entry.Name));
                        RaiseStateUpdated();

                        // If phone is STILL connected over Bluetooth and user didn't manually disconnect, schedule gentle recovery
                        if (Settings.AutoConnectBluetooth && !entry.ManuallyDisconnected && !entry.IsBusy && entry.IsBluetoothOnline)
                        {
                            ScheduleDelayedReconnect(entry.Id, "蓝牙保持在线但音频流意外断开，自动恢复", 1500);
                        }
                    }
                });
            };
        }

        private async void ScheduleDelayedReconnect(string deviceId, string reason, int delayMs)
        {
            await Task.Delay(delayMs);
            if (_disposed) return;
            ManagedPhoneDevice entry;
            if (_devices.TryGetValue(deviceId, out entry))
            {
                if (!entry.IsAudioOpened && !entry.IsBusy && !entry.ManuallyDisconnected && entry.IsBluetoothOnline)
                {
                    await ConnectDeviceAsync(deviceId, reason, false);
                }
            }
        }

        public void DisconnectDevice(string deviceId, bool isManualUserClick)
        {
            ManagedPhoneDevice entry;
            if (!_devices.TryGetValue(deviceId, out entry)) return;

            if (isManualUserClick)
            {
                entry.ManuallyDisconnected = true;
            }

            CloseConnectionSafe(entry);
            UpdateIdleStatusText(entry);
            PersistConnectedDevices();
            Log(string.Format("已断开 [{0}] 音频转发", entry.Name));
            RaiseStateUpdated();
        }

        public async Task RepairDeviceAsync(string deviceId, string reason, bool isManualClick)
        {
            ManagedPhoneDevice entry;
            if (!_devices.TryGetValue(deviceId, out entry)) return;
            if (entry.IsBusy) return;

            entry.LastAutoHealUtc = DateTime.UtcNow;
            entry.BrokenSessionTicks = 0;
            entry.SilentStreamTicks = 0;

            if (isManualClick)
            {
                entry.ManuallyDisconnected = false;
                NativeAudio.UnmuteDefaultRenderEndpoint();
            }

            entry.IsBusy = true;
            entry.Phase = DevicePipePhase.Healing;
            entry.StatusText = "正在重刷音频通道...";
            Log(string.Format("执行音频重刷 [{0}]: {1}", entry.Name, reason));
            RaiseStateUpdated();

            try
            {
                CloseConnectionSafe(entry);
                await Task.Delay(650);
            }
            finally
            {
                entry.IsBusy = false;
            }

            await ConnectDeviceAsync(deviceId, reason, isManualClick);
        }

        public async Task RepairAllActiveAsync(string reason, bool isManualClick)
        {
            if (isManualClick)
            {
                NativeAudio.UnmuteDefaultRenderEndpoint();
            }

            var targets = new List<string>();
            foreach (var d in _devices.Values)
            {
                if (d.IsAudioOpened || (!d.ManuallyDisconnected && d.IsBluetoothOnline))
                {
                    targets.Add(d.Id);
                }
            }

            if (targets.Count == 0 && isManualClick && Settings.LastDevices != null && Settings.LastDevices.Count > 0)
            {
                foreach (string id in Settings.LastDevices)
                {
                    if (_devices.ContainsKey(id)) targets.Add(id);
                }
            }

            if (targets.Count == 0)
            {
                Log("当前无可重刷设备（请确认手机蓝牙已开启并配对）");
                return;
            }

            foreach (string id in targets)
            {
                await RepairDeviceAsync(id, reason, isManualClick);
            }
        }

        public async Task SwitchRenderDeviceAsync(string renderEndpointId, string renderName)
        {
            if (string.IsNullOrEmpty(renderEndpointId)) return;
            if (NativeAudio.SetDefaultRenderEndpoint(renderEndpointId))
            {
                _lastDefaultRenderId = renderEndpointId;
                Log("已切换电脑默认播放设备 -> " + renderName);
                await Task.Delay(500);

                // Re-bind any active Bluetooth audio stream onto the newly selected speaker/headset
                var openIds = new List<string>();
                foreach (var d in _devices.Values)
                {
                    if (d.IsAudioOpened && !d.IsBusy) openIds.Add(d.Id);
                }
                foreach (string id in openIds)
                {
                    var health = NativeAudio.InspectSnkHealth(_devices[id].SnkEndpointId, _devices[id].SnkGuid, _devices[id].Name, true);
                    _devices[id].LastHealth = health;
                    if (!health.ForwardSessionActive)
                    {
                        await RepairDeviceAsync(id, "切换播放设备后重绑蓝牙音频流", false);
                    }
                }
                RaiseStateUpdated();
            }
        }

        private async void OnWatchdogTick(object sender, EventArgs e)
        {
            if (_disposed) return;

            // 1. Detect PC Default Render Device change or 2.4G wireless headset transient bounce (State 4 -> 1)
            var baseHealth = NativeAudio.InspectSnkHealth(null, null, null, false);
            string curRenderId = baseHealth.DefaultRenderId ?? "";
            if (!string.Equals(curRenderId, _lastDefaultRenderId, StringComparison.OrdinalIgnoreCase))
            {
                string prevId = _lastDefaultRenderId;
                _lastDefaultRenderId = curRenderId;
                if (!string.IsNullOrEmpty(curRenderId))
                {
                    Log("检测到电脑默认输出设备变化 -> " + baseHealth.DefaultRenderName);
                    if (Settings.AutoHealSilent && ConnectedCount > 0 && !_renderRebindPending)
                    {
                        _renderRebindPending = true;
                        await Task.Delay(1100);
                        _renderRebindPending = false;
                        if (_disposed) return;

                        foreach (var d in GetDevicesSnapshot())
                        {
                            if (d.IsAudioOpened && !d.IsBusy)
                            {
                                var h = NativeAudio.InspectSnkHealth(d.SnkEndpointId, d.SnkGuid, d.Name, true);
                                d.LastHealth = h;
                                if (!h.ForwardSessionActive || !string.IsNullOrEmpty(prevId))
                                {
                                    await RepairDeviceAsync(d.Id, "输出设备重连/切换后自动重刷音频通道", false);
                                }
                            }
                        }
                    }
                }
            }

            // 2. Inspect each device's audio pipeline health & auto-takeover missed Bluetooth connections
            foreach (var d in GetDevicesSnapshot())
            {
                if (d.IsBusy) continue;

                if (d.IsAudioOpened)
                {
                    var h = NativeAudio.InspectSnkHealth(d.SnkEndpointId, d.SnkGuid, d.Name, true);
                    d.LastHealth = h;
                    if (h.WasAutoUnmuted)
                    {
                        Log(string.Format("[{0}] 检测到系统内部蓝牙转发流被静音/压低，已自动恢复 100%", d.Name));
                    }

                    if (Settings.AutoHealSilent &&
                        (DateTime.UtcNow - d.ConnectedSinceUtc).TotalSeconds > 4.5 &&
                        (DateTime.UtcNow - d.LastAutoHealUtc).TotalSeconds > 25.0 &&
                        !string.IsNullOrEmpty(h.DefaultRenderId))
                    {
                        bool sessionMissing = (!string.IsNullOrEmpty(d.SnkEndpointId) && !h.SnkEndpointActive) || !h.ForwardSessionActive;
                        if (sessionMissing)
                        {
                            d.BrokenSessionTicks++;
                            if (d.BrokenSessionTicks >= 2)
                            {
                                await RepairDeviceAsync(d.Id, "后台巡检发现系统转发会话脱落，自动修复", false);
                                continue;
                            }
                        }
                        else
                        {
                            d.BrokenSessionTicks = 0;
                        }

                        // Phone is actively sending Bluetooth audio, speaker is unmuted, yet render session has 0 output
                        bool streamStalled = h.SnkInputPeak > 0.015f &&
                                             !h.DefaultRenderMuted &&
                                             h.DefaultRenderVolume > 0.02f &&
                                             h.ForwardSessionPeak < 0.0001f &&
                                             h.DefaultRenderPeak < 0.0001f;
                        if (streamStalled)
                        {
                            d.SilentStreamTicks++;
                            if (d.SilentStreamTicks >= 3)
                            {
                                await RepairDeviceAsync(d.Id, "检测到手机有声音输入但电脑无声输出，自动重刷通道", false);
                                continue;
                            }
                        }
                        else
                        {
                            d.SilentStreamTicks = 0;
                        }
                    }
                }
                else
                {
                    UpdateIdleStatusText(d);
                    if (Settings.AutoConnectBluetooth &&
                        !d.ManuallyDisconnected &&
                        d.IsBluetoothOnline &&
                        (DateTime.UtcNow - d.LastAutoAttemptUtc).TotalSeconds > 15.0)
                    {
                        await ConnectDeviceAsync(d.Id, "巡检发现手机蓝牙在线，自动激活音频", false);
                    }
                }
            }

            RaiseStateUpdated();
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                PostToUi(async () =>
                {
                    Log("电脑从睡眠/休眠唤醒，3秒后自动检查并恢复蓝牙音频...");
                    await Task.Delay(3200);
                    if (_disposed) return;
                    await RefreshDeviceListAsync();
                    await RepairAllActiveAsync("系统唤醒后自动恢复蓝牙音频通道", false);
                });
            }
        }

        public void PersistConnectedDevices()
        {
            var ids = new List<string>();
            foreach (var d in _devices.Values)
            {
                if (d.IsAudioOpened)
                {
                    ids.Add(d.Id);
                }
            }
            if (ids.Count > 0)
            {
                Settings.LastDevices = ids;
            }
            Settings.Save();
        }

        private void CloseConnectionSafe(ManagedPhoneDevice entry)
        {
            var conn = entry.Connection;
            entry.Connection = null;
            if (conn != null)
            {
                try { conn.Dispose(); } catch { }
            }
        }

        private void CleanupDeviceEntry(ManagedPhoneDevice entry)
        {
            CloseConnectionSafe(entry);
            var btd = entry.BtDevice;
            entry.BtDevice = null;
            if (btd != null)
            {
                try { btd.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            SystemEvents.PowerModeChanged -= OnPowerModeChanged;

            if (_watchdogTimer != null)
            {
                _watchdogTimer.Stop();
                _watchdogTimer.Dispose();
                _watchdogTimer = null;
            }

            if (_renderWatcher != null)
            {
                _renderWatcher.Dispose();
                _renderWatcher = null;
            }

            // Save connected devices BEFORE closing connections on exit!
            PersistConnectedDevices();

            foreach (var d in _devices.Values)
            {
                CleanupDeviceEntry(d);
            }
            _devices.Clear();
        }
    }
}
