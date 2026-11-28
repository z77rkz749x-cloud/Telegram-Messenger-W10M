using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TL;
using WTelegram;
using TelegramClient.UWP.Media;
using TelegramClient.UWP.Media.Tgs;
using TelegramClient.UWP.Media.Webp;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Utils;
using Windows.Data.Xml.Dom;
using Windows.Foundation.Metadata;
using Windows.Graphics.Imaging;
using Windows.Networking.Connectivity;
using Windows.Networking.PushNotifications;
using Windows.Networking.Sockets;
using Windows.Security.Credentials.UI;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Notifications;
using Windows.UI.Xaml.Media.Imaging;

namespace TelegramClient.UWP.Services
{
    public enum StorageCategory
    {
        Photos = 0,
        VideosAndGifs = 1,
        VoiceAndAudio = 2,
        Documents = 3,
        AvatarsAndStickers = 4
    }

    public sealed class StorageCategoryStats
    {
        public StorageCategory Category { get; set; }
        public int FileCount { get; set; }
        public long TotalBytes { get; set; }
    }

    public sealed class AccountSlotInfo
    {
        public int Slot { get; set; }
        public long UserId { get; set; }
        public string DisplayName { get; set; }
        public string Phone { get; set; }
        public string Username { get; set; }
        public bool HasSession { get; set; }
        public bool IsActive { get; set; }
    }

    public sealed class ChannelStatsSummary
    {
        public bool IsBroadcast { get; set; }
        public bool FromServerStats { get; set; }
        public int Followers { get; set; }
        public double FollowersDelta { get; set; }
        public int OnlineCount { get; set; }
        public double ViewsPerPost { get; set; }
        public double ViewsPerPostPrev { get; set; }
        public double SharesPerPost { get; set; }
        public double ReactionsPerPost { get; set; }
        public double NotificationsEnabledPercent { get; set; }
        public int SampledPosts { get; set; }
        public int TotalSampledViews { get; set; }
        public int TotalSampledForwards { get; set; }
        public int TotalSampledReactions { get; set; }
    }

    public partial class TelegramAppService
    {
        private static readonly Lazy<TelegramAppService> _lazy = new Lazy<TelegramAppService>(() => new TelegramAppService());
        public static TelegramAppService Instance => _lazy.Value;

        private readonly object _initLock = new object();
        private readonly object _cacheLock = new object();
        private readonly SemaphoreSlim _connectLock = new SemaphoreSlim(1, 1);
        private readonly Dictionary<long, User> _users = new Dictionary<long, User>();
        private readonly Dictionary<long, ChatBase> _chats = new Dictionary<long, ChatBase>();
        private readonly Dictionary<long, int> _channelSlowModeSeconds = new Dictionary<long, int>();
        private readonly List<Dialog> _dialogs = new List<Dialog>();
        private readonly List<User> _cachedContacts = new List<User>();
        private readonly Dictionary<string, Dictionary<int, MessageBase>> _messagesByPeer = new Dictionary<string, Dictionary<int, MessageBase>>();
        private readonly Dictionary<string, Task<BitmapImage>> _pendingImages = new Dictionary<string, Task<BitmapImage>>();
        private readonly Dictionary<string, BitmapImage> _memoryImageCache = new Dictionary<string, BitmapImage>(StringComparer.Ordinal);
        private readonly Queue<string> _memoryImageFifo = new Queue<string>();
        private readonly Dictionary<string, DecodedTgsAnimation> _tgsCache = new Dictionary<string, DecodedTgsAnimation>(StringComparer.Ordinal);
        private readonly LinkedList<string> _tgsLru = new LinkedList<string>();
        private readonly Dictionary<string, Task<DecodedTgsAnimation>> _pendingTgs = new Dictionary<string, Task<DecodedTgsAnimation>>(StringComparer.Ordinal);
        private readonly Dictionary<long, Task<byte[]>> _pendingTgsBytes = new Dictionary<long, Task<byte[]>>();
        private readonly Dictionary<long, Document> _customEmojiDocs = new Dictionary<long, Document>();
        private readonly Dictionary<string, Task<string>> _pendingFiles = new Dictionary<string, Task<string>>();
        private readonly Dictionary<string, string> _drafts = new Dictionary<string, string>();
        private readonly List<DialogFilterBase> _dialogFilters = new List<DialogFilterBase>();
        private readonly List<Authorization> _authorizations = new List<Authorization>();
        private readonly Dictionary<long, Authorization> _liveLoginAlerts = new Dictionary<long, Authorization>();
        private readonly HashSet<long> _dismissedAuthHashes = new HashSet<long>();
        private readonly HashSet<string> _notifiedMsgKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<int, string> _toastGroupByMsgId = new Dictionary<int, string>();
        private readonly Dictionary<long, (long accessHash, long adminId)> _activeCalls = new Dictionary<long, (long accessHash, long adminId)>();
        private readonly Dictionary<string, int> _lastNotifiedTopMsg = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _chatScrollAnchors = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _unreadMentionsCount = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly HashSet<string> _localDraftOverrides = new HashSet<string>(StringComparer.Ordinal);
        private readonly SemaphoreSlim _syncLock = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _mediaDownloadGate = new SemaphoreSlim(3, 3);
        private readonly SemaphoreSlim _fastThumbGate = new SemaphoreSlim(6, 6);
        private readonly SecretChatManager _secretChats = new SecretChatManager();
        private byte[] _cachedDhPrime;
        private int _cachedDhG;
        private int _cachedDhVersion;
        private byte[] _cachedDhRandom;
        private string _mediaCacheDirPath;

        private Client _client;
        private bool _started;
        private bool _resuming;
        private bool _reconnecting;
        private bool _syncLoopStarted;
        private bool _dialogsSeededNotif;
        private bool _draftsDirty;
        private DateTime _lastWnsAttemptUtc = DateTime.MinValue;
        private Dictionary<long, string> _effectsMap;
        private List<(long id, string emoticon)> _availableEffects;
        private User _gifBotUser;
        private volatile bool _isSuspendedNoKeepAlive;
        private int _pts;
        private int _qts;
        private DateTime _stateDate;
        private DateTime _lastActiveChannelFetchUtc;
        private DateTime _lastTileUpdateUtc;
        private DateTime _lastSoundPlayUtc;
        private DateTime _lastVibrateUtc;
        private string _lastDialogStateSig = string.Empty;
        private bool _tileFlushScheduled;
        private StorageFolder _mediaCacheFolder;
        public bool IsPickerOpen { get; set; }

        static TelegramAppService()
        {
            WTelegram.Helpers.Log = (lvl, msg) => Log.Write($"[L{lvl}] {msg}");
        }

        private TelegramAppService()
        {
            LoadDismissedAuthHashes();
            LoadPersistedSyncState();
            LoadLastNotifiedTopMsg();
            LoadChatScrollAnchors();
            LoadDrafts();
            _secretChats.EnsureLoadedForSlot(ActiveAccountSlot);
        }

        private void LoadDismissedAuthHashes()
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("DismissedAuthHashes");
                if (string.IsNullOrWhiteSpace(raw)) return;
                lock (_cacheLock)
                {
                    foreach (var tok in raw.Split(','))
                    {
                        if (long.TryParse(tok.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long h) && h != 0)
                            _dismissedAuthHashes.Add(h);
                    }
                }
            }
            catch { }
        }

        private void SaveDismissedAuthHashesLocked()
        {
            try
            {
                SettingsHelper.SetValue("DismissedAuthHashes", string.Join(",", _dismissedAuthHashes));
            }
            catch { }
        }

        private void LoadPersistedSyncState()
        {
            try
            {
                _pts = SettingsHelper.GetValue<int>("SyncPts", 0);
                _qts = SettingsHelper.GetValue<int>("SyncQts", 0);
                long ticks = SettingsHelper.GetValue<long>("SyncDateTicks", 0L);
                _stateDate = ticks > 0 ? new DateTime(ticks, DateTimeKind.Utc) : default(DateTime);
            }
            catch { }
        }

        private void PersistSyncState()
        {
            try
            {
                if (_pts > 0) SettingsHelper.SetValue("SyncPts", _pts);
                if (_qts >= 0) SettingsHelper.SetValue("SyncQts", _qts);
                if (_stateDate != default(DateTime)) SettingsHelper.SetValue("SyncDateTicks", _stateDate.Ticks);
            }
            catch { }
        }

        private void LoadLastNotifiedTopMsg()
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("LastNotifiedTopMsg");
                if (string.IsNullOrEmpty(raw)) return;
                lock (_cacheLock)
                {
                    foreach (var part in raw.Split(';'))
                    {
                        int eq = part.IndexOf('=');
                        if (eq > 0 && int.TryParse(part.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                            _lastNotifiedTopMsg[part.Substring(0, eq)] = id;
                    }
                }
            }
            catch { }
        }

        private void SaveLastNotifiedTopMsgLocked()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                int count = 0;
                foreach (var kv in _lastNotifiedTopMsg.OrderByDescending(x => x.Value))
                {
                    if (count++ >= 80) break;
                    if (sb.Length > 0) sb.Append(';');
                    sb.Append(kv.Key).Append('=').Append(kv.Value.ToString(CultureInfo.InvariantCulture));
                }
                SettingsHelper.SetValue("LastNotifiedTopMsg", sb.ToString());
            }
            catch { }
        }

        private void LoadChatScrollAnchors()
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("ChatScrollAnchorsV1");
                if (string.IsNullOrEmpty(raw)) return;
                lock (_cacheLock)
                {
                    foreach (var part in raw.Split(';'))
                    {
                        int eq = part.IndexOf('=');
                        if (eq > 0 && int.TryParse(part.Substring(eq + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int msgId) && msgId > 0)
                            _chatScrollAnchors[part.Substring(0, eq)] = msgId;
                    }
                }
            }
            catch { }
        }

        private void SaveChatScrollAnchorsLocked()
        {
            try
            {
                var sb = new System.Text.StringBuilder();
                int count = 0;
                foreach (var kv in _chatScrollAnchors)
                {
                    if (kv.Value <= 0) continue;
                    if (count++ >= 120) break;
                    if (sb.Length > 0) sb.Append(';');
                    sb.Append(kv.Key).Append('=').Append(kv.Value.ToString(CultureInfo.InvariantCulture));
                }
                SettingsHelper.SetValue("ChatScrollAnchorsV1", sb.ToString());
            }
            catch { }
        }

        public int GetSavedScrollAnchor(Peer peer)
        {
            if (peer == null) return 0;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
                return _chatScrollAnchors.TryGetValue(key, out int id) ? id : 0;
        }

        public void SetSavedScrollAnchor(Peer peer, int messageId)
        {
            if (peer == null) return;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                int prev = _chatScrollAnchors.TryGetValue(key, out int oldId) ? oldId : 0;
                if (messageId <= 0)
                {
                    if (prev == 0) return;
                    _chatScrollAnchors.Remove(key);
                }
                else
                {
                    if (prev == messageId) return;
                    _chatScrollAnchors[key] = messageId;
                }
                SaveChatScrollAnchorsLocked();
            }
        }

        public (int readInboxMaxId, int unreadCount, int topMessageId) GetDialogReadState(Peer peer)
        {
            if (peer == null) return (0, 0, 0);
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                var dlg = _dialogs.FirstOrDefault(d => d?.peer != null && GetPeerKey(d.peer) == key);
                if (dlg == null) return (0, 0, 0);
                return (dlg.read_inbox_max_id, dlg.unread_count, dlg.top_message);
            }
        }

        private void LoadDrafts()
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("DraftsCache");
                if (string.IsNullOrEmpty(raw)) return;
                lock (_cacheLock)
                {
                    foreach (var part in raw.Split('|'))
                    {
                        int eq = part.IndexOf('=');
                        if (eq > 0)
                            _drafts[part.Substring(0, eq)] = Uri.UnescapeDataString(part.Substring(eq + 1));
                    }
                }
            }
            catch { }
        }

        public void FlushDrafts()
        {
            try
            {
                Dictionary<string, string> snap;
                lock (_cacheLock)
                {
                    if (!_draftsDirty) return;
                    _draftsDirty = false;
                    snap = new Dictionary<string, string>(_drafts, StringComparer.Ordinal);
                }
                var sb = new System.Text.StringBuilder();
                int count = 0;
                foreach (var kv in snap)
                {
                    if (string.IsNullOrWhiteSpace(kv.Value)) continue;
                    string encoded = Uri.EscapeDataString(kv.Value);
                    if (sb.Length + kv.Key.Length + encoded.Length + 2 > 7000) break;
                    if (count++ >= 25) break;
                    if (sb.Length > 0) sb.Append('|');
                    sb.Append(kv.Key).Append('=').Append(encoded);
                }
                SettingsHelper.SetValue("DraftsCache", sb.ToString());
            }
            catch { }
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
        public string ActiveChatPeerKey { get; set; }

        public event EventHandler<string> ConnectionStateChanged;
        public event EventHandler DialogsUpdated;
        public event EventHandler<MessageBase> MessageReceived;
        public event EventHandler<long> UserStatusUpdated;
        public event EventHandler<(string peerKey, int maxId)> OutboxReadUpdated;
        public event EventHandler AuthorizationsUpdated;
        public event EventHandler DialogFiltersUpdated;
        public event EventHandler<(string peerKey, string text)> TypingStatusChanged;
        public event EventHandler ActiveChatRefreshRequested;
        public event EventHandler<Peer> ScheduledMessagesUpdated;
        public event EventHandler NewsFeedUpdated;
        public event EventHandler<string> PlaySoundRequested;
        public event EventHandler<(Peer peer, int msgId, string text, bool pending)> TranscriptionUpdated;
        public event EventHandler PasscodeStateChanged;
        public event EventHandler AccountSwitched;

        public int AccountEpoch { get; private set; }
        public int PendingReturnAccountSlot { get; set; } = -1;

        public int ActiveAccountSlot
        {
            get
            {
                int s = SettingsHelper.GetValue<int>("ActiveAccountSlot", 0);
                return (s >= 0 && s <= 2) ? s : 0;
            }
            private set => SettingsHelper.SetValue("ActiveAccountSlot", Math.Max(0, Math.Min(2, value)));
        }

        public static string GetSessionFileNameForSlot(int slot)
        {
            if (slot == 1) return "WTelegram_acc1.session";
            if (slot == 2) return "WTelegram_acc2.session";
            return "WTelegram.session";
        }

        public static string GetSessionFilePathForSlot(int slot)
            => Path.Combine(ApplicationData.Current.LocalFolder.Path, GetSessionFileNameForSlot(slot));

        public static bool HasAccountSession(int slot)
        {
            try { return File.Exists(GetSessionFilePathForSlot(slot)); }
            catch { return false; }
        }

        public IList<AccountSlotInfo> GetAccountSlots()
        {
            var list = new List<AccountSlotInfo>();
            int active = ActiveAccountSlot;
            for (int slot = 0; slot <= 2; slot++)
            {
                bool hasSess = HasAccountSession(slot);
                if (!hasSess && !(slot == active && IsAuthorized)) continue;

                string pfx = "AccSlot_" + slot.ToString(CultureInfo.InvariantCulture) + "_";
                long uid = SettingsHelper.GetValue<long>(pfx + "Uid");
                string name = SettingsHelper.GetValue<string>(pfx + "Name");
                string phone = SettingsHelper.GetValue<string>(pfx + "Phone");
                string uname = SettingsHelper.GetValue<string>(pfx + "User");

                if (slot == active)
                {
                    if (uid == 0) uid = CurrentUserId;
                    if (string.IsNullOrWhiteSpace(name)) name = GetMyDisplayName();
                    if (string.IsNullOrWhiteSpace(phone)) phone = SettingsHelper.GetValue<string>("MyPhone");
                    if (string.IsNullOrWhiteSpace(uname)) uname = SettingsHelper.GetValue<string>("MyUsername");
                }
                if (string.IsNullOrWhiteSpace(name))
                    name = !string.IsNullOrWhiteSpace(phone) ? ("+" + phone.TrimStart('+')) : AppResources.Format("AccountSlotFmt", "Account {0}", slot + 1);

                list.Add(new AccountSlotInfo
                {
                    Slot = slot,
                    UserId = uid,
                    DisplayName = name,
                    Phone = phone ?? string.Empty,
                    Username = uname ?? string.Empty,
                    HasSession = hasSess || (slot == active && IsAuthorized),
                    IsActive = slot == active
                });
            }
            return list;
        }

        public int FirstFreeAccountSlot()
        {
            int active = ActiveAccountSlot;
            for (int slot = 0; slot <= 2; slot++)
            {
                if (!HasAccountSession(slot) && !(slot == active && IsAuthorized))
                    return slot;
            }
            return -1;
        }

        public string GetDraft(Peer peer)
        {
            if (peer == null) return string.Empty;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                return _drafts.TryGetValue(key, out var text) ? text : string.Empty;
            }
        }

        public void SetDraft(Peer peer, string text)
        {
            if (peer == null) return;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
            {
                if (string.IsNullOrWhiteSpace(text)) _drafts.Remove(key);
                else _drafts[key] = text;
                _localDraftOverrides.Add(key);
                _draftsDirty = true;
            }
        }

        public async Task SaveCloudDraftAsync(Peer peer, string text, int replyToMsgId = 0)
        {
            if (peer == null) return;
            SetDraft(peer, text);
            FlushDrafts();
            if (IsSecretChatPeer(peer)) return;
            if (_client == null || !_client.IsConnected) return;
            var key = GetPeerKey(peer);
            try
            {
                InputReplyTo replyTo = replyToMsgId > 0 ? new InputReplyToMessage { reply_to_msg_id = replyToMsgId } : null;
                await _client.Messages_SaveDraft(ToInputPeer(peer), text ?? string.Empty, reply_to: replyTo).ConfigureAwait(false);
                lock (_cacheLock)
                    _localDraftOverrides.Remove(key);
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            }
            catch (Exception ex)
            {
                Log.Write("SaveCloudDraftAsync warning: " + ex.Message);
            }
        }

        public string SessionFilePath => GetSessionFilePathForSlot(ActiveAccountSlot);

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
            set => SettingsHelper.SetValue("CurrentUserId", value);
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
            get => true;
            set => SettingsHelper.SetValue("LiveTileEnabled", true);
        }

        public bool TranslateMessagesEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("TranslateMessagesEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("TranslateMessagesEnabled", value);
        }

        public bool SmartRepliesEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("SmartRepliesEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("SmartRepliesEnabled", value);
        }

        public static void CacheCurrentUserProfile(User u)
        {
            if (u == null) return;
            try
            {
                SettingsHelper.SetValue("MyFirstName", u.first_name ?? string.Empty);
                SettingsHelper.SetValue("MyLastName", u.last_name ?? string.Empty);
                SettingsHelper.SetValue("MyUsername", u.MainUsername ?? string.Empty);
                SettingsHelper.SetValue("MyPhone", u.phone ?? string.Empty);

                int slot = SettingsHelper.GetValue<int>("ActiveAccountSlot", 0);
                if (slot < 0 || slot > 2) slot = 0;
                string pfx = "AccSlot_" + slot.ToString(CultureInfo.InvariantCulture) + "_";
                SettingsHelper.SetValue(pfx + "Uid", u.id);
                SettingsHelper.SetValue(pfx + "Name", PeerUiHelper.GetTitle(u, u.id));
                SettingsHelper.SetValue(pfx + "Phone", u.phone ?? string.Empty);
                SettingsHelper.SetValue(pfx + "User", u.MainUsername ?? string.Empty);
            }
            catch { }
        }

        public string GetMyDisplayName()
        {
            return PeerUiHelper.GetAccountDisplayName(
                CurrentUser,
                SettingsHelper.GetValue<string>("MyFirstName"),
                SettingsHelper.GetValue<string>("MyLastName"),
                SettingsHelper.GetValue<string>("MyUsername"),
                SettingsHelper.GetValue<string>("MyPhone"));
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

        public bool ShowNotificationPreview
        {
            get
            {
                var obj = SettingsHelper.GetValue("ShowNotificationPreview");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("ShowNotificationPreview", value);
        }

        public bool SendByEnter
        {
            get
            {
                var obj = SettingsHelper.GetValue("SendByEnter");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("SendByEnter", value);
        }

        public bool AutoDownloadPhotos
        {
            get
            {
                var obj = SettingsHelper.GetValue("AutoDownloadPhotos");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("AutoDownloadPhotos", value);
        }

        public bool AutoDownloadVoice
        {
            get
            {
                var obj = SettingsHelper.GetValue("AutoDownloadVoice");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("AutoDownloadVoice", value);
        }

        public bool SavePhotosToGallery
        {
            get => SettingsHelper.GetValue<bool>("SavePhotosToGallery", false);
            set => SettingsHelper.SetValue("SavePhotosToGallery", value);
        }

        public bool ContactSortByOnline
        {
            get => SettingsHelper.GetValue<bool>("ContactSortByOnline", false);
            set => SettingsHelper.SetValue("ContactSortByOnline", value);
        }

        public bool InAppSoundsEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("InAppSoundsEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("InAppSoundsEnabled", value);
        }

        public string NotificationSoundFile
        {
            get => SanitizeSoundFile(SettingsHelper.GetValue<string>("NotificationSoundFile"));
            set => SettingsHelper.SetValue("NotificationSoundFile", SanitizeSoundFile(value));
        }

        public static string SanitizeSoundFile(string raw)
        {
            switch ((raw ?? string.Empty).Trim())
            {
                case "System":
                case "Sound1.wav":
                case "Sound2.wav":
                case "Sound3.wav":
                case "Sound4.wav":
                case "Sound5.wav":
                case "Sound6.wav":
                    return raw.Trim();
                default:
                    return "Default.wav";
            }
        }

        public bool VibrationEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("VibrationEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("VibrationEnabled", value);
        }

        public void VibrateNotification(int durationMs = 260, bool ignoreCooldown = false)
        {
            if (!VibrationEnabled) return;
            var now = DateTime.UtcNow;
            if (!ignoreCooldown && (now - _lastVibrateUtc).TotalMilliseconds < 1400) return;
            _lastVibrateUtc = now;
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Phone.Devices.Notification.VibrationDevice"))
                    return;
#if HAS_WINDOWS_MOBILE
                TriggerVibrateNative(durationMs);
#else
                var vibType = Type.GetType("Windows.Phone.Devices.Notification.VibrationDevice, Windows.Phone.Devices.Notification, ContentType=WindowsRuntime")
                    ?? Type.GetType("Windows.Phone.Devices.Notification.VibrationDevice, Windows, ContentType=WindowsRuntime");
                var getDef = vibType?.GetRuntimeMethod("GetDefault", new Type[0]);
                var dev = getDef?.Invoke(null, null);
                var vibMeth = vibType?.GetRuntimeMethod("Vibrate", new[] { typeof(TimeSpan) });
                vibMeth?.Invoke(dev, new object[] { TimeSpan.FromMilliseconds(Math.Max(50, Math.Min(1500, durationMs))) });
#endif
            }
            catch { }
        }

#if HAS_WINDOWS_MOBILE
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void TriggerVibrateNative(int durationMs)
        {
            Windows.Phone.Devices.Notification.VibrationDevice.GetDefault()?.Vibrate(TimeSpan.FromMilliseconds(Math.Max(50, Math.Min(1500, durationMs))));
        }
#endif

        public void SendTestNotification()
        {
            try
            {
                string title = "Telegram Messenger";
                string body = AppResources.Get("TestNotificationBody", "Notifications, sound and vibration are active.");
                bool supportsCustomAudio = true;
                try { supportsCustomAudio = ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 2); } catch { supportsCustomAudio = false; }

                string audioXml;
                if (!SoundsEnabled)
                    audioXml = "<audio silent='true'/>";
                else if (string.Equals(NotificationSoundFile, "System", StringComparison.OrdinalIgnoreCase) || !supportsCustomAudio)
                    audioXml = "<audio src='ms-winsoundevent:Notification.IM'/>";
                else
                    audioXml = "<audio src='ms-appx:///Assets/Sounds/" + EscapeXml(NotificationSoundFile) + "'/>";

                string xml =
                    "<toast launch='action=test'>" +
                    "<visual><binding template='ToastGeneric'>" +
                    "<text>" + EscapeXml(title) + "</text>" +
                    "<text>" + EscapeXml(body) + "</text>" +
                    "</binding></visual>" +
                    audioXml +
                    "</toast>";

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var toast = new ToastNotification(doc)
                {
                    Group = "test",
                    Tag = "test_1",
                    SuppressPopup = false
                };
                ToastNotificationManager.CreateToastNotifier().Show(toast);
            }
            catch (Exception ex)
            {
                Log.Write("SendTestNotification warning: " + ex.Message);
            }

            if (SoundsEnabled)
                PlaySoundPreview(NotificationSoundFile);
            VibrateNotification(280, ignoreCooldown: true);
        }

        public bool AutoPlayGifs
        {
            get
            {
                var obj = SettingsHelper.GetValue("AutoPlayGifs");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("AutoPlayGifs", value);
        }

        public bool WakeScreenOnPush
        {
            get
            {
                var obj = SettingsHelper.GetValue("WakeScreenOnPush");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("WakeScreenOnPush", value);
        }

        public bool KeepAliveExtendedSession
        {
            get
            {
                var obj = SettingsHelper.GetValue("KeepAliveExtendedSession");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("KeepAliveExtendedSession", value);
        }

        public bool PowerSavingAnimations
        {
            get => SettingsHelper.GetValue<bool>("PowerSavingAnimations", false);
            set => SettingsHelper.SetValue("PowerSavingAnimations", value);
        }

        public bool ResumeWhereLeftOff
        {
            get
            {
                var obj = SettingsHelper.GetValue("ResumeWhereLeftOff");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("ResumeWhereLeftOff", value);
        }

        public bool WarnWeakNetworkEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("WarnWeakNetworkEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("WarnWeakNetworkEnabled", value);
        }

        public bool VoiceWarnWeakNetworkEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("VoiceWarnWeakNetworkEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("VoiceWarnWeakNetworkEnabled", value);
        }

        public bool AutoDataSaverCellular
        {
            get
            {
                var obj = SettingsHelper.GetValue("AutoDataSaverCellular");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set => SettingsHelper.SetValue("AutoDataSaverCellular", value);
        }

        private volatile bool _isWeakCellularActive;
        public bool IsWeakCellularActive
        {
            get => _isWeakCellularActive;
            set => _isWeakCellularActive = value;
        }

        public bool IsWeakCellularDataSaverActive => _isWeakCellularActive && AutoDataSaverCellular;

        public string DoubleTapReactionEmoji
        {
            get
            {
                var s = SettingsHelper.GetValue<string>("DoubleTapReactionEmoji");
                return string.IsNullOrWhiteSpace(s) ? "❤️" : s.Trim();
            }
            set => SettingsHelper.SetValue("DoubleTapReactionEmoji", string.IsNullOrWhiteSpace(value) ? "❤️" : value.Trim());
        }

        public bool ConfirmStickerSend
        {
            get => SettingsHelper.GetValue<bool>("ConfirmStickerSend", false);
            set => SettingsHelper.SetValue("ConfirmStickerSend", value);
        }

        public string LastOpenPeerKey
        {
            get => SettingsHelper.GetValue<string>("LastOpenPeerKey", string.Empty) ?? string.Empty;
            set => SettingsHelper.SetValue("LastOpenPeerKey", value ?? string.Empty);
        }

        public bool AiAssistantEnabled
        {
            get => SettingsHelper.GetValue<bool>("AiAssistantEnabled", true);
            set => SettingsHelper.SetValue("AiAssistantEnabled", value);
        }

        public bool VoiceDictationEnabled
        {
            get => SettingsHelper.GetValue<bool>("VoiceDictationEnabled", true);
            set => SettingsHelper.SetValue("VoiceDictationEnabled", value);
        }

        public string VoiceDictationLanguage
        {
            get
            {
                var l = SettingsHelper.GetValue<string>("VoiceDictationLanguage", "ru-RU");
                return string.IsNullOrWhiteSpace(l) ? "ru-RU" : l.Trim();
            }
            set => SettingsHelper.SetValue("VoiceDictationLanguage", string.IsNullOrWhiteSpace(value) ? "ru-RU" : value.Trim());
        }

        public string CustomAiProvider
        {
            get
            {
                var p = SettingsHelper.GetValue<string>("CustomAiProvider", "cloud");
                return string.IsNullOrWhiteSpace(p) ? "cloud" : p.Trim().ToLowerInvariant();
            }
            set => SettingsHelper.SetValue("CustomAiProvider", string.IsNullOrWhiteSpace(value) ? "cloud" : value.Trim().ToLowerInvariant());
        }

        public string CustomAiApiKey
        {
            get => SettingsHelper.GetValue<string>("CustomAiApiKey", string.Empty) ?? string.Empty;
            set => SettingsHelper.SetValue("CustomAiApiKey", value ?? string.Empty);
        }

        public string QuickReplyTemplatesRaw
        {
            get => SettingsHelper.GetValue<string>("QuickReplyTemplatesRaw");
            set => SettingsHelper.SetValue("QuickReplyTemplatesRaw", value ?? string.Empty);
        }

        public List<string> GetQuickReplyTemplates()
        {
            string raw = QuickReplyTemplatesRaw;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return new List<string>
                {
                    AppResources.Get("QuickReply1", "ОК, понял"),
                    AppResources.Get("QuickReply2", "Скоро отвечу"),
                    AppResources.Get("QuickReply3", "В пути, напишу позже"),
                    AppResources.Get("QuickReply4", "Спасибо")
                };
            }
            return raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .ToList();
        }

        public void SaveQuickReplyTemplates(IEnumerable<string> items)
        {
            var list = (items ?? Enumerable.Empty<string>())
                .Select(s => (s ?? string.Empty).Replace("\r", " ").Replace("\n", " ").Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .Take(20)
                .ToList();
            QuickReplyTemplatesRaw = list.Count > 0 ? string.Join("\n", list) : string.Empty;
        }

        public HashSet<int> GetChatBookmarks(string peerKey)
        {
            var set = new HashSet<int>();
            if (string.IsNullOrEmpty(peerKey)) return set;
            string raw = SettingsHelper.GetValue<string>("Bookmarks_" + peerKey, string.Empty);
            if (!string.IsNullOrEmpty(raw))
            {
                foreach (var p in raw.Split(','))
                {
                    if (int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int id))
                        set.Add(id);
                }
            }
            return set;
        }

        public bool ToggleChatBookmark(string peerKey, int msgId)
        {
            if (string.IsNullOrEmpty(peerKey) || msgId == 0) return false;
            var set = GetChatBookmarks(peerKey);
            bool added;
            if (set.Contains(msgId))
            {
                set.Remove(msgId);
                added = false;
            }
            else
            {
                set.Add(msgId);
                added = true;
            }
            SettingsHelper.SetValue("Bookmarks_" + peerKey, string.Join(",", set.OrderBy(x => x).Take(120)));
            return added;
        }

        public int KeepMediaDays
        {
            get => SettingsHelper.GetValue<int>("KeepMediaDays", 0);
            set => SettingsHelper.SetValue("KeepMediaDays", value);
        }

        private bool _isAppLocked;
        public bool IsAppLocked
        {
            get => _isAppLocked;
            set
            {
                if (_isAppLocked == value) return;
                _isAppLocked = value;
                Execute.BeginOnUIThread(() => PasscodeStateChanged?.Invoke(this, EventArgs.Empty));
            }
        }

        public bool HasPasscode => !string.IsNullOrEmpty(SettingsHelper.GetValue<string>("PasscodeHash"));

        public int PasscodeAutoLockMinutes
        {
            get => SettingsHelper.GetValue<int>("PasscodeAutoLockMin", 5);
            set => SettingsHelper.SetValue("PasscodeAutoLockMin", Math.Max(0, value));
        }

        public void SetPasscode(string pin)
        {
            if (string.IsNullOrWhiteSpace(pin) || pin.Length < 4)
                throw new ArgumentException("Invalid passcode");
            var saltBytes = new byte[16];
            new Org.BouncyCastle.Security.SecureRandom().NextBytes(saltBytes);
            string saltHex = BitConverter.ToString(saltBytes).Replace("-", "");
            string hashHex = ComputePasscodeHashHex(saltHex, pin);
            SettingsHelper.SetValue("PasscodeSalt", saltHex);
            SettingsHelper.SetValue("PasscodeHash", hashHex);
            Execute.BeginOnUIThread(() => PasscodeStateChanged?.Invoke(this, EventArgs.Empty));
        }

        public bool VerifyPasscode(string pin)
        {
            if (string.IsNullOrEmpty(pin)) return false;
            var expected = SettingsHelper.GetValue<string>("PasscodeHash");
            var salt = SettingsHelper.GetValue<string>("PasscodeSalt");
            if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(salt)) return false;
            var actual = ComputePasscodeHashHex(salt, pin);
            if (actual.Length != expected.Length) return false;
            int diff = 0;
            for (int i = 0; i < actual.Length; i++)
                diff |= actual[i] ^ expected[i];
            return diff == 0;
        }

        public bool WindowsHelloEnabled
        {
            get => SettingsHelper.GetValue<bool>("WindowsHelloEnabled", false);
            set
            {
                SettingsHelper.SetValue("WindowsHelloEnabled", value);
                Execute.BeginOnUIThread(() => PasscodeStateChanged?.Invoke(this, EventArgs.Empty));
            }
        }

        public async Task<bool> IsWindowsHelloAvailableAsync()
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Security.Credentials.UI.UserConsentVerifier"))
                    return false;
                var avail = await UserConsentVerifier.CheckAvailabilityAsync().AsTask().ConfigureAwait(false);
                return avail == UserConsentVerifierAvailability.Available;
            }
            catch
            {
                return false;
            }
        }

        public async Task<bool> VerifyWindowsHelloAsync(string message)
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.Security.Credentials.UI.UserConsentVerifier"))
                    return false;
                var res = await UserConsentVerifier.RequestVerificationAsync(
                    string.IsNullOrWhiteSpace(message)
                        ? AppResources.Get("WindowsHelloPrompt", "Unlock Telegram with Windows Hello")
                        : message).AsTask();
                if (res == UserConsentVerificationResult.Verified)
                {
                    IsAppLocked = false;
                    return true;
                }
            }
            catch (Exception ex)
            {
                Log.Write("Windows Hello warning: " + ex.Message);
            }
            return false;
        }

        public void ClearPasscode()
        {
            SettingsHelper.SetValue("PasscodeSalt", string.Empty);
            SettingsHelper.SetValue("PasscodeHash", string.Empty);
            SettingsHelper.SetValue("WindowsHelloEnabled", false);
            _isAppLocked = false;
            Execute.BeginOnUIThread(() => PasscodeStateChanged?.Invoke(this, EventArgs.Empty));
        }

        public void LockAppNow()
        {
            if (HasPasscode)
                IsAppLocked = true;
        }

        private static string ComputePasscodeHashHex(string saltHex, string pin)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(saltHex + ":" + pin);
            var digest = new Org.BouncyCastle.Crypto.Digests.Sha256Digest();
            digest.BlockUpdate(bytes, 0, bytes.Length);
            var outHash = new byte[32];
            digest.DoFinal(outHash, 0);
            return BitConverter.ToString(outHash).Replace("-", "");
        }

        public bool IsCurrentUserPremium
        {
            get
            {
                var cu = CurrentUser;
                return cu != null && cu.flags.HasFlag(User.Flags.premium);
            }
        }

        public void PlaySoundPreview(string soundFile)
        {
            PlaySoundRequested?.Invoke(this, SanitizeSoundFile(soundFile));
        }

        private void RequestInAppSound()
        {
            if (!Execute.IsForegroundApp || !SoundsEnabled || !InAppSoundsEnabled) return;
            var now = DateTime.UtcNow;
            if ((now - _lastSoundPlayUtc).TotalMilliseconds < 1500) return;
            _lastSoundPlayUtc = now;
            PlaySoundRequested?.Invoke(this, NotificationSoundFile);
        }

        public double MessageFontSize
        {
            get
            {
                var obj = SettingsHelper.GetValue("MessageFontSize");
                if (obj != null && double.TryParse(Convert.ToString(obj, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out double v))
                {
                    if (v >= 13 && v <= 20) return v;
                }
                return 15.0;
            }
            set => SettingsHelper.SetValue("MessageFontSize", value);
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
            if (_client == null || !_client.IsConnected)
                return AppResources.Get("WaitingForNetwork", "Waiting for network...");
            if (!string.IsNullOrEmpty(ConnectionStateText))
                return ConnectionStateText;
            return AppResources.Get("ConnectedCleanStatus", "Connected");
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
                case "app_version": return "1.0.1.0";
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
            client.PingInterval = 10;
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
                SettingsHelper.SetValue("FgHeartbeatTicks", DateTime.UtcNow.Ticks);
                NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
                ApplySavedProxySettings();

                SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                _ = EnsureConnectedAndResumeAsync();
                _ = Task.Run(PruneExpiredCacheAsync);
                if (!_syncLoopStarted)
                {
                    _syncLoopStarted = true;
                    _ = Task.Run(RunPeriodicSyncLoopAsync);
                }
            }
            catch (Exception ex)
            {
                Log.Write("TelegramAppService.EnsureStarted exception: " + ex);
            }
        }

        private async Task<Client> CreateClientWithRetryAsync()
        {
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    ApplySavedProxySettings();
                    var client = new Client(ConfigCallback);
                    client.MaxAutoReconnects = 20;
                    Guid socketGuid = App.EnsureSocketTaskReady();
                    if (socketGuid != Guid.Empty)
                        client.SocketBrokerTaskId = socketGuid;
                    AttachClientEvents(client);
                    var mtp = MtProxyUrl;
                    client.MTProxyUrl = string.IsNullOrWhiteSpace(mtp) ? null : mtp.Trim();
                    return client;
                }
                catch (IOException) when (attempt < 7)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException) when (attempt < 7)
                {
                    await Task.Delay(250).ConfigureAwait(false);
                }
            }
            throw new IOException("Session file locked");
        }

        private async Task RunPeriodicSyncLoopAsync()
        {
            int tick = 0;
            while (true)
            {
                try
                {
                    int delayMs = Execute.IsForegroundApp ? 10000 : 4500;
                    await Task.Delay(delayMs).ConfigureAwait(false);
                    if (_isSuspendedNoKeepAlive)
                    {
                        SettingsHelper.SetValue("FgHeartbeatTicks", 0L);
                        continue;
                    }

                    SettingsHelper.SetValue("FgHeartbeatTicks", DateTime.UtcNow.Ticks);
                    FlushDrafts();

                    if (!IsAuthorized) continue;

                    await ProcessPendingBgToastActionAsync().ConfigureAwait(false);

                    if (_client == null || !_client.IsConnected)
                    {
                        await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
                    }
                    else if (!Execute.IsForegroundApp)
                    {
                        try
                        {
                            var probe = _client.Updates_GetState();
                            if (await Task.WhenAny(probe, Task.Delay(4500)).ConfigureAwait(false) != probe)
                                await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
                        }
                        catch
                        {
                            try { await EnsureConnectedAndResumeAsync().ConfigureAwait(false); } catch { }
                        }
                    }

                    if (!Execute.IsForegroundApp || tick % 2 == 0)
                        await SyncUpdatesDifferenceAsync().ConfigureAwait(false);
                    tick++;

                    if (_client != null && _client.IsConnected)
                    {
                        if (Execute.IsForegroundApp)
                        {
                            if (tick % 6 == 1)
                            {
                                try { await _client.Account_UpdateStatus(false).ConfigureAwait(false); } catch { }
                                _ = TryRegisterWnsOnceAsync();
                            }

                            var activeKey = ActiveChatPeerKey;
                            if (!string.IsNullOrEmpty(activeKey)
                                && activeKey.StartsWith("ch:", StringComparison.Ordinal)
                                && (DateTime.UtcNow - _lastActiveChannelFetchUtc).TotalSeconds >= 12.0)
                            {
                                var activePeer = ParsePeerKey(activeKey);
                                if (activePeer != null)
                                {
                                    _lastActiveChannelFetchUtc = DateTime.UtcNow;
                                    try
                                    {
                                        await GetHistoryAsync(activePeer, 0, 25).ConfigureAwait(false);
                                        Execute.BeginOnUIThread(() => ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty));
                                    }
                                    catch { }
                                }
                            }

                            // Safety dialog refresh every ~50s; live messages arrive via MTProto socket updates
                            if (tick % 5 == 1)
                            {
                                try { await GetDialogsAsync(35).ConfigureAwait(false); } catch { }
                            }
                        }
                        else
                        {
                            if (tick % 3 == 1)
                            {
                                try { await GetDialogsAsync(25).ConfigureAwait(false); } catch { }
                            }
                        }
                    }
                }
                catch { }
            }
        }

        private async Task ProcessPendingBgToastActionAsync()
        {
            try
            {
                var raw = SettingsHelper.GetValue<string>("PendingBgToastAction");
                if (string.IsNullOrWhiteSpace(raw)) return;
                SettingsHelper.RemoveValue("PendingBgToastAction");

                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var part in raw.TrimStart('?').Split('&'))
                {
                    var kv = part.Split(new[] { '=' }, 2);
                    if (kv.Length == 2)
                        dict[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
                }

                dict.TryGetValue("action", out var action);
                dict.TryGetValue("peer", out var peerKey);
                dict.TryGetValue("msgId", out var msgIdStr);
                int.TryParse(msgIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int msgId);

                if (string.Equals(action, "call_decline", StringComparison.OrdinalIgnoreCase))
                {
                    dict.TryGetValue("callId", out var callIdStr);
                    dict.TryGetValue("accessHash", out var accessHashStr);
                    long.TryParse(callIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long callId);
                    long.TryParse(accessHashStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long accessHash);
                    await DeclineCallAsync(callId, accessHash).ConfigureAwait(false);
                    return;
                }

                var peer = ParsePeerKey(peerKey);
                if (peer == null) return;

                if (string.Equals(action, "markread", StringComparison.OrdinalIgnoreCase))
                {
                    ClearToastsForPeer(peer);
                    ReadHistoryAsync(peer, msgId > 0 ? msgId : int.MaxValue);
                    return;
                }

                if (string.Equals(action, "mute", StringComparison.OrdinalIgnoreCase))
                {
                    await SetMutePeerAsync(peer, true).ConfigureAwait(false);
                    ClearToastsForPeer(peer);
                    return;
                }

                if (string.Equals(action, "reply", StringComparison.OrdinalIgnoreCase)
                    && dict.TryGetValue("replyText", out var replyText)
                    && !string.IsNullOrWhiteSpace(replyText))
                {
                    await SendTextMessageAsync(peer, replyText.Trim(), msgId).ConfigureAwait(false);
                    ClearToastsForPeer(peer);
                    if (msgId > 0) ReadHistoryAsync(peer, msgId);
                }
            }
            catch (Exception ex)
            {
                Log.Write("ProcessPendingBgToastActionAsync warning: " + ex.Message);
            }
        }

        private void OnNetworkStatusChanged(object sender)
        {
            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                bool hasInternet = profile != null && profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
                if (hasInternet && IsAuthorized)
                {
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            if (_client == null || !_client.IsConnected)
                                await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
                            else
                                await SyncUpdatesDifferenceAsync().ConfigureAwait(false);
                        }
                        catch { }
                    });
                }
            }
            catch { }
        }

        public async Task EnsureConnectedAsync()
        {
            _isSuspendedNoKeepAlive = false;
            EnsureStarted();
            if (_client != null && _client.IsConnected) return;
            await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
        }

        private async Task EnsureConnectedAndResumeAsync()
        {
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                try
                {
                    var transferred = SocketActivityInformation.AllSockets;
                    if (transferred != null)
                    {
                        foreach (var kv in transferred)
                        {
                            try { kv.Value?.StreamSocket?.Dispose(); } catch { }
                        }
                    }
                }
                catch { }

                if (_client == null)
                    _client = await CreateClientWithRetryAsync().ConfigureAwait(false);

                if (!_client.IsConnected)
                {
                    SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                    try
                    {
                        await _client.ConnectAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // Recreate client once in case of stale disposed/broken socket state
                        var stale = _client;
                        _client = null;
                        if (stale != null)
                        {
                            try { await stale.DisposeAsync().ConfigureAwait(false); } catch { }
                        }
                        _client = await CreateClientWithRetryAsync().ConfigureAwait(false);
                        await _client.ConnectAsync().ConfigureAwait(false);
                    }
                }

                IsInitialized = true;
                SetConnectionState(string.Empty);
                SettingsHelper.SetValue("FgHeartbeatTicks", DateTime.UtcNow.Ticks);
                Log.Write("WTelegram connected: " + _client.GetTransportSummary());

                if (_client.UserId != 0 && !_resuming)
                {
                    _resuming = true;
                    try
                    {
                        var users = await _client.Users_GetUsers(InputUser.Self).ConfigureAwait(false);
                        if (users != null && users.Length > 0 && users[0] is User self)
                        {
                            lock (_cacheLock)
                            {
                                _users[self.id] = self;
                                InjectSecretChatsIntoCachesLocked();
                            }
                            CurrentUserId = self.id;
                            CacheCurrentUserProfile(self);
                            SettingsHelper.SetValue(Constants.IsAuthorizedKey, true);
                            Log.Write("Resumed session as user " + self.id);
                        }
                        _ = Task.Run(SyncGlobalNotifySettingsAsync);

                        var st = await _client.Updates_GetState().ConfigureAwait(false);
                        if (st != null)
                        {
                            if (_pts > 0 && st.pts > _pts)
                            {
                                _ = Task.Run(async () =>
                                {
                                    try { await SyncUpdatesDifferenceAsync().ConfigureAwait(false); } catch { }
                                });
                            }
                            else
                            {
                                _pts = st.pts;
                                _qts = st.qts;
                                _stateDate = st.date;
                                PersistSyncState();
                            }
                        }

                        _ = Task.Run(async () =>
                        {
                            try { await _client.Account_UpdateStatus(false).ConfigureAwait(false); } catch { }
                            try { await RefreshAuthorizationsAsync().ConfigureAwait(false); } catch { }
                            try { await RefreshDialogFiltersAsync().ConfigureAwait(false); } catch { }
                            try { await TryRegisterWnsOnceAsync().ConfigureAwait(false); } catch { }
                        });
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
                                DetectedCountryCode = ndc.country;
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

        private async Task TryRegisterWnsOnceAsync()
        {
            if (!IsAuthorized || !NotificationsEnabled || _client == null || !_client.IsConnected) return;
            if ((DateTime.UtcNow - _lastWnsAttemptUtc).TotalMinutes < 30) return;
            _lastWnsAttemptUtc = DateTime.UtcNow;
            try
            {
                var ch = await PushNotificationChannelManager.CreatePushNotificationChannelForApplicationAsync().AsTask().ConfigureAwait(false);
                if (!string.IsNullOrEmpty(ch?.Uri))
                {
                    string prevUri = SettingsHelper.GetValue<string>("LastWnsChannelUri") ?? string.Empty;
                    long prevTicks = SettingsHelper.GetValue<long>("LastWnsV8RegTicks");
                    if (!string.Equals(prevUri, ch.Uri, StringComparison.Ordinal) || (DateTime.UtcNow.Ticks - prevTicks) > TimeSpan.FromHours(6).Ticks)
                    {
                        await _client.Account_RegisterDevice(8, ch.Uri, false, Array.Empty<byte>(), Array.Empty<long>()).ConfigureAwait(false);
                        SettingsHelper.SetValue("LastWnsChannelUri", ch.Uri);
                        SettingsHelper.SetValue("LastWnsV8RegTicks", DateTime.UtcNow.Ticks);
                    }
                }
            }
            catch
            {
            }
        }

        public async Task<bool> ForceRefreshAsync(Peer activePeer = null)
        {
            if (!IsAuthorized) return false;
            try
            {
                SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                await EnsureConnectedAsync().ConfigureAwait(false);

                bool healthy = false;
                if (_client != null && _client.IsConnected)
                {
                    try
                    {
                        var probeTask = _client.Updates_GetState();
                        var done = await Task.WhenAny(probeTask, Task.Delay(4500)).ConfigureAwait(false);
                        if (done == probeTask)
                        {
                            await probeTask.ConfigureAwait(false);
                            healthy = true;
                        }
                    }
                    catch
                    {
                        healthy = false;
                    }
                }

                if (!healthy)
                {
                    await _connectLock.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var old = _client;
                        _client = null;
                        IsInitialized = false;
                        if (old != null)
                        {
                            try { await old.DisposeAsync().ConfigureAwait(false); } catch { }
                        }
                    }
                    finally
                    {
                        _connectLock.Release();
                    }
                    await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
                }

                if (_client == null || !_client.IsConnected)
                    return false;

                SetConnectionState(AppResources.Get("Updating", "Updating..."));
                await SyncUpdatesDifferenceAsync().ConfigureAwait(false);
                await GetDialogsAsync(80).ConfigureAwait(false);
                if (activePeer != null)
                    await GetHistoryAsync(activePeer, 0, 50).ConfigureAwait(false);

                SetConnectionState(string.Empty);
                Execute.BeginOnUIThread(() =>
                {
                    DialogsUpdated?.Invoke(this, EventArgs.Empty);
                    ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                });
                return true;
            }
            catch (Exception ex)
            {
                Log.Write("ForceRefreshAsync warning: " + ex.Message);
                if (_client == null || !_client.IsConnected)
                    SetConnectionState(AppResources.Get("WaitingForNetwork", "Waiting for network..."));
                else
                    SetConnectionState(string.Empty);
                return false;
            }
        }

        public void OnSuspending(bool keepAliveForExtendedExecution = false)
        {
            _ = OnSuspendingAsync(keepAliveForExtendedExecution);
        }

        public async Task OnSuspendingAsync(bool keepAliveForExtendedExecution = false)
        {
            bool effectiveKeepAlive = keepAliveForExtendedExecution || IsPickerOpen;
            _isSuspendedNoKeepAlive = !effectiveKeepAlive;
            FlushDrafts();
            PersistSyncState();
            lock (_cacheLock) SaveLastNotifiedTopMsgLocked();

            if (effectiveKeepAlive)
            {
                SettingsHelper.SetValue("FgHeartbeatTicks", DateTime.UtcNow.Ticks);
                Log.Write(IsPickerOpen
                    ? "App suspending while file picker is active; keeping session alive."
                    : "App suspending with ExtendedExecution keepalive active.");
                return;
            }

            SettingsHelper.SetValue("FgHeartbeatTicks", 0L);
            Client toDispose = null;
            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                toDispose = _client;
                _client = null;
                IsInitialized = false;
            }
            finally
            {
                _connectLock.Release();
            }

            if (toDispose != null)
            {
                try
                {
                    if (NotificationsEnabled && IsAuthorized)
                        await Task.WhenAny(toDispose.TransferMainSocketToBrokerAsync("TgPushSocket", 180), Task.Delay(1800)).ConfigureAwait(false);
                    else
                        await Task.WhenAny(toDispose.DisposeAsync(), Task.Delay(1200)).ConfigureAwait(false);
                }
                catch { }
            }
        }

        public void OnWindowVisibilityChanged(bool visible)
        {
            if (!IsAuthorized) return;
            if (!visible)
            {
                SettingsHelper.SetValue("FgHeartbeatTicks", 0L);
                UpdateTileAndBadge();
            }
            else
            {
                SettingsHelper.SetValue("FgHeartbeatTicks", DateTime.UtcNow.Ticks);
                var activeKey = ActiveChatPeerKey;
                if (!string.IsNullOrEmpty(activeKey))
                {
                    var p = ParsePeerKey(activeKey);
                    if (p != null) ClearToastsForPeer(p);
                }
                var cl = _client;
                if (cl != null && cl.IsConnected)
                {
                    _ = Task.Run(async () =>
                    {
                        try { await cl.Account_UpdateStatus(false).ConfigureAwait(false); } catch { }
                        try { await SyncUpdatesDifferenceAsync().ConfigureAwait(false); } catch { }
                    });
                }
            }
        }

        public void OnResuming()
        {
            _isSuspendedNoKeepAlive = false;
            SettingsHelper.SetValue("FgHeartbeatTicks", DateTime.UtcNow.Ticks);
            LoadPersistedSyncState();
            LoadLastNotifiedTopMsg();
            try
            {
                if (!IsAuthorized) return;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        if (_client == null || !_client.IsConnected)
                            await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
                        else
                        {
                            try { await _client.Account_UpdateStatus(false).ConfigureAwait(false); } catch { }
                        }
                        await SyncUpdatesDifferenceAsync().ConfigureAwait(false);
                        await GetDialogsAsync(100).ConfigureAwait(false);
                        try { await RefreshAuthorizationsAsync().ConfigureAwait(false); } catch { }
                        Execute.BeginOnUIThread(() =>
                        {
                            DialogsUpdated?.Invoke(this, EventArgs.Empty);
                            ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                        });
                    }
                    catch { }
                });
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
                _client.MTProxyUrl = string.IsNullOrEmpty(trimmed) ? null : trimmed;
            _ = ReconnectClientAsync();
        }

        public async Task ApplyProxyConfigAsync(bool enableMt, string mtUrl, bool enableSocks5, string host, int port, string username, string password)
        {
            string cleanMt = enableMt ? (mtUrl?.Trim() ?? string.Empty) : string.Empty;
            MtProxyUrl = cleanMt;

            bool cleanS5 = enableSocks5 && !string.IsNullOrWhiteSpace(host) && port > 0;
            SettingsHelper.SetValue("ProxyEnabled", cleanS5);
            SettingsHelper.SetValue("ProxyHost", host?.Trim() ?? string.Empty);
            SettingsHelper.SetValue("ProxyPort", port > 0 ? port : 1080);
            SettingsHelper.SetValue("ProxyUser", username ?? string.Empty);
            SettingsHelper.SetValue("ProxyPass", password ?? string.Empty);

            Client.ConfigureSocks5Proxy(
                cleanS5,
                host?.Trim() ?? string.Empty,
                port > 0 ? port : 1080,
                username ?? string.Empty,
                password ?? string.Empty);

            if (_client != null)
                _client.MTProxyUrl = string.IsNullOrEmpty(cleanMt) ? null : cleanMt;

            await ReconnectClientAsync().ConfigureAwait(false);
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
            PendingReturnAccountSlot = -1;
            var user = _client.LoginAlreadyDone(auth);
            if (user != null)
            {
                lock (_cacheLock) _users[user.id] = user;
                CurrentUserId = user.id;
                CacheCurrentUserProfile(user);
            }
            SettingsHelper.SetValue(Constants.IsAuthorizedKey, true);
            AccountEpoch++;
            SetConnectionState(string.Empty);
            _ = WakeUpdatesAsync();
            Execute.BeginOnUIThread(() => AccountSwitched?.Invoke(this, EventArgs.Empty));
        }

        public async Task SwitchAccountAsync(int targetSlot, bool allowBlankForNewLogin = false)
        {
            if (targetSlot < 0) targetSlot = 0;
            if (targetSlot > 2) targetSlot = 2;

            await _connectLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_client != null)
                {
                    try { await _client.DisposeAsync().ConfigureAwait(false); } catch { }
                    _client = null;
                }
                IsInitialized = false;
                lock (_initLock) { _started = false; }

                SelectedPeer = null;
                SelectedWith = null;
                ActiveChatPeerKey = null;
                PendingSentCode = null;
                PendingPassword = null;
                PendingPhoneNumber = null;
                PendingPhoneNumberDisplay = null;
                PendingPhoneCodeHash = null;

                lock (_cacheLock)
                {
                    _users.Clear();
                    _chats.Clear();
                    _channelSlowModeSeconds.Clear();
                    _dialogs.Clear();
                    _cachedContacts.Clear();
                    _messagesByPeer.Clear();
                    _dialogFilters.Clear();
                    _authorizations.Clear();
                    _liveLoginAlerts.Clear();
                    _drafts.Clear();
                    _unreadMentionsCount.Clear();
                    _localDraftOverrides.Clear();
                    _lastNotifiedTopMsg.Clear();
                    _notifiedMsgKeys.Clear();
                    _toastGroupByMsgId.Clear();
                    _activeCalls.Clear();
                    _dialogsSeededNotif = false;
                    _lastDialogStateSig = string.Empty;
                    _pts = 0;
                    _qts = 0;
                    _stateDate = default(DateTime);
                }

                PersistSyncState();
                SettingsHelper.RemoveValue("DraftsCache");
                SettingsHelper.RemoveValue("LastNotifiedTopMsg");

                ActiveAccountSlot = targetSlot;
                string pfx = "AccSlot_" + targetSlot.ToString(CultureInfo.InvariantCulture) + "_";
                long slotUid = SettingsHelper.GetValue<long>(pfx + "Uid");
                string slotName = SettingsHelper.GetValue<string>(pfx + "Name") ?? string.Empty;
                string slotPhone = SettingsHelper.GetValue<string>(pfx + "Phone") ?? string.Empty;
                string slotUser = SettingsHelper.GetValue<string>(pfx + "User") ?? string.Empty;

                if (allowBlankForNewLogin)
                {
                    CurrentUserId = 0;
                    SettingsHelper.SetValue("MyFirstName", string.Empty);
                    SettingsHelper.SetValue("MyLastName", string.Empty);
                    SettingsHelper.SetValue("MyUsername", string.Empty);
                    SettingsHelper.SetValue("MyPhone", string.Empty);
                    SettingsHelper.SetValue(Constants.IsAuthorizedKey, false);
                    try
                    {
                        var blankPath = GetSessionFilePathForSlot(targetSlot);
                        if (File.Exists(blankPath)) File.Delete(blankPath);
                    }
                    catch { }
                }
                else
                {
                    CurrentUserId = slotUid;
                    SettingsHelper.SetValue("MyFirstName", slotName);
                    SettingsHelper.SetValue("MyLastName", string.Empty);
                    SettingsHelper.SetValue("MyUsername", slotUser);
                    SettingsHelper.SetValue("MyPhone", slotPhone);
                    bool hasSession = HasAccountSession(targetSlot);
                    SettingsHelper.SetValue(Constants.IsAuthorizedKey, hasSession);
                }

                AccountEpoch++;
            }
            finally
            {
                _connectLock.Release();
            }

            _secretChats.ReloadForSlot(ActiveAccountSlot);
            lock (_cacheLock) InjectSecretChatsIntoCachesLocked();

            if (IsAuthorized)
            {
                EnsureStarted();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await EnsureConnectedAsync().ConfigureAwait(false);
                        await GetDialogsAsync(80).ConfigureAwait(false);
                    }
                    catch { }
                });
            }

            Execute.BeginOnUIThread(() => AccountSwitched?.Invoke(this, EventArgs.Empty));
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
                    var st = await _client.Updates_GetState().ConfigureAwait(false);
                    if (st != null)
                    {
                        _pts = st.pts;
                        _qts = st.qts;
                        _stateDate = st.date;
                        PersistSyncState();
                    }
                    try { await RefreshAuthorizationsAsync().ConfigureAwait(false); } catch { }
                    try { await RefreshDialogFiltersAsync().ConfigureAwait(false); } catch { }
                    try { await TryRegisterWnsOnceAsync().ConfigureAwait(false); } catch { }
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
            int loggedOutSlot = ActiveAccountSlot;
            ClearLocalSession();
            for (int slot = 0; slot <= 2; slot++)
            {
                if (slot != loggedOutSlot && HasAccountSession(slot))
                {
                    await SwitchAccountAsync(slot, allowBlankForNewLogin: false).ConfigureAwait(false);
                    return;
                }
            }
            if (loggedOutSlot != 0)
                ActiveAccountSlot = 0;
        }

        private void ClearLocalSession()
        {
            int activeSlot = ActiveAccountSlot;
            string pfx = "AccSlot_" + activeSlot.ToString(CultureInfo.InvariantCulture) + "_";
            SettingsHelper.RemoveValue(pfx + "Uid");
            SettingsHelper.RemoveValue(pfx + "Name");
            SettingsHelper.RemoveValue(pfx + "Phone");
            SettingsHelper.RemoveValue(pfx + "User");
            SettingsHelper.SetValue("MyFirstName", string.Empty);
            SettingsHelper.SetValue("MyLastName", string.Empty);
            SettingsHelper.SetValue("MyUsername", string.Empty);
            SettingsHelper.SetValue("MyPhone", string.Empty);

            SettingsHelper.SetValue(Constants.IsAuthorizedKey, false);
            SettingsHelper.SetValue("CurrentUserId", 0L);
            SettingsHelper.RemoveValue("SyncPts");
            SettingsHelper.RemoveValue("SyncQts");
            SettingsHelper.RemoveValue("SyncDateTicks");
            SettingsHelper.RemoveValue("LastNotifiedTopMsg");
            SettingsHelper.RemoveValue("DraftsCache");
            SettingsHelper.SetValue("FgHeartbeatTicks", 0L);
            PendingSentCode = null;
            PendingPassword = null;
            PendingPhoneNumber = null;
            PendingPhoneNumberDisplay = null;
            PendingPhoneCodeHash = null;
            SelectedPeer = null;
            SelectedWith = null;
            lock (_cacheLock)
            {
                _dialogs.Clear();
                _authorizations.Clear();
                _liveLoginAlerts.Clear();
                _dismissedAuthHashes.Clear();
                SaveDismissedAuthHashesLocked();
            }

            lock (_cacheLock)
            {
                _users.Clear();
                _chats.Clear();
                _channelSlowModeSeconds.Clear();
                _dialogs.Clear();
                _cachedContacts.Clear();
                _messagesByPeer.Clear();
                _dialogFilters.Clear();
                _authorizations.Clear();
                _drafts.Clear();
                _unreadMentionsCount.Clear();
                _localDraftOverrides.Clear();
                _pts = 0;
                _qts = 0;
                _stateDate = default(DateTime);
            }

            try
            {
                if (File.Exists(SessionFilePath)) File.Delete(SessionFilePath);
            }
            catch { }

            _secretChats.DeleteSlotFile(activeSlot);
            ClearTileAndBadge();
        }

        public static bool IsSecretChatPeer(Peer peer) => SecretChatManager.IsSecretChatPeer(peer);

        public SecretChatRecord GetSecretChatInfo(Peer peer)
        {
            if (!IsSecretChatPeer(peer)) return null;
            return _secretChats.GetRecord(ActiveAccountSlot, SecretChatManager.GetSecretChatId(peer));
        }

        private async Task<(int g, byte[] p, byte[] random)> EnsureDhConfigAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var cfg = await _client.Messages_GetDhConfig(_cachedDhPrime != null ? _cachedDhVersion : 0, 256).ConfigureAwait(false);
            if (cfg is Messages_DhConfig dhc)
            {
                _cachedDhG = dhc.g;
                _cachedDhPrime = dhc.p;
                _cachedDhVersion = dhc.version;
                _cachedDhRandom = dhc.random;
            }
            else if (cfg is Messages_DhConfigNotModified nm)
            {
                _cachedDhRandom = nm.random;
            }
            if (_cachedDhPrime == null || _cachedDhPrime.Length != 256)
                throw new InvalidOperationException("Failed to fetch DH parameters.");
            return (_cachedDhG, _cachedDhPrime, _cachedDhRandom);
        }

        private void InjectSecretChatsIntoCachesLocked()
        {
            var recs = _secretChats.GetAllRecordsSnapshot(ActiveAccountSlot);
            long selfId = CurrentUserId;
            for (int i = 0; i < recs.Count; i++)
            {
                var rec = recs[i];
                string partnerName = null;
                if (rec.PartnerUserId != 0 && _users.TryGetValue(rec.PartnerUserId, out var pu))
                    partnerName = PeerUiHelper.GetTitle(pu, selfId);
                var (chat, dlg, recent) = _secretChats.BuildUiModels(rec, partnerName, selfId);
                _chats[chat.id] = chat;

                string pk = GetPeerKey(dlg.peer);
                int existingIdx = _dialogs.FindIndex(d => d?.peer != null && GetPeerKey(d.peer) == pk);
                if (existingIdx >= 0) _dialogs[existingIdx] = dlg;
                else _dialogs.Add(dlg);

                var fullMsgs = _secretChats.GetHistory(ActiveAccountSlot, rec.ChatId, selfId);
                if (fullMsgs.Count > 0)
                {
                    if (!_messagesByPeer.TryGetValue(pk, out var peerMap))
                    {
                        peerMap = new Dictionary<int, MessageBase>();
                        _messagesByPeer[pk] = peerMap;
                    }
                    peerMap.Clear();
                    foreach (var m in fullMsgs)
                        peerMap[m.ID] = m;
                }
            }
        }

        public async Task<Peer> StartSecretChatAsync(User partner)
        {
            if (partner == null || partner.id == CurrentUserId)
                throw new ArgumentException("Invalid secret chat partner.");
            var (g, p, rnd) = await EnsureDhConfigAsync().ConfigureAwait(false);
            var (secretA, gA) = SecretChatCrypto.GenerateDhSecretAndPublic(g, p, rnd);
            var ecBase = await _client.Messages_RequestEncryption(ToInputUser(partner), unchecked((int)Helpers.RandomLong()), gA).ConfigureAwait(false);
            if (ecBase is EncryptedChatWaiting ecw)
            {
                _secretChats.RegisterOutgoingRequest(ActiveAccountSlot, ecw, secretA, CurrentUserId);
                lock (_cacheLock)
                {
                    StoreUserNoMinClobber(partner);
                    InjectSecretChatsIntoCachesLocked();
                }
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
                return SecretChatManager.MakeSecretPeer(ecw.id);
            }
            if (ecBase is EncryptedChat ec)
            {
                _secretChats.RegisterOutgoingRequest(ActiveAccountSlot, new EncryptedChatWaiting
                {
                    id = ec.id,
                    access_hash = ec.access_hash,
                    date = ec.date,
                    admin_id = ec.admin_id,
                    participant_id = ec.participant_id
                }, secretA, CurrentUserId);
                _secretChats.HandleChatActivated(ActiveAccountSlot, ec, p, CurrentUserId);
                lock (_cacheLock)
                {
                    StoreUserNoMinClobber(partner);
                    InjectSecretChatsIntoCachesLocked();
                }
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
                return SecretChatManager.MakeSecretPeer(ec.id);
            }
            throw new InvalidOperationException("Unexpected secret chat response.");
        }

        private async Task HandleSecretChatEncryptionUpdateAsync(EncryptedChatBase chatBase)
        {
            if (chatBase == null) return;
            try
            {
                long selfId = CurrentUserId;
                if (chatBase is EncryptedChatRequested req)
                {
                    var (g, p, rnd) = await EnsureDhConfigAsync().ConfigureAwait(false);
                    var (secretB, gB) = SecretChatCrypto.GenerateDhSecretAndPublic(g, p, rnd);
                    var (authKey, fp) = SecretChatCrypto.ComputeSharedKeyAndFingerprint(req.g_a, secretB, p);
                    var accepted = await _client.Messages_AcceptEncryption(
                        new InputEncryptedChat { chat_id = req.id, access_hash = req.access_hash },
                        gB,
                        fp).ConfigureAwait(false);

                    if (accepted is EncryptedChatDiscarded)
                    {
                        _secretChats.HandleChatDiscarded(ActiveAccountSlot, req.id, false);
                    }
                    else
                    {
                        var rec = _secretChats.AcceptIncomingRequest(ActiveAccountSlot, req, gB, authKey, fp, selfId);
                        if (rec != null)
                        {
                            try
                            {
                                var (payload, rndId) = _secretChats.PrepareOutgoingService(
                                    ActiveAccountSlot,
                                    rec.ChatId,
                                    SecretChatCrypto.ActionNotifyLayer,
                                    SecretChatCrypto.CurrentSecretLayer,
                                    selfId);
                                if (payload != null)
                                {
                                    await _client.Messages_SendEncryptedService(
                                        new InputEncryptedChat { chat_id = rec.ChatId, access_hash = rec.AccessHash },
                                        rndId,
                                        payload).ConfigureAwait(false);
                                }
                            }
                            catch { }
                        }
                    }
                }
                else if (chatBase is EncryptedChat ec)
                {
                    var (_, p, _) = await EnsureDhConfigAsync().ConfigureAwait(false);
                    var (rec, becameActive) = _secretChats.HandleChatActivated(ActiveAccountSlot, ec, p, selfId);
                    if (becameActive && rec != null)
                    {
                        try
                        {
                            var (payload, rndId) = _secretChats.PrepareOutgoingService(
                                ActiveAccountSlot,
                                rec.ChatId,
                                SecretChatCrypto.ActionNotifyLayer,
                                SecretChatCrypto.CurrentSecretLayer,
                                selfId);
                            if (payload != null)
                            {
                                await _client.Messages_SendEncryptedService(
                                    new InputEncryptedChat { chat_id = rec.ChatId, access_hash = rec.AccessHash },
                                    rndId,
                                    payload).ConfigureAwait(false);
                            }
                        }
                        catch { }
                    }
                }
                else if (chatBase is EncryptedChatDiscarded ecd)
                {
                    _secretChats.HandleChatDiscarded(
                        ActiveAccountSlot,
                        ecd.id,
                        ecd.flags.HasFlag(EncryptedChatDiscarded.Flags.history_deleted));
                }

                lock (_cacheLock) InjectSecretChatsIntoCachesLocked();
                Execute.BeginOnUIThread(() =>
                {
                    DialogsUpdated?.Invoke(this, EventArgs.Empty);
                    ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                });
            }
            catch (Exception ex)
            {
                Log.Write("HandleSecretChatEncryptionUpdateAsync error: " + ex.Message);
            }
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

        public string ResolveUserTitle(long userId)
        {
            if (userId == 0) return null;
            var u = GetUser(userId);
            return u != null ? PeerUiHelper.GetTitle(u, CurrentUserId) : null;
        }

        public string ResolveChatOrChannelTitle(long chatId)
        {
            if (chatId == 0) return null;
            var cb = GetChat(chatId);
            return cb != null && !string.IsNullOrWhiteSpace(cb.Title) ? cb.Title : null;
        }

        public async Task<ChatBase> ResolveChannelByIdAsync(long channelId)
        {
            if (channelId <= 0) return null;
            var existing = GetChat(channelId);
            if (existing != null) return existing;
            if (_client == null || !_client.IsConnected) return null;
            try
            {
                var res = await _client.Channels_GetChannels(new InputChannelBase[] { new InputChannel(channelId, 0) }).ConfigureAwait(false);
                if (res?.chats != null)
                {
                    CacheUsersAndChats(null, res.chats);
                    return GetChat(channelId);
                }
            }
            catch { }
            return null;
        }

        public string FormatMessagePreviewResolved(MessageBase msg)
        {
            return PeerUiHelper.FormatMessagePreview(msg, ResolveUserTitle, ResolveChatOrChannelTitle, CurrentUserId);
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
                return _dialogs
                    .OrderByDescending(d => d.flags.HasFlag(Dialog.Flags.pinned))
                    .ThenByDescending(d =>
                    {
                        var key = GetPeerKey(d.peer);
                        if (_messagesByPeer.TryGetValue(key, out var map) && map.TryGetValue(d.top_message, out var msg))
                            return msg.Date;
                        return DateTime.MinValue;
                    })
                    .ToList();
            }
        }

        public IList<User> GetCachedContacts()
        {
            lock (_cacheLock)
            {
                return _cachedContacts.ToList();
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

        public void CacheUsersAndChats(IDictionary<long, User> users, IDictionary<long, ChatBase> chats)
        {
            lock (_cacheLock)
            {
                EnsureOfficialTelegramUserLocked();
                if (users != null)
                {
                    foreach (var kv in users)
                        StoreUserNoMinClobber(kv.Value);
                }
                if (chats != null)
                {
                    foreach (var kv in chats)
                        StoreChatNoMinClobber(kv.Value);
                }
            }
        }

        private void EnsureOfficialTelegramUserLocked()
        {
            if (!_users.TryGetValue(777000L, out var existing) || existing == null || string.IsNullOrEmpty(existing.first_name))
            {
                _users[777000L] = new User
                {
                    id = 777000L,
                    first_name = "Telegram",
                    flags = User.Flags.verified | User.Flags.has_first_name
                };
            }
        }

        private static readonly object _svcFileLock = new object();

        private void PersistServiceNotificationsToSlot(IEnumerable<Message> incoming)
        {
            if (incoming == null) return;
            var svcList = incoming.Where(m => m != null && m.id < 0 && m.Peer is PeerUser pu && pu.user_id == 777000L).ToList();
            if (svcList.Count == 0) return;
            try
            {
                lock (_svcFileLock)
                {
                    int slot = ActiveAccountSlot;
                    string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "svc777000_slot" + slot.ToString(CultureInfo.InvariantCulture) + ".bin");
                    var existingIds = new HashSet<int>();
                    var lines = new List<string>();
                    if (File.Exists(path))
                    {
                        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            lines.Add(line);
                            int p = line.IndexOf('|');
                            if (p > 0 && int.TryParse(line.Substring(0, p), NumberStyles.Integer, CultureInfo.InvariantCulture, out int eid))
                                existingIds.Add(eid);
                        }
                    }
                    bool changed = false;
                    foreach (var m in svcList)
                    {
                        if (!existingIds.Add(m.id)) continue;
                        string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(m.message ?? string.Empty));
                        long ticks = m.Date != default(DateTime) ? m.Date.ToUniversalTime().Ticks : DateTime.UtcNow.Ticks;
                        lines.Add(m.id.ToString(CultureInfo.InvariantCulture) + "|" + ticks.ToString(CultureInfo.InvariantCulture) + "|" + b64);
                        changed = true;
                    }
                    if (changed)
                    {
                        if (lines.Count > 80) lines = lines.Skip(lines.Count - 80).ToList();
                        File.WriteAllLines(path, lines, Encoding.UTF8);
                    }
                }
            }
            catch { }
        }

        private List<Message> LoadServiceNotificationsForCurrentSlot()
        {
            var list = new List<Message>();
            try
            {
                lock (_svcFileLock)
                {
                    int slot = ActiveAccountSlot;
                    string path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "svc777000_slot" + slot.ToString(CultureInfo.InvariantCulture) + ".bin");
                    if (!File.Exists(path)) return list;
                    foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        var parts = line.Split('|');
                        if (parts.Length < 3) continue;
                        if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int id)) continue;
                        if (!long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks)) continue;
                        string msgText = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
                        list.Add(new Message
                        {
                            id = id,
                            from_id = new PeerUser { user_id = 777000L },
                            peer_id = new PeerUser { user_id = 777000L },
                            date = new DateTime(ticks, DateTimeKind.Utc),
                            message = msgText
                        });
                    }
                }
            }
            catch { }
            return list;
        }

        private void StoreUserNoMinClobber(User u)
        {
            if (u == null) return;
            if (u.flags.HasFlag(User.Flags.min) && _users.TryGetValue(u.id, out var existing) && !existing.flags.HasFlag(User.Flags.min))
            {
                if (u.status != null)
                {
                    existing.status = u.status;
                    existing.flags |= User.Flags.has_status;
                }
                if (u.flags.HasFlag(User.Flags.apply_min_photo) && u.photo != null)
                {
                    existing.photo = u.photo;
                    existing.flags |= User.Flags.has_photo;
                }
                return;
            }
            _users[u.id] = u;
        }

        private void StoreChatNoMinClobber(ChatBase cb)
        {
            if (cb == null) return;
            if (cb is Channel ch && ch.flags.HasFlag(Channel.Flags.min)
                && _chats.TryGetValue(ch.id, out var existing) && existing is Channel ech && !ech.flags.HasFlag(Channel.Flags.min))
            {
                return;
            }
            _chats[cb.ID] = cb;
        }

        private void CacheMessages(IEnumerable<MessageBase> messages, bool loadingOlder = false)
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
                    const int steadyCap = 240;
                    const int steadyTrim = 200;
                    const int olderCap = 800;
                    const int olderTrim = 700;
                    if (!loadingOlder && map.Count > steadyCap)
                    {
                        var removeIds = map.Keys.OrderBy(id => id).Take(map.Count - steadyTrim).ToList();
                        for (int i = 0; i < removeIds.Count; i++)
                            map.Remove(removeIds[i]);
                    }
                    else if (loadingOlder && map.Count > olderCap)
                    {
                        var removeIds = map.Keys.OrderByDescending(id => id).Take(map.Count - olderTrim).ToList();
                        for (int i = 0; i < removeIds.Count; i++)
                            map.Remove(removeIds[i]);
                    }
                }
            }
        }

        public void TrimMemoryCaches()
        {
            lock (_pendingImages)
            {
                _memoryImageCache.Clear();
                _memoryImageFifo.Clear();
            }
            lock (_tgsCache)
            {
                _tgsCache.Clear();
                _tgsLru.Clear();
            }
            var activeKey = ActiveChatPeerKey;
            lock (_cacheLock)
            {
                foreach (var kv in _messagesByPeer)
                {
                    if (!string.IsNullOrEmpty(activeKey) && string.Equals(kv.Key, activeKey, StringComparison.Ordinal))
                        continue;
                    var map = kv.Value;
                    if (map.Count > 100)
                    {
                        var removeIds = map.Keys.OrderBy(id => id).Take(map.Count - 100).ToList();
                        for (int i = 0; i < removeIds.Count; i++)
                            map.Remove(removeIds[i]);
                    }
                }
            }
        }

        public void CachePeerObject(IPeerInfo peerObj)
        {
            if (peerObj == null) return;
            lock (_cacheLock)
            {
                if (peerObj is User u) StoreUserNoMinClobber(u);
                else if (peerObj is ChatBase cb) StoreChatNoMinClobber(cb);
            }
        }

        public Peer ParsePeerKey(string peerKey)
        {
            if (string.IsNullOrWhiteSpace(peerKey)) return null;
            if (peerKey.StartsWith("u:", StringComparison.Ordinal) && long.TryParse(peerKey.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var uid))
                return new PeerUser { user_id = uid };
            if (peerKey.StartsWith("c:", StringComparison.Ordinal) && long.TryParse(peerKey.Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cid))
                return new PeerChat { chat_id = cid };
            if (peerKey.StartsWith("ch:", StringComparison.Ordinal) && long.TryParse(peerKey.Substring(3), NumberStyles.Integer, CultureInfo.InvariantCulture, out var chid))
                return new PeerChannel { channel_id = chid };
            return null;
        }

        public bool IsPeerMuted(Peer peer)
        {
            if (peer == null) return false;
            if (peer is PeerUser offPu && offPu.user_id == 777000L) return false;
            var dlg = GetDialog(peer);
            var ns = dlg?.notify_settings;
            if (ns != null)
            {
                bool hasExplicit = ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent)
                    || ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until);
                if (hasExplicit)
                {
                    return (ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && ns.silent)
                        || (ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && ns.mute_until > DateTime.UtcNow);
                }
            }
            if (peer is PeerUser) return SettingsHelper.GetValue<bool>("NotifyUsersMuted");
            if (peer is PeerChat) return SettingsHelper.GetValue<bool>("NotifyChatsMuted");
            if (peer is PeerChannel pch)
            {
                var chObj = GetChat(pch.channel_id);
                if (chObj is Channel ch && ch.flags.HasFlag(Channel.Flags.megagroup))
                    return SettingsHelper.GetValue<bool>("NotifyChatsMuted");
                return SettingsHelper.GetValue<bool>("NotifyBroadcastsMuted");
            }
            return false;
        }

        private static bool IsSettingsMuted(PeerNotifySettings ns)
        {
            if (ns == null) return false;
            return (ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && ns.silent)
                || (ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && ns.mute_until > DateTime.UtcNow);
        }

        private async Task SyncGlobalNotifySettingsAsync()
        {
            if (_client == null || !_client.IsConnected) return;
            try
            {
                var uNs = await _client.Account_GetNotifySettings(new InputNotifyUsers()).ConfigureAwait(false);
                SettingsHelper.SetValue("NotifyUsersMuted", IsSettingsMuted(uNs));
                var cNs = await _client.Account_GetNotifySettings(new InputNotifyChats()).ConfigureAwait(false);
                SettingsHelper.SetValue("NotifyChatsMuted", IsSettingsMuted(cNs));
                var bNs = await _client.Account_GetNotifySettings(new InputNotifyBroadcasts()).ConfigureAwait(false);
                SettingsHelper.SetValue("NotifyBroadcastsMuted", IsSettingsMuted(bNs));
            }
            catch { }
        }

        private void PersistMutePeerListsLocked()
        {
            try
            {
                var muted = new List<string>();
                var unmuted = new List<string>();
                foreach (var d in _dialogs)
                {
                    if (d?.peer == null || d.notify_settings == null) continue;
                    bool hasExp = d.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_silent)
                        || d.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until);
                    if (!hasExp) continue;
                    string pk = GetPeerKey(d.peer);
                    if (IsSettingsMuted(d.notify_settings))
                    {
                        if (muted.Count < 300) muted.Add(pk);
                    }
                    else
                    {
                        if (unmuted.Count < 300) unmuted.Add(pk);
                    }
                }
                SettingsHelper.SetValue("MutedPeerKeys", string.Join(",", muted));
                SettingsHelper.SetValue("UnmutedPeerKeys", string.Join(",", unmuted));
            }
            catch { }
        }

        public InputPeer ToInputPeer(Peer peer)
        {
            if (peer == null) return null;
            if (peer is PeerUser pu)
            {
                if (pu.user_id == CurrentUserId) return InputPeer.Self;
                var u = GetUser(pu.user_id) ?? (SelectedWith is User su && su.id == pu.user_id ? su : null);
                return u != null ? u.ToInputPeer() : new InputPeerUser(pu.user_id, 0);
            }
            if (peer is PeerChat pc)
            {
                var c = GetChat(pc.chat_id) ?? (SelectedWith is ChatBase sc && sc.ID == pc.chat_id ? sc : null);
                return c != null ? c.ToInputPeer() : new InputPeerChat(pc.chat_id);
            }
            if (peer is PeerChannel pch)
            {
                var ch = GetChat(pch.channel_id) ?? (SelectedWith is ChatBase sch && sch.ID == pch.channel_id ? sch : null);
                return ch != null ? ch.ToInputPeer() : new InputPeerChannel(pch.channel_id, 0);
            }
            return null;
        }

        public InputUserBase ToInputUser(UserBase user)
        {
            if (user is User u)
                return (u.id == CurrentUserId || u.flags.HasFlag(User.Flags.self))
                    ? (InputUserBase)InputUser.Self
                    : new InputUser(u.id, u.access_hash);
            if (user != null) return new InputUser(user.ID, 0);
            return InputUser.Self;
        }

        // --- Messaging & Data RPCs ---

        public async Task<Messages_DialogsBase> GetDialogsAsync(int limit = 100)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetDialogs(folder_id: 0, limit: limit).ConfigureAwait(false);

            if (res is Messages_Dialogs md)
            {
                CacheUsersAndChats(md.users, md.chats);
                CacheMessages(md.messages);

                bool hasArchiveFolder = md.dialogs != null
                    && md.dialogs.OfType<DialogFolder>().Any(df => df.folder != null && df.folder.id == 1);

                Messages_Dialogs archivedMd = null;
                if (hasArchiveFolder)
                {
                    try
                    {
                        var archivedRes = await _client.Messages_GetDialogs(folder_id: 1, limit: 40).ConfigureAwait(false);
                        archivedMd = archivedRes as Messages_Dialogs;
                        if (archivedMd != null)
                        {
                            CacheUsersAndChats(archivedMd.users, archivedMd.chats);
                            CacheMessages(archivedMd.messages);
                        }
                    }
                    catch { }
                }

                var msgByPeerTop = new Dictionary<string, Message>();
                if (md.messages != null)
                {
                    foreach (var mb in md.messages)
                    {
                        if (mb is Message m && m.Peer != null)
                            msgByPeerTop[GetPeerKey(m.Peer) + "#" + m.id.ToString(CultureInfo.InvariantCulture)] = m;
                    }
                }
                if (archivedMd?.messages != null)
                {
                    foreach (var mb in archivedMd.messages)
                    {
                        if (mb is Message m && m.Peer != null)
                            msgByPeerTop[GetPeerKey(m.Peer) + "#" + m.id.ToString(CultureInfo.InvariantCulture)] = m;
                    }
                }

                var pendingToasts = new List<Message>();
                var discoveredTopMsgs = new List<Message>();
                bool anyBroadcastUpdated = false;
                bool stateChanged = false;
                bool notifyAllowed = _dialogsSeededNotif && NotificationsEnabled;
                var activeKey = ActiveChatPeerKey;

                lock (_cacheLock)
                {
                    bool wasSeeded = _dialogsSeededNotif;
                    var map = new Dictionary<string, Dialog>();
                    if (md.dialogs != null)
                    {
                        foreach (var d in md.dialogs.OfType<Dialog>())
                        {
                            if (d.peer == null) continue;
                            map[GetPeerKey(d.peer)] = d;
                        }
                    }
                    if (archivedMd?.dialogs != null)
                    {
                        foreach (var ad in archivedMd.dialogs.OfType<Dialog>())
                        {
                            if (ad.peer == null) continue;
                            if (!ad.flags.HasFlag(Dialog.Flags.has_folder_id) || ad.folder_id != 1)
                                continue;
                            var k = GetPeerKey(ad.peer);
                            if (!map.ContainsKey(k))
                                map[k] = ad;
                        }
                    }
                    _dialogs.Clear();
                    _dialogs.AddRange(map.Values);
                    InjectSecretChatsIntoCachesLocked();

                    var sigSb = new System.Text.StringBuilder();
                    foreach (var d in _dialogs)
                    {
                        if (d?.peer == null) continue;
                        var pk = GetPeerKey(d.peer);
                        _unreadMentionsCount[pk] = Math.Max(0, d.unread_mentions_count);
                        if (!_localDraftOverrides.Contains(pk))
                        {
                            string serverDraft = d.draft is DraftMessage sdm ? (sdm.message ?? string.Empty) : string.Empty;
                            string existingDraft = _drafts.TryGetValue(pk, out var exD) ? exD : string.Empty;
                            if (!string.Equals(serverDraft, existingDraft, StringComparison.Ordinal))
                            {
                                if (string.IsNullOrWhiteSpace(serverDraft)) _drafts.Remove(pk);
                                else _drafts[pk] = serverDraft;
                                _draftsDirty = true;
                            }
                        }
                        bool isMuted = d.notify_settings != null
                            && ((d.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && d.notify_settings.silent)
                             || (d.notify_settings.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && d.notify_settings.mute_until > DateTime.UtcNow));
                        sigSb.Append(pk).Append(':')
                             .Append(d.top_message).Append(':')
                             .Append(d.unread_count).Append(':')
                             .Append(d.unread_mentions_count).Append(':')
                             .Append(d.read_outbox_max_id).Append(':')
                             .Append(d.folder_id).Append(':')
                             .Append(d.draft is DraftMessage cdm ? (cdm.message?.Length ?? 0) : 0).Append(':')
                             .Append(d.flags.HasFlag(Dialog.Flags.pinned) ? 'P' : '_')
                             .Append(isMuted ? 'M' : '_').Append(';');

                        if (d.top_message <= 0) continue;
                        int prev = _lastNotifiedTopMsg.TryGetValue(pk, out int val) ? val : 0;

                        if (d.top_message > prev)
                        {
                            bool isSameChatOpen = Execute.IsForegroundApp && string.Equals(activeKey, pk, StringComparison.Ordinal);

                            if (msgByPeerTop.TryGetValue(pk + "#" + d.top_message.ToString(CultureInfo.InvariantCulture), out var topMsg))
                            {
                                bool isFreshUnnotified = _notifiedMsgKeys.Add(pk + ":" + topMsg.id);
                                if (wasSeeded && isFreshUnnotified)
                                {
                                    discoveredTopMsgs.Add(topMsg);
                                    if (d.peer is PeerChannel) anyBroadcastUpdated = true;
                                }

                                if (notifyAllowed && !isMuted && !isSameChatOpen
                                    && d.unread_count > 0 && d.top_message > d.read_inbox_max_id
                                    && !topMsg.flags.HasFlag(Message.Flags.out_)
                                    && !(topMsg.from_id is PeerUser fp && fp.user_id == CurrentUserId)
                                    && (topMsg.Date == default(DateTime) || topMsg.Date.ToUniversalTime() >= DateTime.UtcNow.AddMinutes(-20))
                                    && isFreshUnnotified)
                                {
                                    pendingToasts.Add(topMsg);
                                }
                            }

                            _lastNotifiedTopMsg[pk] = d.top_message;
                        }
                    }

                    string sig = sigSb.ToString();
                    stateChanged = !wasSeeded || !string.Equals(sig, _lastDialogStateSig, StringComparison.Ordinal);
                    _lastDialogStateSig = sig;

                    if (pendingToasts.Count > 0 || !_dialogsSeededNotif || discoveredTopMsgs.Count > 0)
                        SaveLastNotifiedTopMsgLocked();
                    PersistMutePeerListsLocked();
                    _dialogsSeededNotif = true;
                }

                for (int i = 0; i < Math.Min(3, pendingToasts.Count); i++)
                    ShowToastForMessage(pendingToasts[i], suppressPopup: false);

                if (pendingToasts.Count > 0)
                    VibrateNotification(260);

                if (discoveredTopMsgs.Count > 0 || anyBroadcastUpdated || stateChanged)
                {
                    Execute.BeginOnUIThread(() =>
                    {
                        foreach (var m in discoveredTopMsgs)
                            MessageReceived?.Invoke(this, m);
                        if (anyBroadcastUpdated)
                            NewsFeedUpdated?.Invoke(this, EventArgs.Empty);
                        if (stateChanged)
                            DialogsUpdated?.Invoke(this, EventArgs.Empty);
                    });
                }

                if (stateChanged || pendingToasts.Count > 0)
                    UpdateTileAndBadge();
            }
            return res;
        }

        public async Task<Messages_DialogsBase> GetDialogsPagedAsync(DateTime offsetDate = default, int offsetId = 0, Peer offsetPeer = null, int limit = 60, int? folderId = 0)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inPeer = offsetPeer != null ? ToInputPeer(offsetPeer) : InputPeer.Self;
            var res = await _client.Messages_GetDialogs(
                offset_date: offsetDate,
                offset_id: offsetId,
                offset_peer: inPeer,
                limit: limit,
                folder_id: folderId).ConfigureAwait(false);

            if (res is Messages_Dialogs md)
            {
                CacheUsersAndChats(md.users, md.chats);
                CacheMessages(md.messages);
                lock (_cacheLock)
                {
                    if (md.dialogs != null)
                    {
                        var existingKeys = new HashSet<string>(_dialogs.Select(x => GetPeerKey(x.peer)));
                        foreach (var d in md.dialogs.OfType<Dialog>())
                        {
                            if (d.peer == null) continue;
                            if (folderId == 1 && (!d.flags.HasFlag(Dialog.Flags.has_folder_id) || d.folder_id != 1))
                                continue;
                            if (folderId == 0 && d.folder_id == 1)
                                continue;
                            var k = GetPeerKey(d.peer);
                            if (existingKeys.Add(k))
                                _dialogs.Add(d);
                            else
                            {
                                var idx = _dialogs.FindIndex(x => GetPeerKey(x.peer) == k);
                                if (idx >= 0) _dialogs[idx] = d;
                            }
                        }
                    }
                }
                UpdateTileAndBadge();
            }
            return res;
        }

        public async Task<Messages_MessagesBase> GetHistoryAsync(Peer peer, int offsetId = 0, int limit = 40)
        {
            if (IsSecretChatPeer(peer))
            {
                int scId = SecretChatManager.GetSecretChatId(peer);
                var msgs = _secretChats.GetHistory(ActiveAccountSlot, scId, CurrentUserId);
                CacheMessages(msgs);
                return new Messages_Messages { messages = msgs.ToArray() };
            }
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var res = await _client.Messages_GetHistory(inputPeer, offset_id: offsetId, limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);

            if (peer is PeerUser offPu && offPu.user_id == 777000L && offsetId == 0)
            {
                lock (_cacheLock) EnsureOfficialTelegramUserLocked();
                var savedSvc = LoadServiceNotificationsForCurrentSlot();
                if (savedSvc.Count > 0 && res is Messages_Messages mm777)
                {
                    var existing = mm777.messages != null ? new List<MessageBase>(mm777.messages) : new List<MessageBase>();
                    foreach (var sm in savedSvc)
                    {
                        bool dup = existing.Any(x => x.ID == sm.ID
                            || (x is Message xm && Math.Abs((xm.Date - sm.Date).TotalSeconds) < 2 && string.Equals(xm.message, sm.message, StringComparison.Ordinal)));
                        if (!dup) existing.Add(sm);
                    }
                    mm777.messages = existing.OrderByDescending(x => x.Date).ToArray();
                }
            }

            CacheMessages(res?.Messages, loadingOlder: offsetId > 0);
            return res;
        }

        public async Task<Messages_MessagesBase> GetHistoryAtDateAsync(Peer peer, DateTime offsetDateUtc, int limit = 40)
        {
            if (IsSecretChatPeer(peer))
                return await GetHistoryAsync(peer, 0, limit).ConfigureAwait(false);
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var res = await _client.Messages_GetHistory(inputPeer, offset_date: offsetDateUtc, limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);

            CacheMessages(res?.Messages, loadingOlder: true);
            return res;
        }

        public async Task<Dictionary<string, int>> GetSharedMediaCountsAsync(Peer peer)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            if (peer == null || IsSecretChatPeer(peer)) return counts;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inPeer = ToInputPeer(peer);
            var filters = new MessagesFilter[]
            {
                new InputMessagesFilterPhotos(),
                new InputMessagesFilterVideo(),
                new InputMessagesFilterDocument(),
                new InputMessagesFilterUrl(),
                new InputMessagesFilterRoundVoice()
            };
            var res = await _client.Messages_GetSearchCounters(inPeer, filters).ConfigureAwait(false);
            if (res != null)
            {
                foreach (var sc in res)
                {
                    if (sc?.filter is InputMessagesFilterPhotos) counts["photos"] = sc.count;
                    else if (sc?.filter is InputMessagesFilterVideo) counts["videos"] = sc.count;
                    else if (sc?.filter is InputMessagesFilterDocument) counts["files"] = sc.count;
                    else if (sc?.filter is InputMessagesFilterUrl) counts["links"] = sc.count;
                    else if (sc?.filter is InputMessagesFilterRoundVoice) counts["voice"] = sc.count;
                }
            }
            return counts;
        }

        public async Task<MessageBase> GetSingleMessageAsync(Peer peer, int messageId)
        {
            if (peer == null || messageId <= 0) return null;
            var cached = GetCachedMessage(peer, messageId);
            if (cached != null) return cached;

            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.GetMessages(ToInputPeer(peer), new InputMessageID { id = messageId }).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);

            CacheMessages(res?.Messages);
            return res?.Messages?.FirstOrDefault(m => m.ID == messageId);
        }

        public async Task<Messages_MessagesBase> SearchMessagesAsync(Peer peer, string query, int offsetId = 0, int limit = 30)
        {
            if (IsSecretChatPeer(peer))
            {
                var all = _secretChats.GetHistory(ActiveAccountSlot, SecretChatManager.GetSecretChatId(peer), CurrentUserId);
                string q = (query ?? string.Empty).Trim();
                var matches = string.IsNullOrEmpty(q)
                    ? all.ToArray()
                    : all.OfType<Message>().Where(m => !string.IsNullOrEmpty(m.message) && m.message.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).Cast<MessageBase>().ToArray();
                return new Messages_Messages { messages = matches };
            }
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_Search(ToInputPeer(peer), query ?? string.Empty, offset_id: offsetId, limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);
            return res;
        }

        public async Task<Messages_MessagesBase> GetSharedPhotosAsync(Peer peer, int offsetId = 0, int limit = 24)
        {
            return await GetSharedMediaAsync(peer, "photos", offsetId, limit).ConfigureAwait(false);
        }

        public async Task<Messages_MessagesBase> GetSharedMediaAsync(Peer peer, string mediaTab, int offsetId = 0, int limit = 36)
        {
            if (IsSecretChatPeer(peer))
                return new Messages_Messages { messages = Array.Empty<MessageBase>() };
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inPeer = ToInputPeer(peer);
            MessagesFilter filter;
            switch ((mediaTab ?? "photos").ToLowerInvariant())
            {
                case "videos": filter = new InputMessagesFilterVideo(); break;
                case "files": filter = new InputMessagesFilterDocument(); break;
                case "links": filter = new InputMessagesFilterUrl(); break;
                case "voice": filter = new InputMessagesFilterRoundVoice(); break;
                default: filter = new InputMessagesFilterPhotos(); break;
            }
            var res = await _client.Messages_Search(inPeer, null, filter, offset_id: offsetId, limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);
            if (string.Equals(mediaTab, "photos", StringComparison.OrdinalIgnoreCase))
                CacheMessages(res?.Messages, loadingOlder: offsetId > 0);
            return res;
        }

        public async Task<Message> SendTextMessageAsync(Peer peer, string text, int replyToMsgId = 0, bool silent = false, long? effectId = null, string quoteText = null, int quoteOffset = 0, int topicId = 0, MessageEntity[] entities = null)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            if (IsSecretChatPeer(peer))
            {
                int scId = SecretChatManager.GetSecretChatId(peer);
                var rec = _secretChats.GetRecord(ActiveAccountSlot, scId);
                if (rec == null || rec.State != SecretChatState.Active)
                    throw new InvalidOperationException("Secret chat is not active.");
                var (encPayload, rndId, stored) = _secretChats.PrepareOutgoingText(ActiveAccountSlot, scId, text, CurrentUserId);
                var sentEnc = await _client.Messages_SendEncrypted(
                    new InputEncryptedChat { chat_id = rec.ChatId, access_hash = rec.AccessHash },
                    rndId,
                    encPayload,
                    silent: silent).ConfigureAwait(false);
                var tlMsg = SecretChatManager.BuildTlMessage(rec, stored, CurrentUserId) as Message;
                lock (_cacheLock) InjectSecretChatsIntoCachesLocked();
                if (tlMsg != null) ApplySentMessageToCache(peer, tlMsg);
                return tlMsg;
            }
            if (entities == null && !string.IsNullOrEmpty(text))
            {
                text = MarkdownParser.ParseOutgoingMarkdown(text, out var parsedEntities);
                entities = parsedEntities;
            }
            var inputPeer = ToInputPeer(peer);
            Message sent = null;
            bool hasQuote = !string.IsNullOrWhiteSpace(quoteText);
            bool hasTopic = topicId > 0;
            bool hasEntities = entities != null && entities.Length > 0;
            bool useExtendedSend = (effectId.HasValue && effectId.Value != 0) || hasQuote || hasTopic || hasEntities;

            if (!useExtendedSend)
            {
                sent = await _client.SendMessageAsync(inputPeer, text, reply_to_msg_id: replyToMsgId, silent: silent).ConfigureAwait(false);
            }
            else
            {
                int targetReplyId = replyToMsgId > 0 ? replyToMsgId : (hasTopic ? topicId : 0);
                InputReplyToMessage replyHdr = null;
                if (targetReplyId > 0)
                {
                    replyHdr = new InputReplyToMessage { reply_to_msg_id = targetReplyId };
                    if (hasTopic && topicId != targetReplyId)
                    {
                        replyHdr.flags |= InputReplyToMessage.Flags.has_top_msg_id;
                        replyHdr.top_msg_id = topicId;
                    }
                    if (hasQuote)
                    {
                        string trimmedQuote = quoteText.Length > 1024 ? quoteText.Substring(0, 1024) : quoteText;
                        replyHdr.flags |= InputReplyToMessage.Flags.has_quote_text;
                        replyHdr.quote_text = trimmedQuote;
                        if (quoteOffset > 0)
                        {
                            replyHdr.flags |= InputReplyToMessage.Flags.has_quote_offset;
                            replyHdr.quote_offset = quoteOffset;
                        }
                    }
                }

                long rnd = Helpers.RandomLong();
                long? effParam = (effectId.HasValue && effectId.Value != 0) ? effectId : null;
                var upd = await _client.Messages_SendMessage(
                    inputPeer,
                    text,
                    rnd,
                    reply_to: replyHdr,
                    entities: hasEntities ? entities : null,
                    effect: effParam,
                    silent: silent).ConfigureAwait(false);
                if (upd is UpdateShortSentMessage ssm)
                {
                    MessageReplyHeader sentReply = null;
                    if (targetReplyId > 0)
                    {
                        sentReply = new MessageReplyHeader
                        {
                            reply_to_msg_id = targetReplyId,
                            flags = MessageReplyHeader.Flags.has_reply_to_msg_id
                        };
                        if (hasQuote)
                        {
                            sentReply.quote_text = quoteText;
                            sentReply.flags |= MessageReplyHeader.Flags.has_quote_text;
                        }
                    }
                    var resolvedEntities = ssm.entities ?? entities;
                    sent = new Message
                    {
                        flags = (Message.Flags)ssm.flags
                            | (targetReplyId == 0 ? 0 : Message.Flags.has_reply_to)
                            | (inputPeer is InputPeerSelf ? 0 : Message.Flags.has_from_id)
                            | (resolvedEntities != null && resolvedEntities.Length > 0 ? Message.Flags.has_entities : 0),
                        flags2 = effParam.HasValue ? Message.Flags2.has_effect : (Message.Flags2)0,
                        effect = effParam ?? 0L,
                        id = ssm.id,
                        date = ssm.date,
                        message = text,
                        entities = resolvedEntities,
                        media = ssm.media,
                        ttl_period = ssm.ttl_period,
                        reply_to = sentReply,
                        from_id = inputPeer is InputPeerSelf ? null : new PeerUser { user_id = CurrentUserId },
                        peer_id = peer
                    };
                }
                else if (upd != null)
                {
                    int targetId = -1;
                    foreach (var u in upd.UpdateList)
                    {
                        if (u is UpdateMessageID um && um.random_id == rnd) targetId = um.id;
                        else if (u is UpdateNewMessage unm && unm.message is Message m1 && (sent == null || m1.id == targetId)) sent = m1;
                        else if (u is UpdateNewChannelMessage unc && unc.message is Message m2 && (sent == null || m2.id == targetId)) sent = m2;
                    }
                    if (sent != null && effParam.HasValue && sent.effect == 0)
                    {
                        sent.flags2 |= Message.Flags2.has_effect;
                        sent.effect = effParam.Value;
                    }
                }
            }
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<Message> SendPhotoAsync(Peer peer, byte[] photoBytes, string caption, int replyToMsgId = 0, bool silent = false, int ttlSeconds = 0)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            InputFileBase uploaded;
            using (var ms = new MemoryStream(photoBytes))
            {
                uploaded = await _client.UploadFileAsync(ms, "photo_" + DateTime.UtcNow.Ticks + ".jpg").ConfigureAwait(false);
            }
            int effectiveTtl = (ttlSeconds > 0 && peer is PeerUser) ? ttlSeconds : 0;
            Message sent;
            if (effectiveTtl > 0)
            {
                var media = new InputMediaUploadedPhoto
                {
                    flags = InputMediaUploadedPhoto.Flags.has_ttl_seconds,
                    file = uploaded,
                    ttl_seconds = effectiveTtl
                };
                sent = await _client.SendMessageAsync(inputPeer, caption ?? string.Empty, media, reply_to_msg_id: replyToMsgId, silent: silent).ConfigureAwait(false);
            }
            else
            {
                sent = await _client.SendMediaAsync(inputPeer, caption ?? string.Empty, uploaded, mimeType: "photo", reply_to_msg_id: replyToMsgId, silent: silent).ConfigureAwait(false);
            }
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<byte[]> TranscodePhotoForUploadAsync(StorageFile file)
        {
            if (file == null) return Array.Empty<byte>();
            try
            {
                using (IRandomAccessStream inStream = await file.OpenAsync(FileAccessMode.Read).AsTask().ConfigureAwait(false))
                {
                    var decoder = await BitmapDecoder.CreateAsync(inStream).AsTask().ConfigureAwait(false);
                    uint rawW = decoder.PixelWidth;
                    uint rawH = decoder.PixelHeight;
                    if (rawW == 0 || rawH == 0)
                        throw new InvalidOperationException("Empty image dimensions");

                    uint maxDim = Math.Max(rawW, rawH);
                    double scale = maxDim > 1280 ? (1280.0 / maxDim) : 1.0;
                    uint tw = Math.Max(1u, (uint)Math.Round(rawW * scale));
                    uint th = Math.Max(1u, (uint)Math.Round(rawH * scale));
                    bool swapped = decoder.OrientedPixelWidth != decoder.PixelWidth;
                    uint outW = swapped ? th : tw;
                    uint outH = swapped ? tw : th;

                    var transform = new BitmapTransform
                    {
                        ScaledWidth = tw,
                        ScaledHeight = th,
                        InterpolationMode = BitmapInterpolationMode.Fant
                    };
                    var pixelProvider = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Ignore,
                        transform,
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
                    var pixels = pixelProvider.DetachPixelData();

                    using (var outStream = new InMemoryRandomAccessStream())
                    {
                        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outStream).AsTask().ConfigureAwait(false);
                        encoder.SetPixelData(
                            BitmapPixelFormat.Bgra8,
                            BitmapAlphaMode.Ignore,
                            outW,
                            outH,
                            decoder.DpiX > 0 ? decoder.DpiX : 96.0,
                            decoder.DpiY > 0 ? decoder.DpiY : 96.0,
                            pixels);
                        await encoder.FlushAsync().AsTask().ConfigureAwait(false);
                        outStream.Seek(0);
                        using (var netStream = outStream.AsStreamForRead())
                        using (var ms = new MemoryStream())
                        {
                            await netStream.CopyToAsync(ms).ConfigureAwait(false);
                            return ms.ToArray();
                        }
                    }
                }
            }
            catch
            {
                using (var rawStream = await file.OpenStreamForReadAsync().ConfigureAwait(false))
                using (var ms = new MemoryStream())
                {
                    await rawStream.CopyToAsync(ms).ConfigureAwait(false);
                    return ms.ToArray();
                }
            }
        }

        public async Task<IList<Message>> SendPhotoAlbumAsync(Peer peer, IList<byte[]> jpegList, string caption, int replyToMsgId = 0, bool silent = false)
        {
            var sentList = new List<Message>();
            if (peer == null || jpegList == null || jpegList.Count == 0) return sentList;
            if (jpegList.Count == 1)
            {
                var one = await SendPhotoAsync(peer, jpegList[0], caption, replyToMsgId, silent: silent).ConfigureAwait(false);
                if (one != null) sentList.Add(one);
                return sentList;
            }

            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var medias = new List<InputMedia>(jpegList.Count);
            for (int i = 0; i < jpegList.Count; i++)
            {
                var bytes = jpegList[i];
                if (bytes == null || bytes.Length == 0) continue;
                using (var ms = new MemoryStream(bytes))
                {
                    var uploaded = await _client.UploadFileAsync(ms, "album_" + DateTime.UtcNow.Ticks + "_" + i + ".jpg").ConfigureAwait(false);
                    medias.Add(new InputMediaUploadedPhoto { file = uploaded });
                }
            }
            if (medias.Count == 0) return sentList;

            var albumRes = await _client.SendAlbumAsync(
                inputPeer,
                medias,
                string.IsNullOrWhiteSpace(caption) ? null : caption,
                reply_to_msg_id: replyToMsgId,
                silent: silent).ConfigureAwait(false);

            if (albumRes != null)
            {
                foreach (var msg in albumRes)
                {
                    if (msg != null)
                    {
                        ApplySentMessageToCache(peer, msg);
                        sentList.Add(msg);
                    }
                }
            }
            return sentList;
        }

        public List<Channel> GetSubscribedBroadcastChannels(bool unmutedOnly = false)
        {
            var list = new List<(Channel ch, int sortId)>();
            lock (_cacheLock)
            {
                var seen = new HashSet<long>();
                foreach (var d in _dialogs)
                {
                    if (d?.peer is PeerChannel pch && _chats.TryGetValue(pch.channel_id, out var cb) && cb is Channel ch)
                    {
                        if (!ch.flags.HasFlag(Channel.Flags.broadcast) || ch.flags.HasFlag(Channel.Flags.left)) continue;
                        if (unmutedOnly && IsPeerMuted(d.peer)) continue;
                        if (seen.Add(ch.id))
                            list.Add((ch, d.top_message));
                    }
                }
            }
            return list.OrderByDescending(x => x.sortId).Select(x => x.ch).ToList();
        }

        public async Task<IList<Message>> FetchNewsFeedAsync(bool forceNetwork, bool unmutedOnly, int perChannelLimit = 12)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var channels = GetSubscribedBroadcastChannels(unmutedOnly).Take(14).ToList();
            if (channels.Count == 0)
            {
                try { await GetDialogsAsync(80).ConfigureAwait(false); } catch { }
                channels = GetSubscribedBroadcastChannels(unmutedOnly).Take(14).ToList();
            }

            if (channels.Count > 0)
            {
                var toFetch = new List<Channel>();
                lock (_cacheLock)
                {
                    foreach (var ch in channels)
                    {
                        int cachedCount = _messagesByPeer.TryGetValue("ch:" + ch.id.ToString(CultureInfo.InvariantCulture), out var map) ? map.Count : 0;
                        if (forceNetwork || cachedCount < 3)
                            toFetch.Add(ch);
                    }
                }

                if (toFetch.Count > 0)
                {
                    var gate = new SemaphoreSlim(3, 3);
                    var tasks = toFetch.Select(async ch =>
                    {
                        await gate.WaitAsync().ConfigureAwait(false);
                        try
                        {
                            await GetHistoryAsync(new PeerChannel { channel_id = ch.id }, 0, perChannelLimit).ConfigureAwait(false);
                        }
                        catch { }
                        finally
                        {
                            gate.Release();
                        }
                    }).ToArray();
                    await Task.WhenAll(tasks).ConfigureAwait(false);
                }
            }

            return CollectCachedNewsFeed(unmutedOnly);
        }

        public async Task<(IList<Message> posts, bool fetchedAny)> FetchOlderNewsFeedAsync(bool unmutedOnly)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var channels = GetSubscribedBroadcastChannels(unmutedOnly).Take(12).ToList();
            var targets = new List<(Peer peer, int offsetId)>();
            lock (_cacheLock)
            {
                foreach (var ch in channels)
                {
                    var pk = "ch:" + ch.id.ToString(CultureInfo.InvariantCulture);
                    if (_messagesByPeer.TryGetValue(pk, out var map) && map.Count > 0)
                    {
                        int minId = map.Keys.Where(id => id > 1).DefaultIfEmpty(0).Min();
                        if (minId > 1)
                            targets.Add((new PeerChannel { channel_id = ch.id }, minId));
                    }
                }
            }

            bool fetchedAny = false;
            if (targets.Count > 0)
            {
                var gate = new SemaphoreSlim(3, 3);
                var tasks = targets.Select(async t =>
                {
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        var res = await GetHistoryAsync(t.peer, t.offsetId, 10).ConfigureAwait(false);
                        if (res?.Messages != null && res.Messages.Length > 0)
                            fetchedAny = true;
                    }
                    catch { }
                    finally
                    {
                        gate.Release();
                    }
                }).ToArray();
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            return (CollectCachedNewsFeed(unmutedOnly), fetchedAny);
        }

        public IList<Message> CollectCachedNewsFeed(bool unmutedOnly)
        {
            var channels = GetSubscribedBroadcastChannels(unmutedOnly);
            var posts = new List<Message>();
            lock (_cacheLock)
            {
                foreach (var ch in channels)
                {
                    var pk = "ch:" + ch.id.ToString(CultureInfo.InvariantCulture);
                    if (!_messagesByPeer.TryGetValue(pk, out var map)) continue;
                    foreach (var mb in map.Values)
                    {
                        if (mb is Message m && (!string.IsNullOrWhiteSpace(m.message) || m.media != null))
                            posts.Add(m);
                    }
                }
            }
            return posts
                .OrderByDescending(m => m.Date)
                .ThenByDescending(m => m.id)
                .Take(180)
                .ToList();
        }

        public async Task<(string text, bool pending, int trialRemains)> TranscribeVoiceAsync(Peer peer, int msgId)
        {
            if (peer == null || msgId <= 0 || _client == null) return (null, false, 0);
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                var res = await _client.Messages_TranscribeAudio(ToInputPeer(peer), msgId).ConfigureAwait(false);
                if (res == null) return (null, false, 0);
                bool pending = res.flags.HasFlag(Messages_TranscribedAudio.Flags.pending);
                int trial = res.flags.HasFlag(Messages_TranscribedAudio.Flags.has_trial_remains_num) ? res.trial_remains_num : 0;
                return (res.text ?? string.Empty, pending, trial);
            }
            catch
            {
                return (null, false, 0);
            }
        }

        public async Task<string> TranscribeAudioBufferViaTelegramAsync(byte[] oggBytes, int durationSec, byte[] waveform)
        {
            if (!IsAuthorized || _client == null || oggBytes == null || oggBytes.Length == 0)
                return null;

            int sentMsgId = 0;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                InputFileBase uploaded;
                using (var ms = new MemoryStream(oggBytes, false))
                {
                    uploaded = await _client.UploadFileAsync(ms, "dictation_" + DateTime.UtcNow.Ticks + ".ogg").ConfigureAwait(false);
                }
                if (uploaded == null) return null;

                var audioFlags = DocumentAttributeAudio.Flags.voice;
                if (waveform != null && waveform.Length > 0)
                    audioFlags |= DocumentAttributeAudio.Flags.has_waveform;

                var audioAttr = new DocumentAttributeAudio
                {
                    flags = audioFlags,
                    duration = Math.Max(1, durationSec),
                    waveform = waveform
                };

                var media = new InputMediaUploadedDocument
                {
                    file = uploaded,
                    mime_type = "audio/ogg",
                    attributes = new DocumentAttribute[] { audioAttr }
                };

                var sent = await _client.SendMessageAsync(InputPeer.Self, string.Empty, media, silent: true).ConfigureAwait(false);
                sentMsgId = sent != null ? sent.id : 0;
                if (sentMsgId <= 0) return null;

                var tcs = new TaskCompletionSource<string>();
                EventHandler<(Peer peer, int msgId, string text, bool pending)> handler = null;
                handler = (_, tr) =>
                {
                    if (tr.msgId == sentMsgId && (!tr.pending || !string.IsNullOrWhiteSpace(tr.text)))
                    {
                        if (!tr.pending && !string.IsNullOrWhiteSpace(tr.text))
                            tcs.TrySetResult(tr.text.Trim());
                    }
                };

                TranscriptionUpdated += handler;
                try
                {
                    var res = await _client.Messages_TranscribeAudio(InputPeer.Self, sentMsgId).ConfigureAwait(false);
                    if (res != null)
                    {
                        bool pending = res.flags.HasFlag(Messages_TranscribedAudio.Flags.pending);
                        if (!pending && !string.IsNullOrWhiteSpace(res.text))
                            return res.text.Trim();

                        if (pending)
                        {
                            var doneTask = await Task.WhenAny(tcs.Task, Task.Delay(7500)).ConfigureAwait(false);
                            if (doneTask == tcs.Task && !string.IsNullOrWhiteSpace(tcs.Task.Result))
                                return tcs.Task.Result.Trim();
                        }

                        if (!string.IsNullOrWhiteSpace(res.text))
                            return res.text.Trim();
                    }
                }
                finally
                {
                    TranscriptionUpdated -= handler;
                }
            }
            catch
            {
            }
            finally
            {
                if (sentMsgId > 0)
                {
                    try { await _client.Messages_DeleteMessages(new[] { sentMsgId }, revoke: true).ConfigureAwait(false); } catch { }
                }
            }
            return null;
        }

        public async Task<Message> SendChecklistAsync(Peer peer, string title, IList<string> items, bool othersCanComplete, bool othersCanAppend, int replyToMsgId = 0)
        {
            if (peer == null || string.IsNullOrWhiteSpace(title) || items == null || items.Count == 0 || !IsCurrentUserPremium)
                return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var todoItems = items
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select((s, idx) => new TodoItem
                {
                    id = idx + 1,
                    title = new TextWithEntities { text = s.Trim(), entities = Array.Empty<MessageEntity>() }
                })
                .ToArray();
            if (todoItems.Length == 0) return null;

            TodoList.Flags tFlags = 0;
            if (othersCanComplete) tFlags |= TodoList.Flags.others_can_complete;
            if (othersCanAppend) tFlags |= TodoList.Flags.others_can_append;

            var media = new InputMediaTodo
            {
                todo = new TodoList
                {
                    flags = tFlags,
                    title = new TextWithEntities { text = title.Trim(), entities = Array.Empty<MessageEntity>() },
                    list = todoItems
                }
            };

            var sent = await _client.SendMessageAsync(ToInputPeer(peer), string.Empty, media, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task ToggleTodoItemAsync(Peer peer, int msgId, int itemId, bool completed)
        {
            if (peer == null || msgId <= 0 || itemId <= 0) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Messages_ToggleTodoCompleted(
                ToInputPeer(peer),
                msgId,
                completed ? new[] { itemId } : Array.Empty<int>(),
                completed ? Array.Empty<int>() : new[] { itemId }).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
        }

        public async Task<GlobalPrivacySettings.Flags> GetGlobalPrivacyFlagsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var s = await _client.Account_GetGlobalPrivacySettings().ConfigureAwait(false);
            return s != null ? s.flags : 0;
        }

        public async Task<GlobalPrivacySettings.Flags> SetGlobalPrivacyFlagAsync(GlobalPrivacySettings.Flags flag, bool enabled)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var cur = await _client.Account_GetGlobalPrivacySettings().ConfigureAwait(false) ?? new GlobalPrivacySettings();
            if (enabled) cur.flags |= flag;
            else cur.flags &= ~flag;
            var res = await _client.Account_SetGlobalPrivacySettings(cur).ConfigureAwait(false);
            return res != null ? res.flags : cur.flags;
        }

        public long? GetMyEmojiStatusDocId()
        {
            var cu = CurrentUser;
            if (cu?.emoji_status is EmojiStatus es) return es.document_id;
            if (cu?.emoji_status is EmojiStatusCollectible ec) return ec.document_id;
            return null;
        }

        public async Task<List<(long docId, string alt, Document doc, BitmapImage thumb)>> GetSuggestedEmojiStatusesAsync()
        {
            var result = new List<(long, string, Document, BitmapImage)>();
            if (!IsCurrentUserPremium) return result;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var statusesRes = await _client.Account_GetDefaultEmojiStatuses(0).ConfigureAwait(false);
            if (statusesRes?.statuses == null || statusesRes.statuses.Length == 0) return result;

            var docIds = new List<long>();
            foreach (var st in statusesRes.statuses)
            {
                long id = st is EmojiStatus es ? es.document_id : (st is EmojiStatusCollectible ec ? ec.document_id : 0);
                if (id != 0 && !docIds.Contains(id)) docIds.Add(id);
                if (docIds.Count >= 20) break;
            }
            if (docIds.Count == 0) return result;

            var docs = await _client.Messages_GetCustomEmojiDocuments(docIds.ToArray()).ConfigureAwait(false);
            if (docs == null) return result;

            foreach (var db in docs)
            {
                if (!(db is Document doc)) continue;
                var ce = doc.attributes?.OfType<DocumentAttributeCustomEmoji>().FirstOrDefault();
                string alt = !string.IsNullOrEmpty(ce?.alt) ? ce.alt : "★";
                BitmapImage thumb = null;
                try { thumb = await LoadDocumentThumbAsync(doc).ConfigureAwait(false); } catch { }
                result.Add((doc.id, alt, doc, thumb));
            }
            return result;
        }

        public async Task<bool> SetMyEmojiStatusAsync(long? customEmojiDocId)
        {
            if (!IsCurrentUserPremium) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            EmojiStatusBase statusObj = customEmojiDocId.HasValue && customEmojiDocId.Value != 0
                ? (EmojiStatusBase)new EmojiStatus { document_id = customEmojiDocId.Value }
                : null;
            bool ok = await _client.Account_UpdateEmojiStatus(statusObj).ConfigureAwait(false);
            if (ok)
            {
                try
                {
                    var users = await _client.Users_GetUsers(InputUser.Self).ConfigureAwait(false);
                    if (users != null && users.Length > 0 && users[0] is User self)
                        lock (_cacheLock) StoreUserNoMinClobber(self);
                }
                catch { }
            }
            return ok;
        }

        public async Task<Message> SendPollAsync(
            Peer peer,
            string question,
            IList<string> options,
            bool isAnonymous,
            bool multipleChoice,
            bool isQuiz,
            int correctIndex,
            string quizSolution,
            int replyToMsgId = 0)
        {
            if (peer == null || string.IsNullOrWhiteSpace(question) || options == null) return null;
            var cleanOpts = options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim()).ToList();
            if (cleanOpts.Count < 2) return null;

            await EnsureConnectedAsync().ConfigureAwait(false);
            Poll.Flags pFlags = 0;
            if (!isAnonymous) pFlags |= Poll.Flags.public_voters;
            if (isQuiz) pFlags |= Poll.Flags.quiz;
            else if (multipleChoice) pFlags |= Poll.Flags.multiple_choice;

            var answers = new PollAnswerBase[cleanOpts.Count];
            for (int i = 0; i < cleanOpts.Count; i++)
            {
                answers[i] = new PollAnswer
                {
                    text = new TextWithEntities { text = cleanOpts[i], entities = Array.Empty<MessageEntity>() },
                    option = i.ToString(CultureInfo.InvariantCulture)
                };
            }

            InputMediaPoll.Flags impFlags = 0;
            int[] correctArr = null;
            string solText = null;
            MessageEntity[] solEnts = null;
            if (isQuiz && correctIndex >= 0 && correctIndex < cleanOpts.Count)
            {
                impFlags |= InputMediaPoll.Flags.has_correct_answers;
                correctArr = new[] { correctIndex };
                if (!string.IsNullOrWhiteSpace(quizSolution))
                {
                    impFlags |= InputMediaPoll.Flags.has_solution;
                    solText = quizSolution.Trim();
                    solEnts = Array.Empty<MessageEntity>();
                }
            }

            var media = new InputMediaPoll
            {
                flags = impFlags,
                poll = new Poll
                {
                    id = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0),
                    flags = pFlags,
                    question = new TextWithEntities { text = question.Trim(), entities = Array.Empty<MessageEntity>() },
                    answers = answers
                },
                correct_answers = correctArr,
                solution = solText,
                solution_entities = solEnts
            };

            var sent = await _client.SendMessageAsync(ToInputPeer(peer), string.Empty, media, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<Message> SendVideoAsync(Peer peer, Stream stream, string fileName, string caption, int replyToMsgId = 0)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var safeName = string.IsNullOrWhiteSpace(fileName) ? "video.mp4" : fileName;
            var uploaded = await _client.UploadFileAsync(stream, safeName).ConfigureAwait(false);
            var sent = await _client.SendMediaAsync(inputPeer, caption ?? string.Empty, uploaded, mimeType: "video", reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<Message> SendCapturedVideoAsync(Peer peer, StorageFile file, string caption, bool isRoundNote, int durationSec, int width, int height, int replyToMsgId = 0, bool silent = false, int ttlSeconds = 0)
        {
            if (peer == null || file == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            string fileName = (isRoundNote ? "round_" : "video_") + DateTime.UtcNow.Ticks + ".mp4";

            InputFileBase uploaded;
            using (IRandomAccessStream inStream = await file.OpenAsync(FileAccessMode.Read).AsTask().ConfigureAwait(false))
            using (var readStream = inStream.AsStreamForRead())
            {
                uploaded = await _client.UploadFileAsync(readStream, fileName).ConfigureAwait(false);
            }

            InputFileBase thumbFile = null;
            try
            {
                using (var thumb = await file.GetThumbnailAsync(Windows.Storage.FileProperties.ThumbnailMode.VideosView, 320).AsTask().ConfigureAwait(false))
                {
                    if (thumb != null && thumb.Size > 0)
                    {
                        var decoder = await BitmapDecoder.CreateAsync(thumb).AsTask().ConfigureAwait(false);
                        uint tw = Math.Min(320u, Math.Max(1u, decoder.PixelWidth));
                        uint th = Math.Min(320u, Math.Max(1u, decoder.PixelHeight));
                        var pixels = await decoder.GetPixelDataAsync(
                            BitmapPixelFormat.Bgra8,
                            BitmapAlphaMode.Ignore,
                            new BitmapTransform { ScaledWidth = tw, ScaledHeight = th, InterpolationMode = BitmapInterpolationMode.Fant },
                            ExifOrientationMode.RespectExifOrientation,
                            ColorManagementMode.DoNotColorManage).AsTask().ConfigureAwait(false);
                        uint outW = decoder.OrientedPixelWidth != decoder.PixelWidth ? th : tw;
                        uint outH = decoder.OrientedPixelWidth != decoder.PixelWidth ? tw : th;
                        using (var jpgStream = new InMemoryRandomAccessStream())
                        {
                            var propSet = new BitmapPropertySet
                            {
                                { "ImageQuality", new BitmapTypedValue(0.82f, Windows.Foundation.PropertyType.Single) }
                            };
                            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, jpgStream, propSet).AsTask().ConfigureAwait(false);
                            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, outW, outH, 96, 96, pixels.DetachPixelData());
                            await encoder.FlushAsync().AsTask().ConfigureAwait(false);
                            jpgStream.Seek(0);
                            using (var ts = jpgStream.AsStreamForRead())
                                thumbFile = await _client.UploadFileAsync(ts, "thumb.jpg").ConfigureAwait(false);
                        }
                    }
                }
            }
            catch { }

            var videoFlags = DocumentAttributeVideo.Flags.supports_streaming;
            if (isRoundNote) videoFlags |= DocumentAttributeVideo.Flags.round_message;

            var docFlags = (InputMediaUploadedDocument.Flags)0;
            if (thumbFile != null) docFlags |= InputMediaUploadedDocument.Flags.has_thumb;
            int effectiveTtl = (!isRoundNote && ttlSeconds > 0 && peer is PeerUser) ? ttlSeconds : 0;
            if (effectiveTtl > 0) docFlags |= InputMediaUploadedDocument.Flags.has_ttl_seconds;

            var media = new InputMediaUploadedDocument
            {
                flags = docFlags,
                file = uploaded,
                thumb = thumbFile,
                mime_type = "video/mp4",
                attributes = new DocumentAttribute[]
                {
                    new DocumentAttributeVideo
                    {
                        flags = videoFlags,
                        duration = Math.Max(1, durationSec),
                        w = width > 0 ? width : (isRoundNote ? 360 : 640),
                        h = height > 0 ? height : (isRoundNote ? 360 : 480)
                    }
                },
                ttl_seconds = effectiveTtl
            };

            var sent = await _client.SendMessageAsync(
                inputPeer,
                isRoundNote ? string.Empty : (caption ?? string.Empty),
                media,
                reply_to_msg_id: replyToMsgId,
                silent: silent).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<Message> SendDocumentAsync(Peer peer, Stream stream, string fileName, string mimeType, string caption, int replyToMsgId = 0)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var safeName = string.IsNullOrWhiteSpace(fileName) ? "file.bin" : fileName;
            var uploaded = await _client.UploadFileAsync(stream, safeName).ConfigureAwait(false);
            var sent = await _client.SendMediaAsync(inputPeer, caption ?? string.Empty, uploaded, mimeType: mimeType ?? "", reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<Message> SendStickerAsync(Peer peer, Document stickerDoc, int replyToMsgId = 0)
        {
            if (stickerDoc == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var media = new InputMediaDocument
            {
                id = new InputDocument
                {
                    id = stickerDoc.id,
                    access_hash = stickerDoc.access_hash,
                    file_reference = stickerDoc.file_reference
                }
            };
            var sent = await _client.SendMessageAsync(inputPeer, string.Empty, media, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task<Message> SendVoiceMessageAsync(Peer peer, byte[] oggBytes, int durationSec, byte[] waveform, int replyToMsgId = 0)
        {
            if (peer == null || oggBytes == null || oggBytes.Length == 0) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            InputFileBase uploaded;
            using (var ms = new MemoryStream(oggBytes, false))
            {
                uploaded = await _client.UploadFileAsync(ms, "voice_" + DateTime.UtcNow.Ticks + ".ogg").ConfigureAwait(false);
            }

            var audioFlags = DocumentAttributeAudio.Flags.voice;
            if (waveform != null && waveform.Length > 0)
                audioFlags |= DocumentAttributeAudio.Flags.has_waveform;

            var audioAttr = new DocumentAttributeAudio
            {
                flags = audioFlags,
                duration = Math.Max(1, durationSec),
                waveform = waveform
            };

            var media = new InputMediaUploadedDocument
            {
                file = uploaded,
                mime_type = "audio/ogg",
                attributes = new DocumentAttribute[] { audioAttr }
            };

            var sent = await _client.SendMessageAsync(inputPeer, string.Empty, media, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async void SendTypingActionAsync(Peer peer, bool recordingVoice = false)
        {
            if (peer == null || _client == null || !_client.IsConnected) return;
            try
            {
                if (IsSecretChatPeer(peer))
                {
                    var sc = GetSecretChatInfo(peer);
                    if (sc != null && sc.State == SecretChatState.Active)
                        await _client.Messages_SetEncryptedTyping(new InputEncryptedChat { chat_id = sc.ChatId, access_hash = sc.AccessHash }, true).ConfigureAwait(false);
                    return;
                }
                SendMessageAction action = recordingVoice
                    ? (SendMessageAction)new SendMessageRecordAudioAction()
                    : new SendMessageTypingAction();
                await _client.Messages_SetTyping(ToInputPeer(peer), action).ConfigureAwait(false);
            }
            catch { }
        }

        public async Task<bool> EditMessageAsync(Peer peer, int messageId, string text)
        {
            if (IsSecretChatPeer(peer)) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            string parsedText = text ?? string.Empty;
            var parsedTextOut = MarkdownParser.ParseOutgoingMarkdown(parsedText, out var parsedEntities);
            var updates = await _client.Messages_EditMessage(
                ToInputPeer(peer),
                messageId,
                parsedTextOut ?? string.Empty,
                entities: parsedEntities).ConfigureAwait(false);
            if (updates != null)
                await HandleUpdatesAsync(updates).ConfigureAwait(false);

            var cached = GetCachedMessage(peer, messageId) as Message;
            if (cached != null)
            {
                cached.message = parsedTextOut ?? string.Empty;
                cached.entities = parsedEntities;
                if (parsedEntities != null && parsedEntities.Length > 0) cached.flags |= Message.Flags.has_entities;
                cached.edit_date = DateTime.UtcNow;
                cached.flags |= Message.Flags.has_edit_date;
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public async Task<bool> ReplaceMessageMediaAsync(Peer peer, int messageId, StorageFile file, string caption)
        {
            if (peer == null || IsSecretChatPeer(peer) || messageId <= 0 || file == null)
                return false;
            await EnsureConnectedAsync().ConfigureAwait(false);

            string ext = (Path.GetExtension(file.Name) ?? string.Empty).ToLowerInvariant();
            bool isPhoto = ext == ".jpg" || ext == ".jpeg" || ext == ".png" || ext == ".bmp";
            InputMedia inputMedia;
            if (isPhoto)
            {
                byte[] jpeg = await TranscodePhotoForUploadAsync(file).ConfigureAwait(false);
                if (jpeg == null || jpeg.Length == 0)
                    throw new InvalidOperationException("Could not encode replacement photo.");
                using (var ms = new MemoryStream(jpeg))
                {
                    var uploaded = await _client.UploadFileAsync(ms, "replace_" + DateTime.UtcNow.Ticks + ".jpg").ConfigureAwait(false);
                    inputMedia = new InputMediaUploadedPhoto { file = uploaded };
                }
            }
            else
            {
                string safeName = string.IsNullOrWhiteSpace(file.Name) ? ("file_" + DateTime.UtcNow.Ticks + ext) : file.Name;
                InputFileBase uploaded;
                using (var fs = await file.OpenStreamForReadAsync().ConfigureAwait(false))
                {
                    uploaded = await _client.UploadFileAsync(fs, safeName).ConfigureAwait(false);
                }
                string mime = !string.IsNullOrEmpty(file.ContentType)
                    ? file.ContentType
                    : (ext == ".mp4" ? "video/mp4" : (ext == ".pdf" ? "application/pdf" : "application/octet-stream"));
                var attrs = new List<DocumentAttribute> { new DocumentAttributeFilename { file_name = safeName } };
                if (ext == ".mp4" || ext == ".mov")
                {
                    int w = 640, h = 480, dur = 0;
                    try
                    {
                        var vp = await file.Properties.GetVideoPropertiesAsync().AsTask().ConfigureAwait(false);
                        if (vp.Width > 0 && vp.Height > 0) { w = (int)vp.Width; h = (int)vp.Height; }
                        dur = Math.Max(0, (int)Math.Round(vp.Duration.TotalSeconds));
                    }
                    catch { }
                    attrs.Add(new DocumentAttributeVideo
                    {
                        flags = DocumentAttributeVideo.Flags.supports_streaming,
                        w = w,
                        h = h,
                        duration = dur
                    });
                }
                inputMedia = new InputMediaUploadedDocument
                {
                    file = uploaded,
                    mime_type = mime,
                    attributes = attrs.ToArray()
                };
            }

            string parsedCaption = caption ?? string.Empty;
            parsedCaption = MarkdownParser.ParseOutgoingMarkdown(parsedCaption, out var capEntities);
            var upd = await _client.Messages_EditMessage(
                ToInputPeer(peer),
                messageId,
                message: parsedCaption ?? string.Empty,
                media: inputMedia,
                entities: capEntities).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);

            Execute.BeginOnUIThread(() =>
            {
                DialogsUpdated?.Invoke(this, EventArgs.Empty);
                ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
            });
            return true;
        }

        public async Task<Message[]> ForwardMessagesAsync(Peer fromPeer, int[] messageIds, Peer toPeer, bool dropAuthor = false)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var sent = await _client.ForwardMessagesAsync(ToInputPeer(fromPeer), messageIds, ToInputPeer(toPeer), drop_author: dropAuthor).ConfigureAwait(false);
            if (sent != null)
            {
                foreach (var m in sent)
                {
                    if (m != null) ApplySentMessageToCache(toPeer, m);
                }
            }
            return sent;
        }

        public async Task VotePollAsync(Peer peer, int messageId, params string[] options)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var updates = await _client.Messages_SendVote(ToInputPeer(peer), messageId, options).ConfigureAwait(false);
            if (updates != null)
                await HandleUpdatesAsync(updates).ConfigureAwait(false);
        }

        public async Task<StickerSet[]> GetInstalledStickerSetsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var all = await _client.Messages_GetAllStickers(0).ConfigureAwait(false);
            return all?.sets ?? new StickerSet[0];
        }

        public async Task<Messages_StickerSet> GetStickerSetAsync(StickerSet set)
        {
            if (set == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Messages_GetStickerSet(new InputStickerSetID
            {
                id = set.id,
                access_hash = set.access_hash
            }, 0).ConfigureAwait(false);
        }

        public async Task<StickerSetCoveredBase[]> GetFeaturedStickerSetsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetFeaturedStickers(0).ConfigureAwait(false);
            if (res is Messages_FeaturedStickers fs && fs.sets != null)
                return fs.sets;
            return new StickerSetCoveredBase[0];
        }

        public async Task<bool> InstallStickerSetAsync(StickerSet set)
        {
            if (set == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_InstallStickerSet(new InputStickerSetID
            {
                id = set.id,
                access_hash = set.access_hash
            }, false).ConfigureAwait(false);
            return res != null;
        }

        public async Task<List<(long id, string emoticon)>> GetAvailableEffectsAsync()
        {
            if (_availableEffects != null && _availableEffects.Count > 0)
                return _availableEffects;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                var res = await _client.Messages_GetAvailableEffects(0).ConfigureAwait(false);
                if (res?.effects != null && res.effects.Length > 0)
                {
                    var list = new List<(long id, string emoticon)>(res.effects.Length);
                    var map = new Dictionary<long, string>(res.effects.Length);
                    foreach (var ef in res.effects)
                    {
                        if (ef == null || ef.id == 0) continue;
                        string emo = string.IsNullOrEmpty(ef.emoticon) ? "✨" : ef.emoticon;
                        list.Add((ef.id, emo));
                        map[ef.id] = emo;
                    }
                    _availableEffects = list;
                    _effectsMap = map;
                    return list;
                }
            }
            catch { }
            return new List<(long id, string emoticon)>();
        }

        public string GetEffectEmoticon(long effectId)
        {
            if (effectId == 0) return null;
            if (_effectsMap != null && _effectsMap.TryGetValue(effectId, out var emo))
                return emo;
            if (_availableEffects == null)
                _ = Task.Run(GetAvailableEffectsAsync);
            return "✨";
        }

        public async Task<List<SavedReactionTag>> GetSavedReactionTagsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetSavedReactionTags(0, InputPeer.Self).ConfigureAwait(false);
            return res?.tags != null ? res.tags.Where(t => t != null && t.reaction != null).ToList() : new List<SavedReactionTag>();
        }

        public async Task<bool> UpdateSavedReactionTagAsync(Reaction reaction, string title)
        {
            if (reaction == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            string clean = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
            if (clean != null && clean.Length > 12) clean = clean.Substring(0, 12);
            return await _client.Messages_UpdateSavedReactionTag(reaction, clean).ConfigureAwait(false);
        }

        public async Task<List<MessageBase>> SearchSavedMessagesByTagAsync(Reaction reaction, int limit = 60)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_Search(
                InputPeer.Self,
                string.Empty,
                filter: null,
                limit: limit,
                saved_reaction: reaction != null ? new[] { reaction } : null).ConfigureAwait(false);
            if (res is Messages_Messages mm) CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm) CacheUsersAndChats(cm.users, cm.chats);
            return res?.Messages != null ? res.Messages.ToList() : new List<MessageBase>();
        }

        public async Task<Messages_ForumTopics> GetForumTopicsAsync(Peer peer, int limit = 30)
        {
            if (peer == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetForumTopics(ToInputPeer(peer), limit: limit).ConfigureAwait(false);
            if (res != null)
                CacheUsersAndChats(res.users, res.chats);
            return res;
        }

        public async Task<List<MessageBase>> GetTopicMessagesAsync(Peer peer, int topicId, int limit = 50)
        {
            if (peer == null || topicId <= 0) return new List<MessageBase>();
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetReplies(ToInputPeer(peer), topicId, limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm) CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm) CacheUsersAndChats(cm.users, cm.chats);
            return res?.Messages != null ? res.Messages.ToList() : new List<MessageBase>();
        }

        public async Task<List<ChatBase>> GetCommonChatsAsync(UserBase user, int limit = 40)
        {
            if (user == null) return new List<ChatBase>();
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetCommonChats(ToInputUser(user), limit: limit).ConfigureAwait(false);
            if (res?.chats != null)
            {
                CacheUsersAndChats(null, res.chats);
                return res.chats.Values.Where(c => c != null).ToList();
            }
            return new List<ChatBase>();
        }

        public async Task<List<ChatBase>> GetSimilarChannelsAsync(Peer peer)
        {
            if (peer == null) return new List<ChatBase>();
            var ch = GetChat(peer.ID) as Channel;
            if (ch == null && peer is PeerChannel pch)
                ch = await ResolveChannelByIdAsync(pch.channel_id).ConfigureAwait(false) as Channel;
            if (ch == null) return new List<ChatBase>();

            await EnsureConnectedAsync().ConfigureAwait(false);
            try
            {
                var res = await _client.Channels_GetChannelRecommendations(new InputChannel(ch.id, ch.access_hash)).ConfigureAwait(false);
                if (res?.chats != null)
                {
                    CacheUsersAndChats(null, res.chats);
                    return res.chats.Values.Where(c => c != null && c.ID != ch.id).ToList();
                }
            }
            catch (Exception ex)
            {
                Log.Write("GetSimilarChannelsAsync error: " + ex.Message);
            }
            return new List<ChatBase>();
        }

        public async Task<bool> UpdateBirthdayAsync(Birthday birthday)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Account_UpdateBirthday(birthday).ConfigureAwait(false);
        }

        public async Task<List<Document>> GetSavedGifsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetSavedGifs(0).ConfigureAwait(false);
            return res?.gifs != null ? res.gifs.OfType<Document>().ToList() : new List<Document>();
        }

        public async Task<bool> SaveGifAsync(Document doc, bool unsave = false)
        {
            if (doc == null || doc.id == 0) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Messages_SaveGif(new InputDocument
            {
                id = doc.id,
                access_hash = doc.access_hash,
                file_reference = doc.file_reference ?? Array.Empty<byte>()
            }, unsave).ConfigureAwait(false);
        }

        public async Task<Messages_BotResults> SearchInlineGifBotAsync(Peer peer, string query, string offset = "")
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            if (_gifBotUser == null)
            {
                var resolved = await _client.Contacts_ResolveUsername("gif").ConfigureAwait(false);
                if (resolved?.users != null)
                {
                    CacheUsersAndChats(resolved.users, resolved.chats);
                    _gifBotUser = resolved.users.Values.OfType<User>().FirstOrDefault(u => u.IsBot) ?? resolved.users.Values.OfType<User>().FirstOrDefault();
                }
            }
            if (_gifBotUser == null) return null;
            return await _client.Messages_GetInlineBotResults(
                _gifBotUser,
                ToInputPeer(peer) ?? InputPeer.Self,
                query ?? string.Empty,
                offset ?? string.Empty).ConfigureAwait(false);
        }

        public async Task SendInlineGifResultAsync(Peer peer, long queryId, string resultId, int replyToMsgId = 0)
        {
            if (peer == null || queryId == 0 || string.IsNullOrEmpty(resultId)) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Messages_SendInlineBotResult(
                ToInputPeer(peer),
                Helpers.RandomLong(),
                queryId,
                resultId,
                reply_to: replyToMsgId > 0 ? new InputReplyToMessage { reply_to_msg_id = replyToMsgId } : null).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
        }

        public Task<BitmapImage> LoadWebThumbAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return Task.FromResult<BitmapImage>(null);
            uint hash = 2166136261;
            for (int i = 0; i < url.Length; i++)
            {
                hash ^= url[i];
                hash *= 16777619;
            }
            string fileName = string.Format(CultureInfo.InvariantCulture, "wt_{0:X8}.jpg", hash);
            return LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                using (var http = new Windows.Web.Http.HttpClient())
                {
                    var buf = await http.GetBufferAsync(new Uri(url)).AsTask().ConfigureAwait(false);
                    byte[] data = buf?.ToArray();
                    if (data == null || data.Length == 0) return false;
                    ms.Write(data, 0, data.Length);
                    return true;
                }
            }, convertWebpOnSave: false, decodePixelWidth: 160);
        }

        public async Task<Users_UserFull> GetFullUserAsync(UserBase user)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var full = await _client.Users_GetFullUser(ToInputUser(user)).ConfigureAwait(false);
            if (full != null)
                CacheUsersAndChats(full.users, full.chats);
            return full;
        }

        public async Task<Messages_ChatFull> GetFullChatOrChannelAsync(ChatBase chat)
        {
            if (chat == null || chat.ID >= SecretChatManager.SecretChatPeerOffset) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            Messages_ChatFull full = chat is Channel ch
                ? await _client.Channels_GetFullChannel(ch).ConfigureAwait(false)
                : await _client.Messages_GetFullChat(chat.ID).ConfigureAwait(false);
            if (full != null)
            {
                CacheUsersAndChats(full.users, full.chats);
                if (full.full_chat is ChannelFull cf)
                {
                    lock (_cacheLock)
                        _channelSlowModeSeconds[chat.ID] = cf.flags.HasFlag(ChannelFull.Flags.has_slowmode_seconds) ? cf.slowmode_seconds : 0;
                }
            }
            return full;
        }

        public int GetCachedSlowModeSeconds(Peer peer)
        {
            if (!(peer is PeerChannel pch)) return 0;
            lock (_cacheLock)
                return _channelSlowModeSeconds.TryGetValue(pch.channel_id, out int s) ? s : 0;
        }

        public async Task<bool> SetChannelSlowModeAsync(Peer peer, int seconds)
        {
            if (!(GetPeerObject(peer) is Channel ch)) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Channels_ToggleSlowMode(ch, seconds).ConfigureAwait(false);
            lock (_cacheLock)
                _channelSlowModeSeconds[ch.id] = seconds;
            if (upd != null)
            {
                CacheUsersAndChats(upd.Users, upd.Chats);
                ApplyUpdatesBatch(null, upd.UpdateList, fromDiffSync: false);
            }
            return true;
        }

        public async Task<ChannelStatsSummary> GetChannelStatsAsync(Peer peer)
        {
            if (!(GetPeerObject(peer) is Channel ch)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);

            bool isBroadcast = !ch.flags.HasFlag(Channel.Flags.megagroup);
            var summary = new ChannelStatsSummary
            {
                IsBroadcast = isBroadcast,
                Followers = ch.participants_count
            };

            try
            {
                if (isBroadcast)
                {
                    var bs = await _client.Stats_GetBroadcastStats(ch).ConfigureAwait(false);
                    if (bs != null)
                    {
                        if (bs.followers != null)
                        {
                            summary.Followers = (int)Math.Round(bs.followers.current);
                            summary.FollowersDelta = bs.followers.current - bs.followers.previous;
                        }
                        if (bs.views_per_post != null)
                        {
                            summary.ViewsPerPost = bs.views_per_post.current;
                            summary.ViewsPerPostPrev = bs.views_per_post.previous;
                        }
                        if (bs.shares_per_post != null)
                            summary.SharesPerPost = bs.shares_per_post.current;
                        if (bs.reactions_per_post != null)
                            summary.ReactionsPerPost = bs.reactions_per_post.current;
                        if (bs.enabled_notifications != null && bs.enabled_notifications.total > 0)
                            summary.NotificationsEnabledPercent = Math.Min(100.0, bs.enabled_notifications.part * 100.0 / bs.enabled_notifications.total);
                        summary.FromServerStats = true;
                    }
                }
                else
                {
                    var ms = await _client.Stats_GetMegagroupStats(ch).ConfigureAwait(false);
                    if (ms != null)
                    {
                        if (ms.members != null)
                        {
                            summary.Followers = (int)Math.Round(ms.members.current);
                            summary.FollowersDelta = ms.members.current - ms.members.previous;
                        }
                        if (ms.messages != null)
                        {
                            summary.ViewsPerPost = ms.messages.current;
                            summary.ViewsPerPostPrev = ms.messages.previous;
                        }
                        if (ms.viewers != null)
                            summary.SharesPerPost = ms.viewers.current;
                        if (ms.posters != null)
                            summary.ReactionsPerPost = ms.posters.current;
                        summary.FromServerStats = true;
                    }
                }
            }
            catch { }

            try
            {
                var full = await GetFullChatOrChannelAsync(ch).ConfigureAwait(false);
                if (full?.full_chat is ChannelFull cf)
                {
                    if (!summary.FromServerStats && cf.participants_count > 0)
                        summary.Followers = cf.participants_count;
                    summary.OnlineCount = cf.online_count;
                }
            }
            catch { }

            try
            {
                var hist = await GetHistoryAsync(peer, 0, 30).ConfigureAwait(false);
                if (hist?.Messages != null)
                {
                    foreach (var mb in hist.Messages)
                    {
                        if (!(mb is Message m)) continue;
                        if (string.IsNullOrEmpty(m.message) && m.media == null) continue;
                        summary.SampledPosts++;
                        summary.TotalSampledViews += Math.Max(0, m.views);
                        summary.TotalSampledForwards += Math.Max(0, m.forwards);
                        if (m.reactions?.results != null)
                        {
                            foreach (var rc in m.reactions.results)
                            {
                                if (rc != null && rc.count > 0)
                                    summary.TotalSampledReactions += rc.count;
                            }
                        }
                    }

                    if (!summary.FromServerStats && summary.SampledPosts > 0)
                    {
                        summary.ViewsPerPost = (double)summary.TotalSampledViews / summary.SampledPosts;
                        summary.SharesPerPost = (double)summary.TotalSampledForwards / summary.SampledPosts;
                        summary.ReactionsPerPost = (double)summary.TotalSampledReactions / summary.SampledPosts;
                    }
                }
            }
            catch { }

            return summary;
        }

        public async Task<Channels_ChannelParticipants> GetChannelParticipantsAsync(Channel ch, int offset = 0, int limit = 50)
        {
            if (ch == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Channels_GetParticipants(ch, new ChannelParticipantsRecent(), offset, limit, 0).ConfigureAwait(false);
            if (res != null)
                CacheUsersAndChats(res.users, res.chats);
            return res;
        }

        public async Task<Channel> JoinChannelAsync(Channel ch)
        {
            if (ch == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Channels_JoinChannel(ch).ConfigureAwait(false);
            if (res is Messages_ChatInviteJoinResultOk ok && ok.updates != null)
                await HandleUpdatesAsync(ok.updates).ConfigureAwait(false);

            ch.flags &= ~Channel.Flags.left;
            lock (_cacheLock)
            {
                _chats[ch.id] = ch;
            }
            try { await GetDialogsAsync(40).ConfigureAwait(false); } catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return GetChat(ch.id) as Channel ?? ch;
        }

        public async Task LeavePeerAsync(IPeerInfo peerInfo)
        {
            if (peerInfo == null) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            Peer peer = null;
            if (peerInfo is Channel ch)
            {
                peer = new PeerChannel { channel_id = ch.id };
                var upd = await _client.Channels_LeaveChannel(ch).ConfigureAwait(false);
                if (upd != null) await HandleUpdatesAsync(upd).ConfigureAwait(false);
                ch.flags |= Channel.Flags.left;
            }
            else if (peerInfo is Chat c)
            {
                peer = new PeerChat { chat_id = c.id };
                var upd = await _client.Messages_DeleteChatUser(c.id, InputUser.Self).ConfigureAwait(false);
                if (upd != null) await HandleUpdatesAsync(upd).ConfigureAwait(false);
                c.flags |= Chat.Flags.left;
            }

            if (peer != null)
            {
                var key = GetPeerKey(peer);
                lock (_cacheLock)
                {
                    _dialogs.RemoveAll(d => GetPeerKey(d.peer) == key);
                }
                UpdateTileAndBadge();
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            }
        }

        public async Task<Peer> CreateGroupChatAsync(string title, IList<User> members)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputs = (members ?? new List<User>())
                .Where(u => u != null && u.id != CurrentUserId)
                .Select(u => ToInputUser(u))
                .ToArray();
            var res = await _client.Messages_CreateChat(inputs, title.Trim()).ConfigureAwait(false);
            Peer createdPeer = null;
            if (res?.updates != null)
            {
                await HandleUpdatesAsync(res.updates).ConfigureAwait(false);
                if (res.updates.Chats != null)
                {
                    foreach (var c in res.updates.Chats.Values)
                    {
                        if (c is Chat chat) { createdPeer = new PeerChat { chat_id = chat.id }; break; }
                        if (c is Channel ch) { createdPeer = new PeerChannel { channel_id = ch.id }; break; }
                    }
                }
            }
            try { await GetDialogsAsync(40).ConfigureAwait(false); } catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return createdPeer;
        }

        public async Task<Peer> CreateChannelOrSupergroupAsync(string title, string about, bool broadcast)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Channels_CreateChannel(
                title.Trim(),
                (about ?? string.Empty).Trim(),
                broadcast: broadcast,
                megagroup: !broadcast).ConfigureAwait(false);
            Peer createdPeer = null;
            if (upd != null)
            {
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
                if (upd.Chats != null)
                {
                    foreach (var c in upd.Chats.Values)
                    {
                        if (c is Channel ch) { createdPeer = new PeerChannel { channel_id = ch.id }; break; }
                    }
                }
            }
            try { await GetDialogsAsync(40).ConfigureAwait(false); } catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return createdPeer;
        }

        public async Task ClearOrDeleteHistoryAsync(Peer peer, bool deleteChat, bool revoke = false)
        {
            if (peer == null) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            if (IsSecretChatPeer(peer))
            {
                int scId = SecretChatManager.GetSecretChatId(peer);
                var rec = _secretChats.GetRecord(ActiveAccountSlot, scId);
                if (deleteChat)
                {
                    try { await _client.Messages_DiscardEncryption(scId, delete_history: revoke || deleteChat).ConfigureAwait(false); } catch { }
                    _secretChats.RemoveChat(ActiveAccountSlot, scId);
                    string scKey = GetPeerKey(peer);
                    lock (_cacheLock)
                    {
                        _messagesByPeer.Remove(scKey);
                        _dialogs.RemoveAll(d => GetPeerKey(d.peer) == scKey);
                    }
                }
                else
                {
                    if (rec != null && rec.State == SecretChatState.Active)
                    {
                        try
                        {
                            var (payload, rndId) = _secretChats.PrepareOutgoingService(
                                ActiveAccountSlot,
                                scId,
                                SecretChatCrypto.ActionFlushHistory,
                                0,
                                CurrentUserId);
                            if (payload != null)
                                await _client.Messages_SendEncryptedService(new InputEncryptedChat { chat_id = rec.ChatId, access_hash = rec.AccessHash }, rndId, payload).ConfigureAwait(false);
                        }
                        catch { }
                    }
                    _secretChats.ClearMessages(ActiveAccountSlot, scId);
                    string scKey = GetPeerKey(peer);
                    lock (_cacheLock)
                    {
                        _messagesByPeer.Remove(scKey);
                        InjectSecretChatsIntoCachesLocked();
                    }
                }
                UpdateTileAndBadge();
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
                return;
            }
            var info = GetPeerObject(peer);

            if (deleteChat && (info is Channel || info is Chat))
            {
                await LeavePeerAsync(info).ConfigureAwait(false);
                if (info is Chat)
                {
                    try { await _client.Messages_DeleteHistory(ToInputPeer(peer), max_id: int.MaxValue, just_clear: false, revoke: false).ConfigureAwait(false); } catch { }
                }
                var keyC = GetPeerKey(peer);
                lock (_cacheLock) { _messagesByPeer.Remove(keyC); }
                return;
            }

            if (info is Channel ch)
            {
                int maxId = 0;
                var key = GetPeerKey(peer);
                lock (_cacheLock)
                {
                    if (_messagesByPeer.TryGetValue(key, out var list) && list.Count > 0)
                        maxId = list.Keys.Max();
                    var dlg = _dialogs.FirstOrDefault(d => d?.peer != null && GetPeerKey(d.peer) == key);
                    if (dlg != null && dlg.top_message > maxId) maxId = dlg.top_message;
                }
                if (maxId <= 0) maxId = int.MaxValue;
                var upd = await _client.Channels_DeleteHistory(ch, max_id: maxId, for_everyone: revoke).ConfigureAwait(false);
                if (upd != null) await HandleUpdatesAsync(upd).ConfigureAwait(false);
            }
            else
            {
                await _client.Messages_DeleteHistory(ToInputPeer(peer), max_id: int.MaxValue, just_clear: !deleteChat, revoke: revoke).ConfigureAwait(false);
            }

            var pkey = GetPeerKey(peer);
            lock (_cacheLock)
            {
                _messagesByPeer.Remove(pkey);
                if (deleteChat)
                {
                    _dialogs.RemoveAll(d => GetPeerKey(d.peer) == pkey);
                }
                else
                {
                    var dlg = _dialogs.FirstOrDefault(d => d?.peer != null && GetPeerKey(d.peer) == pkey);
                    if (dlg != null) dlg.unread_count = 0;
                }
            }
            UpdateTileAndBadge();
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
        }

        public async Task<string> ExportChatInviteLinkAsync(Peer peer)
        {
            if (peer == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inv = await _client.Messages_ExportChatInvite(ToInputPeer(peer)).ConfigureAwait(false);
            return (inv as ChatInviteExported)?.link;
        }

        public async Task<ChatInviteBase> CheckChatInviteAsync(string hash)
        {
            if (string.IsNullOrWhiteSpace(hash)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Messages_CheckChatInvite(hash.Trim()).ConfigureAwait(false);
        }

        public async Task<Peer> ImportChatInviteAsync(string hash)
        {
            if (string.IsNullOrWhiteSpace(hash)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_ImportChatInvite(hash.Trim()).ConfigureAwait(false);
            Peer joined = null;
            if (res is Messages_ChatInviteJoinResultOk ok && ok.updates != null)
            {
                await HandleUpdatesAsync(ok.updates).ConfigureAwait(false);
                if (ok.updates.Chats != null)
                {
                    foreach (var c in ok.updates.Chats.Values)
                    {
                        if (c is Channel ch) { joined = new PeerChannel { channel_id = ch.id }; break; }
                        if (c is Chat chat) { joined = new PeerChat { chat_id = chat.id }; break; }
                    }
                }
            }
            try { await GetDialogsAsync(40).ConfigureAwait(false); } catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return joined;
        }

        public async Task<Peer> ResolveUsernamePeerAsync(string username)
        {
            if (string.IsNullOrWhiteSpace(username)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var resolved = await _client.Contacts_ResolveUsername(username.Trim().TrimStart('@')).ConfigureAwait(false);
            if (resolved != null)
                CacheUsersAndChats(resolved.users, resolved.chats);
            return resolved?.peer;
        }

        public async Task<bool> PinChatToStartScreenAsync(Peer peer, IPeerInfo with)
        {
            if (peer == null) return false;
            string peerKey = GetPeerKey(peer);
            if (string.IsNullOrEmpty(peerKey)) return false;

            string safeId = new string(peerKey.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
            string tileId = "tg_chat_" + safeId;
            var effectiveWith = with ?? GetPeerObject(peer);
            string title = PeerUiHelper.GetTitle(effectiveWith, CurrentUserId);
            if (string.IsNullOrWhiteSpace(title)) title = "Telegram";
            if (title.Length > 40) title = title.Substring(0, 40);

            Uri logoUri = new Uri("ms-appx:///Assets/Square150x150Logo.png");
            try
            {
                long photoId = PeerUiHelper.GetPhotoId(effectiveWith);
                if (photoId != 0 && effectiveWith != null)
                {
                    var cacheFolder = await GetMediaCacheFolderAsync();
                    string srcAvatar = Path.Combine(cacheFolder.Path, string.Format(CultureInfo.InvariantCulture, "av_{0}_{1}.jpg", effectiveWith.ID, photoId));
                    if (File.Exists(srcAvatar))
                    {
                        var tilesFolder = await ApplicationData.Current.LocalFolder.CreateFolderAsync("tiles", CreationCollisionOption.OpenIfExists).AsTask();
                        string tileImgName = "tile_" + safeId + ".jpg";
                        string destAvatar = Path.Combine(tilesFolder.Path, tileImgName);
                        File.Copy(srcAvatar, destAvatar, true);
                        logoUri = new Uri("ms-appdata:///local/tiles/" + tileImgName);
                    }
                }
            }
            catch { }

            var tile = new Windows.UI.StartScreen.SecondaryTile(
                tileId,
                title,
                "peer=" + Uri.EscapeDataString(peerKey),
                logoUri,
                Windows.UI.StartScreen.TileSize.Square150x150);
            tile.VisualElements.ShowNameOnSquare150x150Logo = true;
            tile.VisualElements.BackgroundColor = Windows.UI.Color.FromArgb(255, 36, 161, 222);
            return await tile.RequestCreateAsync().AsTask();
        }

        public async Task<bool> BlockUserAsync(User user, bool block)
        {
            if (user == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return block
                ? await _client.Contacts_Block(user.ToInputPeer()).ConfigureAwait(false)
                : await _client.Contacts_Unblock(user.ToInputPeer()).ConfigureAwait(false);
        }

        public async Task UpdateBioAsync(string bio)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var updated = await _client.Account_UpdateProfile(about: bio ?? string.Empty).ConfigureAwait(false);
            if (updated is User u)
            {
                lock (_cacheLock) _users[u.id] = u;
                CacheCurrentUserProfile(u);
            }
        }

        public async Task UpdateProfileNameAsync(string firstName, string lastName)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var updated = await _client.Account_UpdateProfile(
                first_name: (firstName ?? string.Empty).Trim(),
                last_name: (lastName ?? string.Empty).Trim()).ConfigureAwait(false);
            if (updated is User u)
            {
                lock (_cacheLock) _users[u.id] = u;
                CacheCurrentUserProfile(u);
            }
        }

        public async Task UpdateUsernameAsync(string username)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var clean = (username ?? string.Empty).Trim().TrimStart('@');
            var updated = await _client.Account_UpdateUsername(clean).ConfigureAwait(false);
            if (updated is User u)
            {
                lock (_cacheLock) _users[u.id] = u;
                CacheCurrentUserProfile(u);
            }
        }

        public async Task<string> GetPrivacyModeAsync(InputPrivacyKey key)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Account_GetPrivacy(key).ConfigureAwait(false);
            if (res?.rules != null)
            {
                foreach (var r in res.rules)
                {
                    if (r is PrivacyValueAllowAll) return "Everybody";
                    if (r is PrivacyValueAllowContacts) return "Contacts";
                    if (r is PrivacyValueDisallowAll) return "Nobody";
                }
            }
            return "Contacts";
        }

        public async Task SetPrivacyModeAsync(InputPrivacyKey key, string mode)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            InputPrivacyRule rule;
            if (string.Equals(mode, "Everybody", StringComparison.OrdinalIgnoreCase))
                rule = new InputPrivacyValueAllowAll();
            else if (string.Equals(mode, "Contacts", StringComparison.OrdinalIgnoreCase))
                rule = new InputPrivacyValueAllowContacts();
            else
                rule = new InputPrivacyValueDisallowAll();

            await _client.Account_SetPrivacy(key, rule).ConfigureAwait(false);
        }

        public async Task<bool> GetGlobalArchiveAndMuteAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var s = await _client.Account_GetGlobalPrivacySettings().ConfigureAwait(false);
            return s != null && s.flags.HasFlag(GlobalPrivacySettings.Flags.archive_and_mute_new_noncontact_peers);
        }

        public async Task<bool> SetGlobalArchiveAndMuteAsync(bool archiveAndMute)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var cur = await _client.Account_GetGlobalPrivacySettings().ConfigureAwait(false) ?? new GlobalPrivacySettings();
            if (archiveAndMute) cur.flags |= GlobalPrivacySettings.Flags.archive_and_mute_new_noncontact_peers;
            else cur.flags &= ~GlobalPrivacySettings.Flags.archive_and_mute_new_noncontact_peers;
            var res = await _client.Account_SetGlobalPrivacySettings(cur).ConfigureAwait(false);
            return res != null && res.flags.HasFlag(GlobalPrivacySettings.Flags.archive_and_mute_new_noncontact_peers);
        }

        public async Task<bool> GetContactJoinedNotifyAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            bool silent = await _client.Account_GetContactSignUpNotification().ConfigureAwait(false);
            return !silent;
        }

        public async Task<bool> SetContactJoinedNotifyAsync(bool enabled)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Account_SetContactSignUpNotification(!enabled).ConfigureAwait(false);
        }

        public async Task<bool> ResetAllNotificationsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var ok = await _client.Account_ResetNotifySettings().ConfigureAwait(false);
            try { await GetDialogsAsync(80).ConfigureAwait(false); } catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<bool> RemoveStickerSetAsync(StickerSet set)
        {
            if (set == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Messages_UninstallStickerSet(new InputStickerSetID
            {
                id = set.id,
                access_hash = set.access_hash
            }).ConfigureAwait(false);
        }

        public async Task<bool> UploadMyProfilePhotoAsync(Stream stream, string fileName)
        {
            if (stream == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var safeName = string.IsNullOrWhiteSpace(fileName) ? "avatar.jpg" : fileName;
            var uploaded = await _client.UploadFileAsync(stream, safeName).ConfigureAwait(false);
            var res = await _client.Photos_UploadProfilePhoto(file: uploaded).ConfigureAwait(false);
            if (res?.users != null)
                CacheUsersAndChats(res.users, null);
            try
            {
                var users = await _client.Users_GetUsers(InputUser.Self).ConfigureAwait(false);
                if (users != null && users.Length > 0 && users[0] is User self)
                    lock (_cacheLock) _users[self.id] = self;
            }
            catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return res != null;
        }

        public async Task<bool> DeleteMyProfilePhotoAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var photosRes = await _client.Photos_GetUserPhotos(InputUser.Self, limit: 5).ConfigureAwait(false);
            var first = photosRes?.photos?.OfType<Photo>().FirstOrDefault();
            if (first == null) return false;
            await _client.Photos_DeletePhotos(new InputPhoto
            {
                id = first.id,
                access_hash = first.access_hash,
                file_reference = first.file_reference
            }).ConfigureAwait(false);
            try
            {
                var users = await _client.Users_GetUsers(InputUser.Self).ConfigureAwait(false);
                if (users != null && users.Length > 0 && users[0] is User self)
                    lock (_cacheLock) _users[self.id] = self;
            }
            catch { }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public async Task<bool> UpdateContactNoteAsync(UserBase user, string noteText)
        {
            if (user == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Contacts_UpdateContactNote(
                ToInputUser(user),
                new TextWithEntities
                {
                    text = (noteText ?? string.Empty).Trim(),
                    entities = Array.Empty<MessageEntity>()
                }).ConfigureAwait(false);
        }

        public async Task<User> ImportPhoneContactAsync(string phone, string firstName, string lastName)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var ipc = new InputPhoneContact
            {
                client_id = DateTime.UtcNow.Ticks,
                phone = (phone ?? string.Empty).Trim(),
                first_name = (firstName ?? string.Empty).Trim(),
                last_name = (lastName ?? string.Empty).Trim()
            };
            var res = await _client.Contacts_ImportContacts(ipc).ConfigureAwait(false);
            if (res?.users != null)
                CacheUsersAndChats(res.users, null);
            try { await GetContactsAsync().ConfigureAwait(false); } catch { }
            return res?.users?.Values?.FirstOrDefault();
        }

        public async Task<bool> AddOrEditContactAsync(UserBase user, string firstName, string lastName, string phone = "", bool sharePhonePrivacy = false, string noteText = null)
        {
            if (user == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            TextWithEntities note = noteText != null
                ? new TextWithEntities { text = noteText.Trim(), entities = Array.Empty<MessageEntity>() }
                : null;
            var upd = await _client.Contacts_AddContact(
                ToInputUser(user),
                (firstName ?? string.Empty).Trim(),
                (lastName ?? string.Empty).Trim(),
                phone ?? string.Empty,
                note: note,
                add_phone_privacy_exception: sharePhonePrivacy).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            if (user is User u)
            {
                lock (_cacheLock)
                {
                    u.first_name = (firstName ?? string.Empty).Trim();
                    u.last_name = (lastName ?? string.Empty).Trim();
                    u.flags |= User.Flags.contact;
                    _users[u.id] = u;
                    if (_cachedContacts.All(c => c.id != u.id))
                        _cachedContacts.Add(u);
                }
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public async Task<bool> DeleteContactAsync(UserBase user)
        {
            if (user == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Contacts_DeleteContacts(ToInputUser(user)).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            if (user is User u)
            {
                lock (_cacheLock)
                {
                    u.flags &= ~(User.Flags.contact | User.Flags.mutual_contact);
                    _users[u.id] = u;
                    _cachedContacts.RemoveAll(c => c.id == u.id);
                }
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public async Task<IList<PeerBlocked>> GetBlockedPeersAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Contacts_GetBlocked(0, 100).ConfigureAwait(false);
            if (res != null) CacheUsersAndChats(res.users, res.chats);
            return res?.blocked != null ? res.blocked.ToList() : new List<PeerBlocked>();
        }

        public async Task<bool> UnblockPeerAsync(Peer peer)
        {
            if (peer == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Contacts_Unblock(ToInputPeer(peer)).ConfigureAwait(false);
        }

        public async Task SendScheduledTextMessageAsync(Peer peer, string text, DateTime scheduleUtc, int replyToMsgId = 0)
        {
            if (peer == null || string.IsNullOrWhiteSpace(text)) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var inputPeer = ToInputPeer(peer);
            var replyTo = replyToMsgId > 0 ? new InputReplyToMessage { reply_to_msg_id = replyToMsgId } : null;
            long rnd = BitConverter.ToInt64(Guid.NewGuid().ToByteArray(), 0);
            var updates = await _client.Messages_SendMessage(
                inputPeer,
                text,
                rnd,
                reply_to: replyTo,
                schedule_date: scheduleUtc).ConfigureAwait(false);
            if (updates != null)
                await HandleUpdatesAsync(updates).ConfigureAwait(false);
            Execute.BeginOnUIThread(() => ScheduledMessagesUpdated?.Invoke(this, peer));
        }

        public async Task<IList<MessageBase>> GetScheduledHistoryAsync(Peer peer)
        {
            if (peer == null || IsSecretChatPeer(peer)) return new List<MessageBase>();
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetScheduledHistory(ToInputPeer(peer)).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);

            return res?.Messages != null
                ? res.Messages.Where(m => m != null).OrderBy(m => m.Date).ToList()
                : new List<MessageBase>();
        }

        public async Task SendScheduledNowAsync(Peer peer, int messageId)
        {
            if (peer == null || messageId <= 0) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Messages_SendScheduledMessages(ToInputPeer(peer), messageId).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            Execute.BeginOnUIThread(() => ScheduledMessagesUpdated?.Invoke(this, peer));
        }

        public async Task DeleteScheduledMessageAsync(Peer peer, int messageId)
        {
            if (peer == null || messageId <= 0) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Messages_DeleteScheduledMessages(ToInputPeer(peer), messageId).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            Execute.BeginOnUIThread(() => ScheduledMessagesUpdated?.Invoke(this, peer));
        }

        public async Task<string> TranslateMessageAsync(Peer peer, int messageId, string targetLang = null)
        {
            if (peer == null || messageId <= 0) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            string lang = targetLang;
            if (string.IsNullOrWhiteSpace(lang))
            {
                string ov = LanguageOverride;
                lang = !string.IsNullOrEmpty(ov) ? ov.Split('-')[0] : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                if (string.IsNullOrWhiteSpace(lang)) lang = "ru";
            }
            var res = await _client.Messages_TranslateText(
                to_lang: lang.Trim().ToLowerInvariant(),
                peer: ToInputPeer(peer),
                id: new[] { messageId }).ConfigureAwait(false);
            if (res is Messages_TranslateResult tr && tr.result != null && tr.result.Length > 0)
                return tr.result[0]?.text;
            return null;
        }

        public async Task<string> TranslateDraftTextAsync(string text, string targetLang)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            string lang = string.IsNullOrWhiteSpace(targetLang) ? "en" : targetLang.Trim().ToLowerInvariant();
            int dash = lang.IndexOf('-');
            if (dash > 0) lang = lang.Substring(0, dash);
            var res = await _client.Messages_TranslateText(
                to_lang: lang,
                text: new[] { new TextWithEntities { text = text, entities = new MessageEntity[0] } }).ConfigureAwait(false);
            if (res is Messages_TranslateResult tr && tr.result != null && tr.result.Length > 0)
                return tr.result[0]?.text;
            return null;
        }

        public bool IsPeerNoForwards(Peer peer)
        {
            if (peer == null) return false;
            if (peer is PeerChat pc && GetChat(pc.chat_id) is Chat c)
                return c.flags.HasFlag(Chat.Flags.noforwards);
            if (peer is PeerChannel pch && GetChat(pch.channel_id) is Channel ch)
                return ch.flags.HasFlag(Channel.Flags.noforwards);
            return SettingsHelper.GetValue<bool>("NoForwards_" + GetPeerKey(peer), false);
        }

        public async Task<bool> TogglePeerNoForwardsAsync(Peer peer, bool enabled)
        {
            if (peer == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var upd = await _client.Messages_ToggleNoForwards(ToInputPeer(peer), enabled).ConfigureAwait(false);
            SettingsHelper.SetValue("NoForwards_" + GetPeerKey(peer), enabled);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            return enabled;
        }

        public async Task<List<Channel>> GetRecommendedChannelsAsync()
        {
            var list = new List<Channel>();
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Channels_GetChannelRecommendations().ConfigureAwait(false);
            if (res?.chats != null)
            {
                CacheUsersAndChats(null, res.chats);
                foreach (var kv in res.chats)
                {
                    if (kv.Value is Channel ch && !ch.flags.HasFlag(Channel.Flags.left))
                    {
                        list.Add(ch);
                    }
                    else if (kv.Value is Channel chRec)
                    {
                        list.Add(chRec);
                    }
                }
            }
            return list;
        }

        public async Task<bool> EditMemberRankAsync(Peer chatPeer, User memberUser, string rank)
        {
            if (chatPeer == null || memberUser == null) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            string cleanRank = (rank ?? string.Empty).Trim();
            if (cleanRank.Length > 16) cleanRank = cleanRank.Substring(0, 16);

            UpdatesBase upd = null;
            try
            {
                upd = await _client.Messages_EditChatParticipantRank(
                    ToInputPeer(chatPeer),
                    ToInputPeer(new PeerUser { user_id = memberUser.id }),
                    cleanRank).ConfigureAwait(false);
            }
            catch
            {
                if (chatPeer is PeerChannel pch && GetChat(pch.channel_id) is Channel ch)
                {
                    var rights = ch.admin_rights ?? new ChatAdminRights
                    {
                        flags = ChatAdminRights.Flags.manage_call | ChatAdminRights.Flags.invite_users | ChatAdminRights.Flags.pin_messages
                    };
                    upd = await _client.Channels_EditAdmin(ch, ToInputUser(memberUser), rights, cleanRank).ConfigureAwait(false);
                }
                else
                {
                    throw;
                }
            }

            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            return true;
        }

        public async Task<StoryItem> GetStoryItemAsync(Peer peer, int storyId)
        {
            if (peer == null || storyId <= 0) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Stories_GetStoriesByID(ToInputPeer(peer), storyId).ConfigureAwait(false);
            if (res != null)
            {
                CacheUsersAndChats(res.users, res.chats);
                return res.stories?.OfType<StoryItem>().FirstOrDefault();
            }
            return null;
        }

        private void ApplySentMessageToCache(Peer peer, Message sent)
        {
            var effectivePeer = sent.peer_id ?? peer;
            if (sent.peer_id == null && peer != null) sent.peer_id = peer;
            CacheMessages(new[] { (MessageBase)sent });
            var key = GetPeerKey(effectivePeer);
            lock (_cacheLock)
            {
                var dlg = _dialogs.FirstOrDefault(d => GetPeerKey(d.peer) == key);
                if (dlg != null)
                {
                    dlg.top_message = sent.ID;
                }
                else if (effectivePeer != null)
                {
                    _dialogs.Insert(0, new Dialog
                    {
                        peer = effectivePeer,
                        top_message = sent.ID
                    });
                }
            }
            UpdateTileAndBadge();
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
        }

        public async void ReadHistoryAsync(Peer peer, int maxId)
        {
            if (peer == null || maxId <= 0) return;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                if (IsSecretChatPeer(peer))
                {
                    int scId = SecretChatManager.GetSecretChatId(peer);
                    var sc = _secretChats.GetRecord(ActiveAccountSlot, scId);
                    _secretChats.MarkInboxRead(ActiveAccountSlot, scId, maxId);
                    if (sc != null && sc.State == SecretChatState.Active)
                        await _client.Messages_ReadEncryptedHistory(new InputEncryptedChat { chat_id = sc.ChatId, access_hash = sc.AccessHash }, DateTime.UtcNow).ConfigureAwait(false);
                    lock (_cacheLock) InjectSecretChatsIntoCachesLocked();
                    UpdateTileAndBadge();
                    ClearToastsForPeer(peer);
                    Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
                    return;
                }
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
                ClearToastsForPeer(peer);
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
            RemoveToastById(key, messageId);
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public async Task<Messages_BotCallbackAnswer> ClickInlineButtonAsync(Peer peer, int messageId, byte[] callbackData, bool isGame = false)
        {
            if (peer == null || messageId <= 0) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            return await _client.Messages_GetBotCallbackAnswer(ToInputPeer(peer), messageId, data: callbackData, game: isGame).ConfigureAwait(false);
        }

        public async Task<bool> PinMessageAsync(Peer peer, int messageId, bool unpin = false, bool silent = false)
        {
            if (peer == null || messageId <= 0) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var updates = await _client.Messages_UpdatePinnedMessage(ToInputPeer(peer), messageId, silent: silent, unpin: unpin).ConfigureAwait(false);
            if (updates != null)
                await HandleUpdatesAsync(updates).ConfigureAwait(false);
            Execute.BeginOnUIThread(() => ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty));
            return true;
        }

        public int GetUnreadMentionsCount(Peer peer)
        {
            if (peer == null) return 0;
            var key = GetPeerKey(peer);
            lock (_cacheLock)
                return _unreadMentionsCount.TryGetValue(key, out int cnt) ? cnt : 0;
        }

        public async Task<MessageBase[]> GetUnreadMentionsAsync(Peer peer, int limit = 20)
        {
            if (peer == null || IsSecretChatPeer(peer)) return Array.Empty<MessageBase>();
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetUnreadMentions(ToInputPeer(peer), limit: limit).ConfigureAwait(false);
            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);
            var msgs = res?.Messages ?? Array.Empty<MessageBase>();
            if (msgs.Length > 0)
                CacheMessages(msgs);
            var key = GetPeerKey(peer);
            lock (_cacheLock)
                _unreadMentionsCount[key] = msgs.Length;
            return msgs;
        }

        public async Task MarkMentionsReadAsync(Peer peer)
        {
            if (peer == null) return;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                await _client.Messages_ReadMentions(ToInputPeer(peer)).ConfigureAwait(false);
                var key = GetPeerKey(peer);
                lock (_cacheLock)
                    _unreadMentionsCount[key] = 0;
                Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            }
            catch (Exception ex)
            {
                Log.Write("MarkMentionsReadAsync warning: " + ex.Message);
            }
        }

        public async Task<string> ExportMessageLinkAsync(Peer peer, int messageId)
        {
            if (peer == null || messageId <= 0) return string.Empty;
            if (peer is PeerChannel && GetPeerObject(peer) is Channel ch)
            {
                try
                {
                    await EnsureConnectedAsync().ConfigureAwait(false);
                    var res = await _client.Channels_ExportMessageLink(new InputChannel(ch.id, ch.access_hash), messageId).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(res?.link))
                        return res.link;
                }
                catch (Exception ex)
                {
                    Log.Write("ExportMessageLinkAsync warning: " + ex.Message);
                }
                if (!string.IsNullOrWhiteSpace(ch.MainUsername))
                    return "https://t.me/" + ch.MainUsername + "/" + messageId.ToString(CultureInfo.InvariantCulture);
                return "https://t.me/c/" + ch.id.ToString(CultureInfo.InvariantCulture) + "/" + messageId.ToString(CultureInfo.InvariantCulture);
            }
            return string.Empty;
        }

        public async Task<Message> SendDiceAsync(Peer peer, string emoticon, int replyToMsgId = 0)
        {
            if (peer == null) return null;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var media = new InputMediaDice { emoticon = string.IsNullOrWhiteSpace(emoticon) ? "🎲" : emoticon };
            var sent = await _client.SendMessageAsync(ToInputPeer(peer), string.Empty, media, reply_to_msg_id: replyToMsgId).ConfigureAwait(false);
            if (sent != null)
                ApplySentMessageToCache(peer, sent);
            return sent;
        }

        public async Task DeclineCallAsync(long callId, long accessHash)
        {
            DismissCallNotification(callId);
            if (callId == 0) return;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                await _client.Phone_DiscardCall(
                    new InputPhoneCall { id = callId, access_hash = accessHash },
                    0,
                    new PhoneCallDiscardReasonHangup(),
                    0).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Write("DeclineCallAsync warning: " + ex.Message);
            }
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
            lock (_cacheLock) PersistMutePeerListsLocked();
            UpdateTileAndBadge();
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<Contacts_Contacts> GetContactsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Contacts_GetContacts().ConfigureAwait(false);
            if (res != null)
            {
                CacheUsersAndChats(res.users, null);
                lock (_cacheLock)
                {
                    _cachedContacts.Clear();
                    if (res.users != null)
                        _cachedContacts.AddRange(res.users.Values.Where(u => u != null));
                }
            }
            return res;
        }

        public async Task<Contacts_Found> SearchGlobalAsync(string query, int limit = 25)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Contacts_Search(query ?? string.Empty, limit: limit).ConfigureAwait(false);
            if (res != null) CacheUsersAndChats(res.users, res.chats);
            return res;
        }

        public async Task<Messages_MessagesBase> SearchGlobalMessagesAsync(string query, string filterMode, int limit = 35)
        {
            MessagesFilter filterObj = null;
            switch ((filterMode ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "photos": filterObj = new InputMessagesFilterPhotos(); break;
                case "videos": filterObj = new InputMessagesFilterVideo(); break;
                case "files": filterObj = new InputMessagesFilterDocument(); break;
                case "links": filterObj = new InputMessagesFilterUrl(); break;
                case "music": filterObj = new InputMessagesFilterMusic(); break;
                default: filterObj = null; break;
            }

            if (filterObj == null && string.IsNullOrWhiteSpace(query))
                return new Messages_Messages { messages = Array.Empty<MessageBase>() };

            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_SearchGlobal(
                q: query ?? string.Empty,
                filter: filterObj,
                offset_peer: InputPeer.Self,
                limit: limit).ConfigureAwait(false);

            if (res is Messages_Messages mm)
                CacheUsersAndChats(mm.users, mm.chats);
            else if (res is Messages_ChannelMessages cm)
                CacheUsersAndChats(cm.users, cm.chats);

            return res;
        }

        public async Task<Account_Authorizations> GetAuthorizationsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Account_GetAuthorizations().ConfigureAwait(false);
            if (res?.authorizations != null)
            {
                lock (_cacheLock)
                {
                    _authorizations.Clear();
                    var seenHashes = new HashSet<long>();
                    foreach (var a in res.authorizations)
                    {
                        if (a == null) continue;
                        _authorizations.Add(a);
                        seenHashes.Add(a.hash);
                    }
                    foreach (var kv in _liveLoginAlerts)
                    {
                        if (!_dismissedAuthHashes.Contains(kv.Key) && !seenHashes.Contains(kv.Key))
                            _authorizations.Add(kv.Value);
                    }
                }
                Execute.BeginOnUIThread(() => AuthorizationsUpdated?.Invoke(this, EventArgs.Empty));
            }
            return res;
        }

        public async Task<IList<Authorization>> RefreshAuthorizationsAsync()
        {
            var res = await GetAuthorizationsAsync().ConfigureAwait(false);
            return GetCachedAuthorizations();
        }

        public IList<Authorization> GetCachedAuthorizations()
        {
            lock (_cacheLock)
            {
                return _authorizations.ToList();
            }
        }

        public IList<Authorization> GetUnconfirmedAuthorizations()
        {
            var cutoff = DateTime.UtcNow.AddHours(-48);
            lock (_cacheLock)
            {
                return _authorizations
                    .Where(a => a != null
                        && !a.flags.HasFlag(Authorization.Flags.current)
                        && !_dismissedAuthHashes.Contains(a.hash)
                        && (a.flags.HasFlag(Authorization.Flags.unconfirmed)
                            || _liveLoginAlerts.ContainsKey(a.hash)
                            || (a.date_created != default(DateTime) && a.date_created.ToUniversalTime() >= cutoff)))
                    .OrderByDescending(a => a.date_created != default(DateTime) ? a.date_created : a.date_active)
                    .ToList();
            }
        }

        public async Task<bool> ConfirmAuthorizationAsync(long hash)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            bool needServerConfirm = false;
            lock (_cacheLock)
            {
                var item = _authorizations.FirstOrDefault(a => a.hash == hash);
                if (item != null && item.flags.HasFlag(Authorization.Flags.unconfirmed))
                    needServerConfirm = true;
            }
            bool ok = true;
            if (needServerConfirm)
            {
                try
                {
                    ok = await _client.Account_ChangeAuthorizationSettings(hash, confirmed: true).ConfigureAwait(false);
                }
                catch (RpcException rpcEx) when (rpcEx.Code == 400 || rpcEx.Code == 406)
                {
                    ok = true;
                }
            }
            lock (_cacheLock)
            {
                var item = _authorizations.FirstOrDefault(a => a.hash == hash);
                if (item != null) item.flags &= ~Authorization.Flags.unconfirmed;
                _liveLoginAlerts.Remove(hash);
                _dismissedAuthHashes.Add(hash);
                SaveDismissedAuthHashesLocked();
            }
            Execute.BeginOnUIThread(() => AuthorizationsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<Authorization> AcceptQrLoginUrlAsync(string qrTextOrToken)
        {
            if (string.IsNullOrWhiteSpace(qrTextOrToken))
                throw new ArgumentException("Empty QR link.");

            string raw = qrTextOrToken.Trim();
            string tokenPart = raw;
            if (raw.StartsWith("tg://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                int qIdx = raw.IndexOf('?');
                if (qIdx >= 0)
                {
                    tokenPart = null;
                    string qs = raw.Substring(qIdx + 1);
                    foreach (var pair in qs.Split('&'))
                    {
                        int eq = pair.IndexOf('=');
                        if (eq > 0 && string.Equals(pair.Substring(0, eq), "token", StringComparison.OrdinalIgnoreCase))
                        {
                            tokenPart = Uri.UnescapeDataString(pair.Substring(eq + 1));
                            break;
                        }
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(tokenPart))
                throw new FormatException("Invalid tg://login token link.");

            string b64 = tokenPart.Trim().Replace('-', '+').Replace('_', '/');
            int mod = b64.Length % 4;
            if (mod > 0) b64 = b64.PadRight(b64.Length + (4 - mod), '=');
            byte[] tokenBytes = Convert.FromBase64String(b64);

            await EnsureConnectedAsync().ConfigureAwait(false);
            var auth = await _client.Auth_AcceptLoginToken(tokenBytes).ConfigureAwait(false);
            try { await RefreshAuthorizationsAsync().ConfigureAwait(false); } catch { }
            return auth;
        }

        public async Task<bool> TerminateAuthorizationAsync(long hash)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            bool ok;
            try
            {
                ok = await _client.Account_ResetAuthorization(hash).ConfigureAwait(false);
            }
            catch (RpcException rpcEx) when (rpcEx.Message != null && rpcEx.Message.IndexOf("FRESH_RESET_AUTHORISATION_FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new InvalidOperationException("Telegram blocks terminating other devices during the first 24 hours after logging in on this phone. Wait 24 hours or terminate that session from an older device.");
            }
            catch (RpcException rpcEx) when (rpcEx.Message != null && rpcEx.Message.IndexOf("HASH_INVALID", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                ok = true;
            }
            lock (_cacheLock)
            {
                _authorizations.RemoveAll(a => a.hash == hash);
                _liveLoginAlerts.Remove(hash);
                _dismissedAuthHashes.Add(hash);
                SaveDismissedAuthHashesLocked();
            }
            Execute.BeginOnUIThread(() => AuthorizationsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<bool> TerminateAllOtherAuthorizationsAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            bool ok;
            try
            {
                ok = await _client.Auth_ResetAuthorizations().ConfigureAwait(false);
            }
            catch (RpcException rpcEx) when (rpcEx.Message != null && rpcEx.Message.IndexOf("FRESH_RESET_AUTHORISATION_FORBIDDEN", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new InvalidOperationException("Telegram blocks terminating other devices during the first 24 hours after logging in on this phone.");
            }
            lock (_cacheLock)
            {
                _authorizations.RemoveAll(a => !a.flags.HasFlag(Authorization.Flags.current));
                _liveLoginAlerts.Clear();
            }
            Execute.BeginOnUIThread(() => AuthorizationsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<IList<DialogFilterBase>> RefreshDialogFiltersAsync()
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var res = await _client.Messages_GetDialogFilters().ConfigureAwait(false);
            lock (_cacheLock)
            {
                _dialogFilters.Clear();
                if (res?.filters != null)
                {
                    foreach (var f in res.filters)
                    {
                        if (f is DialogFilter || f is DialogFilterChatlist)
                            _dialogFilters.Add(f);
                    }
                }
            }
            Execute.BeginOnUIThread(() => DialogFiltersUpdated?.Invoke(this, EventArgs.Empty));
            return GetCachedDialogFilters();
        }

        public IList<DialogFilterBase> GetCachedDialogFilters()
        {
            lock (_cacheLock)
            {
                return _dialogFilters.ToList();
            }
        }

        public async Task<bool> CreateOrUpdateDialogFilterAsync(
            int id,
            string title,
            DialogFilter.Flags flags,
            IList<Peer> includePeers = null,
            string emoticon = null)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            string cleanTitle = (title ?? string.Empty).Trim();
            if (cleanTitle.Length > 12) cleanTitle = cleanTitle.Substring(0, 12);
            if (string.IsNullOrWhiteSpace(cleanTitle))
                throw new ArgumentException("Folder name cannot be empty");

            DialogFilter existing = null;
            lock (_cacheLock)
            {
                existing = _dialogFilters.OfType<DialogFilter>().FirstOrDefault(f => f.id == id);
                if (id <= 1)
                {
                    int maxId = 1;
                    foreach (var df in _dialogFilters)
                    {
                        if (df.ID > maxId) maxId = df.ID;
                    }
                    id = maxId + 1;
                }
            }

            var incArr = includePeers != null
                ? includePeers.Select(ToInputPeer).Where(p => p != null).ToArray()
                : (existing?.include_peers ?? new InputPeer[0]);
            var pinArr = existing?.pinned_peers ?? new InputPeer[0];
            var excArr = existing?.exclude_peers ?? new InputPeer[0];

            if (!string.IsNullOrEmpty(emoticon))
                flags |= DialogFilter.Flags.has_emoticon;

            var filter = new DialogFilter
            {
                id = id,
                flags = flags,
                title = new TextWithEntities { text = cleanTitle, entities = new MessageEntity[0] },
                emoticon = emoticon,
                pinned_peers = pinArr,
                include_peers = incArr,
                exclude_peers = excArr
            };

            var ok = await _client.Messages_UpdateDialogFilter(id, filter).ConfigureAwait(false);
            try { await RefreshDialogFiltersAsync().ConfigureAwait(false); } catch { }
            return ok;
        }

        public async Task<bool> DeleteDialogFilterAsync(int id)
        {
            if (id <= 1) return false;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var ok = await _client.Messages_UpdateDialogFilter(id, null).ConfigureAwait(false);
            try { await RefreshDialogFiltersAsync().ConfigureAwait(false); } catch { }
            return ok;
        }

        public bool MatchesDialogFilter(Dialog d, DialogFilterBase filterBase)
        {
            if (d?.peer == null || filterBase == null) return false;
            var selfId = CurrentUserId;

            if (filterBase is DialogFilterChatlist chatlist)
            {
                return PeerInInputPeers(d.peer, chatlist.pinned_peers, selfId)
                    || PeerInInputPeers(d.peer, chatlist.include_peers, selfId);
            }

            if (!(filterBase is DialogFilter f)) return true;

            if (PeerInInputPeers(d.peer, f.pinned_peers, selfId) || PeerInInputPeers(d.peer, f.include_peers, selfId))
                return true;

            if (PeerInInputPeers(d.peer, f.exclude_peers, selfId))
                return false;

            if (f.flags.HasFlag(DialogFilter.Flags.exclude_archived) && d.folder_id == 1)
                return false;

            if (f.flags.HasFlag(DialogFilter.Flags.exclude_muted) && IsPeerMuted(d.peer))
                return false;

            if (f.flags.HasFlag(DialogFilter.Flags.exclude_read) && d.unread_count == 0 && !d.flags.HasFlag(Dialog.Flags.unread_mark))
                return false;

            var with = GetPeerObject(d.peer);
            if (f.flags.HasFlag(DialogFilter.Flags.bots) && with is User botU && botU.IsBot)
                return true;
            if (f.flags.HasFlag(DialogFilter.Flags.contacts) && with is User contU && !contU.IsBot && (contU.flags.HasFlag(User.Flags.contact) || contU.flags.HasFlag(User.Flags.mutual_contact)))
                return true;
            if (f.flags.HasFlag(DialogFilter.Flags.non_contacts) && with is User nonU && !nonU.IsBot && !nonU.flags.HasFlag(User.Flags.contact) && !nonU.flags.HasFlag(User.Flags.mutual_contact))
                return true;
            if (f.flags.HasFlag(DialogFilter.Flags.groups) && PeerUiHelper.IsGroup(with))
                return true;
            if (f.flags.HasFlag(DialogFilter.Flags.broadcasts) && PeerUiHelper.IsBroadcastChannel(with))
                return true;

            return false;
        }

        private static bool PeerInInputPeers(Peer peer, InputPeer[] list, long selfId)
        {
            if (peer == null || list == null || list.Length == 0) return false;
            foreach (var ip in list)
            {
                if (ip is InputPeerSelf && peer is PeerUser pus && pus.user_id == selfId) return true;
                if (ip is InputPeerUser ipu && peer is PeerUser pu && pu.user_id == ipu.user_id) return true;
                if (ip is InputPeerChat ipc && peer is PeerChat pc && pc.chat_id == ipc.chat_id) return true;
                if (ip is InputPeerChannel ipch && peer is PeerChannel pch && pch.channel_id == ipch.channel_id) return true;
            }
            return false;
        }

        public async Task<bool> ToggleDialogPinAsync(Peer peer, bool pinned)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var ok = await _client.Messages_ToggleDialogPin(new InputDialogPeer { peer = ToInputPeer(peer) }, pinned: pinned).ConfigureAwait(false);
            var dlg = GetDialog(peer);
            if (dlg != null)
            {
                if (pinned) dlg.flags |= Dialog.Flags.pinned;
                else dlg.flags &= ~Dialog.Flags.pinned;
            }
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task<int> GetPeerHistoryTtlAsync(Peer peer)
        {
            if (peer == null) return 0;
            if (IsSecretChatPeer(peer))
            {
                var sc = GetSecretChatInfo(peer);
                return sc != null ? sc.TtlSeconds : 0;
            }
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                var obj = GetPeerObject(peer);
                if (peer is PeerUser || obj is User)
                {
                    var fullU = await GetFullUserAsync((obj as UserBase) ?? new User { id = peer.ID }).ConfigureAwait(false);
                    if (fullU?.full_user != null && fullU.full_user.ttl_period > 0)
                        return fullU.full_user.ttl_period;
                }
                else if (obj is ChatBase cb)
                {
                    var fullC = await GetFullChatOrChannelAsync(cb).ConfigureAwait(false);
                    if (fullC?.full_chat != null && fullC.full_chat.TtlPeriod > 0)
                        return fullC.full_chat.TtlPeriod;
                }
            }
            catch { }
            return 0;
        }

        public async Task SetPeerHistoryTtlAsync(Peer peer, int periodSeconds)
        {
            if (peer == null) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            if (IsSecretChatPeer(peer))
            {
                int scId = SecretChatManager.GetSecretChatId(peer);
                var rec = _secretChats.GetRecord(ActiveAccountSlot, scId);
                if (rec == null || rec.State != SecretChatState.Active) return;
                int cleanSec = Math.Max(0, periodSeconds);
                string label = cleanSec > 0
                    ? AppResources.Format("AutoDeleteSetFmt", "Auto-delete timer set to {0}", FormatTtlShort(cleanSec))
                    : AppResources.Get("AutoDeleteOffMsg", "Auto-delete disabled");
                var (payload, rndId) = _secretChats.PrepareOutgoingService(
                    ActiveAccountSlot,
                    scId,
                    SecretChatCrypto.ActionSetMessageTtl,
                    cleanSec,
                    CurrentUserId,
                    label);
                if (payload != null)
                {
                    await _client.Messages_SendEncryptedService(
                        new InputEncryptedChat { chat_id = rec.ChatId, access_hash = rec.AccessHash },
                        rndId,
                        payload).ConfigureAwait(false);
                }
                lock (_cacheLock) InjectSecretChatsIntoCachesLocked();
                Execute.BeginOnUIThread(() =>
                {
                    DialogsUpdated?.Invoke(this, EventArgs.Empty);
                    ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                });
                return;
            }
            var upd = await _client.Messages_SetHistoryTTL(ToInputPeer(peer), Math.Max(0, periodSeconds)).ConfigureAwait(false);
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
        }

        private static string FormatTtlShort(int sec)
        {
            if (sec >= 86400) return (sec / 86400).ToString(CultureInfo.InvariantCulture) + "d";
            if (sec >= 3600) return (sec / 3600).ToString(CultureInfo.InvariantCulture) + "h";
            if (sec >= 60) return (sec / 60).ToString(CultureInfo.InvariantCulture) + "m";
            return sec.ToString(CultureInfo.InvariantCulture) + "s";
        }

        public async Task ToggleArchivePeerAsync(Peer peer, bool archive)
        {
            if (peer == null) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            int targetFolder = archive ? 1 : 0;
            var upd = await _client.Folders_EditPeerFolders(new InputFolderPeer
            {
                peer = ToInputPeer(peer),
                folder_id = targetFolder
            }).ConfigureAwait(false);
            var dlg = GetDialog(peer);
            if (dlg != null)
            {
                dlg.folder_id = targetFolder;
                if (targetFolder != 0) dlg.flags |= Dialog.Flags.has_folder_id;
                else dlg.flags &= ~Dialog.Flags.has_folder_id;
            }
            if (upd != null)
                await HandleUpdatesAsync(upd).ConfigureAwait(false);
            UpdateTileAndBadge();
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
        }

        public async Task<bool> MarkDialogUnreadAsync(Peer peer, bool unread)
        {
            await EnsureConnectedAsync().ConfigureAwait(false);
            var ok = await _client.Messages_MarkDialogUnread(new InputDialogPeer { peer = ToInputPeer(peer) }, unread: unread).ConfigureAwait(false);
            var dlg = GetDialog(peer);
            if (dlg != null)
            {
                if (unread)
                {
                    dlg.flags |= Dialog.Flags.unread_mark;
                    if (dlg.unread_count == 0) dlg.unread_count = 1;
                }
                else
                {
                    dlg.flags &= ~Dialog.Flags.unread_mark;
                    dlg.unread_count = 0;
                }
            }
            UpdateTileAndBadge();
            Execute.BeginOnUIThread(() => DialogsUpdated?.Invoke(this, EventArgs.Empty));
            return ok;
        }

        public async Task SendReactionAsync(Peer peer, int messageId, string emoji)
        {
            if (peer == null || messageId <= 0 || string.IsNullOrEmpty(emoji)) return;
            await EnsureConnectedAsync().ConfigureAwait(false);
            var cached = GetCachedMessage(peer, messageId) as Message;
            bool alreadyChosen = false;
            if (cached?.reactions?.results != null)
            {
                alreadyChosen = cached.reactions.results.Any(r =>
                    r.flags.HasFlag(ReactionCount.Flags.has_chosen_order) &&
                    r.reaction is ReactionEmoji re &&
                    string.Equals(re.emoticon, emoji, StringComparison.Ordinal));
            }
            var reaction = alreadyChosen
                ? Array.Empty<Reaction>()
                : new Reaction[] { new ReactionEmoji { emoticon = emoji } };

            var updates = await _client.Messages_SendReaction(ToInputPeer(peer), messageId, reaction, big: false, add_to_recent: true).ConfigureAwait(false);
            if (updates != null)
                await HandleUpdatesAsync(updates).ConfigureAwait(false);
        }

        // --- Media, Stickers, Audio & LocalCache ---

        private string GetMediaCacheDirSync()
        {
            if (!string.IsNullOrEmpty(_mediaCacheDirPath)) return _mediaCacheDirPath;
            string path;
            try { path = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "media_cache"); }
            catch { path = Path.Combine(ApplicationData.Current.LocalFolder.Path, "media_cache"); }
            try { Directory.CreateDirectory(path); } catch { }
            _mediaCacheDirPath = path;
            return path;
        }

        private async Task<StorageFolder> GetMediaCacheFolderAsync()
        {
            if (_mediaCacheFolder != null) return _mediaCacheFolder;
            _mediaCacheFolder = await ApplicationData.Current.LocalCacheFolder
                .CreateFolderAsync("media_cache", CreationCollisionOption.OpenIfExists)
                .AsTask().ConfigureAwait(false);
            return _mediaCacheFolder;
        }

        private static StorageCategory ClassifyMediaCacheFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return StorageCategory.Documents;
            var lower = fileName.ToLowerInvariant();
            if (lower.StartsWith("ph_", StringComparison.Ordinal))
                return StorageCategory.Photos;
            if (lower.StartsWith("av_", StringComparison.Ordinal) || lower.StartsWith("avb_", StringComparison.Ordinal)
                || lower.StartsWith("st_", StringComparison.Ordinal) || lower.StartsWith("dt_", StringComparison.Ordinal)
                || lower.StartsWith("tgs_", StringComparison.Ordinal) || lower.StartsWith("tgs0_", StringComparison.Ordinal)
                || lower.StartsWith("ce_", StringComparison.Ordinal))
                return StorageCategory.AvatarsAndStickers;
            if (lower.StartsWith("voc_", StringComparison.Ordinal) || lower.EndsWith(".mp3", StringComparison.Ordinal)
                || lower.EndsWith(".wav", StringComparison.Ordinal) || lower.EndsWith(".ogg", StringComparison.Ordinal)
                || lower.EndsWith(".m4a", StringComparison.Ordinal) || lower.EndsWith(".aac", StringComparison.Ordinal))
                return StorageCategory.VoiceAndAudio;
            if (lower.EndsWith(".mp4", StringComparison.Ordinal) || lower.EndsWith(".mov", StringComparison.Ordinal)
                || lower.EndsWith(".wmv", StringComparison.Ordinal) || lower.EndsWith(".mkv", StringComparison.Ordinal)
                || lower.EndsWith(".webm", StringComparison.Ordinal) || lower.EndsWith(".avi", StringComparison.Ordinal))
                return StorageCategory.VideosAndGifs;
            return StorageCategory.Documents;
        }

        private async Task<List<(string path, StorageCategory cat, FileInfo info)>> EnumerateAllCachedFilesAsync()
        {
            var list = new List<(string, StorageCategory, FileInfo)>();
            try
            {
                var folder = await GetMediaCacheFolderAsync().ConfigureAwait(false);
                foreach (var f in Directory.GetFiles(folder.Path, "*", SearchOption.AllDirectories))
                {
                    try { list.Add((f, ClassifyMediaCacheFile(Path.GetFileName(f)), new FileInfo(f))); } catch { }
                }
            }
            catch { }

            try
            {
                var gifDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "gif_cache");
                if (Directory.Exists(gifDir))
                {
                    foreach (var f in Directory.GetFiles(gifDir))
                    {
                        try { list.Add((f, StorageCategory.VideosAndGifs, new FileInfo(f))); } catch { }
                    }
                }
            }
            catch { }

            try
            {
                var tileDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "tile_avatars");
                if (Directory.Exists(tileDir))
                {
                    foreach (var f in Directory.GetFiles(tileDir))
                    {
                        try { list.Add((f, StorageCategory.AvatarsAndStickers, new FileInfo(f))); } catch { }
                    }
                }
            }
            catch { }

            return list;
        }

        public async Task<Dictionary<StorageCategory, StorageCategoryStats>> GetStorageBreakdownAsync()
        {
            var dict = new Dictionary<StorageCategory, StorageCategoryStats>();
            foreach (StorageCategory c in Enum.GetValues(typeof(StorageCategory)))
                dict[c] = new StorageCategoryStats { Category = c };

            var files = await EnumerateAllCachedFilesAsync().ConfigureAwait(false);
            foreach (var item in files)
            {
                var st = dict[item.cat];
                st.FileCount++;
                st.TotalBytes += item.info.Length;
            }
            return dict;
        }

        public async Task ClearStorageCategoriesAsync(ISet<StorageCategory> categories)
        {
            if (categories == null || categories.Count == 0) return;
            var files = await EnumerateAllCachedFilesAsync().ConfigureAwait(false);
            foreach (var item in files)
            {
                if (categories.Contains(item.cat))
                {
                    try { File.Delete(item.path); } catch { }
                }
            }
            if (categories.Contains(StorageCategory.Photos) || categories.Contains(StorageCategory.AvatarsAndStickers))
            {
                lock (_pendingImages)
                {
                    _memoryImageCache.Clear();
                    _memoryImageFifo.Clear();
                }
                lock (_tgsCache)
                {
                    _tgsCache.Clear();
                    _tgsLru.Clear();
                }
            }
            if (categories.Contains(StorageCategory.AvatarsAndStickers))
                UpdateTileAndBadge();
        }

        public async Task PruneExpiredCacheAsync()
        {
            int days = KeepMediaDays;
            if (days <= 0) return;
            try
            {
                var cutoffUtc = DateTime.UtcNow.AddDays(-days);
                var files = await EnumerateAllCachedFilesAsync().ConfigureAwait(false);
                foreach (var item in files)
                {
                    if (item.cat == StorageCategory.AvatarsAndStickers) continue;
                    try
                    {
                        if (item.info.LastWriteTimeUtc < cutoffUtc)
                            File.Delete(item.path);
                    }
                    catch { }
                }
            }
            catch { }
        }

        public async Task<(int fileCount, long totalBytes)> GetMediaCacheStatsAsync()
        {
            try
            {
                var files = await EnumerateAllCachedFilesAsync().ConfigureAwait(false);
                long total = 0;
                foreach (var item in files)
                    total += item.info.Length;
                return (files.Count, total);
            }
            catch
            {
                return (0, 0);
            }
        }

        public async Task ClearMediaCacheAsync()
        {
            await ClearStorageCategoriesAsync(new HashSet<StorageCategory>
            {
                StorageCategory.Photos,
                StorageCategory.VideosAndGifs,
                StorageCategory.VoiceAndAudio,
                StorageCategory.Documents,
                StorageCategory.AvatarsAndStickers
            }).ConfigureAwait(false);
        }

        public Task<BitmapImage> LoadProfilePhotoAsync(IPeerInfo peerInfo, long photoId = 0, bool big = false)
        {
            if (peerInfo == null) return Task.FromResult<BitmapImage>(null);
            long resolvedPhotoId = photoId;
            if (resolvedPhotoId == 0)
            {
                if (peerInfo is User u && u.photo != null) resolvedPhotoId = u.photo.photo_id;
                else if (peerInfo is ChatBase c && c.Photo != null) resolvedPhotoId = c.Photo.photo_id;
            }
            if (resolvedPhotoId == 0) return Task.FromResult<BitmapImage>(null);

            string prefix = big ? "avb" : "av";
            string fileName = string.Format(CultureInfo.InvariantCulture, "{0}_{1}_{2}.jpg", prefix, peerInfo.ID, resolvedPhotoId);
            return LoadProfilePhotoAndSyncTileAsync(peerInfo, resolvedPhotoId, big, fileName);
        }

        private async Task<BitmapImage> LoadProfilePhotoAndSyncTileAsync(IPeerInfo peerInfo, long resolvedPhotoId, bool big, string fileName)
        {
            int px = big ? 160 : 56;
            var bmp = await LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                if (_client == null) return false;
                var type = await _client.DownloadProfilePhotoAsync(peerInfo, ms, big: big).ConfigureAwait(false);
                return type != 0 && ms.Length > 0;
            }, decodePixelWidth: px, useFastGate: true).ConfigureAwait(false);

            if (!big && bmp != null)
            {
                bool hasUnread;
                lock (_cacheLock)
                    hasUnread = _dialogs.Any(d => d?.unread_count > 0 && d.peer != null && d.peer.ID == peerInfo.ID);
                if (hasUnread)
                    UpdateTileAndBadge();
            }
            return bmp;
        }

        public async Task<Uri> GetGifPlaybackUriAsync(Document doc)
        {
            if (doc == null || doc.id == 0 || doc.size > 6 * 1024 * 1024) return null;
            string mime = doc.mime_type ?? string.Empty;
            if (mime.IndexOf("mp4", StringComparison.OrdinalIgnoreCase) < 0) return null;

            string gifDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "gif_cache");
            Directory.CreateDirectory(gifDir);
            string fileName = string.Format(CultureInfo.InvariantCulture, "gif_{0}.mp4", doc.id);
            string finalPath = Path.Combine(gifDir, fileName);
            if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0)
                return new Uri("ms-appdata:///local/gif_cache/" + fileName);

            await EnsureConnectedAsync().ConfigureAwait(false);
            string tmpPath = finalPath + ".tmp";
            await _mediaDownloadGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (File.Exists(finalPath) && new FileInfo(finalPath).Length > 0)
                    return new Uri("ms-appdata:///local/gif_cache/" + fileName);

                using (var fs = File.Create(tmpPath))
                {
                    await _client.DownloadFileAsync(doc, fs).ConfigureAwait(false);
                }
                if (File.Exists(tmpPath) && new FileInfo(tmpPath).Length > 0)
                {
                    if (File.Exists(finalPath)) File.Delete(finalPath);
                    File.Move(tmpPath, finalPath);
                    return new Uri("ms-appdata:///local/gif_cache/" + fileName);
                }
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            }
            finally
            {
                _mediaDownloadGate.Release();
            }
            return null;
        }

        public static PhotoSizeBase SelectBestPhotoSize(Photo photo, bool fullRes, bool dataSaver)
        {
            if (photo?.sizes == null || photo.sizes.Length == 0) return photo?.LargestPhotoSize;
            var candidates = photo.sizes
                .Where(s => (s is PhotoSize || s is PhotoSizeProgressive) && s.Width > 0)
                .ToList();
            if (candidates.Count == 0) return photo.LargestPhotoSize;

            if (fullRes)
            {
                return candidates
                    .Where(s => s.Width <= 2560)
                    .OrderByDescending(s => s.Width)
                    .FirstOrDefault()
                    ?? candidates.OrderByDescending(s => s.Width).FirstOrDefault()
                    ?? photo.LargestPhotoSize;
            }
            if (dataSaver)
            {
                return candidates
                    .Where(s => s.Width >= 240 && s.Width <= 480)
                    .OrderBy(s => s.Width)
                    .FirstOrDefault()
                    ?? candidates.OrderBy(s => s.Width).FirstOrDefault()
                    ?? photo.LargestPhotoSize;
            }
            return candidates
                .Where(s => s.Width >= 480 && s.Width <= 800)
                .OrderBy(s => s.Width)
                .FirstOrDefault()
                ?? candidates.Where(s => s.Width <= 1024).OrderByDescending(s => s.Width).FirstOrDefault()
                ?? candidates.OrderByDescending(s => s.Width).FirstOrDefault()
                ?? photo.LargestPhotoSize;
        }

        public async Task<BitmapImage> LoadPhotoAsync(Photo photo, bool fullRes = false)
        {
            if (photo == null || photo.id == 0) return null;
            string hdFileName = string.Format(CultureInfo.InvariantCulture, "ph_hd_{0}.jpg", photo.id);
            string chatFileName = string.Format(CultureInfo.InvariantCulture, "ph_chat_{0}.jpg", photo.id);
            string dsFileName = string.Format(CultureInfo.InvariantCulture, "ph_ds_{0}.jpg", photo.id);
            bool dataSaver = !fullRes && IsWeakCellularDataSaverActive;

            int px = fullRes ? 0 : (dataSaver ? 280 : 480);
            string fileName = fullRes ? hdFileName : (dataSaver ? dsFileName : chatFileName);
            if (!fullRes)
            {
                fileName = await Task.Run(() =>
                {
                    try
                    {
                        string dir = GetMediaCacheDirSync();
                        if (File.Exists(Path.Combine(dir, hdFileName)))
                            return hdFileName;
                        if (dataSaver && File.Exists(Path.Combine(dir, chatFileName)))
                            return chatFileName;
                    }
                    catch { }
                    return dataSaver ? dsFileName : chatFileName;
                }).ConfigureAwait(false);
            }

            PhotoSizeBase preferredSize = SelectBestPhotoSize(photo, fullRes, dataSaver);
            int prefW = preferredSize != null ? preferredSize.Width : 0;
            if (prefW == 0 && PeerUiHelper.TryGetPhotoDimensions(photo, out int maxW, out _))
                prefW = maxW;
            if (px > 0 && prefW > 0 && prefW < px)
                px = 0;

            return await LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                if (_client == null) return false;
                var type = await _client.DownloadFileAsync(photo, ms, preferredSize).ConfigureAwait(false);
                return type != 0 && ms.Length > 0;
            }, decodePixelWidth: px, useFastGate: !fullRes).ConfigureAwait(false);
        }

        public async Task<string> GetCachedPhotoPathAsync(Photo photo)
        {
            if (photo == null || photo.id == 0) return null;
            await LoadPhotoAsync(photo, fullRes: true).ConfigureAwait(false);
            string dir = GetMediaCacheDirSync();
            string[] names =
            {
                string.Format(CultureInfo.InvariantCulture, "ph_hd_{0}.jpg", photo.id),
                string.Format(CultureInfo.InvariantCulture, "ph_chat_{0}.jpg", photo.id),
                string.Format(CultureInfo.InvariantCulture, "ph_{0}.jpg", photo.id),
                string.Format(CultureInfo.InvariantCulture, "ph_ds_{0}.jpg", photo.id),
                string.Format(CultureInfo.InvariantCulture, "ph_th_{0}.jpg", photo.id)
            };
            for (int i = 0; i < names.Length; i++)
            {
                string p = Path.Combine(dir, names[i]);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        public Task<BitmapImage> CreateStrippedPhotoThumbAsync(Photo photo)
        {
            var stripped = photo?.sizes?.OfType<PhotoStrippedSize>().FirstOrDefault();
            if (stripped?.bytes == null) return Task.FromResult<BitmapImage>(null);
            var jpg = StrippedThumbHelper.InflateStrippedThumb(stripped.bytes);
            return jpg != null ? CreateBitmapFromBytesAsync(jpg, decodePixelWidth: 160) : Task.FromResult<BitmapImage>(null);
        }

        public Task<BitmapImage> LoadStickerAsync(Document doc)
        {
            if (doc == null || doc.id == 0) return Task.FromResult<BitmapImage>(null);

            bool isTgsSticker = string.Equals(doc.mime_type, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase)
                && ((doc.size > 0 && doc.size <= 512 * 1024) || doc.id < 0);
            if (isTgsSticker)
            {
                string frame0Name = string.Format(CultureInfo.InvariantCulture, "tgs0_{0}.png", doc.id);
                return LoadOrFetchCachedImageAsync(frame0Name, async ms =>
                {
                    byte[] rawTgs = await GetOrDownloadTgsBytesAsync(doc).ConfigureAwait(false);
                    if (rawTgs == null || rawTgs.Length == 0) return false;
                    if (!TgsLottieDecoder.TryDecode(rawTgs, 128, 1, out var anim) || anim?.Frame0Rgba == null)
                        return false;
                    byte[] png = PngEncoder.EncodeRgba(anim.Width, anim.Height, anim.Frame0Rgba);
                    if (png == null || png.Length == 0) return false;
                    ms.Write(png, 0, png.Length);
                    return true;
                }, convertWebpOnSave: false, decodePixelWidth: 0, useFastGate: true);
            }

            bool isStaticWebp = string.Equals(doc.mime_type, "image/webp", StringComparison.OrdinalIgnoreCase) && doc.size > 0 && doc.size <= 512 * 1024;
            if (!isStaticWebp)
                return LoadDocumentThumbAsync(doc);

            const int targetPx = 150;
            int decodePx = targetPx;
            var imgSize = doc.attributes?.OfType<DocumentAttributeImageSize>().FirstOrDefault();
            if (imgSize != null && imgSize.w > 0 && imgSize.w < decodePx)
                decodePx = 0;

            string fileName = string.Format(CultureInfo.InvariantCulture, "st_{0}.png", doc.id);
            return LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                if (_client == null) return false;
                await _client.DownloadFileAsync(doc, ms).ConfigureAwait(false);
                return ms.Length > 0;
            }, convertWebpOnSave: true, decodePixelWidth: decodePx, useFastGate: true);
        }

        public Task<DecodedTgsAnimation> LoadAnimatedStickerAsync(Document doc, int targetSize = 96)
        {
            if (doc == null || doc.id == 0) return Task.FromResult<DecodedTgsAnimation>(null);
            if (!string.Equals(doc.mime_type, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult<DecodedTgsAnimation>(null);

            string key = string.Format(CultureInfo.InvariantCulture, "tgs_{0}_{1}", targetSize, doc.id);
            lock (_tgsCache)
            {
                if (_tgsCache.TryGetValue(key, out var hit))
                {
                    _tgsLru.Remove(key);
                    _tgsLru.AddFirst(key);
                    return Task.FromResult(hit);
                }
                if (_pendingTgs.TryGetValue(key, out var existing))
                    return existing;

                var task = LoadAnimatedStickerCoreAsync(doc, targetSize, key);
                _pendingTgs[key] = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_tgsCache) _pendingTgs.Remove(key);
                }, TaskScheduler.Default);
                return task;
            }
        }

        private async Task<DecodedTgsAnimation> LoadAnimatedStickerCoreAsync(Document doc, int targetSize, string cacheKey)
        {
            try
            {
                byte[] tgsBytes = await GetOrDownloadTgsBytesAsync(doc).ConfigureAwait(false);
                if (tgsBytes == null || tgsBytes.Length == 0) return null;

                var anim = await Task.Run(() =>
                {
                    return TgsLottieDecoder.TryDecode(tgsBytes, targetSize, 48, out var decoded) ? decoded : null;
                }).ConfigureAwait(false);
                if (anim == null) return null;

                // Persist static frame 0 preview PNG if absent
                try
                {
                    if (anim.Frame0Rgba != null)
                    {
                        var folder = await GetMediaCacheFolderAsync().ConfigureAwait(false);
                        string f0Path = Path.Combine(folder.Path, string.Format(CultureInfo.InvariantCulture, "tgs0_{0}.png", doc.id));
                        if (!File.Exists(f0Path))
                        {
                            byte[] png = PngEncoder.EncodeRgba(anim.Width, anim.Height, anim.Frame0Rgba);
                            if (png != null && png.Length > 0)
                                File.WriteAllBytes(f0Path, png);
                        }
                    }
                }
                catch { }

                const int MaxTgsCache = 14;
                lock (_tgsCache)
                {
                    if (!_tgsCache.ContainsKey(cacheKey))
                    {
                        while (_tgsCache.Count >= MaxTgsCache && _tgsLru.Last != null)
                        {
                            string tail = _tgsLru.Last.Value;
                            _tgsLru.RemoveLast();
                            _tgsCache.Remove(tail);
                        }
                        _tgsCache[cacheKey] = anim;
                        _tgsLru.AddFirst(cacheKey);
                    }
                }
                return anim;
            }
            catch (Exception ex)
            {
                Log.Write("LoadAnimatedStickerAsync failed: " + ex.Message);
                return null;
            }
        }

        private Task<byte[]> GetOrDownloadTgsBytesAsync(Document doc)
        {
            if (doc == null || doc.id == 0) return Task.FromResult<byte[]>(null);
            lock (_pendingTgsBytes)
            {
                if (_pendingTgsBytes.TryGetValue(doc.id, out var existing))
                    return existing;
                var task = GetOrDownloadTgsBytesCoreAsync(doc);
                _pendingTgsBytes[doc.id] = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_pendingTgsBytes) _pendingTgsBytes.Remove(doc.id);
                }, TaskScheduler.Default);
                return task;
            }
        }

        private async Task<byte[]> GetOrDownloadTgsBytesCoreAsync(Document doc)
        {
            try
            {
                var folder = await GetMediaCacheFolderAsync().ConfigureAwait(false);
                string tgsPath = Path.Combine(folder.Path, string.Format(CultureInfo.InvariantCulture, "tgs_{0}.tgs", doc.id));
                if (File.Exists(tgsPath) && new FileInfo(tgsPath).Length > 10)
                    return File.ReadAllBytes(tgsPath);

                if (_client == null) return null;
                await _mediaDownloadGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (File.Exists(tgsPath) && new FileInfo(tgsPath).Length > 10)
                        return File.ReadAllBytes(tgsPath);

                    using (var ms = new MemoryStream())
                    {
                        await _client.DownloadFileAsync(doc, ms).ConfigureAwait(false);
                        byte[] bytes = ms.ToArray();
                        if (bytes.Length < 10) return null;
                        try
                        {
                            string tmp = tgsPath + ".tmp";
                            File.WriteAllBytes(tmp, bytes);
                            if (File.Exists(tgsPath)) File.Delete(tgsPath);
                            File.Move(tmp, tgsPath);
                        }
                        catch { }
                        return bytes;
                    }
                }
                finally
                {
                    _mediaDownloadGate.Release();
                }
            }
            catch
            {
                return null;
            }
        }

        public async Task PrefetchCustomEmojiDocumentsAsync(IEnumerable<long> documentIds)
        {
            if (documentIds == null || _client == null) return;
            List<long> missing = null;
            lock (_customEmojiDocs)
            {
                foreach (long id in documentIds)
                {
                    if (id > 0 && !_customEmojiDocs.ContainsKey(id))
                    {
                        if (missing == null) missing = new List<long>();
                        if (!missing.Contains(id)) missing.Add(id);
                    }
                }
            }
            if (missing == null || missing.Count == 0) return;
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                for (int offset = 0; offset < missing.Count; offset += 50)
                {
                    var batch = missing.Skip(offset).Take(50).ToArray();
                    var docs = await _client.Messages_GetCustomEmojiDocuments(batch).ConfigureAwait(false);
                    if (docs != null)
                    {
                        lock (_customEmojiDocs)
                        {
                            foreach (var db in docs)
                            {
                                if (db is Document d) _customEmojiDocs[d.id] = d;
                            }
                        }
                    }
                }
            }
            catch { }
        }

        public async Task<BitmapImage> LoadCustomEmojiBitmapAsync(long documentId)
        {
            if (documentId == 0) return null;
            Document doc;
            lock (_customEmojiDocs)
                _customEmojiDocs.TryGetValue(documentId, out doc);

            if (doc == null)
            {
                await PrefetchCustomEmojiDocumentsAsync(new[] { documentId }).ConfigureAwait(false);
                lock (_customEmojiDocs)
                    _customEmojiDocs.TryGetValue(documentId, out doc);
            }
            if (doc == null) return null;

            string fileName = string.Format(CultureInfo.InvariantCulture, "ce_{0}.png", doc.id);
            bool isTgs = string.Equals(doc.mime_type, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase);
            bool isWebp = string.Equals(doc.mime_type, "image/webp", StringComparison.OrdinalIgnoreCase);
            if (isTgs)
            {
                return await LoadOrFetchCachedImageAsync(fileName, async ms =>
                {
                    byte[] rawTgs = await GetOrDownloadTgsBytesAsync(doc).ConfigureAwait(false);
                    if (rawTgs == null) return false;
                    if (!TgsLottieDecoder.TryDecode(rawTgs, 48, 1, out var anim) || anim?.Frame0Rgba == null)
                        return false;
                    byte[] png = PngEncoder.EncodeRgba(anim.Width, anim.Height, anim.Frame0Rgba);
                    if (png == null || png.Length == 0) return false;
                    ms.Write(png, 0, png.Length);
                    return true;
                }, convertWebpOnSave: false, decodePixelWidth: 36, useFastGate: true).ConfigureAwait(false);
            }
            if (isWebp)
            {
                return await LoadOrFetchCachedImageAsync(fileName, async ms =>
                {
                    if (_client == null) return false;
                    await _client.DownloadFileAsync(doc, ms).ConfigureAwait(false);
                    return ms.Length > 0;
                }, convertWebpOnSave: true, decodePixelWidth: 36, useFastGate: true).ConfigureAwait(false);
            }
            return await LoadDocumentThumbAsync(doc).ConfigureAwait(false);
        }

        public Task<BitmapImage> LoadDocumentThumbAsync(Document doc)
        {
            if (doc == null || doc.id == 0) return Task.FromResult<BitmapImage>(null);
            const int thumbPx = 320;

            var cachedSize = doc.thumbs?.OfType<PhotoCachedSize>().FirstOrDefault(s => s.bytes != null && s.bytes.Length > 0);
            if (cachedSize != null)
                return CreateBitmapFromBytesAsync(cachedSize.bytes, decodePixelWidth: thumbPx);

            var dlThumb = doc.thumbs?
                .Where(t => (t is PhotoSize || t is PhotoSizeProgressive) && t.Width > 0 && t.Width <= 640)
                .OrderByDescending(t => t.Width)
                .FirstOrDefault()
                ?? doc.thumbs?.FirstOrDefault(t => !(t is PhotoStrippedSize) && !(t is PhotoPathSize));

            if (dlThumb == null)
            {
                var stripped = doc.thumbs?.OfType<PhotoStrippedSize>().FirstOrDefault();
                if (stripped?.bytes != null)
                {
                    var jpg = StrippedThumbHelper.InflateStrippedThumb(stripped.bytes);
                    if (jpg != null) return CreateBitmapFromBytesAsync(jpg, decodePixelWidth: thumbPx);
                }
                return Task.FromResult<BitmapImage>(null);
            }

            string fileName = string.Format(CultureInfo.InvariantCulture, "dt2_{0}.png", doc.id);
            return LoadOrFetchCachedImageAsync(fileName, async ms =>
            {
                if (_client == null) return false;
                await _client.DownloadFileAsync(doc, ms, dlThumb).ConfigureAwait(false);
                return ms.Length > 0;
            }, convertWebpOnSave: true, decodePixelWidth: thumbPx, useFastGate: true);
        }

        public Task<string> GetDocumentFileAsync(Document doc, string extension, IProgress<double> progress = null)
        {
            if (doc == null || doc.id == 0) return Task.FromResult<string>(null);

            string cleanName = Models.PeerUiHelper.GetRealDocumentFileName(doc, extension);
            string relativeCachePath = Path.Combine("files", doc.id.ToString(CultureInfo.InvariantCulture), cleanName);
            lock (_pendingFiles)
            {
                if (_pendingFiles.TryGetValue(relativeCachePath, out var existing))
                    return existing;
                var task = DownloadFileToCacheCoreAsync(doc, relativeCachePath, progress);
                _pendingFiles[relativeCachePath] = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_pendingFiles) _pendingFiles.Remove(relativeCachePath);
                }, TaskScheduler.Default);
                return task;
            }
        }

        private async Task<string> DownloadFileToCacheCoreAsync(Document doc, string fileName, IProgress<double> progress)
        {
            var folder = await GetMediaCacheFolderAsync().ConfigureAwait(false);
            string finalPath = Path.Combine(folder.Path, fileName);
            string dir = Path.GetDirectoryName(finalPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            if (File.Exists(finalPath))
            {
                var fi = new FileInfo(finalPath);
                if (fi.Length > 0 && (doc.size == 0 || fi.Length >= doc.size))
                {
                    progress?.Report(100);
                    return finalPath;
                }
            }

            await EnsureConnectedAsync().ConfigureAwait(false);
            string tmpPath = finalPath + ".tmp";
            try
            {
                using (var fs = File.Create(tmpPath))
                {
                    await _client.DownloadFileAsync(doc, fs, (PhotoSizeBase)null, (cur, total) =>
                    {
                        long denom = total > 0 ? total : doc.size;
                        if (denom > 0)
                            progress?.Report(Math.Min(100.0, (double)cur * 100.0 / denom));
                    }).ConfigureAwait(false);
                }

                if (File.Exists(finalPath)) File.Delete(finalPath);
                File.Move(tmpPath, finalPath);
                progress?.Report(100);
                return finalPath;
            }
            catch
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                throw;
            }
        }

        public async Task<(string filePath, string contentType)> GetVoiceOrAudioFileAsync(Document doc, IProgress<double> progress = null)
        {
            if (doc == null || doc.id == 0) return (null, null);

            var audioAttr = doc.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
            bool isVoice = audioAttr != null && audioAttr.flags.HasFlag(DocumentAttributeAudio.Flags.voice);
            string mime = doc.mime_type ?? string.Empty;
            bool isOggOpus = mime.IndexOf("ogg", StringComparison.OrdinalIgnoreCase) >= 0
                          || mime.IndexOf("opus", StringComparison.OrdinalIgnoreCase) >= 0
                          || (isVoice && mime.IndexOf("mpeg", StringComparison.OrdinalIgnoreCase) < 0
                                      && mime.IndexOf("mp4", StringComparison.OrdinalIgnoreCase) < 0
                                      && mime.IndexOf("wav", StringComparison.OrdinalIgnoreCase) < 0);

            if (!isOggOpus)
            {
                string ext = ".mp3";
                if (mime.IndexOf("wav", StringComparison.OrdinalIgnoreCase) >= 0) ext = ".wav";
                else if (mime.IndexOf("mp4", StringComparison.OrdinalIgnoreCase) >= 0 || mime.IndexOf("m4a", StringComparison.OrdinalIgnoreCase) >= 0) ext = ".m4a";
                else if (mime.IndexOf("aac", StringComparison.OrdinalIgnoreCase) >= 0) ext = ".aac";
                var path = await GetDocumentFileAsync(doc, ext, progress).ConfigureAwait(false);
                return (path, string.IsNullOrEmpty(mime) ? "audio/mpeg" : mime);
            }

            var folder = await GetMediaCacheFolderAsync().ConfigureAwait(false);
            string wavFileName = string.Format(CultureInfo.InvariantCulture, "voc_{0}.wav", doc.id);
            string wavPath = Path.Combine(folder.Path, wavFileName);
            if (File.Exists(wavPath) && new FileInfo(wavPath).Length > 44)
            {
                progress?.Report(100);
                return (wavPath, "audio/wav");
            }

            string oggPath = await GetDocumentFileAsync(doc, ".ogg", progress).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(oggPath) && File.Exists(oggPath))
            {
                var hdr = new byte[12];
                int read = 0;
                try
                {
                    using (var fs = new FileStream(oggPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        read = fs.Read(hdr, 0, hdr.Length);
                }
                catch { read = 0; }

                if (read >= 4 && hdr[0] == (byte)'R' && hdr[1] == (byte)'I' && hdr[2] == (byte)'F' && hdr[3] == (byte)'F')
                {
                    string directWav = Path.Combine(folder.Path, string.Format(CultureInfo.InvariantCulture, "aud_{0}.wav", doc.id));
                    try { File.Copy(oggPath, directWav, overwrite: true); return (directWav, "audio/wav"); } catch { }
                    return (oggPath, "audio/wav");
                }
                if (read >= 8 && hdr[4] == (byte)'f' && hdr[5] == (byte)'t' && hdr[6] == (byte)'y' && hdr[7] == (byte)'p')
                {
                    string directM4a = Path.Combine(folder.Path, string.Format(CultureInfo.InvariantCulture, "aud_{0}.m4a", doc.id));
                    try { File.Copy(oggPath, directM4a, overwrite: true); return (directM4a, "audio/mp4"); } catch { }
                    return (oggPath, "audio/mp4");
                }
                bool isMp3 = (read >= 3 && hdr[0] == (byte)'I' && hdr[1] == (byte)'D' && hdr[2] == (byte)'3')
                    || (read >= 2 && hdr[0] == 0xFF && (hdr[1] & 0xE0) == 0xE0);
                if (isMp3)
                {
                    string directMp3 = Path.Combine(folder.Path, string.Format(CultureInfo.InvariantCulture, "aud_{0}.mp3", doc.id));
                    try { File.Copy(oggPath, directMp3, overwrite: true); return (directMp3, "audio/mpeg"); } catch { }
                    return (oggPath, "audio/mpeg");
                }
            }

            string tmpWav = wavPath + ".tmp";
            try
            {
                OpusWavDecoder.DecodeOggOpusToWavFile(oggPath, tmpWav);
                if (File.Exists(wavPath)) File.Delete(wavPath);
                File.Move(tmpWav, wavPath);
                try { File.Delete(oggPath); } catch { }
                return (wavPath, "audio/wav");
            }
            catch
            {
                try { if (File.Exists(tmpWav)) File.Delete(tmpWav); } catch { }
                return (oggPath, string.IsNullOrEmpty(mime) ? "audio/ogg" : mime);
            }
        }

        private Task<BitmapImage> LoadOrFetchCachedImageAsync(string fileName, Func<MemoryStream, Task<bool>> downloader, bool convertWebpOnSave = false, int decodePixelWidth = 0, bool useFastGate = false)
        {
            string memKey = fileName + "@" + decodePixelWidth.ToString(CultureInfo.InvariantCulture);
            lock (_pendingImages)
            {
                if (_memoryImageCache.TryGetValue(memKey, out var cachedBmp))
                    return Task.FromResult(cachedBmp);
                if (_pendingImages.TryGetValue(memKey, out var existing))
                    return existing;
                var task = LoadOrFetchCachedImageCoreAsync(fileName, memKey, downloader, convertWebpOnSave, decodePixelWidth, useFastGate);
                _pendingImages[memKey] = task;
                _ = task.ContinueWith(_ =>
                {
                    lock (_pendingImages) _pendingImages.Remove(memKey);
                }, TaskScheduler.Default);
                return task;
            }
        }

        private async Task<BitmapImage> LoadOrFetchCachedImageCoreAsync(string fileName, string memKey, Func<MemoryStream, Task<bool>> downloader, bool convertWebpOnSave, int decodePixelWidth, bool useFastGate)
        {
            try
            {
                string filePath = Path.Combine(GetMediaCacheDirSync(), fileName);
                if (File.Exists(filePath))
                {
                    bool isWebp = false;
                    long fileLen = 0;
                    try
                    {
                        var hdr = new byte[12];
                        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        {
                            fileLen = fs.Length;
                            int got = fileLen > 0 ? fs.Read(hdr, 0, (int)Math.Min(12, fileLen)) : 0;
                            if (got >= 12) isWebp = WebpDecoder.IsWebp(hdr);
                        }
                    }
                    catch { fileLen = 0; }

                    if (fileLen > 0)
                    {
                        if (!isWebp)
                        {
                            var bmp = await CreateBitmapFromFilePathAsync(filePath, decodePixelWidth).ConfigureAwait(false);
                            if (bmp != null)
                            {
                                StoreMemoryImage(memKey, bmp);
                                return bmp;
                            }
                        }
                        else
                        {
                            var cachedBytes = File.ReadAllBytes(filePath);
                            cachedBytes = NormalizeImageBytes(cachedBytes, convertWebpOnSave, filePath);
                            if (cachedBytes != null)
                            {
                                var bmp = await CreateBitmapFromBytesAsync(cachedBytes, decodePixelWidth).ConfigureAwait(false);
                                StoreMemoryImage(memKey, bmp);
                                return bmp;
                            }
                        }
                    }
                }

                using (var ms = new MemoryStream())
                {
                    bool ok = false;
                    var gate = useFastGate ? _fastThumbGate : _mediaDownloadGate;
                    await gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        ok = await downloader(ms).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                    if (!ok || ms.Length == 0) return null;
                    var bytes = ms.ToArray();
                    bytes = NormalizeImageBytes(bytes, true, null);
                    if (bytes == null) return null;

                    var bmp = await CreateBitmapFromBytesAsync(bytes, decodePixelWidth).ConfigureAwait(false);
                    StoreMemoryImage(memKey, bmp);
                    var bytesCopy = bytes;
                    var pathCopy = filePath;
                    _ = Task.Run(() =>
                    {
                        try { File.WriteAllBytes(pathCopy, bytesCopy); } catch { }
                    });
                    return bmp;
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadImage error (" + fileName + "): " + ex.Message);
                return null;
            }
        }

        private void StoreMemoryImage(string memKey, BitmapImage bmp)
        {
            if (bmp == null || string.IsNullOrEmpty(memKey)) return;
            const int maxCache = 140;
            lock (_pendingImages)
            {
                if (_memoryImageCache.ContainsKey(memKey)) return;
                while (_memoryImageCache.Count >= maxCache && _memoryImageFifo.Count > 0)
                {
                    var old = _memoryImageFifo.Dequeue();
                    _memoryImageCache.Remove(old);
                }
                _memoryImageCache[memKey] = bmp;
                _memoryImageFifo.Enqueue(memKey);
            }
        }

        private static byte[] NormalizeImageBytes(byte[] bytes, bool rewriteIfWebp, string pathToOverwrite)
        {
            if (bytes == null || bytes.Length == 0) return null;
            if (!WebpDecoder.IsWebp(bytes)) return bytes;

            int w, h;
            byte[] rgba;
            if (!WebpDecoder.TryDecode(bytes, out w, out h, out rgba))
                return null;

            byte[] png = PngEncoder.EncodeRgba(w, h, rgba);
            if (rewriteIfWebp && !string.IsNullOrEmpty(pathToOverwrite))
            {
                try { File.WriteAllBytes(pathToOverwrite, png); } catch { }
            }
            return png;
        }

        private static bool TryReadImageDimensions(Stream stream, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (stream == null || !stream.CanRead) return false;
            try
            {
                long origPos = stream.CanSeek ? stream.Position : 0;
                int cap = stream.CanSeek ? (int)Math.Min(32768L, Math.Max(0L, stream.Length - origPos)) : 32768;
                if (cap < 10) return false;
                var buf = new byte[cap];
                int read = 0;
                while (read < cap)
                {
                    int n = stream.Read(buf, read, cap - read);
                    if (n <= 0) break;
                    read += n;
                }
                if (stream.CanSeek) stream.Position = origPos;
                return TryReadImageDimensions(buf, read, out width, out height);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryReadImageDimensions(byte[] data, out int width, out int height)
            => TryReadImageDimensions(data, data != null ? data.Length : 0, out width, out height);

        private static bool TryReadImageDimensions(byte[] data, int len, out int width, out int height)
        {
            width = 0;
            height = 0;
            if (data == null || len < 10) return false;

            // PNG: 8-byte signature + IHDR chunk
            if (len >= 24 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
                && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
            {
                width = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
                height = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
                return width > 0 && height > 0;
            }

            // GIF87a / GIF89a
            if (data[0] == 'G' && data[1] == 'I' && data[2] == 'F')
            {
                width = data[6] | (data[7] << 8);
                height = data[8] | (data[9] << 8);
                return width > 0 && height > 0;
            }

            // BMP
            if (len >= 26 && data[0] == 'B' && data[1] == 'M')
            {
                int dibSize = data[14] | (data[15] << 8) | (data[16] << 16) | (data[17] << 24);
                if (dibSize >= 40)
                {
                    width = data[18] | (data[19] << 8) | (data[20] << 16) | (data[21] << 24);
                    int rawH = data[22] | (data[23] << 8) | (data[24] << 16) | (data[25] << 24);
                    height = Math.Abs(rawH);
                    return width > 0 && height > 0;
                }
                if (dibSize == 12)
                {
                    width = data[18] | (data[19] << 8);
                    height = data[20] | (data[21] << 8);
                    return width > 0 && height > 0;
                }
            }

            // WebP (RIFF....WEBP)
            if (len >= 25 && data[0] == 'R' && data[1] == 'I' && data[2] == 'F' && data[3] == 'F'
                && data[8] == 'W' && data[9] == 'E' && data[10] == 'B' && data[11] == 'P')
            {
                if (len >= 30 && data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == ' '
                    && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
                {
                    width = (data[26] | (data[27] << 8)) & 0x3FFF;
                    height = (data[28] | (data[29] << 8)) & 0x3FFF;
                    return width > 0 && height > 0;
                }
                if (data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == 'L' && data[20] == 0x2F)
                {
                    int bits = data[21] | (data[22] << 8) | (data[23] << 16) | (data[24] << 24);
                    width = (bits & 0x3FFF) + 1;
                    height = ((bits >> 14) & 0x3FFF) + 1;
                    return width > 0 && height > 0;
                }
                if (len >= 30 && data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == 'X')
                {
                    width = (data[24] | (data[25] << 8) | (data[26] << 16)) + 1;
                    height = (data[27] | (data[28] << 8) | (data[29] << 16)) + 1;
                    return width > 0 && height > 0;
                }
            }

            // JPEG SOF0..SOF15
            if (data[0] == 0xFF && data[1] == 0xD8)
            {
                int i = 2;
                while (i + 1 < len)
                {
                    if (data[i] != 0xFF) { i++; continue; }
                    while (i < len && data[i] == 0xFF) i++;
                    if (i >= len) break;
                    byte marker = data[i++];
                    if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9))
                    {
                        if (marker == 0xD9) break;
                        continue;
                    }
                    if (marker == 0xDA || i + 1 >= len) break;
                    int segLen = (data[i] << 8) | data[i + 1];
                    if (segLen < 2 || i + segLen > len) break;
                    if ((marker >= 0xC0 && marker <= 0xC3) || (marker >= 0xC5 && marker <= 0xC7)
                        || (marker >= 0xC9 && marker <= 0xCB) || (marker >= 0xCD && marker <= 0xCF))
                    {
                        if (segLen >= 7 && i + 7 <= len)
                        {
                            height = (data[i + 3] << 8) | data[i + 4];
                            width = (data[i + 5] << 8) | data[i + 6];
                            return width > 0 && height > 0;
                        }
                        break;
                    }
                    i += segLen;
                }
            }

            return false;
        }

        private static async Task<BitmapImage> CreateBitmapFromFilePathAsync(string filePath, int decodePixelWidth = 0)
        {
            if (string.IsNullOrEmpty(filePath)) return null;
            var tcs = new TaskCompletionSource<BitmapImage>();
            Execute.BeginOnUIThread(async () =>
            {
                try
                {
                    using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    {
                        int effectiveDecodeW = decodePixelWidth;
                        if (effectiveDecodeW > 0 && TryReadImageDimensions(fs, out int nativeW, out _) && nativeW > 0 && nativeW < effectiveDecodeW)
                            effectiveDecodeW = 0;

                        using (var ras = fs.AsRandomAccessStream())
                        {
                            var bmp = new BitmapImage();
                            try { bmp.DecodePixelType = DecodePixelType.Logical; } catch { }
                            if (effectiveDecodeW > 0)
                                bmp.DecodePixelWidth = effectiveDecodeW;
                            await bmp.SetSourceAsync(ras).AsTask();
                            tcs.TrySetResult(bmp);
                        }
                    }
                }
                catch
                {
                    tcs.TrySetResult(null);
                }
            });
            return await tcs.Task.ConfigureAwait(false);
        }

        private static async Task<BitmapImage> CreateBitmapFromBytesAsync(byte[] bytes, int decodePixelWidth = 0)
        {
            if (bytes == null || bytes.Length == 0) return null;
            bytes = NormalizeImageBytes(bytes, false, null);
            if (bytes == null || bytes.Length == 0) return null;

            if (decodePixelWidth > 0 && TryReadImageDimensions(bytes, out int nativeW, out _) && nativeW > 0 && nativeW < decodePixelWidth)
                decodePixelWidth = 0;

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
                        try { bmp.DecodePixelType = DecodePixelType.Logical; } catch { }
                        if (decodePixelWidth > 0)
                            bmp.DecodePixelWidth = decodePixelWidth;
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

        // --- Real-time Updates & Difference Sync ---

        private Task HandleOtherAsync(IObject obj)
        {
            if (obj is Updates_State us)
            {
                if (_pts > 0 && us.pts > _pts)
                    _ = Task.Run(async () => { try { await SyncUpdatesDifferenceAsync().ConfigureAwait(false); } catch { } });
                else
                {
                    _pts = us.pts;
                    _qts = us.qts;
                    _stateDate = us.date;
                    PersistSyncState();
                }
                return Task.CompletedTask;
            }

            if (obj is ReactorError re)
            {
                Log.Write("ReactorError: " + re.Exception?.Message);
                IsInitialized = false;
                SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                ScheduleReconnect();
            }
            return Task.CompletedTask;
        }

        private void ScheduleReconnect()
        {
            if (_reconnecting || !IsAuthorized) return;
            _reconnecting = true;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    if (_client != null && !_client.IsConnected)
                    {
                        await EnsureConnectedAndResumeAsync().ConfigureAwait(false);
                        await SyncUpdatesDifferenceAsync().ConfigureAwait(false);
                    }
                }
                catch { }
                finally
                {
                    _reconnecting = false;
                }
            });
        }

        public async Task SyncUpdatesDifferenceAsync()
        {
            if (!IsAuthorized || _client == null || _client.UserId == 0) return;
            await _syncLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await EnsureConnectedAsync().ConfigureAwait(false);
                if (_pts <= 0 || _stateDate == default(DateTime))
                {
                    var st = await _client.Updates_GetState().ConfigureAwait(false);
                    if (st != null)
                    {
                        _pts = st.pts;
                        _qts = st.qts;
                        _stateDate = st.date;
                    }
                    await GetDialogsAsync(100).ConfigureAwait(false);
                    Execute.BeginOnUIThread(() =>
                    {
                        DialogsUpdated?.Invoke(this, EventArgs.Empty);
                        ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                    });
                    return;
                }

                bool fetchedAny = false;
                for (int page = 0; page < 5; page++)
                {
                    var diffBase = await _client.Updates_GetDifference(_pts, _stateDate, _qts).ConfigureAwait(false);
                    if (diffBase is Updates_DifferenceEmpty empty)
                    {
                        _stateDate = empty.date;
                        break;
                    }
                    else if (diffBase is Updates_Difference diff)
                    {
                        CacheUsersAndChats(diff.users, diff.chats);
                        ApplyUpdatesBatch(diff.new_messages, diff.other_updates, fromDiffSync: true);
                        if (diff.state != null)
                        {
                            _pts = diff.state.pts;
                            _qts = diff.state.qts;
                            _stateDate = diff.state.date;
                        }
                        fetchedAny = true;
                        break;
                    }
                    else if (diffBase is Updates_DifferenceSlice slice)
                    {
                        CacheUsersAndChats(slice.users, slice.chats);
                        ApplyUpdatesBatch(slice.new_messages, slice.other_updates, fromDiffSync: true);
                        if (slice.intermediate_state != null)
                        {
                            _pts = slice.intermediate_state.pts;
                            _qts = slice.intermediate_state.qts;
                            _stateDate = slice.intermediate_state.date;
                        }
                        fetchedAny = true;
                    }
                    else if (diffBase is Updates_DifferenceTooLong tooLong)
                    {
                        _pts = tooLong.pts;
                        var st = await _client.Updates_GetState().ConfigureAwait(false);
                        if (st != null)
                        {
                            _pts = st.pts;
                            _qts = st.qts;
                            _stateDate = st.date;
                        }
                        await GetDialogsAsync(100).ConfigureAwait(false);
                        Execute.BeginOnUIThread(() =>
                        {
                            DialogsUpdated?.Invoke(this, EventArgs.Empty);
                            ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                        });
                        break;
                    }
                    else
                    {
                        break;
                    }
                }

                if (fetchedAny)
                {
                    Execute.BeginOnUIThread(() => ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty));
                }
                PersistSyncState();
            }
            catch (Exception ex)
            {
                Log.Write("SyncUpdatesDifferenceAsync warning: " + ex.Message);
            }
            finally
            {
                _syncLock.Release();
            }
        }

        private Task HandleUpdatesAsync(UpdatesBase updates)
        {
            if (updates == null) return Task.CompletedTask;

            try
            {
                if (updates is UpdatesTooLong)
                {
                    _ = Task.Run(async () => { try { await SyncUpdatesDifferenceAsync().ConfigureAwait(false); } catch { } });
                    return Task.CompletedTask;
                }

                bool missingPeer = false;
                if (updates is UpdateShortMessage usm)
                {
                    lock (_cacheLock) missingPeer = !_users.ContainsKey(usm.user_id);
                }
                else if (updates is UpdateShortChatMessage uscm)
                {
                    lock (_cacheLock) missingPeer = !_chats.ContainsKey(uscm.chat_id) || !_users.ContainsKey(uscm.from_id);
                }

                CacheUsersAndChats(updates.Users, updates.Chats);
                ApplyUpdatesBatch(null, updates.UpdateList, fromDiffSync: false);

                if (missingPeer && IsAuthorized)
                    _ = Task.Run(async () => { try { await GetDialogsAsync(25).ConfigureAwait(false); } catch { } });
            }
            catch (Exception ex)
            {
                Log.Write("HandleUpdatesAsync error: " + ex);
            }

            return Task.CompletedTask;
        }

        private void ApplyUpdatesBatch(MessageBase[] directMessages, Update[] updateList, bool fromDiffSync)
        {
            bool dialogsDirty = false;
            var newMsgs = new List<MessageBase>();
            var toastMsgs = new List<MessageBase>();
            var statusUsers = new List<long>();
            var outboxReads = new List<(string peerKey, int maxId)>();
            var typingEvents = new List<(string peerKey, string text)>();
            var discardedCallIds = new HashSet<long>();
            var transcriptions = new List<(Peer peer, int msgId, string text, bool pending)>();
            Peer scheduledPeerChanged = null;
            bool refreshAuth = false;
            bool anyChannelUpdated = false;
            bool playInAppSound = false;

            if (updateList != null)
            {
                foreach (var upd in updateList)
                {
                    if (upd is UpdatePhoneCall preUpc && preUpc.phone_call != null &&
                        (preUpc.phone_call is PhoneCallDiscarded || preUpc.phone_call is PhoneCallAccepted || preUpc.phone_call is PhoneCall))
                    {
                        discardedCallIds.Add(preUpc.phone_call.ID);
                    }
                }
            }

            if (directMessages != null)
            {
                foreach (var dm in directMessages)
                {
                    if (dm == null) continue;
                    CacheMessages(new[] { dm });
                    newMsgs.Add(dm);
                    toastMsgs.Add(dm);
                    UpdateDialogOnIncomingMessage(dm);
                    if (dm.Peer is PeerChannel) anyChannelUpdated = true;
                    if (dm.Peer is PeerUser spu && spu.user_id == 777000)
                        refreshAuth = true;
                    if (dm is MessageService msrv && msrv.action is MessageActionPhoneCall)
                        DismissAllCallNotifications();
                    dialogsDirty = true;
                }
            }

            if (updateList != null)
            {
                foreach (var upd in updateList)
                {
                    switch (upd)
                    {
                        case UpdateNewMessage unm when unm.message != null:
                            if (!(unm is UpdateNewChannelMessage) && unm.pts > _pts) _pts = unm.pts;
                            CacheMessages(new[] { unm.message });
                            newMsgs.Add(unm.message);
                            toastMsgs.Add(unm.message);
                            UpdateDialogOnIncomingMessage(unm.message);
                            if (unm.message.Peer is PeerChannel) anyChannelUpdated = true;
                            if (unm.message.Peer is PeerUser nspu && nspu.user_id == 777000)
                                refreshAuth = true;
                            if (unm.message is MessageService msrv2 && msrv2.action is MessageActionPhoneCall)
                                DismissAllCallNotifications();
                            dialogsDirty = true;
                            break;

                        case UpdateServiceNotification usn when !string.IsNullOrWhiteSpace(usn.message) || usn.media != null:
                            {
                                DateTime svcDate = usn.inbox_date != default(DateTime) ? usn.inbox_date : DateTime.UtcNow;
                                string rawText = !string.IsNullOrWhiteSpace(usn.message) ? usn.message : "[Telegram Notification]";
                                string sig = (usn.type ?? string.Empty) + "|" + svcDate.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture) + "|" + rawText;
                                int negId;
                                unchecked
                                {
                                    uint h = 2166136261u;
                                    for (int i = 0; i < sig.Length; i++)
                                        h = (h ^ sig[i]) * 16777619u;
                                    negId = -(100000 + (int)(h % 80000000u));
                                }
                                var svcMsg = new Message
                                {
                                    id = negId,
                                    from_id = new PeerUser { user_id = 777000L },
                                    peer_id = new PeerUser { user_id = 777000L },
                                    date = svcDate,
                                    message = rawText,
                                    media = usn.media,
                                    entities = usn.entities
                                };
                                lock (_cacheLock) EnsureOfficialTelegramUserLocked();
                                PersistServiceNotificationsToSlot(new[] { svcMsg });
                                CacheMessages(new[] { (MessageBase)svcMsg });
                                newMsgs.Add(svcMsg);
                                toastMsgs.Add(svcMsg);
                                UpdateDialogOnIncomingMessage(svcMsg);
                                refreshAuth = true;
                                dialogsDirty = true;
                            }
                            break;

                        case UpdateTranscribedAudio uta when uta.peer != null && uta.msg_id > 0:
                            transcriptions.Add((uta.peer, uta.msg_id, uta.text ?? string.Empty, uta.flags.HasFlag(UpdateTranscribedAudio.Flags.pending)));
                            break;

                        case UpdateEditMessage uem when uem.message != null:
                            if (!(uem is UpdateEditChannelMessage) && uem.pts > _pts) _pts = uem.pts;
                            CacheMessages(new[] { uem.message });
                            newMsgs.Add(uem.message);
                            dialogsDirty = true;
                            break;

                        case UpdateDeleteChannelMessages udcm when udcm.messages != null:
                            RemoveMessagesFromCache("ch:" + udcm.channel_id, udcm.messages);
                            dialogsDirty = true;
                            break;

                        case UpdateDeleteMessages udm when udm.messages != null:
                            if (udm.pts > _pts) _pts = udm.pts;
                            RemoveMessagesFromNonChannelCache(udm.messages);
                            dialogsDirty = true;
                            break;

                        case UpdateReadHistoryInbox urhi:
                            if (urhi.pts > _pts) _pts = urhi.pts;
                            UpdateDialogReadInbox(urhi.peer, urhi.max_id, urhi.still_unread_count);
                            dialogsDirty = true;
                            break;

                        case UpdateReadChannelInbox urci:
                            UpdateDialogReadInbox(new PeerChannel { channel_id = urci.channel_id }, urci.max_id, urci.still_unread_count);
                            dialogsDirty = true;
                            break;

                        case UpdateReadHistoryOutbox urho:
                            if (urho.pts > _pts) _pts = urho.pts;
                            UpdateDialogReadOutbox(urho.peer, urho.max_id);
                            if (urho.peer != null)
                                outboxReads.Add((GetPeerKey(urho.peer), urho.max_id));
                            dialogsDirty = true;
                            break;

                        case UpdateReadChannelOutbox urco:
                            var chPeer = new PeerChannel { channel_id = urco.channel_id };
                            UpdateDialogReadOutbox(chPeer, urco.max_id);
                            outboxReads.Add((GetPeerKey(chPeer), urco.max_id));
                            dialogsDirty = true;
                            break;

                        case UpdateDialogPinned:
                        case UpdatePinnedDialogs:
                            _ = Task.Run(async () => { try { await GetDialogsAsync(100).ConfigureAwait(false); } catch { } });
                            break;

                        case UpdateDraftMessage udm:
                            if (udm.peer != null)
                            {
                                var dpk = GetPeerKey(udm.peer);
                                lock (_cacheLock)
                                {
                                    _localDraftOverrides.Remove(dpk);
                                    if (udm.draft is DraftMessage dm && !string.IsNullOrWhiteSpace(dm.message))
                                        _drafts[dpk] = dm.message;
                                    else
                                        _drafts.Remove(dpk);
                                    _draftsDirty = true;
                                }
                                FlushDrafts();
                                dialogsDirty = true;
                            }
                            break;

                        case UpdatePinnedMessages:
                        case UpdatePinnedChannelMessages:
                            Execute.BeginOnUIThread(() => ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty));
                            break;

                        case UpdateChannelTooLong uctl:
                            _ = Task.Run(async () =>
                            {
                                try
                                {
                                    await GetHistoryAsync(new PeerChannel { channel_id = uctl.channel_id }, 0, 50).ConfigureAwait(false);
                                    Execute.BeginOnUIThread(() =>
                                    {
                                        DialogsUpdated?.Invoke(this, EventArgs.Empty);
                                        ActiveChatRefreshRequested?.Invoke(this, EventArgs.Empty);
                                    });
                                }
                                catch { }
                            });
                            break;

                        case UpdateUserStatus uus:
                            UpdateUserOnlineStatus(uus.user_id, uus.status);
                            statusUsers.Add(uus.user_id);
                            dialogsDirty = true;
                            break;

                        case UpdateMessagePoll ump:
                            var updatedPollMsg = UpdatePollResultsInCache(ump);
                            if (updatedPollMsg != null) newMsgs.Add(updatedPollMsg);
                            break;

                        case UpdateMessageReactions umr:
                            var updatedReactMsg = UpdateReactionsInCache(umr);
                            if (updatedReactMsg != null) newMsgs.Add(updatedReactMsg);
                            break;

                        case UpdateNewAuthorization una:
                            if (una.hash != 0)
                            {
                                lock (_cacheLock)
                                {
                                    if (!_dismissedAuthHashes.Contains(una.hash))
                                    {
                                        var syn = new Authorization
                                        {
                                            hash = una.hash,
                                            flags = Authorization.Flags.unconfirmed,
                                            device_model = string.IsNullOrWhiteSpace(una.device) ? "New device" : una.device,
                                            country = una.location ?? string.Empty,
                                            date_created = una.date != default(DateTime) ? una.date : DateTime.UtcNow,
                                            date_active = una.date != default(DateTime) ? una.date : DateTime.UtcNow
                                        };
                                        _liveLoginAlerts[una.hash] = syn;
                                        if (_authorizations.All(a => a.hash != una.hash))
                                            _authorizations.Insert(0, syn);
                                    }
                                }
                                refreshAuth = true;
                            }
                            break;

                        case UpdateNewScheduledMessage unsm when unsm.message != null:
                            scheduledPeerChanged = unsm.message.Peer;
                            break;

                        case UpdateDeleteScheduledMessages udsm:
                            scheduledPeerChanged = udsm.peer;
                            if (udsm.flags.HasFlag(UpdateDeleteScheduledMessages.Flags.has_sent_messages))
                                dialogsDirty = true;
                            break;

                        case UpdateUserTyping uut when uut.user_id != CurrentUserId:
                            typingEvents.Add(("u:" + uut.user_id, FormatTypingAction(uut.action, null)));
                            break;

                        case UpdateChatUserTyping ucut when ucut.from_id != null:
                            if (!(ucut.from_id is PeerUser fcu && fcu.user_id == CurrentUserId))
                            {
                                var sender = GetPeerObject(ucut.from_id) as User;
                                typingEvents.Add(("c:" + ucut.chat_id, FormatTypingAction(ucut.action, sender?.first_name)));
                            }
                            break;

                        case UpdateChannelUserTyping ucht when ucht.from_id != null:
                            if (!(ucht.from_id is PeerUser fchu && fchu.user_id == CurrentUserId))
                            {
                                var sender = GetPeerObject(ucht.from_id) as User;
                                typingEvents.Add(("ch:" + ucht.channel_id, FormatTypingAction(ucht.action, sender?.first_name)));
                            }
                            break;

                        case UpdateEncryption uenc when uenc.chat != null:
                            _ = HandleSecretChatEncryptionUpdateAsync(uenc.chat);
                            break;

                        case UpdateNewEncryptedMessage unem when unem.message != null:
                            if (unem.qts > _qts) _qts = unem.qts;
                            {
                                var encTl = _secretChats.HandleIncomingEncryptedMessage(ActiveAccountSlot, unem.message, CurrentUserId);
                                if (encTl != null)
                                {
                                    lock (_cacheLock) InjectSecretChatsIntoCachesLocked();
                                    newMsgs.Add(encTl);
                                    if (encTl is Message) toastMsgs.Add(encTl);
                                    dialogsDirty = true;
                                }
                            }
                            break;

                        case UpdateEncryptedMessagesRead uemr:
                            if (_secretChats.MarkOutboxRead(ActiveAccountSlot, uemr.chat_id, uemr.max_date))
                            {
                                lock (_cacheLock) InjectSecretChatsIntoCachesLocked();
                                outboxReads.Add(("c:" + (SecretChatManager.SecretChatPeerOffset + unchecked((uint)uemr.chat_id)).ToString(CultureInfo.InvariantCulture), int.MaxValue));
                                dialogsDirty = true;
                            }
                            break;

                        case UpdateEncryptedChatTyping uect:
                            typingEvents.Add(("c:" + (SecretChatManager.SecretChatPeerOffset + unchecked((uint)uect.chat_id)).ToString(CultureInfo.InvariantCulture), AppResources.Get("TypingStatus", "typing...")));
                            break;

                        case UpdatePhoneCall upc when upc.phone_call != null:
                            {
                                var pc = upc.phone_call;
                                long callId = pc.ID;
                                VoipCallService.Instance.HandlePhoneCallUpdate(pc);
                                if (pc is PhoneCallDiscarded || pc is PhoneCallAccepted || pc is PhoneCall)
                                {
                                    lock (_cacheLock) _activeCalls.Remove(callId);
                                    DismissCallNotification(callId);
                                }
                                else if ((pc is PhoneCallRequested || (pc is PhoneCallWaiting pw && pw.AdminId != CurrentUserId)) && !discardedCallIds.Contains(callId))
                                {
                                    bool isFresh = !fromDiffSync || pc.Date == default(DateTime) || pc.Date.ToUniversalTime() >= DateTime.UtcNow.AddSeconds(-45);
                                    bool alreadyActive;
                                    lock (_cacheLock)
                                    {
                                        alreadyActive = _activeCalls.ContainsKey(callId);
                                        if (isFresh && !alreadyActive)
                                            _activeCalls[callId] = (pc.AccessHash, pc.AdminId);
                                    }

                                    if (isFresh && !alreadyActive && NotificationsEnabled && !Execute.IsForegroundApp)
                                        ShowIncomingCallToast(callId, pc.AccessHash, pc.AdminId);
                                }
                            }
                            break;
                    }
                }
            }

            if (refreshAuth)
            {
                Execute.BeginOnUIThread(() => AuthorizationsUpdated?.Invoke(this, EventArgs.Empty));
                _ = Task.Run(async () => { try { await RefreshAuthorizationsAsync().ConfigureAwait(false); } catch { } });
            }

            if (scheduledPeerChanged != null)
            {
                var pCopy = scheduledPeerChanged;
                Execute.BeginOnUIThread(() => ScheduledMessagesUpdated?.Invoke(this, pCopy));
            }

            if (transcriptions.Count > 0)
            {
                Execute.BeginOnUIThread(() =>
                {
                    foreach (var tr in transcriptions)
                        TranscriptionUpdated?.Invoke(this, tr);
                });
            }

            if (newMsgs.Count > 0 || toastMsgs.Count > 0 || dialogsDirty || statusUsers.Count > 0 || outboxReads.Count > 0 || typingEvents.Count > 0 || anyChannelUpdated)
            {
                int syncPopupCount = 0;
                bool shouldVibrateExternal = false;
                foreach (var tm in toastMsgs)
                {
                    if (tm is Message full && !full.flags.HasFlag(Message.Flags.out_))
                    {
                        bool fromSelf = full.from_id is PeerUser fpu && fpu.user_id == CurrentUserId;
                        bool isScheduledSelf = full.Peer is PeerUser spu && spu.user_id == CurrentUserId && full.flags.HasFlag(Message.Flags.from_scheduled);
                        if ((fromSelf && !isScheduledSelf) || full.Peer == null) continue;

                        var msgPeerKey = GetPeerKey(full.Peer);
                        bool isSameChatOpen = Execute.IsForegroundApp && string.Equals(ActiveChatPeerKey, msgPeerKey, StringComparison.Ordinal);
                        bool isMuted = IsPeerMuted(full.Peer);
                        bool isMsgSilent = full.flags.HasFlag(Message.Flags.silent);
                        if (!fromDiffSync && isSameChatOpen && full.flags2.HasFlag(Message.Flags2.has_effect) && full.effect != 0)
                            App.PlayMessageEffect(GetEffectEmoticon(full.effect));
                        if (!fromDiffSync && !isMuted && !isMsgSilent && isSameChatOpen && Execute.IsForegroundApp && InAppSoundsEnabled && SoundsEnabled)
                            playInAppSound = true;
                        if (!NotificationsEnabled || isMuted || isSameChatOpen) continue;

                        bool firstTime;
                        lock (_cacheLock)
                        {
                            if (_notifiedMsgKeys.Count > 1000) _notifiedMsgKeys.Clear();
                            firstTime = _notifiedMsgKeys.Add(msgPeerKey + ":" + full.ID);
                            if (firstTime && full.ID > 0)
                            {
                                if (!_lastNotifiedTopMsg.TryGetValue(msgPeerKey, out int curTop) || full.ID > curTop)
                                {
                                    _lastNotifiedTopMsg[msgPeerKey] = full.ID;
                                    SaveLastNotifiedTopMsgLocked();
                                }
                            }
                        }
                        if (!firstTime) continue;

                        if (!fromDiffSync)
                        {
                            ShowToastForMessage(full, suppressPopup: false);
                            if (!isMsgSilent) shouldVibrateExternal = true;
                        }
                        else
                        {
                            bool isRecent = full.Date == default(DateTime) || full.Date.ToUniversalTime() >= DateTime.UtcNow.AddMinutes(-10);
                            bool withinHistory = full.Date == default(DateTime) || full.Date.ToUniversalTime() >= DateTime.UtcNow.AddHours(-2);
                            if (isRecent && syncPopupCount < 3)
                            {
                                syncPopupCount++;
                                ShowToastForMessage(full, suppressPopup: false);
                                if (!isMsgSilent) shouldVibrateExternal = true;
                            }
                            else if (withinHistory)
                            {
                                ShowToastForMessage(full, suppressPopup: true);
                            }
                        }
                    }
                }

                if (shouldVibrateExternal)
                    VibrateNotification(260);
                if (playInAppSound)
                    RequestInAppSound();

                Execute.BeginOnUIThread(() =>
                {
                    foreach (var uid in statusUsers)
                        UserStatusUpdated?.Invoke(this, uid);

                    foreach (var ro in outboxReads)
                        OutboxReadUpdated?.Invoke(this, ro);

                    foreach (var te in typingEvents)
                        TypingStatusChanged?.Invoke(this, te);

                    foreach (var m in newMsgs)
                        MessageReceived?.Invoke(this, m);

                    if (anyChannelUpdated)
                        NewsFeedUpdated?.Invoke(this, EventArgs.Empty);

                    if (dialogsDirty)
                    {
                        DialogsUpdated?.Invoke(this, EventArgs.Empty);
                        UpdateTileAndBadge();
                    }
                });
            }
        }

        private static string FormatTypingAction(SendMessageAction action, string senderName)
        {
            if (action is SendMessageCancelAction) return string.Empty;
            string verb = AppResources.Get("ActionTyping", "typing...");
            if (action is SendMessageRecordAudioAction) verb = AppResources.Get("ActionRecordingVoice", "recording voice...");
            else if (action is SendMessageUploadAudioAction) verb = AppResources.Get("ActionSendingAudio", "sending audio...");
            else if (action is SendMessageUploadPhotoAction) verb = AppResources.Get("ActionSendingPhoto", "sending photo...");
            else if (action is SendMessageUploadVideoAction || action is SendMessageRecordVideoAction) verb = AppResources.Get("ActionSendingVideo", "sending video...");
            else if (action is SendMessageRecordRoundAction || action is SendMessageUploadRoundAction) verb = AppResources.Get("ActionRecordingVideo", "recording video...");
            else if (action is SendMessageUploadDocumentAction) verb = AppResources.Get("ActionSendingFile", "sending file...");
            else if (action is SendMessageChooseStickerAction) verb = AppResources.Get("ActionChoosingSticker", "choosing a sticker...");
            return string.IsNullOrEmpty(senderName) ? verb : AppResources.Format("ActionGroupFmt", "{0} is {1}", senderName, verb);
        }

        private MessageBase UpdateReactionsInCache(UpdateMessageReactions umr)
        {
            if (umr?.peer == null || umr.msg_id <= 0) return null;
            var key = GetPeerKey(umr.peer);
            lock (_cacheLock)
            {
                if (_messagesByPeer.TryGetValue(key, out var map) && map.TryGetValue(umr.msg_id, out var mBase) && mBase is Message msg)
                {
                    msg.reactions = umr.reactions;
                    if (umr.reactions != null) msg.flags |= Message.Flags.has_reactions;
                    else msg.flags &= ~Message.Flags.has_reactions;
                    return msg;
                }
            }
            return null;
        }

        private void UpdateUserOnlineStatus(long userId, UserStatus status)
        {
            lock (_cacheLock)
            {
                if (_users.TryGetValue(userId, out var u))
                {
                    u.status = status;
                    if (status != null) u.flags |= User.Flags.has_status;
                }
            }
        }

        private MessageBase UpdatePollResultsInCache(UpdateMessagePoll ump)
        {
            if (ump == null) return null;
            lock (_cacheLock)
            {
                if (ump.peer != null && ump.msg_id > 0)
                {
                    var key = GetPeerKey(ump.peer);
                    if (_messagesByPeer.TryGetValue(key, out var map) && map.TryGetValue(ump.msg_id, out var mBase) && mBase is Message msg && msg.media is MessageMediaPoll mmp)
                    {
                        if (ump.poll != null) mmp.poll = ump.poll;
                        if (ump.results != null) mmp.results = ump.results;
                        return msg;
                    }
                }

                foreach (var map in _messagesByPeer.Values)
                {
                    foreach (var mBase in map.Values)
                    {
                        if (mBase is Message msg && msg.media is MessageMediaPoll mmp && mmp.poll != null && mmp.poll.id == ump.poll_id)
                        {
                            if (ump.poll != null) mmp.poll = ump.poll;
                            if (ump.results != null) mmp.results = ump.results;
                            return msg;
                        }
                    }
                }
            }
            return null;
        }

        private void UpdateDialogOnIncomingMessage(MessageBase msg)
        {
            if (msg?.Peer == null) return;
            var key = GetPeerKey(msg.Peer);
            bool isOut = msg is Message m && m.flags.HasFlag(Message.Flags.out_);
            bool isMentioned = !isOut && msg is Message mm && mm.flags.HasFlag(Message.Flags.mentioned);
            lock (_cacheLock)
            {
                if (isMentioned)
                    _unreadMentionsCount[key] = (_unreadMentionsCount.TryGetValue(key, out int mc) ? mc : 0) + 1;
                int dlgIdx = _dialogs.FindIndex(d => GetPeerKey(d.peer) == key);
                if (dlgIdx >= 0)
                {
                    var dlg = _dialogs[dlgIdx];
                    if (msg.ID >= dlg.top_message || (msg.ID < 0 && dlg.top_message <= 0))
                        dlg.top_message = msg.ID;
                    if (!isOut)
                    {
                        dlg.unread_count++;
                        if (dlgIdx > 0 && !dlg.flags.HasFlag(Dialog.Flags.pinned))
                        {
                            _dialogs.RemoveAt(dlgIdx);
                            int insertAt = _dialogs.TakeWhile(x => x.flags.HasFlag(Dialog.Flags.pinned)).Count();
                            _dialogs.Insert(insertAt, dlg);
                        }
                    }
                }
                else
                {
                    int insertAt = _dialogs.TakeWhile(x => x.flags.HasFlag(Dialog.Flags.pinned)).Count();
                    _dialogs.Insert(insertAt, new Dialog
                    {
                        peer = msg.Peer,
                        top_message = msg.ID,
                        unread_count = isOut ? 0 : 1
                    });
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
            if (ids != null)
            {
                foreach (var id in ids)
                    RemoveToastById(peerKey, id);
            }
        }

        private void RemoveMessagesFromNonChannelCache(int[] ids)
        {
            var toastRemoves = new List<(string group, int id)>();
            lock (_cacheLock)
            {
                foreach (var kv in _messagesByPeer)
                {
                    if (!kv.Key.StartsWith("ch:", StringComparison.Ordinal))
                    {
                        foreach (var id in ids) kv.Value.Remove(id);
                    }
                }
                if (ids != null)
                {
                    foreach (var id in ids)
                    {
                        if (_toastGroupByMsgId.TryGetValue(id, out var grp))
                        {
                            toastRemoves.Add((grp, id));
                            _toastGroupByMsgId.Remove(id);
                        }
                    }
                }
            }
            foreach (var tr in toastRemoves)
            {
                try { ToastNotificationManager.History.Remove((tr.id & 0x7FFFFFFF).ToString(CultureInfo.InvariantCulture), tr.group); } catch { }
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
            if (stillUnread <= 0)
                ClearToastsForPeer(peer);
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

        private static string ClampToastKey(string s)
        {
            if (string.IsNullOrEmpty(s)) return "tg";
            if (s.Length <= 16) return s;
            unchecked
            {
                uint h = 2166136261u;
                for (int i = 0; i < s.Length; i++)
                    h = (h ^ s[i]) * 16777619u;
                return "h" + h.ToString("X8", CultureInfo.InvariantCulture);
            }
        }

        private string GetOrCopyTileAvatarUri(IPeerInfo peerInfo)
        {
            if (peerInfo == null) return null;
            try
            {
                long photoId = PeerUiHelper.GetPhotoId(peerInfo);
                if (photoId == 0) return null;

                string fileName = string.Format(CultureInfo.InvariantCulture, "av_{0}_{1}.jpg", peerInfo.ID, photoId);
                string srcPath = Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "media_cache", fileName);
                if (!File.Exists(srcPath)) return null;

                string destDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "tile_avatars");
                Directory.CreateDirectory(destDir);
                string destPath = Path.Combine(destDir, fileName);
                if (!File.Exists(destPath))
                    File.Copy(srcPath, destPath, true);

                return "ms-appdata:///local/tile_avatars/" + fileName;
            }
            catch
            {
                return null;
            }
        }

        public void UpdateTileAndBadge()
        {
            if (!LiveTileEnabled) return;
            var elapsed = (DateTime.UtcNow - _lastTileUpdateUtc).TotalSeconds;
            if (elapsed < 2.0)
            {
                lock (_cacheLock)
                {
                    if (_tileFlushScheduled) return;
                    _tileFlushScheduled = true;
                }
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(2000).ConfigureAwait(false);
                    }
                    catch { }
                    lock (_cacheLock) _tileFlushScheduled = false;
                    UpdateTileAndBadgeImmediate();
                });
                return;
            }
            UpdateTileAndBadgeImmediate();
        }

        private void UpdateTileAndBadgeImmediate()
        {
            try
            {
                if (!LiveTileEnabled) return;
                _lastTileUpdateUtc = DateTime.UtcNow;

                int totalUnread = 0;
                var unreadSnapshots = new List<(Dialog dlg, IPeerInfo with, MessageBase topMsg, bool isMuted, DateTime date)>();

                lock (_cacheLock)
                {
                    foreach (var d in _dialogs)
                    {
                        if (d?.peer == null || d.unread_count <= 0) continue;

                        IPeerInfo with = d.peer is PeerUser pUser && _users.TryGetValue(pUser.user_id, out var usr) ? usr
                             : (d.peer is PeerChat pc && _chats.TryGetValue(pc.chat_id, out var ch) ? ch
                             : (d.peer is PeerChannel pch && _chats.TryGetValue(pch.channel_id, out var chn) ? chn : null));

                        MessageBase topMsg = null;
                        var key = GetPeerKey(d.peer);
                        if (_messagesByPeer.TryGetValue(key, out var map))
                            map.TryGetValue(d.top_message, out topMsg);

                        bool isMuted = IsPeerMuted(d.peer);
                        if (!isMuted)
                            totalUnread += d.unread_count;

                        DateTime dt = topMsg != null ? topMsg.Date : DateTime.MinValue;
                        unreadSnapshots.Add((d, with, topMsg, isMuted, dt));
                    }
                }

                var badgeUpdater = BadgeUpdateManager.CreateBadgeUpdaterForApplication();
                if (totalUnread > 0)
                {
                    var badgeXml = BadgeUpdateManager.GetTemplateContent(BadgeTemplateType.BadgeNumber);
                    var badgeElement = (XmlElement)badgeXml.SelectSingleNode("/badge");
                    if (badgeElement != null)
                    {
                        badgeElement.SetAttribute("value", totalUnread.ToString(CultureInfo.InvariantCulture));
                        badgeUpdater.Update(new BadgeNotification(badgeXml));
                    }
                }
                else
                {
                    badgeUpdater.Clear();
                }

                var tileUpdater = TileUpdateManager.CreateTileUpdaterForApplication();
                tileUpdater.EnableNotificationQueue(true);
                tileUpdater.Clear();

                if (unreadSnapshots.Count == 0)
                    return;

                var ordered = unreadSnapshots
                    .OrderBy(x => x.isMuted ? 1 : 0)
                    .ThenByDescending(x => x.date)
                    .Take(5)
                    .ToList();

                string largeRowsXml = BuildLargeTileDigestXml(ordered, totalUnread, unreadSnapshots.Count);
                string smallCount = totalUnread > 99 ? "99+" : totalUnread.ToString(CultureInfo.InvariantCulture);

                // Push oldest-to-newest so newest (index 0) is shown immediately first on Start screen.
                for (int i = ordered.Count - 1; i >= 0; i--)
                {
                    var entry = ordered[i];
                    var title = PeerUiHelper.GetTitle(entry.with, CurrentUserId);
                    var preview = FormatTileMessagePreview(entry.topMsg, entry.with);
                    if (string.IsNullOrWhiteSpace(preview)) preview = AppResources.Get("NewMessage", "New message");
                    var timeStr = entry.date != DateTime.MinValue ? PeerUiHelper.FormatShortTime(entry.date) : string.Empty;
                    var unreadLabel = AppResources.Format("TileUnreadFmt", "{0} unread", entry.dlg.unread_count);
                    var metaLine = string.IsNullOrEmpty(timeStr)
                        ? unreadLabel
                        : string.Format(CultureInfo.InvariantCulture, "{0} · {1}", timeStr, unreadLabel);
                    var avatarUri = GetOrCopyTileAvatarUri(entry.with);
                    if (string.IsNullOrEmpty(avatarUri) && entry.with != null)
                        _ = LoadProfilePhotoAsync(entry.with);

                    var wideGroup = !string.IsNullOrEmpty(avatarUri)
                        ? "<group>" +
                          "<subgroup hint-weight='24'><image src='" + EscapeXml(avatarUri) + "' hint-crop='circle' hint-removeMargin='true'/></subgroup>" +
                          "<subgroup>" +
                          "<text hint-style='base' hint-maxLines='1'>" + EscapeXml(title) + "</text>" +
                          "<text hint-style='caption' hint-wrap='true' hint-maxLines='2'>" + EscapeXml(preview) + "</text>" +
                          "<text hint-style='captionSubtle' hint-maxLines='1'>" + EscapeXml(metaLine) + "</text>" +
                          "</subgroup>" +
                          "</group>"
                        : "<text hint-style='subtitle' hint-maxLines='1'>" + EscapeXml(title) + "</text>" +
                          "<text hint-style='caption' hint-wrap='true' hint-maxLines='2'>" + EscapeXml(preview) + "</text>" +
                          "<text hint-style='captionSubtle' hint-maxLines='1'>" + EscapeXml(metaLine) + "</text>";

                    var xml =
                        "<tile><visual>" +
                        "<binding template='TileSmall' branding='none' hint-textStacking='center'>" +
                        "<text hint-style='subtitle' hint-align='center'>" + EscapeXml(smallCount) + "</text>" +
                        "</binding>" +
                        "<binding template='TileMedium' branding='nameAndLogo' hint-displayName='Telegram Messenger'>" +
                        "<text hint-style='body' hint-maxLines='1'>" + EscapeXml(title) + "</text>" +
                        "<text hint-style='caption' hint-wrap='true' hint-maxLines='3'>" + EscapeXml(preview) + "</text>" +
                        "</binding>" +
                        "<binding template='TileWide' branding='nameAndLogo' hint-displayName='Telegram Messenger'>" +
                        wideGroup +
                        "</binding>" +
                        "<binding template='TileLarge' branding='nameAndLogo' hint-displayName='Telegram Messenger'>" +
                        largeRowsXml +
                        "</binding>" +
                        "</visual></tile>";

                    var doc = new XmlDocument();
                    doc.LoadXml(xml);
                    var notif = new TileNotification(doc) { Tag = "t" + i };
                    tileUpdater.Update(notif);
                }
            }
            catch (Exception ex)
            {
                Log.Write("UpdateTileAndBadge warning: " + ex.Message);
            }
        }

        private string BuildLargeTileDigestXml(List<(Dialog dlg, IPeerInfo with, MessageBase topMsg, bool isMuted, DateTime date)> ordered, int totalUnread, int unreadChatsCount)
        {
            var sb = new System.Text.StringBuilder();
            int rows = Math.Min(4, ordered.Count);
            for (int r = 0; r < rows; r++)
            {
                var item = ordered[r];
                var title = PeerUiHelper.GetTitle(item.with, CurrentUserId);
                var preview = FormatTileMessagePreview(item.topMsg, item.with);
                if (string.IsNullOrWhiteSpace(preview)) preview = AppResources.Get("NewMessage", "New message");
                var avatarUri = GetOrCopyTileAvatarUri(item.with);

                sb.Append("<group>");
                if (!string.IsNullOrEmpty(avatarUri))
                {
                    sb.Append("<subgroup hint-weight='18'><image src='");
                    sb.Append(EscapeXml(avatarUri));
                    sb.Append("' hint-crop='circle' hint-removeMargin='true'/></subgroup>");
                }
                sb.Append("<subgroup>");
                sb.Append("<text hint-style='base' hint-maxLines='1'>");
                sb.Append(EscapeXml(title));
                sb.Append("</text>");
                sb.Append("<text hint-style='caption' hint-maxLines='1'>");
                sb.Append(EscapeXml(preview));
                sb.Append("</text>");
                sb.Append("</subgroup></group>");
            }

            sb.Append("<text hint-style='captionSubtle' hint-maxLines='1'>");
            sb.Append(EscapeXml(AppResources.Format("TileDigestFmt", "{0} unread in {1} chats", totalUnread, unreadChatsCount)));
            sb.Append("</text>");
            return sb.ToString();
        }

        private string FormatTileMessagePreview(MessageBase topMsg, IPeerInfo chatObj)
        {
            var body = FormatMessagePreviewResolved(topMsg);
            if (topMsg is Message m && m.From != null && PeerUiHelper.IsGroup(chatObj))
            {
                var senderObj = GetPeerObject(m.From);
                if (senderObj is User su && !string.IsNullOrEmpty(su.first_name))
                    return su.first_name + ": " + body;
            }
            return body;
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

        public void ClearToastsForPeer(Peer peer)
        {
            if (peer == null) return;
            try
            {
                ToastNotificationManager.History.RemoveGroup(ClampToastKey(GetPeerKey(peer)));
            }
            catch { }
        }

        public void RemoveToastById(string peerKey, int msgId)
        {
            if (msgId <= 0) return;
            try
            {
                string group = !string.IsNullOrEmpty(peerKey) ? ClampToastKey(peerKey) : null;
                lock (_cacheLock)
                {
                    if (string.IsNullOrEmpty(group))
                        _toastGroupByMsgId.TryGetValue(msgId, out group);
                    _toastGroupByMsgId.Remove(msgId);
                }
                if (!string.IsNullOrEmpty(group))
                    ToastNotificationManager.History.Remove((msgId & 0x7FFFFFFF).ToString(CultureInfo.InvariantCulture), group);
            }
            catch { }
        }

        public void DismissCallNotification(long callId)
        {
            try
            {
                ToastNotificationManager.History.Remove("call_" + callId.ToString(CultureInfo.InvariantCulture), "calls");
            }
            catch { }
        }

        public void DismissAllCallNotifications()
        {
            try
            {
                lock (_cacheLock) _activeCalls.Clear();
                ToastNotificationManager.History.RemoveGroup("calls");
            }
            catch { }
        }

        private void ShowIncomingCallToast(long callId, long accessHash, long callerId)
        {
            string title = "Telegram Messenger";
            string body = AppResources.Get("IncomingCall", "Incoming Telegram call");
            var peerKey = "u:" + callerId.ToString(CultureInfo.InvariantCulture);
            try
            {
                var caller = callerId != 0 ? GetUser(callerId) : null;
                title = caller != null ? PeerUiHelper.GetTitle(caller, CurrentUserId) : "Telegram Messenger";

                var avatarUri = GetOrCopyTileAvatarUri(caller);
                var imgXml = !string.IsNullOrEmpty(avatarUri)
                    ? "<image placement='appLogoOverride' hint-crop='circle' src='" + EscapeXml(avatarUri) + "'/>"
                    : string.Empty;

                var answerText = AppResources.Get("AnswerCall", "Answer");
                var declineText = AppResources.Get("DeclineCall", "Decline");
                bool supportsCustomAudio = true;
                try { supportsCustomAudio = ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 2); } catch { supportsCustomAudio = false; }
                var audioXml = !SoundsEnabled
                    ? "<audio silent='true'/>"
                    : (supportsCustomAudio
                        ? "<audio src='ms-appx:///Assets/Sounds/voip_call.mp3' loop='true'/>"
                        : "<audio src='ms-winsoundevent:Notification.Looping.Call' loop='true'/>");

                var callArgs = "callId=" + callId.ToString(CultureInfo.InvariantCulture) + "&amp;accessHash=" + accessHash.ToString(CultureInfo.InvariantCulture) + "&amp;peer=" + EscapeXml(peerKey);
                var xml =
                    "<toast scenario='incomingCall' duration='long' launch='action=call_open&amp;" + callArgs + "'>" +
                    "<visual><binding template='ToastGeneric'>" +
                    imgXml +
                    "<text>" + EscapeXml(title) + "</text>" +
                    "<text>" + EscapeXml(body) + "</text>" +
                    "</binding></visual>" +
                    audioXml +
                    "<actions>" +
                    "<action content='" + EscapeXml(answerText) + "' arguments='action=call_answer&amp;" + callArgs + "' activationType='foreground'/>" +
                    "<action content='" + EscapeXml(declineText) + "' arguments='action=call_decline&amp;" + callArgs + "' activationType='background'/>" +
                    "</actions>" +
                    "</toast>";

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var toast = new ToastNotification(doc)
                {
                    Group = "calls",
                    Tag = "call_" + callId.ToString(CultureInfo.InvariantCulture),
                    SuppressPopup = false
                };
                TrySetToastHighPriority(toast);
                ToastNotificationManager.CreateToastNotifier().Show(toast);
                VibrateNotification(420, ignoreCooldown: true);

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(50000).ConfigureAwait(false);
                        bool stillActive;
                        lock (_cacheLock) stillActive = _activeCalls.Remove(callId);
                        if (stillActive)
                            DismissCallNotification(callId);
                    }
                    catch { }
                });
            }
            catch (Exception ex)
            {
                Log.Write("ShowIncomingCallToast warning: " + ex.Message);
                VibrateNotification(420, ignoreCooldown: true);
            }
        }

        private void ShowToastForMessage(Message msg, bool suppressPopup = false)
        {
            var chatPeer = msg?.Peer;
            if (chatPeer == null) return;
            var peerKey = GetPeerKey(chatPeer);
            string title = "Telegram Messenger";
            string body = AppResources.Get("NewMessage", "New message");
            string toastGroup = ClampToastKey(peerKey);

            try
            {
                var chatObj = GetPeerObject(chatPeer);
                title = chatObj != null ? PeerUiHelper.GetTitle(chatObj, CurrentUserId) : "Telegram Messenger";
                body = ShowNotificationPreview
                    ? FormatMessagePreviewResolved(msg)
                    : AppResources.Get("NewMessage", "New message");
                if (string.IsNullOrWhiteSpace(body))
                    body = AppResources.Get("NewMessage", "New message");

                if (ShowNotificationPreview && PeerUiHelper.IsGroup(chatObj) && msg.from_id != null)
                {
                    var senderObj = GetPeerObject(msg.from_id);
                    if (senderObj is User su && !string.IsNullOrEmpty(su.first_name))
                        body = su.first_name + ": " + body;
                }

                var avatarUri = GetOrCopyTileAvatarUri(chatObj ?? GetPeerObject(msg.from_id));
                var imgXml = !string.IsNullOrEmpty(avatarUri)
                    ? "<image placement='appLogoOverride' hint-crop='circle' src='" + EscapeXml(avatarUri) + "'/>"
                    : string.Empty;

                bool canReply = PeerUiHelper.CanSendMessages(chatObj, chatPeer);
                var replyPh = AppResources.Get("YourMessage", "Reply...");
                var replyLabel = AppResources.Get("Send", "Send");
                var markReadLabel = AppResources.Get("MarkAsReadAction", "Mark as read");
                var muteLabel = AppResources.Get("Mute", "Mute");
                string actionsXml;
                if (canReply)
                {
                    actionsXml = "<actions>" +
                      "<input id='tbReply' type='text' placeHolderContent='" + EscapeXml(replyPh) + "'/>" +
                      "<action content='" + EscapeXml(replyLabel) + "' arguments='action=reply&amp;peer=" + EscapeXml(peerKey) + "&amp;msgId=" + msg.id.ToString(CultureInfo.InvariantCulture) + "' activationType='background' hint-inputId='tbReply'/>" +
                      "<action content='" + EscapeXml(markReadLabel) + "' arguments='action=markread&amp;peer=" + EscapeXml(peerKey) + "&amp;msgId=" + msg.id.ToString(CultureInfo.InvariantCulture) + "' activationType='background'/>" +
                      "<action content='" + EscapeXml(muteLabel) + "' arguments='action=mute&amp;peer=" + EscapeXml(peerKey) + "' activationType='background'/>" +
                      "</actions>";
                }
                else
                {
                    actionsXml = "<actions>" +
                      "<action content='" + EscapeXml(markReadLabel) + "' arguments='action=markread&amp;peer=" + EscapeXml(peerKey) + "&amp;msgId=" + msg.id.ToString(CultureInfo.InvariantCulture) + "' activationType='background'/>" +
                      "<action content='" + EscapeXml(muteLabel) + "' arguments='action=mute&amp;peer=" + EscapeXml(peerKey) + "' activationType='background'/>" +
                      "</actions>";
                }

                bool supportsCustomAudio = true;
                try { supportsCustomAudio = ApiInformation.IsApiContractPresent("Windows.Foundation.UniversalApiContract", 2); } catch { supportsCustomAudio = false; }

                string toastAudioXml;
                if (!SoundsEnabled || msg.flags.HasFlag(Message.Flags.silent))
                    toastAudioXml = "<audio silent='true'/>";
                else if (string.Equals(NotificationSoundFile, "System", StringComparison.OrdinalIgnoreCase) || !supportsCustomAudio)
                    toastAudioXml = "<audio src='ms-winsoundevent:Notification.IM'/>";
                else
                    toastAudioXml = "<audio src='ms-appx:///Assets/Sounds/" + EscapeXml(NotificationSoundFile) + "'/>";

                string wakeAttr = (WakeScreenOnPush && !suppressPopup && !msg.flags.HasFlag(Message.Flags.silent))
                    ? " scenario='reminder'"
                    : string.Empty;

                var xml =
                    "<toast" + wakeAttr + " launch='action=open&amp;peer=" + EscapeXml(peerKey) + "'>" +
                    "<visual><binding template='ToastGeneric'>" +
                    imgXml +
                    "<text>" + EscapeXml(title) + "</text>" +
                    "<text>" + EscapeXml(body) + "</text>" +
                    "</binding></visual>" +
                    toastAudioXml +
                    actionsXml +
                    "</toast>";

                lock (_cacheLock)
                {
                    if (_toastGroupByMsgId.Count > 500) _toastGroupByMsgId.Clear();
                    _toastGroupByMsgId[msg.id] = toastGroup;
                }

                var doc = new XmlDocument();
                doc.LoadXml(xml);
                var toast = new ToastNotification(doc)
                {
                    Group = toastGroup,
                    Tag = (msg.id & 0x7FFFFFFF).ToString(CultureInfo.InvariantCulture),
                    SuppressPopup = suppressPopup
                };
                TrySetToastHighPriority(toast);
                ToastNotificationManager.CreateToastNotifier().Show(toast);
            }
            catch (Exception ex)
            {
                Log.Write("ShowToastForMessage warning: " + ex.Message);
                try
                {
                    string wakeAttr = (WakeScreenOnPush && !suppressPopup && !msg.flags.HasFlag(Message.Flags.silent))
                        ? " scenario='reminder'"
                        : string.Empty;
                    var fallbackXml =
                        "<toast" + wakeAttr + " launch='action=open&amp;peer=" + EscapeXml(peerKey) + "'>" +
                        "<visual><binding template='ToastGeneric'>" +
                        "<text>" + EscapeXml(title ?? "Telegram Messenger") + "</text>" +
                        "<text>" + EscapeXml(body ?? "New message") + "</text>" +
                        "</binding></visual>" +
                        (SoundsEnabled ? "<audio src='ms-winsoundevent:Notification.IM'/>" : "<audio silent='true'/>") +
                        "</toast>";
                    var fdoc = new XmlDocument();
                    fdoc.LoadXml(fallbackXml);
                    var ftoast = new ToastNotification(fdoc)
                    {
                        Group = toastGroup,
                        Tag = (msg.id & 0x7FFFFFFF).ToString(CultureInfo.InvariantCulture),
                        SuppressPopup = suppressPopup
                    };
                    TrySetToastHighPriority(ftoast);
                    ToastNotificationManager.CreateToastNotifier().Show(ftoast);
                }
                catch { }
            }
        }

        private static readonly bool HasToastPriorityApi =
            ApiInformation.IsPropertyPresent("Windows.UI.Notifications.ToastNotification", "Priority");

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void TrySetToastHighPriority(ToastNotification toast)
        {
            if (!HasToastPriorityApi || toast == null) return;
            try { toast.Priority = ToastNotificationPriority.High; } catch { }
        }

        private static string EscapeXml(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&apos;");
        }
    }
}
