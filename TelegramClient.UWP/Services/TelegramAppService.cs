using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using TL;
using WTelegram;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Utils;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Xaml.Media.Imaging;

namespace TelegramClient.UWP.Services
{
    public class TelegramAppService
    {
        private static readonly Lazy<TelegramAppService> _lazy = new Lazy<TelegramAppService>(() => new TelegramAppService());
        public static TelegramAppService Instance => _lazy.Value;

        private readonly object _initLock = new object();
        private readonly object _cacheLock = new object();
        private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<long, User> _users = new Dictionary<long, User>();
        private readonly Dictionary<long, ChatBase> _chats = new Dictionary<long, ChatBase>();
        private readonly List<Dialog> _dialogs = new List<Dialog>();
        private readonly Dictionary<string, Dictionary<int, MessageBase>> _messagesByPeer = new Dictionary<string, Dictionary<int, MessageBase>>();
        private readonly Dictionary<string, Task<BitmapImage>> _pendingImages = new Dictionary<string, Task<BitmapImage>>();

        private Client _client;
        private bool _started;
        private bool _resuming;
        private StorageFolder _mediaCacheFolder;

        static TelegramAppService()
        {
            WTelegram.Helpers.Log = (lvl, msg) => Log.Write($"[L{lvl}] {msg}");
        }

        private TelegramAppService()
        {
        }

        public Client Client => _client;
        public bool IsInitialized { get; private set; }
        public string ConnectionStateText { get; private set; } = AppResources.Get("Connecting", "Connecting...");
        public string DetectedCountryCode { get; private set; }

        public string PendingPhoneNumber { get; set; }
        public string PendingPhoneNumberDisplay { get; set; }
        public string PendingPhoneCodeHash { get; set; }
        public Auth_SentCode PendingSentCode { get; set; }
        public Account_Password PendingPassword { get; set; }

        public Peer SelectedPeer { get; set; }
        public IPeerInfo SelectedWith { get; set; }

        public event EventHandler<string> ConnectionStateChanged;
        public event EventHandler DialogsUpdated;
        public event EventHandler<MessageBase> MessageReceived;

        public string SessionFilePath => Path.Combine(ApplicationData.Current.LocalFolder.Path, "WTelegram.session");

        public bool IsAuthorized
        {
            get
            {
                if (SettingsHelper.GetValue<bool>(Constants.IsAuthorizedKey)) return true;
                return _client != null && _client.UserId != 0;
            }
        }

        public long CurrentUserId
        {
            get
            {
                if (_client != null && _client.UserId != 0) return _client.UserId;
                return SettingsHelper.GetValue<long>("CurrentUserId");
            }
            set
            {
                SettingsHelper.SetValue("CurrentUserId", value);
            }
        }

        public User CurrentUser
        {
            get
            {
                if (_client?.User != null) return _client.User;
                var uid = CurrentUserId;
                return uid != 0 ? GetUser(uid) : null;
            }
        }

        public string AppThemePreference
        {
            get => SettingsHelper.GetValue<string>("AppTheme") ?? "System";
            set => SettingsHelper.SetValue("AppTheme", value ?? "System");
        }

        public bool NotificationsEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("NotificationsEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("NotificationsEnabled", value);
        }

        public bool LiveTileEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("LiveTileEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set
            {
                SettingsHelper.SetValue("LiveTileEnabled", value);
                if (!value) ClearTileAndBadge();
            }
        }

        public bool SoundsEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("SoundsEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("SoundsEnabled", value);
        }

        public string LanguageOverride
        {
            get => SettingsHelper.GetValue<string>("LanguageOverride") ?? string.Empty;
            set => SettingsHelper.SetValue("LanguageOverride", value ?? string.Empty);
        }

        public string MtProxyUrl
        {
            get => SettingsHelper.GetValue<string>("MtProxyUrl") ?? string.Empty;
            private set => SettingsHelper.SetValue("MtProxyUrl", value ?? string.Empty);
        }

        public string GetTransportInfo()
        {
            if (_client == null) return "Not initialized";
            var info = _client.GetTransportSummary();
            var s5 = Client.GetSocks5Proxy();
            if (s5.enabled) info += $" | SOCKS5 {s5.host}:{s5.port}";
            if (!string.IsNullOrEmpty(_client.MTProxyUrl)) info += " | MTProxy";
            return info;
        }

        private string ConfigCallback(string what)
        {
            var langCode = !string.IsNullOrEmpty(LanguageOverride)
                ? LanguageOverride.Split('-')[0]
                : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            if (string.IsNullOrWhiteSpace(langCode)) langCode = "en";

            switch (what)
            {
                case "api_id": return Constants.ApiId.ToString(CultureInfo.InvariantCulture);
                case "api_hash": return Constants.ApiHash;
                case "session_pathname": return SessionFilePath;
                case "device_model": return "Lumia Windows 10 Mobile";
                case "system_version": return "Windows 10 Mobile";
                case "app_version": return "3.5.1.0";
                case "lang_code": return langCode;
                case "system_lang_code": return langCode;
                case "lang_pack": return string.Empty;
                default: return null;
            }
        }

        private void ApplySavedProxySettings()
        {
            var enabledObj = SettingsHelper.GetValue("ProxyEnabled");
            bool enabled = enabledObj != null && Convert.ToBoolean(enabledObj, CultureInfo.InvariantCulture);
            string host = SettingsHelper.GetValue<string>("ProxyHost") ?? string.Empty;
            int port = SettingsHelper.GetValue<int>("ProxyPort", 1080);
            string user = SettingsHelper.GetValue<string>("ProxyUser") ?? string.Empty;
            string pass = SettingsHelper.GetValue<string>("ProxyPass") ?? string.Empty;

            Client.ConfigureSocks5Proxy(enabled && !string.IsNullOrWhiteSpace(host) && port > 0, host, port, user, pass);

            if (_client != null)
            {
                var mtp = MtProxyUrl;
                _client.MTProxyUrl = string.IsNullOrWhiteSpace(mtp) ? null : mtp.Trim();
            }
        }

        private void AttachClientEvents(Client client)
        {
            client.OnUpdates += HandleUpdatesAsync;
            client.OnOther += HandleOtherAsync;
        }

        public void EnsureStarted()
        {
            lock (_initLock)
            {
                if (_started) return;
                _started = true;
            }

            try
            {
                Log.Write("TelegramAppService.EnsureStarted initializing WTelegram Layer " + Layer.Version);
                ApplySavedProxySettings();
                var client = new Client(ConfigCallback);
                AttachClientEvents(client);
                _client = client;
                ApplySavedProxySettings();

                SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                _ = EnsureConnectedAndResumeAsync();
            }
            catch (Exception ex)
            {
                Log.Write("TelegramAppService.EnsureStarted exception: " + ex);
            }
        }

        public async Task EnsureConnectedAsync()
        {
            EnsureStarted();
            if (_client != null && _client.IsConnected) return;
            await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
        }

        private async Task EnsureConnectedAndResumeAsync()
        {
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_client == null)
                {
                    var client = new Client(ConfigCallback);
                    AttachClientEvents(client);
                    _client = client;
                    ApplySavedProxySettings();
                }

                if (!_client.IsConnected)
                {
                    SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                    await _client.ConnectAsync().ConfigureAwait(false);
                }

                IsInitialized = true;
                SetConnectionState(string.Empty);
                Log.Write("WTelegram connected: " + _client.GetTransportSummary());

                if (_client.UserId != 0 && !_resuming)
                {
                    _resuming = true;
                    try
                    {
                        var users = await _client.Users_GetUsers(InputUser.Self).ConfigureAwait(false);
                        if (users != null && users.Length > 0 && users[0] is User self)
                        {
                            lock (_cacheLock) _users[self.id] = self;
                            CurrentUserId = self.id;
                            SettingsHelper.SetValue(Constants.IsAuthorizedKey, true);
                            Log.Write("Resumed session as user " + self.id);
                        }
                    }
                    catch (RpcException rpcEx) when (rpcEx.Code == 401)
                    {
                        Log.Write("Saved session unauthorized (" + rpcEx.Message + "), clearing local session.");
                        ClearLocalSession();
                    }
                    catch (Exception ex)
                    {
                        Log.Write("Session resume warning: " + ex.Message);
                    }
                    finally
                    {
                        _resuming = false;
                    }
                }
                else if (string.IsNullOrEmpty(DetectedCountryCode))
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            var ndc = await _client.Help_GetNearestDc().ConfigureAwait(false);
                            if (ndc != null && !string.IsNullOrEmpty(ndc.country))
                            {
                                DetectedCountryCode = ndc.country;
                            }
                        }
                        catch { }
                    });
                }
            }
            catch (Exception ex)
            {
                IsInitialized = false;
                Log.Write("ConnectAsync failed: " + ex.Message);
                SetConnectionState(AppResources.Get("WaitingForNetwork", "Waiting for network..."));
            }
            finally
            {
                _connectLock.Release();
            }
        }

        public void OnSuspending()
        {
            try
            {
                _ = _client?.DisposeAsync();
            }
            catch { }
        }

        private void SetConnectionState(string text)
        {
            ConnectionStateText = text ?? string.Empty;
            Execute.BeginOnUIThread(() => ConnectionStateChanged?.Invoke(this, ConnectionStateText));
        }

        public (bool enabled, string host, int port, string username, string password) GetSocks5Config()
        {
            var obj = SettingsHelper.GetValue("ProxyEnabled");
            bool enabled = obj != null && Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            return (
                enabled,
                SettingsHelper.GetValue<string>("ProxyHost") ?? string.Empty,
                SettingsHelper.GetValue<int>("ProxyPort", 1080),
                SettingsHelper.GetValue<string>("ProxyUser") ?? string.Empty,
                SettingsHelper.GetValue<string>("ProxyPass") ?? string.Empty);
        }

        public void SetSocks5Proxy(bool enabled, string host, int port, string username, string password)
        {
            SettingsHelper.SetValue("ProxyEnabled", enabled);
            SettingsHelper.SetValue("ProxyHost", host?.Trim() ?? string.Empty);
            SettingsHelper.SetValue("ProxyPort", port > 0 ? port : 1080);
            SettingsHelper.SetValue("ProxyUser", username ?? string.Empty);
            SettingsHelper.SetValue("ProxyPass", password ?? string.Empty);

            Client.ConfigureSocks5Proxy(
                enabled && !string.IsNullOrWhiteSpace(host) && port > 0,
                host?.Trim() ?? string.Empty,
                port > 0 ? port : 1080,
                username ?? string.Empty,
                password ?? string.Empty);

            _ = ReconnectClientAsync();
        }

        public void SetMtProxyUrl(string url)
        {
            var trimmed = url?.Trim() ?? string.Empty;
            MtProxyUrl = trimmed;
            if (_client != null)
            {
                _client.MTProxyUrl = string.IsNullOrEmpty(trimmed) ? null : trimmed;
            }
            _ = ReconnectClientAsync();
        }

        private async Task ReconnectClientAsync()
        {
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_client != null)
                {
                    try { await _client.DisposeAsync().ConfigureAwait(false); } catch { }
                    _client = null;
                }
            }
            finally
            {
                _connectLock.Release();
            }
            await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
        }

        // --- Auth Methods ---

        public async Task<Auth_SentCodeBase> SendCodeAsync(string phoneNumber)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            try
            {
                return await _client.Auth_SendCode(phoneNumber, Constants.ApiId, Constants.ApiHash, new CodeSettings()).ConfigureAwait(false);
            }
            catch (RpcException ex) when (ex.Code == 500 && ex.Message == "AUTH_RESTART")
            {
                return await _client.Auth_SendCode(phoneNumber, Constants.ApiId, Constants.ApiHash, new CodeSettings()).ConfigureAwait(false);
            }
        }

        public async Task<Auth_SentCodeBase> ResendCodeAsync(string phoneNumber, string phoneCodeHash)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Auth_ResendCode(phoneNumber, phoneCodeHash).ConfigureAwait(false);
        }

        public async Task<Auth_AuthorizationBase> SignInAsync(string phoneNumber, string phoneCodeHash, string code)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Auth_SignIn(phoneNumber, phoneCodeHash, code).ConfigureAwait(false);
        }

        public async Task<Auth_AuthorizationBase> SignUpAsync(string phoneNumber, string phoneCodeHash, string firstName, string lastName)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Auth_SignUp(phoneNumber, phoneCodeHash, firstName, lastName).ConfigureAwait(false);
        }

        public async Task<Account_Password> GetPasswordAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Account_GetPassword().ConfigureAwait(false);
        }

        public async Task<Auth_AuthorizationBase> CheckPasswordAsync(Account_Password accountPassword, string password)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var srp = await Client.InputCheckPassword(accountPassword, password).ConfigureAwait(false);
            return await _client.Auth_CheckPassword(srp).ConfigureAwait(false);
        }

        public void CompleteSignIn(Auth_AuthorizationBase auth)
        {
            if (auth == null) return;
            var user = _client.LoginAlreadyDone(auth);
            if (user != null)
            {
                lock (_cacheLock) _users[user.id] = user;
                CurrentUserId = user.id;
            }
            SettingsHelper.SetValue(Constants.IsAuthorizedKey, true);
            SetConnectionState(string.Empty);
            _ = WakeUpdatesAsync();
        }

        private async Task WakeUpdatesAsync()
        {
            try
            {
                if (_client != null && _client.IsConnected && _client.UserId != 0)
                {
                    var users = await _client.Users_GetUsers(InputUser.Self).ConfigureAwait(false);
                    if (users != null && users.Length > 0 && users[0] is User self)
                    {
                        lock (_cacheLock) _users[self.id] = self;
                    }
                }
            }
            catch { }
        }

        public async Task LogOutAsync()
        {
            try
            {
                if (_client != null)
                {
                    if (_client.IsConnected)
                    {
                        try { await _client.Auth_LogOut().ConfigureAwait(false); } catch { }
                    }
                    try { await _client.ResetAsync(true, true).ConfigureAwait(false); } catch { }
                }
            }
            catch { }
            ClearLocalSession();
        }

        private void ClearLocalSession()
        {
            SettingsHelper.SetValue(Constants.IsAuthorizedKey, false);
            SettingsHelper.SetValue("CurrentUserId", 0L);
            PendingSentCode = null;
            PendingPassword = null;
            PendingPhoneNumber = null;
            PendingPhoneNumberDisplay = null;
            PendingPhoneCodeHash = null;
            SelectedPeer = null;
            SelectedWith = null;

            lock (_cacheLock)
            {
                _users.Clear();
                _chats.Clear();
                _dialogs.Clear();
                _messagesByPeer.Clear();
            }

            try
            {
                if (File.Exists(SessionFilePath)) File.Delete(SessionFilePath);
            }
            catch { }

            ClearTileAndBadge();
        }

        // --- In-memory cache accessors ---

        public User GetUser(long id)
        {
            lock (_cacheLock)
            {
                return _users.TryGetValue(id, out var u) ? u : null;
            }
        }

        public ChatBase GetChat(long id)
        {
            lock (_cacheLock)
            {
                return _chats.TryGetValue(id, out var c) ? c : null;
            }
        }

        public IPeerInfo GetPeerObject(Peer peer)
        {
            if (peer == null) return null;
            lock (_cacheLock)
            {
                if (peer is PeerUser pu) return _users.TryGetValue(pu.user_id, out var u) ? u : null;
                if (peer is PeerChat pc) return _chats.TryGetValue(pc.chat_id, out var c) ? c : null;
                if (peer is PeerChannel pch) return _chats.TryGetValue(pch.channel_id, out var ch) ? ch : null;
                return null;
            }
        }

        public Dialog GetDialog(Peer peer)
        {
            if (peer == null) return null;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                return _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
            }
        }

        public IList<Dialog> GetCachedDialogs()
        {
            lock (_cacheLock)
            {
                return _dialogs.ToList();
            }
        }

        public IList<MessageBase> GetCachedHistory(Peer peer)
        {
            if (peer == null) return new List<MessageBase>();
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                if (!_messagesByPeer.TryGetValue(key, out var map)) return new List<MessageBase>();
                return map.Values.OrderByDescending(m => m.ID).ToList();
            }
        }

        public MessageBase GetCachedMessage(Peer peer, int messageId)
        {
            if (peer == null || messageId <= 0) return null;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                if (_messagesByPeer.TryGetValue(key, out var map) && map.TryGetValue(messageId, out var msg))
                    return msg;
                return null;
            }
        }

        public static string GetPeerKey(Peer peer)
        {
            if (peer is PeerUser pu) return "u:" + pu.user_id;
            if (peer is PeerChat pc) return "c:" + pc.chat_id;
            if (peer is PeerChannel pch) return "ch:" + pch.channel_id;
            return peer?.ID.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }

        private void CacheUsersAndChats(IDictionary<long, User> users, IDictionary<long, ChatBase> chats)
        {
            lock (_cacheLock)
            {
                if (users != null)
                {
                    foreach (var kv in users)
                        if (kv.Value != null) _users[kv.Key] = kv.Value;
                }
                if (chats != null)
                {
                    foreach (var kv in chats)
                        if (kv.Value != null) _chats[kv.Key] = kv.Value;
                }
            }
        }

        private void CacheMessages(IEnumerable<MessageBase> messages)
        {
            if (messages == null) return;
            lock (_cacheLock)
            {
                foreach (var msg in messages)
                {
                    if (msg?.Peer == null) continue;
                    var key = GetPeerKey(msg.Peer);
                    if (!_messagesByPeer.TryGetValue(key, out var map))
                    {
                        map = new Dictionary<int, MessageBase>();
                        _messagesByPeer[key] = map;
                    }
                    map[msg.ID] = msg;
                }
            }
        }

        public InputPeer ToInputPeer(Peer peer)
        {
            if (peer == null) return null;
            if (peer is PeerUser pu)
            {
                if (pu.user_id == CurrentUserId) return InputPeer.Self;
                var u = GetUser(pu.user_id);
                return u != null ? u.ToInputPeer() : new InputPeerUser(pu.user_id, 0);
            }
            if (peer is PeerChat pc)
            {
                var c = GetChat(pc.chat_id);
                return c != null ? c.ToInputPeer() : new InputPeerChat(pc.chat_id);
            }
            if (peer is PeerChannel pch)
            {
                var ch = GetChat(pch.channel_id);
                return ch != null ? ch.ToInputPeer() : new InputPeerChannel(pch.channel_id, 0);
            }
            return null;
        }

        // --- Messaging & Data RPCs ---

        public async Task<Messages_DialogsBase> GetDialogsAsync(int limit = 60)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetDialogs(limit: limit).ConfigureAwait(false);
            if (res is Messages_Dialogs md)
            {
                CacheUsersAndChats(md.users, md.chats);
                CacheMessages(md.messages);
                lock (_cacheLock)
                {
                    _dialogs.Clear();
                    if (md.dialogs != null)
                    {
                        foreach (var d in md.dialogs.OfType<Dialog>())
                            _dialogs.Add(d);
                    }
                }
                UpdateTileAndBadge();
            }
            return res;
        }

        public async Task<Messages_MessagesBase> GetHistoryAsync(Peer peer, int offsetId = 0, int limit = 40)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var res = await _client.Messages_GetHistory(inputPeer, offset_id: offsetId, limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);

            CacheMessages(res?.Messages);
            return res;
        }

        public async Task<Message> SendTextMessageAsync(Peer peer, string text, int replyToMsgId = 0)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var sent = await _client.SendMessageAsync(inputPeer, text, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
            {
                ApplySentMessageToCache(peer, sent);
            }
            return sent;
        }

        public async Task<Message> SendPhotoAsync(Peer peer, byte[] photoBytes, string caption, int replyToMsgId = 0)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            InputFileBase uploaded;
            using (var ms = new MemoryStream(photoBytes))
            {
                uploaded = await _client.UploadFileAsync(ms, "photo_" + DateTime.UtcNow.Ticks + ".jpg").ConfigureAwait(false);
            }
            var sent = await _client.SendMediaAsync(inputPeer, caption ?? string.Empty, uploaded, mimeType: "photo", reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
            {
                ApplySentMessageToCache(peer, sent);
            }
            return sent;
        }

        private void ApplySentMessageToCache(Peer peer, Message sent)
        {
            if (sent.peer_id == null && peer != null) sent.peer_id = peer;
            CacheMessages(new[] { (MessageBase)sent });
            var key = GetPeerKey(sent.peer_id ?? peer);
            lock (_cacheLock)
            {
                var dlg = _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
                if (dlg != null)
                {
                    dlg.top_message = sent.ID;
                }
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
        }

        public async void ReadHistoryAsync(Peer peer, int maxId)
        {
            if (peer == null || maxId <= 0) return;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                await _client.ReadHistory(ToInputPeer(peer), maxId).ConfigureAwait(false);
                var key = GetPeerKey(peer);
                lock (_cacheLock)
                {
                    var dlg = _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
                    if (dlg != null)
                    {
                        if (dlg.read_inbox_max_id < maxId) dlg.read_inbox_max_id = maxId;
                        dlg.unread_count = 0;
                    }
                }
                UpdateTileAndBadge();
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            }
            catch (Exception ex)
            {
                Log.Write("ReadHistory error: " + ex.Message);
            }
        }

        public async Task<bool> DeleteMessagesAsync(Peer peer, int messageId, bool revoke = true)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            if (inputPeer is InputPeerChannel ipc)
                await _client.Channels_DeleteMessages(ipc, messageId).ConfigureAwait(false);
            else
                await _client.Messages_DeleteMessages(new[] { messageId }, revoke: revoke).ConfigureAwait(false);

            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                if (_messagesByPeer.TryGetValue(key, out var map))
                    map.Remove(messageId);
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public async Task<bool> SetMutePeerAsync(Peer peer, bool mute)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var settings = new InputPeerNotifySettings
            {
                flags = InputPeerNotifySettings.Flags.has_mute_until | InputPeerNotifySettings.Flags.has_silent | InputPeerNotifySettings.Flags.has_show_previews,
                mute_until = mute ? DateTime.MaxValue : default(DateTime),
                silent = mute,
                show_previews = !mute
            };
            var ok = await _client.Account_UpdateNotifySettings(new InputNotifyPeer { peer = ToInputPeer(peer) }, settings).ConfigureAwait(false);
            var dlg = GetDialog(peer);
            if (dlg != null)
            {
                dlg.notify_settings ??= new PeerNotifySettings();
                dlg.notify_settings.flags |= PeerNotifySettings.Flags.has_mute_until | PeerNotifySettings.Flags.has_silent;
                dlg.notify_settings.silent = mute;
                dlg.notify_settings.mute_until = mute ? DateTime.MaxValue : default(DateTime);
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<Contacts_Contacts> GetContactsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Contacts_GetContacts().ConfigureAwait(false);
            if (res != null) CacheUsersAndChats(res.users, null);
            return res;
        }

        public async Task<Contacts_Found> SearchGlobalAsync(string query, int limit = 25)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Contacts_Search(query ?? string.Empty, limit: limit).ConfigureAwait(false);
            if (res != null) CacheUsersAndChats(res.users, res.chats);
            return res;
        }

        public async Task<Account_Authorizations> GetAuthorizationsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Account_GetAuthorizations().ConfigureAwait(false);
        }

        // --- Media & Avatar Download + LocalCache ---

        private async Task<StorageFolder> GetMediaCacheFolderAsync()
        {
            if (_mediaCacheFolder != null) return _mediaCacheFolder;
            _mediaCacheFolder = await ApplicationData.Current.LocalCacheFolder
                .CreateFolderAsync("media_cache", CreationCollisionOption.OpenIfExists)
                .AsTask().ConfigureAwait(false);
            return _mediaCacheFolder;
        }

        public Task<BitmapImage> LoadProfilePhotoAsync(IPeerInfo peerInfo, long photoId = 0)
        {
            if (peerInfo == null) return Task.FromResult<BitmapImage>(null);
            long resolvedPhotoId = photoId;
            if (resolvedPhotoId == 0)
            {
                if (peerInfo is User u && u.photo != null) resolvedPhotoId = u.photo.photo_id;
                else if (peerInfo is ChatBase c && c.Photo != null) resolvedPhotoId = c.Photo.photo_id;
            }
            if (resolvedPhotoId == 0) return Task.FromResult<BitmapImage>(null);

            string fileName = string.Format(CultureInfo.InvariantCulture, "av_{0}_{1}.jpg", peerInfo.ID, resolvedPhotoId);
            return LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                if (_client == null) return false;
                var type = await _client.DownloadProfilePhotoAsync(peerInfo, ms, big: false).ConfigureAwait(false);
                return type != 0 && ms.Length > 0;
            });
        }

        public Task<BitmapImage> LoadPhotoAsync(Photo photo)
        {
            if (photo == null || photo.id == 0) return Task.FromResult<BitmapImage>(null);
            string fileName = string.Format(CultureInfo.InvariantCulture, "ph_{0}.jpg", photo.id);
            return LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                if (_client == null) return false;
                var preferredSize = photo.sizes?
                    .OfType<PhotoSize>()
                    .OrderByDescending(s => s.w)
                    .FirstOrDefault(s => s.w <= 1280)
                    ?? photo.sizes?.OfType<PhotoSizeProgressive>().FirstOrDefault() as PhotoSizeBase
                    ?? photo.LargestPhotoSize;
                var type = await _client.DownloadFileAsync(photo, ms, preferredSize).ConfigureAwait(false);
                return type != 0 && ms.Length > 0;
            });
        }

        private Task<BitmapImage> LoadOrFetchCachedImageAsync(string fileName, Func<MemoryStream, Task<bool>> downloader)
        {
            lock (_pendingImages)
            {
                if (_pendingImages.TryGetValue(fileName, out var existing))
                    return existing;
                var task = LoadOrFetchCachedImageCoreAsync(fileName, downloader);
                _pendingImages[fileName] = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_pendingImages) _pendingImages.Remove(fileName);
                }, TaskScheduler.Default);
                return task;
            }
        }

        private async Task<BitmapImage> LoadOrFetchCachedImageCoreAsync(string fileName, Func<MemoryStream, Task<bool>> downloader)
        {
            try
            {
                var folder = await GetMediaCacheFolderAsync().ConfigureAwait(false);
                var existing = await folder.TryGetItemAsync(fileName).AsTask().ConfigureAwait(false) as StorageFile;
                if (existing != null)
                {
                    var cachedBytes = File.ReadAllBytes(existing.Path);
                    if (cachedBytes.Length > 0)
                        return await CreateBitmapFromBytesAsync(cachedBytes).ConfigureAwait(false);
                }

                using (var ms = new MemoryStream())
                {
                    var ok = await downloader(ms).ConfigureAwait(false);
                    if (!ok || ms.Length == 0) return null;
                    var bytes = ms.ToArray();
                    try
                    {
                        var file = await folder.CreateFileAsync(fileName, CreationCollisionOption.ReplaceExisting).AsTask().ConfigureAwait(false);
                        File.WriteAllBytes(file.Path, bytes);
                    }
                    catch { }
                    return await CreateBitmapFromBytesAsync(bytes).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadImage error (" + fileName + "): " + ex.Message);
                return null;
            }
        }

        private static async Task<BitmapImage> CreateBitmapFromBytesAsync(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0) return null;
            var tcs = new TaskCompletionSource<BitmapImage>();
            Execute.BeginOnUIThread(async () =>
            {
                try
                {
                    using (var ras = new InMemoryRandomAccessStream())
                    {
                        await ras.WriteAsync(bytes.AsBuffer()).AsTask();
                        ras.Seek(0);
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(ras).AsTask();
                        tcs.TrySetResult(bmp);
                    }
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            return await tcs.Task.ConfigureAwait(false);
        }

        // --- Real-time Updates ---

        private Task HandleOtherAsync(IObject obj)
        {
            if (obj is ReactorError re)
            {
                Log.Write("ReactorError: " + re.Exception?.Message);
                IsInitialized = false;
                SetConnectionState(AppResources.Get("WaitingForNetwork", "Waiting for network..."));
            }
            return Task.CompletedTask;
        }

        private Task HandleUpdatesAsync(UpdatesBase updates)
        {
            if (updates == null) return Task.CompletedTask;

            try
            {
                CacheUsersAndChats(updates.Users, updates.Chats);
                bool dialogsDirty = false;
                var newMsgs = new List<MessageBase>();

                foreach (var upd in updates.UpdateList)
                {
                    switch (upd)
                    {
                        case UpdateNewMessage unm when unm.message != null:
                            CacheMessages(new[] { unm.message });
                            newMsgs.Add(unm.message);
                            UpdateDialogOnIncomingMessage(unm.message);
                            dialogsDirty = true;
                            break;

                        case UpdateEditMessage uem when uem.message != null:
                            CacheMessages(new[] { uem.message });
                            newMsgs.Add(uem.message);
                            dialogsDirty = true;
                            break;

                        case UpdateDeleteChannelMessages udcm when udcm.messages != null:
                            RemoveMessagesFromCache("ch:" + udcm.channel_id, udcm.messages);
                            dialogsDirty = true;
                            break;

                        case UpdateDeleteMessages udm when udm.messages != null:
                            RemoveMessagesFromNonChannelCache(udm.messages);
                            dialogsDirty = true;
                            break;

                        case UpdateReadHistoryInbox urhi:
                            UpdateDialogReadInbox(urhi.peer, urhi.max_id, urhi.still_unread_count);
                            dialogsDirty = true;
                            break;

                        case UpdateReadChannelInbox urci:
                            UpdateDialogReadInbox(new PeerChannel { channel_id = urci.channel_id }, urci.max_id, urci.still_unread_count);
                            dialogsDirty = true;
                            break;

                        case UpdateReadHistoryOutbox urho:
                            UpdateDialogReadOutbox(urho.peer, urho.max_id);
                            dialogsDirty = true;
                            break;
                    }
                }

                if (newMsgs.Count > 0 || dialogsDirty)
                {
                    Execute.BeginOnUIThread(() =>
                    {
                        foreach (var m in newMsgs)
                        {
                            MessageReceived?.Invoke(this, m);
                            if (m is Message full && !full.flags.HasFlag(Message.Flags.out_) && !Execute.IsForegroundApp && NotificationsEnabled)
                            {
                                ShowToastForMessage(full);
                            }
                        }
                        if (dialogsDirty)
                        {
                            DialogsUpdated?.Invoke(this, EventArgs.Empty);
                            UpdateTileAndBadge();
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Log.Write("HandleUpdatesAsync error: " + ex);
            }

            return Task.CompletedTask;
        }

        private void UpdateDialogOnIncomingMessage(MessageBase msg)
        {
            if (msg?.Peer == null) return;
            var key = GetPeerKey(msg.Peer);
            bool isOut = msg is Message m && m.flags.HasFlag(Message.Flags.out_);
            lock (_cacheLock)
            {
                var dlg = _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
                if (dlg != null)
                {
                    dlg.top_message = msg.ID;
                    if (!isOut) dlg.unread_count++;
                }
            }
        }

        private void RemoveMessagesFromCache(string peerKey, int[] ids)
        {
            lock (_cacheLock)
            {
                if (_messagesByPeer.TryGetValue(peerKey, out var map))
                {
                    foreach (var id in ids) map.Remove(id);
                }
            }
        }

        private void RemoveMessagesFromNonChannelCache(int[] ids)
        {
            lock (_cacheLock)
            {
                foreach (var kv in _messagesByPeer)
                {
                    if (!kv.Key.StartsWith("ch:", StringComparison.Ordinal))
                    {
                        foreach (var id in ids) kv.Value.Remove(id);
                    }
                }
            }
        }

        private void UpdateDialogReadInbox(Peer peer, int maxId, int stillUnread)
        {
            if (peer == null) return;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                var dlg = _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
                if (dlg != null)
                {
                    if (dlg.read_inbox_max_id < maxId) dlg.read_inbox_max_id = maxId;
                    dlg.unread_count = Math.Max(0, stillUnread);
                }
            }
        }

        private void UpdateDialogReadOutbox(Peer peer, int maxId)
        {
            if (peer == null) return;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                var dlg = _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
                if (dlg != null && dlg.read_outbox_max_id < maxId)
                    dlg.read_outbox_max_id = maxId;
            }
        }

        // --- Live Tile, Badge, Toast ---

        public void UpdateTileAndBadge()
        {
            try
            {
                if (!LiveTileEnabled) return;
                int totalUnread = 0;
                Dialog latestUnread = null;
                lock (_cacheLock)
                {
                    foreach (var d in _dialogs)
                    {
                        if (d.unread_count > 0)
                        {
                            totalUnread += d.unread_count;
                            if (latestUnread == null) latestUnread = d;
                        }
                    }
                }

                var badgeXml = BadgeUpdateManager.GetTemplateContent(BadgeTemplateType.BadgeNumber);
                var badgeElement = (XmlElement)badgeXml.SelectSingleNode("/badge");
                if (badgeElement != null)
                {
                    badgeElement.SetAttribute("value", totalUnread.ToString(CultureInfo.InvariantCulture));
                    BadgeUpdateManager.CreateBadgeUpdaterForApplication().Update(new BadgeNotification(badgeXml));
                }

                if (latestUnread != null)
                {
                    var with = GetPeerObject(latestUnread.peer);
                    var topMsg = GetCachedMessage(latestUnread.peer, latestUnread.top_message);
                    var title = PeerUiHelper.GetTitle(with, CurrentUserId);
                    var preview = PeerUiHelper.FormatMessagePreview(topMsg);
                    var xml = "<tile><visual>" +
                              "<binding template='TileMedium'>" +
                              "<text hint-style='base'>" + EscapeXml(title) + "</text>" +
                              "<text hint-style='captionSubtle' hint-wrap='true'>" + EscapeXml(preview) + "</text>" +
                              "</binding>" +
                              "<binding template='TileWide'>" +
                              "<text hint-style='subtitle'>" + EscapeXml(title) + "</text>" +
                              "<text hint-style='bodySubtle' hint-wrap='true'>" + EscapeXml(preview) + "</text>" +
                              "</binding>" +
                              "</visual></tile>";
                    var doc = new XmlDocument();
                    doc.LoadXml(xml);
                    TileUpdateManager.CreateTileUpdaterForApplication().Update(new TileNotification(doc));
                }
                else
                {
                    TileUpdateManager.CreateTileUpdaterForApplication().Clear();
                }
            }
            catch { }
        }

        public void ClearTileAndBadge()
        {
            try
            {
                TileUpdateManager.CreateTileUpdaterForApplication().Clear();
                BadgeUpdateManager.CreateBadgeUpdaterForApplication().Clear();
            }
            catch { }
        }

        private void ShowToastForMessage(Message msg)
        {
            try
            {
                var fromPeer = msg.from_id ?? msg.peer_id;
                var senderObj = GetPeerObject(fromPeer);
                var sender = senderObj != null ? PeerUiHelper.GetTitle(senderObj, CurrentUserId) : "Telegram";
                var body = PeerUiHelper.FormatMessagePreview(msg);
                if (string.IsNullOrWhiteSpace(body)) return;

                var xml = "<toast><visual><binding template='ToastGeneric'>" +
                          "<text>" + EscapeXml(sender) + "</text>" +
                          "<text>" + EscapeXml(body) + "</text>" +
                          "</binding></visual>" +
                          (SoundsEnabled ? string.Empty : "<audio silent='true'/>") +
                          "</toast>";
                var doc = new XmlDocument();
                doc.LoadXml(xml);
                ToastNotificationManager.CreateToastNotifier().Show(new ToastNotification(doc));
            }
            catch { }
        }

        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }
    }
}
