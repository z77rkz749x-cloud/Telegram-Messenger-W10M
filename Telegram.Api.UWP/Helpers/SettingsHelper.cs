// 
// This is the source code of Telegram for Windows Phone v. 3.x.x.
// It is licensed under GNU GPL v. 2 or later.
// You should have received a copy of the license in this archive (see LICENSE).
// 
// Copyright Evgeny Nadymov, 2013-present.
// 
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Xml;
using Telegram.Api;
using Telegram.Api.TL;
#if WINDOWS_PHONE
using System.Windows;
using System.IO.IsolatedStorage;
#else
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.Storage;
#endif

namespace Telegram.Api.Helpers
{
#if WINDOWS_PHONE
    public static class SettingsHelper
    {
        private static readonly object SyncLock = new object();

        public static void CrossThreadAccess(Action<IsolatedStorageSettings> action)
        {
            lock (SyncLock)
            {
                try
                {
                    action(IsolatedStorageSettings.ApplicationSettings);
                }
                catch (Exception e)
                {
                    Execute.ShowDebugMessage("SettingsHelper.CrossThreadAccess" + e);
                }
            }
        }

        public static T GetValue<T>(string key)
        {
            T result;
            lock (SyncLock)
            {
                try
                {
                    if (IsolatedStorageSettings.ApplicationSettings.TryGetValue(key, out result))
                    {
                        return result;
                    }

                    result = default(T);
                }
                catch (Exception e)
                {
                    Logs.Log.Write("SettingsHelper.GetValue " + e);
                    result = default(T);
                }
            }
            return result;
        }

        public static object GetValue(string key)
        {
            object result;
            lock (SyncLock)
            {
                try
                {
                    if (IsolatedStorageSettings.ApplicationSettings.TryGetValue(key, out result))
                    {
                        return result;
                    }

                    result = null;
                }
                catch (Exception e)
                {
                    Logs.Log.Write("SettingsHelper.GetValue " + e);
                    result = null;
                }
            }
            return result;
        }

        public static void SetValue(string key, object value)
        {
            lock (SyncLock)
            {
                IsolatedStorageSettings.ApplicationSettings[key] = value;
                IsolatedStorageSettings.ApplicationSettings.Save();
            }
        }

        public static void RemoveValue(string key)
        {
            lock (SyncLock)
            {
                IsolatedStorageSettings.ApplicationSettings.Remove(key);
            }
        }
    }
#elif WIN_RT
    public static class SettingsHelper
    {
        private static readonly object SyncLock = new object();
        private static readonly Dictionary<string, object> MirrorSettings = new Dictionary<string, object>();
        private static TLConfig _cachedConfig;
        private static bool _configLoaded;
        private const string ConfigBinaryFileName = "tl_config.bin";

        private static string ConfigFilePath
        {
            get { return Path.Combine(ApplicationData.Current.LocalFolder.Path, ConfigBinaryFileName); }
        }

        public static void CrossThreadAccess(Action<Dictionary<string, object>> action)
        {
            lock (SyncLock)
            {
                try
                {
                    foreach (var kvp in ApplicationData.Current.LocalSettings.Values)
                    {
                        MirrorSettings[kvp.Key] = kvp.Value;
                    }
                    var cfg = LoadConfigInternal();
                    if (cfg != null)
                    {
                        MirrorSettings[Constants.ConfigKey] = cfg;
                    }
                    action(MirrorSettings);
                }
                catch (Exception e)
                {
                    Logs.Log.Write("SettingsHelper.CrossThreadAccess " + e);
                }
            }
        }

        public static T GetValue<T>(string key)
        {
            var val = GetValue(key);
            if (val == null)
            {
                return default(T);
            }

            try
            {
                if (val is T)
                {
                    return (T)val;
                }

                return (T)Convert.ChangeType(val, typeof(T), CultureInfo.InvariantCulture);
            }
            catch (Exception e)
            {
                Logs.Log.Write("SettingsHelper.GetValue<T> " + key + " " + e);
                return default(T);
            }
        }

        public static object GetValue(string key)
        {
            lock (SyncLock)
            {
                try
                {
                    if (string.Equals(key, Constants.ConfigKey, StringComparison.Ordinal))
                    {
                        return LoadConfigInternal();
                    }

                    object result;
                    if (ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out result))
                    {
                        return result;
                    }
                }
                catch (Exception e)
                {
                    Logs.Log.Write("SettingsHelper.GetValue " + key + " " + e);
                }
            }

            return null;
        }

        public static void SetValue(string key, object value)
        {
            lock (SyncLock)
            {
                try
                {
                    if (string.Equals(key, Constants.ConfigKey, StringComparison.Ordinal) || value is TLConfig)
                    {
                        var config = value as TLConfig;
                        _cachedConfig = config;
                        _configLoaded = true;
                        SaveConfigInternal(config);
                        return;
                    }

                    if (value == null)
                    {
                        ApplicationData.Current.LocalSettings.Values.Remove(key);
                        MirrorSettings.Remove(key);
                    }
                    else
                    {
                        ApplicationData.Current.LocalSettings.Values[key] = value;
                        MirrorSettings[key] = value;
                    }
                }
                catch (Exception e)
                {
                    Logs.Log.Write("SettingsHelper.SetValue " + key + " " + e);
                }
            }
        }

        public static void RemoveValue(string key)
        {
            lock (SyncLock)
            {
                try
                {
                    if (string.Equals(key, Constants.ConfigKey, StringComparison.Ordinal))
                    {
                        _cachedConfig = null;
                        _configLoaded = true;
                        SaveConfigInternal(null);
                        return;
                    }

                    ApplicationData.Current.LocalSettings.Values.Remove(key);
                    MirrorSettings.Remove(key);
                }
                catch (Exception e)
                {
                    Logs.Log.Write("SettingsHelper.RemoveValue " + key + " " + e);
                }
            }
        }

        private static TLConfig LoadConfigInternal()
        {
            if (_configLoaded)
            {
                return _cachedConfig;
            }

            _configLoaded = true;
            try
            {
                var path = ConfigFilePath;
                if (!File.Exists(path))
                {
                    return null;
                }

                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (var br = new BinaryReader(fs))
                {
                    var version = br.ReadInt32();
                    if (version != 1)
                    {
                        return null;
                    }

                    var date = br.ReadInt32();
                    var expires = br.ReadInt32();
                    var testMode = br.ReadBoolean();
                    var thisDc = br.ReadInt32();
                    var chatSizeMax = br.ReadInt32();
                    var broadcastSizeMax = br.ReadInt32();
                    var lastUpdateTicks = br.ReadInt64();
                    var activeDcIndex = br.ReadInt32();
                    var country = ReadNullableString(br);
                    var cfgFlags = br.ReadInt32();
                    var dcTxtDomain = ReadNullableString(br);
                    var webfileDcId = br.ReadInt32();
                    var editTimeLimit = br.ReadInt32();
                    var revokeTimeLimit = br.ReadInt32();
                    var revokePmTimeLimit = br.ReadInt32();
                    var pinnedDialogsMax = br.ReadInt32();

                    var dcCount = br.ReadInt32();
                    var dcOptions = new TLVector<TLDCOption>();
                    for (var i = 0; i < dcCount; i++)
                    {
                        var id = br.ReadInt32();
                        var hostname = ReadNullableString(br);
                        var ipAddress = ReadNullableString(br);
                        var port = br.ReadInt32();
                        var flags = br.ReadInt32();
                        var secret = ReadNullableBytes(br);
                        var authKey = ReadNullableBytes(br);
                        var isAuth = br.ReadBoolean();
                        var hasSalt = br.ReadBoolean();
                        var saltVal = br.ReadInt64();
                        var ticksDelta = br.ReadInt64();

                        var opt = new TLDCOption78
                        {
                            Id = new TLInt(id),
                            Hostname = hostname != null ? new TLString(hostname) : null,
                            IpAddress = ipAddress != null ? new TLString(ipAddress) : null,
                            Port = new TLInt(port),
                            Flags = new TLInt(flags),
                            AuthKey = authKey,
                            IsAuthorized = isAuth,
                            Salt = hasSalt ? new TLLong(saltVal) : null,
                            ClientTicksDelta = ticksDelta
                        };
                        if (secret != null)
                        {
                            opt.Secret = TLString.FromBigEndianData(secret);
                        }
                        dcOptions.Add(opt);
                    }

                    if (dcOptions.Count == 0)
                    {
                        return null;
                    }

                    if (activeDcIndex < 0 || activeDcIndex >= dcOptions.Count)
                    {
                        activeDcIndex = 0;
                    }

                    var config = new TLConfig82
                    {
                        Flags = new TLInt(cfgFlags),
                        Date = new TLInt(date),
                        Expires = new TLInt(expires),
                        TestMode = new TLBool(testMode),
                        ThisDC = new TLInt(thisDc),
                        DCOptions = dcOptions,
                        DCTxtDomainName = new TLString(dcTxtDomain ?? string.Empty),
                        ChatSizeMax = new TLInt(chatSizeMax),
                        BroadcastSizeMax = new TLInt(broadcastSizeMax),
                        ForwardedCountMax = new TLInt(100),
                        OnlineUpdatePeriodMs = new TLInt(210000),
                        OfflineBlurTimeoutMs = new TLInt(5000),
                        OfflineIdleTimeoutMs = new TLInt(30000),
                        OnlineCloudTimeoutMs = new TLInt(300000),
                        NotifyCloudDelayMs = new TLInt(30000),
                        NotifyDefaultDelayMs = new TLInt(1500),
                        ChatBigSize = new TLInt(int.MaxValue),
                        PushChatPeriodMs = new TLInt(60000),
                        PushChatLimit = new TLInt(2),
                        SavedGifsLimit = new TLInt(200),
                        EditTimeLimit = new TLInt(editTimeLimit),
                        RevokeTimeLimit = new TLInt(revokeTimeLimit),
                        RevokePmTimeLimit = new TLInt(revokePmTimeLimit),
                        RatingEDecay = new TLInt(2419200),
                        StickersRecentLimit = new TLInt(30),
                        StickersFavedLimit = new TLInt(5),
                        ChannelsReadMediaPeriod = new TLInt(604800),
                        PinnedDialogsCountMax = new TLInt(pinnedDialogsMax),
                        CallReceiveTimeoutMs = new TLInt(20000),
                        CallRingTimeoutMs = new TLInt(90000),
                        CallConnectTimeoutMs = new TLInt(30000),
                        CallPacketTimeoutMs = new TLInt(10000),
                        MeUrlPrefix = new TLString("https://t.me/"),
                        CaptionLengthMax = new TLInt(1024),
                        MessageLengthMax = new TLInt(4096),
                        WebfileDCId = new TLInt(webfileDcId),
                        DisabledFeatures = new TLVector<TLDisabledFeature>(),
                        LastUpdate = lastUpdateTicks > 0 ? new DateTime(lastUpdateTicks, DateTimeKind.Utc) : default(DateTime),
                        ActiveDCOptionIndex = activeDcIndex,
                        Country = country
                    };

                    _cachedConfig = config;
                    return config;
                }
            }
            catch (Exception e)
            {
                Logs.Log.Write("SettingsHelper.LoadConfigInternal " + e);
                return null;
            }
        }

        private static void SaveConfigInternal(TLConfig config)
        {
            var path = ConfigFilePath;
            var tempPath = path + ".tmp";
            try
            {
                if (config == null)
                {
                    if (File.Exists(path)) File.Delete(path);
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                    return;
                }

                var cfg23 = config as TLConfig23;
                var cfg61 = config as TLConfig61;
                var cfg71 = config as TLConfig71;
                var cfg76 = config as TLConfig76;
                var cfg82 = config as TLConfig82;

                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var bw = new BinaryWriter(fs))
                {
                    bw.Write(1);
                    bw.Write(config.Date != null ? config.Date.Value : 0);
                    bw.Write(cfg23 != null && cfg23.Expires != null ? cfg23.Expires.Value : 0);
                    bw.Write(config.TestMode != null && config.TestMode.Value);
                    bw.Write(config.ThisDC != null ? config.ThisDC.Value : Constants.FirstServerDCId);
                    bw.Write(config.ChatSizeMax != null ? config.ChatSizeMax.Value : 200);
                    bw.Write(config.BroadcastSizeMax != null ? config.BroadcastSizeMax.Value : 100);
                    bw.Write(config.LastUpdate.Ticks);
                    bw.Write(config.ActiveDCOptionIndex);
                    WriteNullableString(bw, config.Country);
                    bw.Write(cfg23 != null && cfg23.Flags != null ? cfg23.Flags.Value : 0);
                    WriteNullableString(bw, cfg82 != null && cfg82.DCTxtDomainName != null ? cfg82.DCTxtDomainName.ToString() : string.Empty);
                    bw.Write(cfg82 != null && cfg82.WebfileDCId != null ? cfg82.WebfileDCId.Value : 4);
                    bw.Write(cfg61 != null && cfg61.EditTimeLimit != null ? cfg61.EditTimeLimit.Value : 172800);
                    bw.Write(cfg71 != null && cfg71.RevokeTimeLimit != null ? cfg71.RevokeTimeLimit.Value : 172800);
                    bw.Write(cfg76 != null && cfg76.RevokePmTimeLimit != null ? cfg76.RevokePmTimeLimit.Value : 172800);
                    bw.Write(cfg61 != null && cfg61.PinnedDialogsCountMax != null ? cfg61.PinnedDialogsCountMax.Value : 5);

                    var options = config.DCOptions;
                    var count = options != null ? options.Count : 0;
                    bw.Write(count);
                    for (var i = 0; i < count; i++)
                    {
                        var opt = options[i];
                        var opt30 = opt as TLDCOption30;
                        var opt78 = opt as TLDCOption78;
                        bw.Write(opt.Id != null ? opt.Id.Value : 0);
                        WriteNullableString(bw, opt.Hostname != null ? opt.Hostname.ToString() : null);
                        WriteNullableString(bw, opt.IpAddress != null ? opt.IpAddress.ToString() : null);
                        bw.Write(opt.Port != null ? opt.Port.Value : 443);
                        bw.Write(opt30 != null && opt30.Flags != null ? opt30.Flags.Value : 0);
                        WriteNullableBytes(bw, opt78 != null && opt78.Secret != null ? opt78.Secret.Data : null);
                        WriteNullableBytes(bw, opt.AuthKey);
                        bw.Write(opt.IsAuthorized);
                        bw.Write(opt.Salt != null);
                        bw.Write(opt.Salt != null ? opt.Salt.Value : 0L);
                        bw.Write(opt.ClientTicksDelta);
                    }
                }

                File.Copy(tempPath, path, true);
                try { File.Delete(tempPath); } catch { }
            }
            catch (Exception e)
            {
                Logs.Log.Write("SettingsHelper.SaveConfigInternal " + e);
            }
        }

        private static void WriteNullableString(BinaryWriter bw, string value)
        {
            if (value == null)
            {
                bw.Write(false);
            }
            else
            {
                bw.Write(true);
                bw.Write(value);
            }
        }

        private static string ReadNullableString(BinaryReader br)
        {
            return br.ReadBoolean() ? br.ReadString() : null;
        }

        private static void WriteNullableBytes(BinaryWriter bw, byte[] value)
        {
            if (value == null)
            {
                bw.Write(-1);
            }
            else
            {
                bw.Write(value.Length);
                if (value.Length > 0)
                {
                    bw.Write(value);
                }
            }
        }

        private static byte[] ReadNullableBytes(BinaryReader br)
        {
            var len = br.ReadInt32();
            if (len < 0) return null;
            return len == 0 ? new byte[0] : br.ReadBytes(len);
        }
    }
#endif
}
