using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Threading.Tasks;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.Background;
using Windows.ApplicationModel.ExtendedExecution;
using Windows.Foundation;
using Windows.Foundation.Metadata;
using Windows.Globalization;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using TelegramClient.UWP.Controls;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using TelegramClient.UWP.Views;
using TL;

namespace TelegramClient.UWP
{
    sealed partial class App : Application
    {
        public static Func<bool> ActivePageBackHandler { get; set; }
        public static event EventHandler VisibleBoundsUpdated;

        private ExtendedExecutionSession _bgSession;
        private bool _memoryWatcherHooked;
        private bool _bgRequested;
        private bool _soundHooked;
        private bool _toneHooked;
        private bool _visibilityHooked;
        private Grid _rootHost;
        private Frame _rootFrame;
        private MediaElement _soundPlayer;
        private IRandomAccessStream _activeSoundStream;
        private MediaElement _tonePlayer;
        private IRandomAccessStream _activeToneStream;
        private MediaElement _ttsPlayer;
        private IRandomAccessStream _activeTtsStream;
        private MessageEffectOverlayControl _effectOverlay;
        private PasscodeOverlayControl _passcodeOverlay;
        private CallOverlayControl _callOverlay;
        private MiniMusicPlayerControl _miniMusicPlayer;
        private DateTime _lastHiddenUtc;

        public static MiniMusicPlayerControl MusicPlayer => (Current as App)?._miniMusicPlayer;
        public static Frame RootFrame => (Current as App)?._rootFrame ?? (Window.Current?.Content as Frame);

        public App()
        {
            InitializeComponent();
            Suspending += OnSuspending;
            Resuming += OnResuming;
            UnhandledException += OnUnhandledException;

            try
            {
                var themePref = TelegramAppService.Instance.AppThemePreference;
                if (string.Equals(themePref, "Light", StringComparison.OrdinalIgnoreCase))
                {
                    RequestedTheme = ApplicationTheme.Light;
                }
                else if (string.Equals(themePref, "Dark", StringComparison.OrdinalIgnoreCase))
                {
                    RequestedTheme = ApplicationTheme.Dark;
                }
            }
            catch { }
        }

        private Frame EnsureInitializedShellFrame(bool useSplashBridgeBackground)
        {
            Execute.UIDispatcher = Window.Current.Dispatcher;
            Execute.IsForegroundApp = true;

            try
            {
                var lang = TelegramAppService.Instance.LanguageOverride;
#if TELEGRAM_BETA
                if (string.IsNullOrEmpty(lang))
                {
                    lang = "ru-RU";
                    TelegramAppService.Instance.LanguageOverride = lang;
                }
#endif
                if (!string.IsNullOrEmpty(lang))
                {
                    ApplicationLanguages.PrimaryLanguageOverride = lang;
                }
            }
            catch { }

            ConfigureWindowAndChrome();
            TelegramAppService.Instance.EnsureStarted();
            if (!_soundHooked)
            {
                _soundHooked = true;
                TelegramAppService.Instance.PlaySoundRequested += OnPlaySoundRequested;
            }
            if (!_toneHooked)
            {
                _toneHooked = true;
                VoipCallService.Instance.ToneRequested += OnVoipToneRequested;
            }
            if (!_memoryWatcherHooked)
            {
                _memoryWatcherHooked = true;
                try { MemoryManager.AppMemoryUsageIncreased += OnAppMemoryUsageIncreased; } catch { }
            }
            if (!_bgRequested)
            {
                _bgRequested = true;
                _ = RegisterBackgroundTasksAsync();
            }

            if (!_visibilityHooked && Window.Current != null)
            {
                _visibilityHooked = true;
                Window.Current.VisibilityChanged += (s, ev) =>
                {
                    Execute.IsForegroundApp = ev.Visible;
                    if (ev.Visible)
                    {
                        Execute.UIDispatcher = Window.Current.Dispatcher;
                        CheckPasscodeAutoLock();
                    }
                    else
                    {
                        _lastHiddenUtc = DateTime.UtcNow;
                    }
                    TelegramAppService.Instance.OnWindowVisibilityChanged(ev.Visible);
                };
            }

            _rootHost = Window.Current.Content as Grid;
            if (_rootHost == null)
            {
                var svc = TelegramAppService.Instance;
                if (svc.IsAuthorized && svc.HasPasscode)
                    svc.IsAppLocked = true;

                _rootFrame = Window.Current.Content as Frame ?? new Frame();
                _rootFrame.ContentTransitions = new Windows.UI.Xaml.Media.Animation.TransitionCollection();
                if (useSplashBridgeBackground)
                {
                    _rootFrame.Background = new SolidColorBrush(Color.FromArgb(255, 44, 165, 224));
                    NavigatedEventHandler clearBg = null;
                    clearBg = (s, args) =>
                    {
                        _rootFrame.Navigated -= clearBg;
                        _rootFrame.Background = null;
                    };
                    _rootFrame.Navigated += clearBg;
                }
                _rootFrame.NavigationFailed += OnNavigationFailed;

                _soundPlayer = new MediaElement
                {
                    AutoPlay = true,
                    Width = 0,
                    Height = 0,
                    Opacity = 0,
                    IsHitTestVisible = false
                };
                try { _soundPlayer.AudioCategory = AudioCategory.Alerts; } catch { }

                _tonePlayer = new MediaElement
                {
                    AutoPlay = true,
                    Width = 0,
                    Height = 0,
                    Opacity = 0,
                    IsHitTestVisible = false
                };
                try { _tonePlayer.AudioCategory = AudioCategory.Alerts; } catch { }

                _ttsPlayer = new MediaElement
                {
                    AutoPlay = true,
                    Width = 0,
                    Height = 0,
                    Opacity = 0,
                    IsHitTestVisible = false
                };
                try { _ttsPlayer.AudioCategory = AudioCategory.Speech; } catch { }

                _effectOverlay = new MessageEffectOverlayControl();
                _passcodeOverlay = new PasscodeOverlayControl();
                _callOverlay = new CallOverlayControl();
                _miniMusicPlayer = new MiniMusicPlayerControl();

                _rootHost = new Grid
                {
                    Style = Current.Resources["RootHostGridStyle"] as Style
                };
                _rootHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                _rootHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

                Grid.SetRow(_miniMusicPlayer, 0);
                Grid.SetRow(_rootFrame, 1);
                Grid.SetRowSpan(_soundPlayer, 2);
                Grid.SetRowSpan(_tonePlayer, 2);
                Grid.SetRowSpan(_ttsPlayer, 2);
                Grid.SetRowSpan(_effectOverlay, 2);
                Grid.SetRowSpan(_passcodeOverlay, 2);
                Grid.SetRowSpan(_callOverlay, 2);

                _rootHost.Children.Add(_miniMusicPlayer);
                _rootHost.Children.Add(_rootFrame);
                _rootHost.Children.Add(_soundPlayer);
                _rootHost.Children.Add(_tonePlayer);
                _rootHost.Children.Add(_ttsPlayer);
                _rootHost.Children.Add(_effectOverlay);
                _rootHost.Children.Add(_passcodeOverlay);
                _rootHost.Children.Add(_callOverlay);
                Window.Current.Content = _rootHost;
            }
            else if (_rootFrame == null)
            {
                for (int i = 0; i < _rootHost.Children.Count; i++)
                {
                    if (_rootHost.Children[i] is Frame foundFrame)
                    {
                        _rootFrame = foundFrame;
                        break;
                    }
                }
            }
            return _rootFrame;
        }

        public static void PlayMessageEffect(string emoticon)
        {
            try
            {
                if (Current is App app && app._effectOverlay != null)
                {
                    _ = app._effectOverlay.Dispatcher.RunAsync(CoreDispatcherPriority.Normal, () =>
                    {
                        app._effectOverlay.PlayEffect(emoticon);
                    });
                }
            }
            catch { }
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            Frame rootFrame = EnsureInitializedShellFrame(useSplashBridgeBackground: true);

            if (e.PrelaunchActivated == false)
            {
                if (rootFrame.Content == null)
                {
                    if (TelegramAppService.Instance.IsAuthorized)
                    {
                        rootFrame.Navigate(typeof(ShellView), null, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
                    }
                    else
                    {
                        rootFrame.Navigate(typeof(StartupView), null, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
                    }
                }

                if (TelegramAppService.Instance.IsAuthorized && !string.IsNullOrWhiteSpace(e?.Arguments))
                {
                    var tileQuery = ParseQueryString(e.Arguments);
                    if (tileQuery.TryGetValue("peer", out var tilePeerKey))
                    {
                        var tilePeer = TelegramAppService.Instance.ParsePeerKey(tilePeerKey);
                        if (tilePeer != null)
                        {
                            string activeKey = TelegramAppService.GetPeerKey(TelegramAppService.Instance.SelectedPeer);
                            if (!(rootFrame.Content is DialogDetailsView) || !string.Equals(activeKey, tilePeerKey, StringComparison.Ordinal))
                                NavigateToPeer(tilePeer);
                        }
                    }
                }

                Window.Current.Activate();
            }

            UpdateBackButtonVisibility(rootFrame);
        }

        protected override async void OnActivated(IActivatedEventArgs args)
        {
            Frame rootFrame = EnsureInitializedShellFrame(useSplashBridgeBackground: false);
            var svc = TelegramAppService.Instance;

            if (rootFrame.Content == null)
            {
                rootFrame.Navigate(svc.IsAuthorized ? typeof(ShellView) : typeof(StartupView), null, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
            }
            Window.Current.Activate();
            UpdateBackButtonVisibility(rootFrame);

            if (args is ToastNotificationActivatedEventArgs toastArgs && svc.IsAuthorized)
            {
                try
                {
                    var query = ParseQueryString(toastArgs.Argument);
                    query.TryGetValue("action", out var action);
                    query.TryGetValue("peer", out var peerKey);
                    query.TryGetValue("msgId", out var msgIdStr);
                    int.TryParse(msgIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int msgId);

                    if (string.Equals(action, "call_decline", StringComparison.OrdinalIgnoreCase))
                    {
                        query.TryGetValue("callId", out var callIdStr);
                        query.TryGetValue("accessHash", out var accessHashStr);
                        long.TryParse(callIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long callId);
                        long.TryParse(accessHashStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long accessHash);
                        await svc.DeclineCallAsync(callId, accessHash);
                        return;
                    }

                    if (string.Equals(action, "call_answer", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(action, "call_open", StringComparison.OrdinalIgnoreCase))
                    {
                        query.TryGetValue("callId", out var callIdStr);
                        query.TryGetValue("accessHash", out var accessHashStr);
                        long.TryParse(callIdStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long callId);
                        long.TryParse(accessHashStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long accessHash);
                        var callPeer = svc.ParsePeerKey(peerKey);
                        long callerId = callPeer is PeerUser puCall ? puCall.user_id : 0;
                        await VoipCallService.Instance.ActivateFromToastAsync(
                            callId,
                            accessHash,
                            callerId,
                            autoAnswer: string.Equals(action, "call_answer", StringComparison.OrdinalIgnoreCase));
                        _callOverlay?.ExpandCall();
                        return;
                    }

                    var peer = svc.ParsePeerKey(peerKey);
                    if (peer == null) return;

                    if (string.Equals(action, "markread", StringComparison.OrdinalIgnoreCase))
                    {
                        svc.ClearToastsForPeer(peer);
                        if (msgId > 0) svc.ReadHistoryAsync(peer, msgId);
                        else svc.ReadHistoryAsync(peer, int.MaxValue);
                        return;
                    }

                    if (string.Equals(action, "mute", StringComparison.OrdinalIgnoreCase))
                    {
                        try { await svc.SetMutePeerAsync(peer, true); } catch { }
                        svc.ClearToastsForPeer(peer);
                        return;
                    }

                    if (svc.GetPeerObject(peer) == null)
                    {
                        try { await svc.GetDialogsAsync(40); } catch { }
                    }

                    if (string.Equals(action, "reply", StringComparison.OrdinalIgnoreCase)
                        && toastArgs.UserInput != null
                        && toastArgs.UserInput.TryGetValue("tbReply", out var rawReply)
                        && rawReply is string replyStr
                        && !string.IsNullOrWhiteSpace(replyStr))
                    {
                        try
                        {
                            await svc.SendTextMessageAsync(peer, replyStr.Trim(), msgId);
                        }
                        catch (Exception sendEx)
                        {
                            Log.Write("Toast Quick Reply failed: " + sendEx.Message);
                        }
                    }

                    svc.ClearToastsForPeer(peer);
                    if (msgId > 0) svc.ReadHistoryAsync(peer, msgId);

                    svc.SelectedPeer = peer;
                    svc.SelectedWith = svc.GetPeerObject(peer);

                    var activeKey = svc.ActiveChatPeerKey;
                    if (!string.Equals(activeKey, TelegramAppService.GetPeerKey(peer), StringComparison.Ordinal))
                    {
                        MetroAnimationHelper.NavigateTurnstile(rootFrame, typeof(DialogDetailsView));
                        UpdateBackButtonVisibility(rootFrame);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("OnActivated Toast error: " + ex);
                }
            }
            else if (args is ProtocolActivatedEventArgs protoArgs && svc.IsAuthorized)
            {
                try
                {
                    string uri = protoArgs.Uri?.AbsoluteUri;
                    if (!string.IsNullOrWhiteSpace(uri) && uri.IndexOf("tg://login", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var dlg = new ContentDialog
                        {
                            Title = TelegramClient.UWP.Resources.AppResources.Get("ScanQrTitle", "Link Desktop Device"),
                            Content = TelegramClient.UWP.Resources.AppResources.Get("QrProtocolPrompt", "Approve signing in to another device with this Telegram link?"),
                            PrimaryButtonText = TelegramClient.UWP.Resources.AppResources.Get("LoginConfirmYes", "Yes, it's me"),
                            SecondaryButtonText = TelegramClient.UWP.Resources.AppResources.Get("Cancel", "Cancel")
                        };
                        if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
                        {
                            var auth = await svc.AcceptQrLoginUrlAsync(uri);
                            if (auth != null)
                                MetroAnimationHelper.NavigateTurnstile(rootFrame, typeof(DevicesView));
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(uri) && Uri.TryCreate(uri, UriKind.Absolute, out var deepUri))
                    {
                        await OpenOrHandleTelegramUriAsync(deepUri);
                    }
                }
                catch (Exception ex)
                {
                    Log.Write("Protocol login error: " + ex.Message);
                }
            }
        }

        public static Guid EnsureSocketTaskReady()
        {
            const string entryPoint = "Telegram.Background.UWP.TelegramPushTask";
            try
            {
                if (!TelegramAppService.Instance.NotificationsEnabled) return Guid.Empty;
                foreach (var kv in BackgroundTaskRegistration.AllTasks)
                {
                    if (string.Equals(kv.Value?.Name, "TelegramPushSocketTask", StringComparison.Ordinal))
                    {
                        SettingsHelper.SetValue("SocketTaskId", kv.Value.TaskId.ToString());
                        return kv.Value.TaskId;
                    }
                }
                var sockReg = EnsureTaskRegistered("TelegramPushSocketTask", entryPoint, new SocketActivityTrigger(), requireInternet: false);
                if (sockReg != null)
                {
                    SettingsHelper.SetValue("SocketTaskId", sockReg.TaskId.ToString());
                    return sockReg.TaskId;
                }
                SettingsHelper.SetValue("SocketTaskId", string.Empty);
                return Guid.Empty;
            }
            catch { }
            SettingsHelper.SetValue("SocketTaskId", string.Empty);
            return Guid.Empty;
        }

        public static async Task SpeakWarningAsync(string text, string preferredLangPrefix = null)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            try
            {
                if (!(Current is App app) || app._ttsPlayer == null) return;
                if (!ApiInformation.IsTypePresent("Windows.Media.SpeechSynthesis.SpeechSynthesizer")) return;

                using (var synth = new Windows.Media.SpeechSynthesis.SpeechSynthesizer())
                {
                    if (!string.IsNullOrWhiteSpace(preferredLangPrefix))
                    {
                        foreach (var v in Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices)
                        {
                            if (v != null && v.Language != null && v.Language.StartsWith(preferredLangPrefix, StringComparison.OrdinalIgnoreCase))
                            {
                                synth.Voice = v;
                                break;
                            }
                        }
                    }

                    var speechStream = await synth.SynthesizeTextToStreamAsync(text).AsTask();
                    if (speechStream == null) return;

                    Execute.BeginOnUIThread(() =>
                    {
                        try
                        {
                            var prev = app._activeTtsStream;
                            app._activeTtsStream = speechStream;
                            app._ttsPlayer.Stop();
                            app._ttsPlayer.SetSource(speechStream, speechStream.ContentType);
                            app._ttsPlayer.Play();
                            if (prev != null && !ReferenceEquals(prev, speechStream))
                            {
                                try { prev.Dispose(); } catch { }
                            }
                        }
                        catch { }
                    });
                }
            }
            catch { }
        }

        public static async Task RegisterBackgroundTasksAsync(bool forceReregister = false)
        {
            const string entryPoint = "Telegram.Background.UWP.TelegramPushTask";
            const string taskVer = "1.0.1.0";
            const string bgSchemaRev = "w10m_wake_v2";
            bool schemaChanged = !string.Equals(SettingsHelper.GetValue<string>("RegisteredBgSchemaRev"), bgSchemaRev, StringComparison.Ordinal);
            bool needsReset = forceReregister || schemaChanged || !string.Equals(SettingsHelper.GetValue<string>("RegisteredBgTasksVer"), taskVer, StringComparison.Ordinal);
            if (needsReset)
            {
                try
                {
                    foreach (var kv in BackgroundTaskRegistration.AllTasks)
                    {
                        if (kv.Value?.Name != null
                            && kv.Value.Name.StartsWith("TelegramPush", StringComparison.Ordinal)
                            && (forceReregister || schemaChanged || !string.Equals(kv.Value.Name, "TelegramPushSocketTask", StringComparison.Ordinal)))
                        {
                            try { kv.Value.Unregister(false); } catch { }
                        }
                    }
                    if (forceReregister || schemaChanged)
                    {
                        try { BackgroundExecutionManager.RemoveAccess(); } catch { }
                    }
                }
                catch { }
            }

            try
            {
                await BackgroundExecutionManager.RequestAccessAsync();
            }
            catch { }

            try
            {
                if (!TelegramAppService.Instance.NotificationsEnabled)
                    return;

                EnsureTaskRegistered("TelegramPushTimerTask", entryPoint, new TimeTrigger(15, false), requireInternet: true);
                EnsureTaskRegistered("TelegramPushMaintenanceTask", entryPoint, new MaintenanceTrigger(15, false), requireInternet: true);
                EnsureTaskRegistered("TelegramPushNetTask", entryPoint, new SystemTrigger(SystemTriggerType.InternetAvailable, false), requireInternet: false);
                EnsureTaskRegistered("TelegramPushNetChangeTask", entryPoint, new SystemTrigger(SystemTriggerType.NetworkStateChange, false), requireInternet: false);
                EnsureTaskRegistered("TelegramPushUserPresentTask", entryPoint, new SystemTrigger(SystemTriggerType.UserPresent, false), requireInternet: true);
                EnsureTaskRegistered("TelegramPushSessionConnectedTask", entryPoint, new SystemTrigger(SystemTriggerType.SessionConnected, false), requireInternet: true);
                EnsureTaskRegistered("TelegramPushToastActionTask", entryPoint, new ToastNotificationActionTrigger(), requireInternet: false);

                try
                {
                    var sockReg = EnsureTaskRegistered("TelegramPushSocketTask", entryPoint, new SocketActivityTrigger(), requireInternet: false);
                    if (sockReg != null)
                        SettingsHelper.SetValue("SocketTaskId", sockReg.TaskId.ToString());
                }
                catch { }

                try
                {
                    EnsureTaskRegistered("TelegramPushWnsTask", entryPoint, new PushNotificationTrigger(), requireInternet: false);
                }
                catch { }

                SettingsHelper.SetValue("RegisteredBgTasksVer", taskVer);
                SettingsHelper.SetValue("RegisteredBgSchemaRev", bgSchemaRev);
            }
            catch (Exception ex)
            {
                Log.Write("RegisterBackgroundTasksAsync warning: " + ex.Message);
            }
        }

        private static IBackgroundTaskRegistration EnsureTaskRegistered(
            string name,
            string entryPoint,
            IBackgroundTrigger trigger,
            bool requireInternet)
        {
            try
            {
                foreach (var kv in BackgroundTaskRegistration.AllTasks)
                {
                    if (string.Equals(kv.Value.Name, name, StringComparison.Ordinal))
                        return kv.Value;
                }

                var builder = new BackgroundTaskBuilder
                {
                    Name = name,
                    TaskEntryPoint = entryPoint
                };
                builder.SetTrigger(trigger);
                if (requireInternet)
                    builder.AddCondition(new SystemCondition(SystemConditionType.InternetAvailable));
                return builder.Register();
            }
            catch (Exception ex)
            {
                Log.Write("EnsureTaskRegistered(" + name + ") skipped: " + ex.Message);
                return null;
            }
        }

        private static void OnAppMemoryUsageIncreased(object sender, object e)
        {
            try
            {
                if (MemoryManager.AppMemoryUsageLevel >= AppMemoryUsageLevel.High)
                {
                    TelegramAppService.Instance.TrimMemoryCaches();
                    Execute.BeginOnUIThread(EmojiHelper.TrimCache);
                }
            }
            catch { }
        }

        private static Dictionary<string, string> ParseQueryString(string raw)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(raw)) return dict;
            var cleaned = raw.TrimStart('?');
            try
            {
                var decoder = new WwwFormUrlDecoder(cleaned);
                foreach (var entry in decoder)
                    dict[entry.Name] = entry.Value;
            }
            catch
            {
                foreach (var part in cleaned.Split('&'))
                {
                    var kv = part.Split(new[] { '=' }, 2);
                    if (kv.Length == 2)
                        dict[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
                }
            }
            return dict;
        }

        public static void NavigateToPeer(Peer peer)
        {
            if (peer == null) return;
            var svc = TelegramAppService.Instance;
            if (!svc.IsAuthorized) return;
            svc.SelectedPeer = peer;
            svc.SelectedWith = svc.GetPeerObject(peer);
            var rootFrame = (Current as App)?._rootFrame ?? (Window.Current?.Content as Frame);
            if (rootFrame == null) return;
            MetroAnimationHelper.NavigateTurnstile(rootFrame, typeof(DialogDetailsView), TelegramAppService.GetPeerKey(peer));
        }

        public static async Task OpenOrHandleTelegramUriAsync(Uri uri)
        {
            if (uri == null) return;
            var svc = TelegramAppService.Instance;
            if (!svc.IsAuthorized)
            {
                try { await Launcher.LaunchUriAsync(uri); } catch { }
                return;
            }

            string scheme = (uri.Scheme ?? string.Empty).ToLowerInvariant();
            string host = (uri.Host ?? string.Empty).ToLowerInvariant();
            string inviteHash = null;
            string username = null;
            long privateChannelId = 0;

            if (scheme == "tg")
            {
                var q = ParseQueryString(uri.Query);
                if (host == "join" && q.TryGetValue("invite", out var h))
                    inviteHash = h;
                else if (host == "resolve")
                {
                    if (q.TryGetValue("invite", out var invH)) inviteHash = invH;
                    else if (q.TryGetValue("domain", out var dom)) username = dom;
                }
            }
            else if ((scheme == "https" || scheme == "http") && (host == "t.me" || host == "www.t.me" || host == "telegram.me" || host == "www.telegram.me" || host == "telegram.dog"))
            {
                string path = (uri.AbsolutePath ?? string.Empty).Trim('/');
                if (path.StartsWith("+", StringComparison.Ordinal))
                    inviteHash = path.Substring(1);
                else if (path.StartsWith("joinchat/", StringComparison.OrdinalIgnoreCase))
                    inviteHash = path.Substring(9);
                else if (path.StartsWith("s/", StringComparison.OrdinalIgnoreCase))
                    username = path.Substring(2).Split('/')[0];
                else if (path.StartsWith("c/", StringComparison.OrdinalIgnoreCase))
                {
                    var segs = path.Split('/');
                    if (segs.Length >= 2) long.TryParse(segs[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out privateChannelId);
                }
                else if (!string.IsNullOrEmpty(path))
                {
                    string firstSeg = path.Split('/')[0];
                    string lowerSeg = firstSeg.ToLowerInvariant();
                    if (lowerSeg != "addstickers" && lowerSeg != "addemoji" && lowerSeg != "addtheme"
                        && lowerSeg != "setlanguage" && lowerSeg != "proxy" && lowerSeg != "socks"
                        && lowerSeg != "share" && lowerSeg != "iv" && lowerSeg != "confirmphone"
                        && lowerSeg != "login")
                    {
                        username = firstSeg;
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(inviteHash))
            {
                try
                {
                    var info = await svc.CheckChatInviteAsync(inviteHash);
                    if (info is ChatInviteAlready already && already.chat != null)
                    {
                        Peer p = already.chat is Channel ch ? (Peer)new PeerChannel { channel_id = ch.id } : new PeerChat { chat_id = already.chat.ID };
                        NavigateToPeer(p);
                        return;
                    }
                    if (info is ChatInvitePeek peek && peek.chat != null)
                    {
                        Peer p = peek.chat is Channel ch ? (Peer)new PeerChannel { channel_id = ch.id } : new PeerChat { chat_id = peek.chat.ID };
                        NavigateToPeer(p);
                        return;
                    }
                    if (info is ChatInvite ci)
                    {
                        string msg = string.Format(CultureInfo.CurrentUICulture, "{0}: {1}", TelegramClient.UWP.Resources.AppResources.Get("Members", "Members"), ci.participants_count);
                        if (!string.IsNullOrWhiteSpace(ci.about))
                            msg = ci.about + "\n\n" + msg;
                        var dlg = new ContentDialog
                        {
                            Title = string.IsNullOrWhiteSpace(ci.title) ? "Telegram" : ci.title,
                            Content = new TextBlock { Text = msg, TextWrapping = TextWrapping.Wrap },
                            PrimaryButtonText = TelegramClient.UWP.Resources.AppResources.Get("JoinChannelUpper", "ВСТУПИТЬ"),
                            SecondaryButtonText = TelegramClient.UWP.Resources.AppResources.Get("Cancel", "Отмена")
                        };
                        var res = await UiDialogHelper.ShowSafeAsync(dlg);
                        if (res == ContentDialogResult.Primary)
                        {
                            var joinedPeer = await svc.ImportChatInviteAsync(inviteHash);
                            if (joinedPeer != null) NavigateToPeer(joinedPeer);
                        }
                        return;
                    }
                }
                catch { }
            }

            if (privateChannelId > 0 && svc.GetChat(privateChannelId) != null)
            {
                NavigateToPeer(new PeerChannel { channel_id = privateChannelId });
                return;
            }

            if (!string.IsNullOrWhiteSpace(username))
            {
                try
                {
                    var resolvedPeer = await svc.ResolveUsernamePeerAsync(username);
                    if (resolvedPeer != null)
                    {
                        NavigateToPeer(resolvedPeer);
                        return;
                    }
                }
                catch { }
            }

            try { await Launcher.LaunchUriAsync(uri); } catch { }
        }

        private void ConfigureWindowAndChrome()
        {
            try
            {
                var appView = ApplicationView.GetForCurrentView();
                // Critical for Windows 10 Mobile (Lumia 950): resizes root XAML frame cleanly when
                // the bottom software navigation bar is swiped up/down.
                appView.SetDesiredBoundsMode(ApplicationViewBoundsMode.UseVisible);
                appView.VisibleBoundsChanged -= OnVisibleBoundsChanged;
                appView.VisibleBoundsChanged += OnVisibleBoundsChanged;

                var telegramBlue = Color.FromArgb(255, 25, 137, 205);
                var telegramBlueDark = Color.FromArgb(255, 18, 111, 168);
                var titleBar = appView.TitleBar;
                if (titleBar != null)
                {
                    titleBar.BackgroundColor = telegramBlue;
                    titleBar.ForegroundColor = Colors.White;
                    titleBar.ButtonBackgroundColor = telegramBlue;
                    titleBar.ButtonForegroundColor = Colors.White;
                    titleBar.ButtonHoverBackgroundColor = telegramBlueDark;
                    titleBar.ButtonHoverForegroundColor = Colors.White;
                    titleBar.ButtonPressedBackgroundColor = telegramBlueDark;
                    titleBar.InactiveBackgroundColor = telegramBlue;
                    titleBar.InactiveForegroundColor = Color.FromArgb(220, 255, 255, 255);
                    titleBar.ButtonInactiveBackgroundColor = telegramBlue;
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(220, 255, 255, 255);
                }

                StyleMobileStatusBar(telegramBlue, Colors.White);

                var navMgr = SystemNavigationManager.GetForCurrentView();
                navMgr.BackRequested -= OnBackRequested;
                navMgr.BackRequested += OnBackRequested;
            }
            catch (Exception ex)
            {
                Log.Write("ConfigureWindowAndChrome error: " + ex);
            }
        }

        private static void OnVisibleBoundsChanged(ApplicationView sender, object args)
        {
            UpdateLayoutBounds();
        }

        private static void UpdateLayoutBounds()
        {
            try
            {
                VisibleBoundsUpdated?.Invoke(null, EventArgs.Empty);
            }
            catch { }
        }

        private static void StyleMobileStatusBar(Color background, Color foreground)
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
                {
                    return;
                }

#if HAS_WINDOWS_MOBILE
                ApplyMobileStatusBarNative(background, foreground);
#else
                var sbType = Type.GetType("Windows.UI.ViewManagement.StatusBar, Windows, ContentType=WindowsRuntime");
                if (sbType == null) return;

                var getMethod = sbType.GetRuntimeMethod("GetForCurrentView", new Type[0]);
                var sb = getMethod != null ? getMethod.Invoke(null, null) : null;
                if (sb == null) return;

                var bgProp = sbType.GetRuntimeProperty("BackgroundColor");
                if (bgProp != null) bgProp.SetValue(sb, background);

                var opProp = sbType.GetRuntimeProperty("BackgroundOpacity");
                if (opProp != null) opProp.SetValue(sb, 1.0);

                var fgProp = sbType.GetRuntimeProperty("ForegroundColor");
                if (fgProp != null) fgProp.SetValue(sb, foreground);
#endif
            }
            catch { }
        }

#if HAS_WINDOWS_MOBILE
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ApplyMobileStatusBarNative(Color background, Color foreground)
        {
            var statusBar = StatusBar.GetForCurrentView();
            if (statusBar != null)
            {
                statusBar.BackgroundColor = background;
                statusBar.BackgroundOpacity = 1.0;
                statusBar.ForegroundColor = foreground;
            }
        }
#endif

        public static void UpdateBackButtonVisibility(Frame frame)
        {
            try
            {
                var navMgr = SystemNavigationManager.GetForCurrentView();
                if (frame != null && frame.CanGoBack)
                {
                    navMgr.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Visible;
                }
                else
                {
                    navMgr.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
                }
            }
            catch { }
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            if (_callOverlay != null && _callOverlay.HandleBackPressed())
            {
                e.Handled = true;
                return;
            }

            if (_passcodeOverlay != null && _passcodeOverlay.Visibility == Visibility.Visible)
            {
                e.Handled = true;
                return;
            }

            var custom = ActivePageBackHandler;
            if (custom != null && custom())
            {
                e.Handled = true;
                return;
            }

            var rootFrame = _rootFrame ?? (Window.Current.Content as Frame);
            if (rootFrame != null && rootFrame.CanGoBack)
            {
                e.Handled = true;
                MetroAnimationHelper.GoBackTurnstile(rootFrame);
            }
        }

        private void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            Log.Write("Navigation failed: " + e.SourcePageType.FullName + " -> " + e.Exception);
            e.Handled = true;
        }

        private void DisposeExtendedSession()
        {
            if (_bgSession != null)
            {
                try { _bgSession.Dispose(); } catch { }
                _bgSession = null;
            }
        }

        private async void OnSuspending(object sender, SuspendingEventArgs e)
        {
            Controls.AnimatedStickerControl.PauseAll();
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                Execute.IsForegroundApp = false;
                _lastHiddenUtc = DateTime.UtcNow;
                TelegramAppService.Instance.UpdateTileAndBadge();
                DisposeExtendedSession();

                // By default transfer the live socket to the OS Socket Broker so the phone sleeps cleanly
                // and wakes immediately on TCP or WNS push packets. Optionally hold an ExtendedExecutionSession
                // when user enables KeepAliveExtendedSession.
                bool keepAlive = false;
                var svc = TelegramAppService.Instance;
                if (svc.KeepAliveExtendedSession && svc.IsAuthorized && svc.NotificationsEnabled)
                {
                    try
                    {
                        var ext = new ExtendedExecutionSession
                        {
                            Reason = ExtendedExecutionReason.Unspecified,
                            Description = "Telegram realtime notifications"
                        };
                        ext.Revoked += (_, __) => { try { DisposeExtendedSession(); } catch { } };
                        var res = await ext.RequestExtensionAsync().AsTask();
                        if (res == ExtendedExecutionResult.Allowed)
                        {
                            _bgSession = ext;
                            keepAlive = true;
                        }
                        else
                        {
                            ext.Dispose();
                        }
                    }
                    catch { keepAlive = false; }
                }

                await svc.OnSuspendingAsync(keepAliveForExtendedExecution: keepAlive);
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnResuming(object sender, object e)
        {
            DisposeExtendedSession();
            Execute.IsForegroundApp = true;
            Execute.UIDispatcher = Window.Current.Dispatcher;
            CheckPasscodeAutoLock();
            Controls.AnimatedStickerControl.ResumeAll();
            TelegramAppService.Instance.OnResuming();
        }

        private void CheckPasscodeAutoLock()
        {
            var svc = TelegramAppService.Instance;
            if (!svc.IsAuthorized || !svc.HasPasscode || svc.IsAppLocked) return;
            int mins = svc.PasscodeAutoLockMinutes;
            if (mins > 0 && _lastHiddenUtc != default(DateTime) && (DateTime.UtcNow - _lastHiddenUtc).TotalMinutes >= mins)
            {
                svc.IsAppLocked = true;
            }
        }

        private void OnVoipToneRequested(object sender, (string soundFile, bool loop) args)
        {
            Execute.BeginOnUIThread(async () =>
            {
                try
                {
                    if (_tonePlayer == null) return;
                    _tonePlayer.Stop();
                    if (_activeToneStream != null)
                    {
                        try { _activeToneStream.Dispose(); } catch { }
                        _activeToneStream = null;
                    }
                    if (string.IsNullOrEmpty(args.soundFile)) return;
                    if (!TelegramAppService.Instance.SoundsEnabled) return;

                    var sf = await StorageFile.GetFileFromApplicationUriAsync(
                        new Uri("ms-appx:///Assets/Sounds/" + args.soundFile)).AsTask();
                    if (sf == null) return;
                    var stream = await sf.OpenReadAsync().AsTask();
                    _activeToneStream = stream;
                    _tonePlayer.IsLooping = args.loop;
                    _tonePlayer.SetSource(stream, sf.ContentType);
                    _tonePlayer.Play();
                }
                catch { }
            });
        }

        private void OnPlaySoundRequested(object sender, string soundFile)
        {
            Execute.BeginOnUIThread(async () =>
            {
                try
                {
                    if (_soundPlayer == null) return;
                    string targetFile = string.IsNullOrEmpty(soundFile) || string.Equals(soundFile, "System", StringComparison.OrdinalIgnoreCase)
                        ? "Default.wav"
                        : soundFile;
                    var sf = await StorageFile.GetFileFromApplicationUriAsync(
                        new Uri("ms-appx:///Assets/Sounds/" + targetFile)).AsTask();
                    if (sf == null) return;
                    var stream = await sf.OpenReadAsync().AsTask();
                    var prev = _activeSoundStream;
                    _activeSoundStream = stream;
                    _soundPlayer.Stop();
                    _soundPlayer.SetSource(stream, sf.ContentType);
                    _soundPlayer.Play();
                    if (prev != null && !ReferenceEquals(prev, stream))
                    {
                        try { prev.Dispose(); } catch { }
                    }
                }
                catch { }
            });
        }

        private void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            Log.Write("UNHANDLED EXCEPTION: " + e.Message + Environment.NewLine + e.Exception);
            e.Handled = true;
        }
    }
}
