using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;
using Windows.Data.Xml.Dom;
using Windows.Storage;
using Windows.UI.Notifications;
using Windows.UI.Xaml.Media.Imaging;
using Telegram.Api;
using Telegram.Api.Aggregator;
using Telegram.Api.Helpers;
using Telegram.Api.Services;
using Telegram.Api.Services.Cache;
using Telegram.Api.Services.Cache.EventArgs;
using Telegram.Api.Services.Connection;
using Telegram.Api.Services.DeviceInfo;
using Telegram.Api.Services.FileManager;
using Telegram.Api.Services.Updates;
using Telegram.Api.TL;
using Telegram.Api.Transport;
using Telegram.Logs;
using TelegramClient.UWP.Resources;

namespace TelegramClient.UWP.Services
{
    public class TelegramAppService :
        IHandle<TLMessageBase>,
        IHandle<TopMessageUpdatedEventArgs>,
        IHandle<DialogAddedEventArgs>,
        IHandle<DownloadableItem>,
        IHandle<UploadableItem>
    {
        private static readonly Lazy<TelegramAppService> _lazy = new Lazy<TelegramAppService>(() => new TelegramAppService());
        public static TelegramAppService Instance { get { return _lazy.Value; } }

        private readonly object _initLock = new object();
        private bool _started;

        public ITelegramEventAggregator EventAggregator { get; private set; }
        public InMemoryCacheService CacheService { get; private set; }
        public UpdatesService UpdatesService { get; private set; }
        public TransportService TransportService { get; private set; }
        public ConnectionService ConnectionService { get; private set; }
        public MTProtoService MTProtoService { get; private set; }
        public FileManager FileManager { get; private set; }
        public UploadFileManager UploadFileManager { get; private set; }

        public bool IsInitialized { get; private set; }
        public string ConnectionStateText { get; private set; } = AppResources.Get("Connecting", "Connecting...");
        public string DetectedCountryCode { get; private set; }

        // Auth flow transient state
        public string PendingPhoneNumber { get; set; }
        public string PendingPhoneNumberDisplay { get; set; }
        public string PendingPhoneCodeHash { get; set; }
        public TLSentCodeBase PendingSentCode { get; set; }
        public TLPasswordBase PendingPassword { get; set; }

        // Navigation target peer
        public TLPeerBase SelectedPeer { get; set; }
        public TLObject SelectedWith { get; set; }

        public event EventHandler<string> ConnectionStateChanged;
        public event EventHandler DialogsUpdated;
        public event EventHandler<TLMessageBase> MessageReceived;
        public event EventHandler<UploadableItem> FileUploaded;

        private TelegramAppService()
        {
        }

        public bool IsAuthorized
        {
            get { return SettingsHelper.GetValue<bool>(Constants.IsAuthorizedKey); }
        }

        public int CurrentUserId
        {
            get
            {
                var id = SettingsHelper.GetValue<int>("CurrentUserId");
                if (id == 0 && MTProtoService != null && MTProtoService.CurrentUserId != null)
                {
                    id = MTProtoService.CurrentUserId.Value;
                }
                return id;
            }
            set
            {
                SettingsHelper.SetValue("CurrentUserId", value);
                if (MTProtoService != null)
                {
                    MTProtoService.CurrentUserId = new TLInt(value);
                }
            }
        }

        public string AppThemePreference
        {
            get { return SettingsHelper.GetValue<string>("AppTheme") ?? "System"; }
            set { SettingsHelper.SetValue("AppTheme", value ?? "System"); }
        }

        public bool NotificationsEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("NotificationsEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set { SettingsHelper.SetValue("NotificationsEnabled", value); }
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
                if (!value)
                {
                    ClearTileAndBadge();
                }
            }
        }

        public bool SoundsEnabled
        {
            get
            {
                var obj = SettingsHelper.GetValue("SoundsEnabled");
                return obj == null || Convert.ToBoolean(obj, CultureInfo.InvariantCulture);
            }
            set { SettingsHelper.SetValue("SoundsEnabled", value); }
        }

        public string LanguageOverride
        {
            get { return SettingsHelper.GetValue<string>("LanguageOverride") ?? string.Empty; }
            set { SettingsHelper.SetValue("LanguageOverride", value ?? string.Empty); }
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
                Log.Write("TelegramAppService.EnsureStarted initializing pure-C# Telegram.Api stack");

                var langCode = !string.IsNullOrEmpty(LanguageOverride)
                    ? LanguageOverride.Split('-')[0]
                    : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

                var deviceInfo = new DeviceInfoService(
                    "Windows 10 Mobile",
                    "3.5.0",
                    "10.0.10240.0",
                    false,
                    "TelegramClient.UWP",
                    0);

                EventAggregator = new TelegramEventAggregator();
                CacheService = new InMemoryCacheService(EventAggregator);
                UpdatesService = new UpdatesService(CacheService, EventAggregator);
                TransportService = new TransportService();
                ConnectionService = new ConnectionService(deviceInfo);
                var publicConfigService = new MockupPublicConfigService();

                MTProtoService = new MTProtoService(
                    deviceInfo,
                    UpdatesService,
                    CacheService,
                    TransportService,
                    ConnectionService,
                    publicConfigService);

                FileManager = new FileManager(EventAggregator, MTProtoService);
                UploadFileManager = new UploadFileManager(EventAggregator, MTProtoService);

                var uid = SettingsHelper.GetValue<int>("CurrentUserId");
                if (uid != 0)
                {
                    MTProtoService.CurrentUserId = new TLInt(uid);
                    var currentUser = CacheService.GetUser(new TLInt(uid));
                    if (currentUser != null)
                    {
                        UpdatesService.CurrentUser = currentUser;
                    }
                }

                if (IsAuthorized)
                {
                    CacheService.Init();
                }

                EventAggregator.Subscribe(this);

                TransportService.TransportConnecting += (s, e) => SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                TransportService.TransportConnected += (s, e) => SetConnectionState(AppResources.Get("Connected", "Connected"));
                TransportService.ConnectionLost += (s, e) => SetConnectionState(AppResources.Get("WaitingForNetwork", "Waiting for network..."));

                MTProtoService.GotUserCountry += (s, e) =>
                {
                    if (e != null && !string.IsNullOrEmpty(e.Country))
                    {
                        DetectedCountryCode = e.Country;
                    }
                };

                MTProtoService.Initialized += (s, e) =>
                {
                    IsInitialized = true;
                    Log.Write("MTProtoService.Initialized fired");
                    SetConnectionState(string.Empty);

                    if (IsAuthorized && CurrentUserId != 0)
                    {
                        MTProtoService.SetInitState();
                    }
                };

                MTProtoService.InitializationFailed += (s, e) =>
                {
                    IsInitialized = false;
                    Log.Write("MTProtoService.InitializationFailed fired");
                    SetConnectionState(AppResources.Get("WaitingForNetwork", "Waiting for network..."));
                };

                MTProtoService.AuthorizationRequired += (s, e) =>
                {
                    Log.Write("MTProtoService.AuthorizationRequired: " + (e != null ? e.MethodName : ""));
                };

                SetConnectionState(AppResources.Get("Connecting", "Connecting..."));
                MTProtoService.StartInitialize();

                // Ensure init happens even if StartInitialize was deferred
                Execute.BeginOnThreadPool(() =>
                {
                    if (!IsInitialized && MTProtoService != null)
                    {
                        MTProtoService.Initialize();
                    }
                });
            }
            catch (Exception ex)
            {
                Log.Write("TelegramAppService.EnsureStarted exception: " + ex);
            }
        }

        private void SetConnectionState(string text)
        {
            ConnectionStateText = text ?? string.Empty;
            Execute.BeginOnUIThread(() =>
            {
                var h = ConnectionStateChanged;
                if (h != null) h(this, ConnectionStateText);
            });
        }

        public void CompleteSignIn(TLAuthorization auth)
        {
            if (auth != null && auth.User != null)
            {
                CacheService.SyncUser(auth.User, _ => { });
                UpdatesService.CurrentUser = auth.User;
                CurrentUserId = auth.User.Index;
            }
            SettingsHelper.SetValue(Constants.IsAuthorizedKey, true);
            CacheService.Init();
            MTProtoService.SetInitState();
        }

        public Task<TLProxyConfigBase> GetProxyConfigAsync()
        {
            return Task.FromResult(TransportService != null ? TransportService.GetProxyConfig() : TLProxyConfigBase.Empty);
        }

        public void SetSocks5Proxy(bool enabled, string host, int port, string username, string password)
        {
            if (TransportService == null) return;
            if (!enabled || string.IsNullOrWhiteSpace(host) || port <= 0)
            {
                TransportService.SetProxyConfig(TLProxyConfigBase.Empty);
                return;
            }

            var proxy = new TLSocks5Proxy
            {
                Server = new TLString(host.Trim()),
                Port = new TLInt(port),
                Username = new TLString(username ?? string.Empty),
                Password = new TLString(password ?? string.Empty)
            };
            var cfg = new TLProxyConfig76
            {
                CustomFlags = new TLLong(0),
                IsEnabled = TLBool.True,
                SelectedIndex = new TLInt(0),
                UseForCalls = TLBool.False,
                Items = new TLVector<TLProxyBase> { proxy }
            };
            TransportService.SetProxyConfig(cfg);
            if (MTProtoService != null)
            {
                MTProtoService.ClearHistory("ProxyChanged", true);
            }
        }

        public Task<TLSentCodeBase> SendCodeAsync(string phoneNumber)
        {
            var tcs = new TaskCompletionSource<TLSentCodeBase>();
            MTProtoService.SendCodeAsync(
                new TLString(phoneNumber),
                null,
                result => tcs.TrySetResult(result),
                attempt => Log.Write("SendCode attempt failed #" + attempt),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLSentCodeBase> ResendCodeAsync(string phoneNumber, string phoneCodeHash)
        {
            var tcs = new TaskCompletionSource<TLSentCodeBase>();
            MTProtoService.ResendCodeAsync(
                new TLString(phoneNumber),
                new TLString(phoneCodeHash),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLAuthorization> SignInAsync(string phoneNumber, string phoneCodeHash, string code)
        {
            var tcs = new TaskCompletionSource<TLAuthorization>();
            MTProtoService.SignInAsync(
                new TLString(phoneNumber),
                new TLString(phoneCodeHash),
                new TLString(code),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLAuthorization> SignUpAsync(string phoneNumber, string phoneCodeHash, string code, string firstName, string lastName)
        {
            var tcs = new TaskCompletionSource<TLAuthorization>();
            MTProtoService.SignUpAsync(
                new TLString(phoneNumber),
                new TLString(phoneCodeHash),
                new TLString(code),
                new TLString(firstName),
                new TLString(lastName ?? string.Empty),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLPasswordBase> GetPasswordAsync()
        {
            var tcs = new TaskCompletionSource<TLPasswordBase>();
            MTProtoService.GetPasswordAsync(
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLAuthorization> CheckPasswordAsync(TLInputCheckPasswordBase check)
        {
            var tcs = new TaskCompletionSource<TLAuthorization>();
            MTProtoService.CheckPasswordAsync(
                check,
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLDialogsBase> GetDialogsAsync(int offsetDate = 0, int offsetId = 0, int limit = 40)
        {
            var tcs = new TaskCompletionSource<TLDialogsBase>();
            MTProtoService.GetDialogsAsync(
                Stopwatch.StartNew(),
                new TLInt(offsetDate),
                new TLInt(offsetId),
                new TLInputPeerEmpty(),
                new TLInt(limit),
                new TLInt(0),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLMessagesBase> GetHistoryAsync(TLPeerBase peer, int offsetId = 0, int limit = 40)
        {
            var tcs = new TaskCompletionSource<TLMessagesBase>();
            var inputPeer = ToInputPeer(peer);
            MTProtoService.GetHistoryAsync(
                Stopwatch.StartNew(),
                inputPeer,
                peer,
                true,
                new TLInt(0),
                new TLInt(offsetId),
                new TLInt(offsetId),
                new TLInt(limit),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLMessageCommon> SendTextMessageAsync(TLPeerBase peer, string text, TLInt replyToMsgId = null)
        {
            var tcs = new TaskCompletionSource<TLMessageCommon>();
            var date = TLUtils.DateToUniversalTimeTLInt(MTProtoService.ClientTicksDelta, DateTime.Now);
            var msg = new TLMessage73
            {
                Flags = new TLInt(0),
                Id = new TLInt(0),
                FromId = new TLInt(CurrentUserId),
                ToId = peer,
                Out = TLBool.True,
                Unread = TLBool.True,
                Date = date,
                Message = new TLString(text ?? string.Empty),
                Media = new TLMessageMediaEmpty(),
                RandomId = TLLong.Random(),
                Status = MessageStatus.Sending,
                ReplyToMsgId = replyToMsgId
            };

            if (replyToMsgId != null && replyToMsgId.Value != 0)
            {
                msg.SetReply();
            }

            if (peer is TLPeerChannel)
            {
                var ch = CacheService.GetChat(peer.Id) as TLChannel;
                if (ch != null && !ch.IsMegaGroup)
                {
                    msg.IsChannelMessage = true;
                }
            }

            CacheService.SyncSendingMessage(msg, null, _ =>
            {
                MTProtoService.SendMessageAsync(
                    msg,
                    result => tcs.TrySetResult(result),
                    null,
                    error => tcs.TrySetException(new RpcErrorException(error)));
            });

            return tcs.Task;
        }

        public async Task<TLUpdatesBase> SendPhotoAsync(TLPeerBase peer, byte[] photoBytes, string caption, TLInt replyToMsgId = null)
        {
            var fileId = TLLong.Random();
            var tcsUpload = new TaskCompletionSource<UploadableItem>();
            var date = TLUtils.DateToUniversalTimeTLInt(MTProtoService.ClientTicksDelta, DateTime.Now);
            var msg = new TLMessage73
            {
                Flags = new TLInt(0),
                Id = new TLInt(0),
                FromId = new TLInt(CurrentUserId),
                ToId = peer,
                Out = TLBool.True,
                Unread = TLBool.True,
                Date = date,
                Message = new TLString(caption ?? string.Empty),
                Media = new TLMessageMediaEmpty(),
                RandomId = TLLong.Random(),
                Status = MessageStatus.Sending,
                ReplyToMsgId = replyToMsgId
            };

            if (replyToMsgId != null && replyToMsgId.Value != 0)
            {
                msg.SetReply();
            }

            EventHandler<UploadableItem> handler = null;
            handler = (s, uploaded) =>
            {
                if (uploaded != null && uploaded.FileId != null && uploaded.FileId.Value == fileId.Value)
                {
                    FileUploaded -= handler;
                    tcsUpload.TrySetResult(uploaded);
                }
            };
            FileUploaded += handler;

            UploadFileManager.UploadFile(fileId, msg, photoBytes);

            var completedUpload = await tcsUpload.Task;
            var uploadedPhoto = new TLInputMediaUploadedPhoto75
            {
                Flags = new TLInt(0),
                MD5Hash = new byte[0],
                File = new TLInputFile
                {
                    Id = completedUpload.FileId,
                    MD5Checksum = TLString.Empty,
                    Name = new TLString("photo.jpg"),
                    Parts = new TLInt(completedUpload.Parts.Count)
                },
                Caption = new TLString(caption ?? string.Empty),
                Stickers = null,
                TTLSeconds = null
            };
            if (!string.IsNullOrEmpty(caption))
            {
                msg.Message = new TLString(caption);
            }

            var tcsSend = new TaskCompletionSource<TLUpdatesBase>();
            MTProtoService.SendMediaAsync(
                ToInputPeer(peer),
                uploadedPhoto,
                msg,
                result => tcsSend.TrySetResult(result),
                error => tcsSend.TrySetException(new RpcErrorException(error)));
            return await tcsSend.Task;
        }

        public void ReadHistoryAsync(TLPeerBase peer, int maxId)
        {
            if (maxId <= 0 || peer == null) return;
            if (peer is TLPeerChannel)
            {
                var ch = CacheService.GetChat(peer.Id) as TLChannel;
                if (ch != null)
                {
                    MTProtoService.ReadHistoryAsync(ch, new TLInt(maxId), _ => { }, _ => { });
                    return;
                }
            }
            MTProtoService.ReadHistoryAsync(ToInputPeer(peer), new TLInt(maxId), new TLInt(0), _ => { }, _ => { });
        }

        public Task<bool> DeleteMessagesAsync(TLPeerBase peer, int messageId, bool revoke = true)
        {
            var tcs = new TaskCompletionSource<bool>();
            var ids = new TLVector<TLInt> { new TLInt(messageId) };
            if (peer is TLPeerChannel)
            {
                var ch = CacheService.GetChat(peer.Id) as TLChannel;
                if (ch != null)
                {
                    MTProtoService.DeleteMessagesAsync(ch.ToInputChannel(), ids, _ => tcs.TrySetResult(true), e => tcs.TrySetException(new RpcErrorException(e)));
                    return tcs.Task;
                }
            }
            MTProtoService.DeleteMessagesAsync(revoke, ids, _ => tcs.TrySetResult(true), e => tcs.TrySetException(new RpcErrorException(e)));
            return tcs.Task;
        }

        public Task<bool> SetMutePeerAsync(TLPeerBase peer, bool mute)
        {
            var tcs = new TaskCompletionSource<bool>();
            var settings = new TLInputPeerNotifySettings78
            {
                Flags = new TLInt(0),
                MuteUntil = new TLInt(mute ? int.MaxValue : 0),
                Silent = new TLBool(mute),
                ShowPreviews = TLBool.True
            };
            MTProtoService.UpdateNotifySettingsAsync(
                new TLInputNotifyPeer { Peer = ToInputPeer(peer) },
                settings,
                _ => tcs.TrySetResult(true),
                e => tcs.TrySetException(new RpcErrorException(e)));
            return tcs.Task;
        }

        public Task<TLContactsBase> GetContactsAsync()
        {
            var tcs = new TaskCompletionSource<TLContactsBase>();
            MTProtoService.GetContactsAsync(
                new TLInt(0),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLContactsFoundBase> SearchGlobalAsync(string query, int limit = 25)
        {
            var tcs = new TaskCompletionSource<TLContactsFoundBase>();
            MTProtoService.SearchAsync(
                new TLString(query ?? string.Empty),
                new TLInt(limit),
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task<TLAccountAuthorizations> GetAuthorizationsAsync()
        {
            var tcs = new TaskCompletionSource<TLAccountAuthorizations>();
            MTProtoService.GetAuthorizationsAsync(
                result => tcs.TrySetResult(result),
                error => tcs.TrySetException(new RpcErrorException(error)));
            return tcs.Task;
        }

        public Task LogOutAsync()
        {
            var tcs = new TaskCompletionSource<bool>();
            MTProtoService.LogOutAsync(
                _ =>
                {
                    ClearLocalSession();
                    tcs.TrySetResult(true);
                },
                _ =>
                {
                    ClearLocalSession();
                    tcs.TrySetResult(true);
                });
            return tcs.Task;
        }

        private void ClearLocalSession()
        {
            try { CacheService.ClearAsync(); } catch { }
            SettingsHelper.SetValue(Constants.IsAuthorizedKey, false);
            SettingsHelper.SetValue("CurrentUserId", 0);
            ClearTileAndBadge();
        }

        public TLInputPeerBase ToInputPeer(TLPeerBase peer)
        {
            if (peer == null) return new TLInputPeerEmpty();
            if (peer is TLPeerUser)
            {
                var u = CacheService.GetUser(peer.Id);
                return u != null ? u.ToInputPeer() : (TLInputPeerBase)new TLInputPeerUser { UserId = peer.Id, AccessHash = new TLLong(0) };
            }
            if (peer is TLPeerChat)
            {
                return new TLInputPeerChat { ChatId = peer.Id };
            }
            if (peer is TLPeerChannel)
            {
                var c = CacheService.GetChat(peer.Id) as TLChannel;
                return c != null ? c.ToInputPeer() : (TLInputPeerBase)new TLInputPeerChannel { ChannelId = peer.Id, AccessHash = new TLLong(0) };
            }
            return new TLInputPeerEmpty();
        }

        public Task<BitmapImage> LoadPhotoAsync(TLFileLocation location, int fileSize = 0)
        {
            if (location == null) return Task.FromResult<BitmapImage>(null);

            var fileName = location.ToInputFileLocation().GetFileName(string.Empty, ".jpg");
            var fullPath = Path.Combine(ApplicationData.Current.LocalFolder.Path, fileName);
            if (File.Exists(fullPath))
            {
                return CreateBitmapFromFileAsync(fullPath);
            }

            var tcs = new TaskCompletionSource<BitmapImage>();
            FileManager.DownloadFile(location, location, new TLInt(fileSize), async _ =>
            {
                try
                {
                    if (File.Exists(fullPath))
                    {
                        var bmp = await CreateBitmapFromFileAsync(fullPath);
                        tcs.TrySetResult(bmp);
                        return;
                    }
                }
                catch { }
                tcs.TrySetResult(null);
            });
            return tcs.Task;
        }

        private Task<BitmapImage> CreateBitmapFromFileAsync(string fullPath)
        {
            var tcs = new TaskCompletionSource<BitmapImage>();
            Execute.BeginOnUIThread(async () =>
            {
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(fullPath);
                    using (var stream = await file.OpenReadAsync())
                    {
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(stream);
                        tcs.TrySetResult(bmp);
                        return;
                    }
                }
                catch { }
                tcs.TrySetResult(null);
            });
            return tcs.Task;
        }

        public void Handle(TLMessageBase message)
        {
            Execute.BeginOnUIThread(() =>
            {
                var h = MessageReceived;
                if (h != null) h(this, message);
            });
        }

        public void Handle(TopMessageUpdatedEventArgs e)
        {
            Execute.BeginOnUIThread(() =>
            {
                var h = DialogsUpdated;
                if (h != null) h(this, EventArgs.Empty);

                var msg = e != null ? e.Message as TLMessageCommon : null;
                if (msg != null && (msg.Out == null || !msg.Out.Value) && msg.FromId != null && msg.FromId.Value != CurrentUserId)
                {
                    if (NotificationsEnabled)
                    {
                        ShowToastForMessage(msg);
                    }
                    UpdateTileAndBadge();
                }
            });
        }

        public void Handle(DialogAddedEventArgs e)
        {
            Execute.BeginOnUIThread(() =>
            {
                var h = DialogsUpdated;
                if (h != null) h(this, EventArgs.Empty);
                UpdateTileAndBadge();
            });
        }

        public void Handle(DownloadableItem item)
        {
        }

        public void Handle(UploadableItem item)
        {
            var h = FileUploaded;
            if (h != null) h(this, item);
        }

        public void UpdateTileAndBadge()
        {
            try
            {
                if (!LiveTileEnabled || CacheService == null) return;
                var dialogs = CacheService.GetDialogs();
                int totalUnread = 0;
                TLDialog latestUnread = null;
                if (dialogs != null)
                {
                    foreach (var d in dialogs.OfType<TLDialog>())
                    {
                        var c = d.UnreadCount != null ? d.UnreadCount.Value : 0;
                        if (c > 0)
                        {
                            totalUnread += c;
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
                    var title = Models.PeerUiHelper.GetTitle(latestUnread.With, CurrentUserId);
                    var preview = Models.PeerUiHelper.FormatMessagePreview(latestUnread.TopMessage);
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

        private void ShowToastForMessage(TLMessageCommon msg)
        {
            try
            {
                var sender = msg.From != null ? Models.PeerUiHelper.GetTitle(msg.From, CurrentUserId) : "Telegram";
                var body = Models.PeerUiHelper.FormatMessagePreview(msg);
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

    public class RpcErrorException : Exception
    {
        public TLRPCError Error { get; private set; }

        public string ErrorMessageText
        {
            get { return Error != null && Error.Message != null ? Error.Message.ToString() : "RPC Error"; }
        }

        public RpcErrorException(TLRPCError error)
            : base(error != null ? error.ToString() : "RPC Error")
        {
            Error = error;
        }
    }
}
