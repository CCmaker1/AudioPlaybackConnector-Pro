using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace AudioPlaybackConnectorPro
{
    public class RenderEndpointInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
        public float Volume { get; set; }
        public bool Muted { get; set; }
        public float Peak { get; set; }
    }

    public class SnkAudioHealth
    {
        public string SnkEndpointId { get; set; }
        public bool SnkEndpointExists { get; set; }
        public bool SnkEndpointActive { get; set; }
        public float SnkInputPeak { get; set; }
        public bool WasAutoUnmuted { get; set; }

        public string DefaultRenderId { get; set; }
        public string DefaultRenderName { get; set; }
        public float DefaultRenderVolume { get; set; }
        public bool DefaultRenderMuted { get; set; }
        public float DefaultRenderPeak { get; set; }

        public bool ForwardSessionFound { get; set; }
        public bool ForwardSessionActive { get; set; }
        public float ForwardSessionPeak { get; set; }
    }

    internal static class NativeAudio
    {
        [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), ComImport]
        private class MMDeviceEnumeratorComObject { }

        [Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"), ComImport]
        private class PolicyConfigClientComObject { }

        private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
        private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(EDataFlow dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
            int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
            int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
        }

        [Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMNotificationClient
        {
            [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, int dwNewState);
            [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
            [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
            [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PROPERTYKEY key);
        }

        private sealed class RenderEndpointWatcher : IMMNotificationClient, IDisposable
        {
            private IMMDeviceEnumerator _enumerator;
            private readonly Action<string> _onRenderChange;

            public RenderEndpointWatcher(Action<string> onRenderChange)
            {
                _onRenderChange = onRenderChange;
                _enumerator = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                _enumerator.RegisterEndpointNotificationCallback(this);
            }

            public int OnDeviceStateChanged(string pwstrDeviceId, int dwNewState)
            {
                if (!string.IsNullOrEmpty(pwstrDeviceId) && pwstrDeviceId.StartsWith("{0.0.0.00000000}.", StringComparison.OrdinalIgnoreCase))
                {
                    if (_onRenderChange != null) _onRenderChange("state:" + dwNewState);
                }
                return 0;
            }

            public int OnDeviceAdded(string pwstrDeviceId) { return 0; }
            public int OnDeviceRemoved(string pwstrDeviceId) { return 0; }

            public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string pwstrDefaultDeviceId)
            {
                if (flow == EDataFlow.eRender && role == ERole.eMultimedia)
                {
                    if (_onRenderChange != null) _onRenderChange("default:" + (pwstrDefaultDeviceId ?? ""));
                }
                return 0;
            }

            public int OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) { return 0; }

            public void Dispose()
            {
                var en = _enumerator;
                _enumerator = null;
                if (en != null)
                {
                    try { en.UnregisterEndpointNotificationCallback(this); } catch { }
                    ReleaseCom(en);
                }
            }
        }

        public static IDisposable SubscribeRenderEndpointChanges(Action<string> callback)
        {
            try
            {
                return new RenderEndpointWatcher(callback);
            }
            catch
            {
                return null;
            }
        }

        public static bool ToggleRenderEndpointMute(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId)) return false;
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object oVol = null;
            try
            {
                en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                if (en.GetDevice(endpointId, out dev) == 0 && dev != null)
                {
                    Guid iidVol = typeof(IAudioEndpointVolume).GUID;
                    if (dev.Activate(ref iidVol, 23, IntPtr.Zero, out oVol) == 0 && oVol != null)
                    {
                        var v = (IAudioEndpointVolume)oVol;
                        bool muted;
                        v.GetMute(out muted);
                        Guid ctx = Guid.Empty;
                        v.SetMute(!muted, ref ctx);
                        return true;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(oVol);
                ReleaseCom(dev);
                ReleaseCom(en);
            }
            return false;
        }

        [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            int GetCount(out uint pcDevices);
            int Item(uint nDevice, out IMMDevice ppDevice);
        }

        [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
            int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
            int GetState(out int pdwState);
        }

        [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPropertyStore
        {
            int GetCount(out uint cProps);
            int GetAt(uint iProp, out PROPERTYKEY pkey);
            int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPERTYKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROPVARIANT
        {
            public ushort vt;
            public ushort r1;
            public ushort r2;
            public ushort r3;
            public IntPtr p;
            public int p2;
        }

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);

        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr pNotify);
            int UnregisterControlChangeNotify(IntPtr pNotify);
            int GetChannelCount(out uint pnChannelCount);
            int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            int GetMasterVolumeLevel(out float pfLevelDB);
            int GetMasterVolumeLevelScalar(out float pfLevel);
            int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioMeterInformation
        {
            int GetPeakValue(out float pfPeak);
        }

        [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
            int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
            int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
        }

        [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            int GetCount(out int SessionCount);
            int GetSession(int SessionCount, out IAudioSessionControl Session);
        }

        [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl
        {
            int GetState(out int pRetVal);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        }

        [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            int GetState(out int pRetVal);
            int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
            int GetGroupingParam(out Guid pRetVal);
            int SetGroupingParam(ref Guid Override, ref Guid EventContext);
            int RegisterAudioSessionNotification(IntPtr NewNotifications);
            int UnregisterAudioSessionNotification(IntPtr NewNotifications);
            int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
            int GetProcessId(out uint pRetVal);
            int IsSystemSoundsSession();
        }

        [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ISimpleAudioVolume
        {
            int SetMasterVolume(float fLevel, ref Guid EventContext);
            int GetMasterVolume(out float pfLevel);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid EventContext);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }

        [Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPolicyConfig
        {
            int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr ppFormat);
            int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr ppFormat);
            int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
            int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr mixFormat);
            int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, IntPtr pmftDefaultPeriod, IntPtr pmftMinimumPeriod);
            int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pmftPeriod);
            int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
            int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr mode);
            int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, ref PROPERTYKEY key, out PROPVARIANT pv);
            int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bFxStore, ref PROPERTYKEY key, ref PROPVARIANT pv);
            int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int role);
            int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bVisible);
        }

        private static string GetFriendlyName(IMMDevice dev)
        {
            IPropertyStore store = null;
            try
            {
                if (dev.OpenPropertyStore(0, out store) != 0 || store == null) return "(未知设备)";
                var pk = new PROPERTYKEY { fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), pid = 14 };
                PROPVARIANT pv;
                if (store.GetValue(ref pk, out pv) == 0)
                {
                    try
                    {
                        if (pv.vt == 31 && pv.p != IntPtr.Zero)
                        {
                            return Marshal.PtrToStringUni(pv.p);
                        }
                    }
                    finally
                    {
                        PropVariantClear(ref pv);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(store);
            }
            return "(未知设备)";
        }

        private static void ReleaseCom(object obj)
        {
            if (obj != null && Marshal.IsComObject(obj))
            {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }

        /// <summary>
        /// Resolves the hidden Windows BthA2dp Capture MMDevice ID ({0.0.1.00000000}.{guid}) and subkey GUID
        /// for a paired Bluetooth A2DP Sink source device via ContainerId + "A2DP SNK" adapter name.
        /// </summary>
        public static bool FindSnkCaptureEndpoint(Guid containerId, string deviceName, out string endpointId, out string snkGuid)
        {
            endpointId = null;
            snkGuid = null;
            string fallbackGuid = null;

            const string captureRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture";
            const string propAdapterDesc = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
            const string propContainerId = "{8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c},2";

            try
            {
                using (RegistryKey capRoot = Registry.LocalMachine.OpenSubKey(captureRegPath, false))
                {
                    if (capRoot == null) return false;
                    foreach (string subName in capRoot.GetSubKeyNames())
                    {
                        using (RegistryKey propKey = capRoot.OpenSubKey(subName + @"\Properties", false))
                        {
                            if (propKey == null) continue;
                            object descObj = propKey.GetValue(propAdapterDesc);
                            string desc = descObj != null ? descObj.ToString() : "";
                            if (desc.IndexOf("A2DP SNK", StringComparison.OrdinalIgnoreCase) < 0)
                            {
                                continue;
                            }

                            if (containerId != Guid.Empty)
                            {
                                byte[] rawCont = propKey.GetValue(propContainerId) as byte[];
                                if (rawCont != null && rawCont.Length >= 24 && BitConverter.ToUInt16(rawCont, 0) == 72)
                                {
                                    byte[] guidBytes = new byte[16];
                                    Buffer.BlockCopy(rawCont, 8, guidBytes, 0, 16);
                                    Guid regGuid = new Guid(guidBytes);
                                    if (regGuid == containerId)
                                    {
                                        snkGuid = subName;
                                        endpointId = "{0.0.1.00000000}." + subName;
                                        return true;
                                    }
                                }
                            }

                            if (!string.IsNullOrEmpty(deviceName) &&
                                desc.StartsWith(deviceName, StringComparison.OrdinalIgnoreCase))
                            {
                                fallbackGuid = subName;
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            if (!string.IsNullOrEmpty(fallbackGuid))
            {
                snkGuid = fallbackGuid;
                endpointId = "{0.0.1.00000000}." + fallbackGuid;
                return true;
            }
            return false;
        }

        public static List<RenderEndpointInfo> GetActiveRenderEndpoints()
        {
            var list = new List<RenderEndpointInfo>();
            IMMDeviceEnumerator en = null;
            IMMDevice defDev = null;
            IMMDeviceCollection col = null;
            try
            {
                en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                string defId = "";
                if (en.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out defDev) == 0 && defDev != null)
                {
                    defDev.GetId(out defId);
                }

                if (en.EnumAudioEndpoints(EDataFlow.eRender, 1, out col) == 0 && col != null)
                {
                    uint count;
                    col.GetCount(out count);
                    for (uint i = 0; i < count; i++)
                    {
                        IMMDevice d = null;
                        try
                        {
                            if (col.Item(i, out d) == 0 && d != null)
                            {
                                string id;
                                d.GetId(out id);
                                string name = GetFriendlyName(d);
                                float vol = 1.0f;
                                bool mute = false;
                                float peak = 0.0f;

                                object oVol = null;
                                Guid iidVol = typeof(IAudioEndpointVolume).GUID;
                                if (d.Activate(ref iidVol, 23, IntPtr.Zero, out oVol) == 0 && oVol != null)
                                {
                                    try
                                    {
                                        var v = (IAudioEndpointVolume)oVol;
                                        v.GetMasterVolumeLevelScalar(out vol);
                                        v.GetMute(out mute);
                                    }
                                    finally { ReleaseCom(oVol); }
                                }

                                object oMeter = null;
                                Guid iidMeter = typeof(IAudioMeterInformation).GUID;
                                if (d.Activate(ref iidMeter, 23, IntPtr.Zero, out oMeter) == 0 && oMeter != null)
                                {
                                    try
                                    {
                                        ((IAudioMeterInformation)oMeter).GetPeakValue(out peak);
                                    }
                                    finally { ReleaseCom(oMeter); }
                                }

                                list.Add(new RenderEndpointInfo
                                {
                                    Id = id,
                                    Name = name,
                                    IsDefault = string.Equals(id, defId, StringComparison.OrdinalIgnoreCase),
                                    Volume = vol,
                                    Muted = mute,
                                    Peak = peak
                                });
                            }
                        }
                        finally
                        {
                            ReleaseCom(d);
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(col);
                ReleaseCom(defDev);
                ReleaseCom(en);
            }
            return list;
        }

        public static bool SetDefaultRenderEndpoint(string endpointId)
        {
            if (string.IsNullOrEmpty(endpointId)) return false;
            IPolicyConfig pc = null;
            try
            {
                pc = (IPolicyConfig)(new PolicyConfigClientComObject());
                pc.SetDefaultEndpoint(endpointId, 0); // eConsole
                pc.SetDefaultEndpoint(endpointId, 1); // eMultimedia
                pc.SetDefaultEndpoint(endpointId, 2); // eCommunications
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                ReleaseCom(pc);
            }
        }

        public static bool UnmuteDefaultRenderEndpoint()
        {
            IMMDeviceEnumerator en = null;
            IMMDevice defDev = null;
            object oVol = null;
            try
            {
                en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());
                if (en.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out defDev) == 0 && defDev != null)
                {
                    Guid iidVol = typeof(IAudioEndpointVolume).GUID;
                    if (defDev.Activate(ref iidVol, 23, IntPtr.Zero, out oVol) == 0 && oVol != null)
                    {
                        var v = (IAudioEndpointVolume)oVol;
                        Guid ctx = Guid.Empty;
                        v.SetMute(false, ref ctx);
                        float level;
                        v.GetMasterVolumeLevelScalar(out level);
                        if (level < 0.05f)
                        {
                            v.SetMasterVolumeLevelScalar(0.35f, ref ctx);
                        }
                        return true;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(oVol);
                ReleaseCom(defDev);
                ReleaseCom(en);
            }
            return false;
        }

        public static SnkAudioHealth InspectSnkHealth(string snkEndpointId, string snkGuid, string deviceName, bool autoUnmutePipe)
        {
            var health = new SnkAudioHealth();
            health.SnkEndpointId = snkEndpointId;

            IMMDeviceEnumerator en = null;
            IMMDevice defRender = null;
            IMMDevice snkDev = null;
            object oRenderVol = null;
            object oRenderMeter = null;
            object oSessionMgr = null;
            IAudioSessionEnumerator sessEnum = null;

            try
            {
                en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorComObject());

                // 1. Inspect Default Render Endpoint & Audiosrv SNK forwarding session
                if (en.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out defRender) == 0 && defRender != null)
                {
                    string defId;
                    defRender.GetId(out defId);
                    health.DefaultRenderId = defId;
                    health.DefaultRenderName = GetFriendlyName(defRender);

                    Guid iidVol = typeof(IAudioEndpointVolume).GUID;
                    if (defRender.Activate(ref iidVol, 23, IntPtr.Zero, out oRenderVol) == 0 && oRenderVol != null)
                    {
                        var rv = (IAudioEndpointVolume)oRenderVol;
                        float rvol;
                        bool rmute;
                        rv.GetMasterVolumeLevelScalar(out rvol);
                        rv.GetMute(out rmute);
                        health.DefaultRenderVolume = rvol;
                        health.DefaultRenderMuted = rmute;
                    }

                    Guid iidMeter = typeof(IAudioMeterInformation).GUID;
                    if (defRender.Activate(ref iidMeter, 23, IntPtr.Zero, out oRenderMeter) == 0 && oRenderMeter != null)
                    {
                        float rpeak;
                        ((IAudioMeterInformation)oRenderMeter).GetPeakValue(out rpeak);
                        health.DefaultRenderPeak = rpeak;
                    }

                    Guid iidSess = typeof(IAudioSessionManager2).GUID;
                    if (defRender.Activate(ref iidSess, 23, IntPtr.Zero, out oSessionMgr) == 0 && oSessionMgr != null)
                    {
                        if (((IAudioSessionManager2)oSessionMgr).GetSessionEnumerator(out sessEnum) == 0 && sessEnum != null)
                        {
                            int count;
                            sessEnum.GetCount(out count);
                            for (int i = 0; i < count; i++)
                            {
                                IAudioSessionControl ctrl = null;
                                try
                                {
                                    if (sessEnum.GetSession(i, out ctrl) == 0 && ctrl != null)
                                    {
                                        var c2 = (IAudioSessionControl2)ctrl;
                                        string sid = "";
                                        string dname = "";
                                        c2.GetSessionIdentifier(out sid);
                                        c2.GetDisplayName(out dname);

                                        bool match = false;
                                        if (!string.IsNullOrEmpty(snkGuid) && !string.IsNullOrEmpty(sid) &&
                                            sid.IndexOf(snkGuid, StringComparison.OrdinalIgnoreCase) >= 0)
                                        {
                                            match = true;
                                        }
                                        else if (!string.IsNullOrEmpty(dname) &&
                                                 dname.IndexOf("A2DP SNK", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                                 (string.IsNullOrEmpty(deviceName) || dname.IndexOf(deviceName, StringComparison.OrdinalIgnoreCase) >= 0))
                                        {
                                            match = true;
                                        }

                                        if (match)
                                        {
                                            health.ForwardSessionFound = true;
                                            int st;
                                            c2.GetState(out st);
                                            if (st == 1) health.ForwardSessionActive = true;

                                            var sav = (ISimpleAudioVolume)ctrl;
                                            float svol;
                                            bool smute;
                                            sav.GetMasterVolume(out svol);
                                            sav.GetMute(out smute);
                                            if (autoUnmutePipe && (smute || svol < 0.99f))
                                            {
                                                Guid ctx = Guid.Empty;
                                                sav.SetMute(false, ref ctx);
                                                sav.SetMasterVolume(1.0f, ref ctx);
                                                health.WasAutoUnmuted = true;
                                            }

                                            var smeter = (IAudioMeterInformation)ctrl;
                                            float speak;
                                            smeter.GetPeakValue(out speak);
                                            if (speak > health.ForwardSessionPeak)
                                            {
                                                health.ForwardSessionPeak = speak;
                                            }

                                            if (health.ForwardSessionActive) break;
                                        }
                                    }
                                }
                                finally
                                {
                                    ReleaseCom(ctrl);
                                }
                            }
                        }
                    }
                }

                // 2. Inspect hidden BthA2dp Capture Endpoint directly
                if (!string.IsNullOrEmpty(snkEndpointId))
                {
                    if (en.GetDevice(snkEndpointId, out snkDev) == 0 && snkDev != null)
                    {
                        health.SnkEndpointExists = true;
                        int st;
                        snkDev.GetState(out st);
                        health.SnkEndpointActive = (st == 1);

                        if (health.SnkEndpointActive)
                        {
                            object oSnkVol = null;
                            Guid iidVol = typeof(IAudioEndpointVolume).GUID;
                            if (snkDev.Activate(ref iidVol, 23, IntPtr.Zero, out oSnkVol) == 0 && oSnkVol != null)
                            {
                                try
                                {
                                    var sv = (IAudioEndpointVolume)oSnkVol;
                                    float svol;
                                    bool smute;
                                    sv.GetMasterVolumeLevelScalar(out svol);
                                    sv.GetMute(out smute);
                                    if (autoUnmutePipe && (smute || svol < 0.99f))
                                    {
                                        Guid ctx = Guid.Empty;
                                        sv.SetMute(false, ref ctx);
                                        sv.SetMasterVolumeLevelScalar(1.0f, ref ctx);
                                        health.WasAutoUnmuted = true;
                                    }
                                }
                                finally { ReleaseCom(oSnkVol); }
                            }

                            object oSnkMeter = null;
                            Guid iidMeter = typeof(IAudioMeterInformation).GUID;
                            if (snkDev.Activate(ref iidMeter, 23, IntPtr.Zero, out oSnkMeter) == 0 && oSnkMeter != null)
                            {
                                try
                                {
                                    float speak;
                                    ((IAudioMeterInformation)oSnkMeter).GetPeakValue(out speak);
                                    health.SnkInputPeak = speak;
                                }
                                finally { ReleaseCom(oSnkMeter); }
                            }
                        }
                    }
                }
            }
            catch
            {
            }
            finally
            {
                ReleaseCom(sessEnum);
                ReleaseCom(oSessionMgr);
                ReleaseCom(oRenderMeter);
                ReleaseCom(oRenderVol);
                ReleaseCom(snkDev);
                ReleaseCom(defRender);
                ReleaseCom(en);
            }

            return health;
        }
    }
}
