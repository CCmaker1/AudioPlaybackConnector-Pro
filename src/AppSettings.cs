using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;

namespace AudioPlaybackConnectorPro
{
    [DataContract]
    public class AppSettings
    {
        [DataMember(Name = "schemaVersion", Order = 1)]
        public int SchemaVersion { get; set; }

        [DataMember(Name = "reconnect", Order = 2)]
        public bool Reconnect { get; set; }

        [DataMember(Name = "autoConnectBluetooth", Order = 3)]
        public bool AutoConnectBluetooth { get; set; }

        [DataMember(Name = "autoHealSilent", Order = 4)]
        public bool AutoHealSilent { get; set; }

        [DataMember(Name = "showBalloonTips", Order = 5)]
        public bool ShowBalloonTips { get; set; }

        [DataMember(Name = "lastDevices", Order = 6)]
        public List<string> LastDevices { get; set; }

        public AppSettings()
        {
            SchemaVersion = 0;
            Reconnect = true;
            AutoConnectBluetooth = true;
            AutoHealSilent = true;
            ShowBalloonTips = false;
            LastDevices = new List<string>();
        }

        public static string GetConfigPath()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(exeDir, "AudioPlaybackConnector.json");
        }

        public static AppSettings Load()
        {
            string path = GetConfigPath();
            try
            {
                if (File.Exists(path))
                {
                    byte[] raw = File.ReadAllBytes(path);
                    if (raw.Length > 0)
                    {
                        var ser = new DataContractJsonSerializer(typeof(AppSettings));
                        using (var ms = new MemoryStream(raw))
                        {
                            var loaded = ser.ReadObject(ms) as AppSettings;
                            if (loaded != null)
                            {
                                if (loaded.LastDevices == null)
                                {
                                    loaded.LastDevices = new List<string>();
                                }
                                // Migrate from v1.3.1 config (SchemaVersion == 0)
                                if (loaded.SchemaVersion < 2)
                                {
                                    loaded.SchemaVersion = 2;
                                    loaded.Reconnect = true;
                                    loaded.AutoConnectBluetooth = true;
                                    loaded.AutoHealSilent = true;
                                    loaded.Save();
                                }
                                return loaded;
                            }
                        }
                    }
                }
            }
            catch
            {
            }

            var def = new AppSettings();
            def.SchemaVersion = 2;
            def.Save();
            return def;
        }

        public void Save()
        {
            try
            {
                if (SchemaVersion < 2) SchemaVersion = 2;
                if (LastDevices == null) LastDevices = new List<string>();

                string path = GetConfigPath();
                var ser = new DataContractJsonSerializer(typeof(AppSettings));
                using (var ms = new MemoryStream())
                {
                    ser.WriteObject(ms, this);
                    byte[] bytes = ms.ToArray();
                    File.WriteAllBytes(path, bytes);
                }
            }
            catch
            {
            }
        }

        private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValueName = "AudioPlaybackConnector";

        public static bool IsAutoStartEnabled()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false))
                {
                    if (key == null) return false;
                    object val = key.GetValue(RunValueName);
                    return val != null && val.ToString().Length > 0;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void SetAutoStart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true))
                {
                    if (key == null) return;
                    if (enable)
                    {
                        string exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                        key.SetValue(RunValueName, "\"" + exePath + "\" --tray");
                    }
                    else
                    {
                        key.DeleteValue(RunValueName, false);
                    }
                }
            }
            catch
            {
            }
        }
    }
}
