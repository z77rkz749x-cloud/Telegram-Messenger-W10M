using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices.WindowsRuntime;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using User = TL.User;
using TelegramClient.UWP.Media;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Foundation.Metadata;
using Windows.Graphics.Display;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class DialogDetailsView : Page
    {
        private readonly ObservableCollection<MessageItem> _messages = new ObservableCollection<MessageItem>();
        private readonly ObservableCollection<StickerPackTabItem> _stickerTabs = new ObservableCollection<StickerPackTabItem>();
        private readonly ObservableCollection<StickerPickerItem> _pickerStickers = new ObservableCollection<StickerPickerItem>();
        private readonly ObservableCollection<PendingPhotoAttachment> _pendingPhotos = new ObservableCollection<PendingPhotoAttachment>();
        private readonly ObservableCollection<SavedReactionTagItem> _savedTags = new ObservableCollection<SavedReactionTagItem>();
        private readonly ObservableCollection<ForumTopicChipItem> _forumTopics = new ObservableCollection<ForumTopicChipItem>();
        private readonly ObservableCollection<GifPickerItem> _pickerGifs = new ObservableCollection<GifPickerItem>();
        private int _activeEmojiCategory = 1;
        private bool _gifsLoaded;
        private int _gifSearchSeq;
        private DateTime _suppressTagClickUntilUtc;
        private int _activeForumTopicId;
        private string _replyQuoteText;
        private int _replyQuoteOffset;
        private double _voicePlaybackRate = 1.0;
        private double _videoPlaybackRate = 1.0;
        private int _pendingVideoSeekSeconds;
        private int _pendingAudioSeekSeconds;

        private Peer _peer;
        private IPeerInfo _with;
        private string _rawPeerTitle = "Chat";
        private MessageItem _replyTarget;
        private MessageItem _editTarget;
        private int _pinnedMsgId;
        private bool _isMuted;
        private bool _isChannel;
        private bool _emojiInitialized;
        private bool _stickersLoaded;
        private bool _stickerSetsAutoOpened;
        private bool _loadingOlder;
        private bool _hasMoreOlderHistory = true;
        private bool _initialScrollSettled;
        private bool _preserveUnreadPosition;
        private bool _initialAnchorApplied;
        private int _initialAnchorMsgId;
        private int _readInboxWatermarkId;
        private int _chatUnreadCount;
        private int _navLoadSeq;
        private DateTime _suppressAutoLoadOlderUntilUtc;
        private string _loadedPeerKey = string.Empty;
        private string _defaultSubtitleText = string.Empty;
        private DispatcherTimer _typingSubtitleTimer;
        private ScrollViewer _messagesScrollViewer;
        private int _lastLocEpoch = -1;

        private MessageItem _playingAudioItem;
        private IRandomAccessStream _activeAudioStream;
        private IRandomAccessStream _activeVideoStream;
        private Photo _viewerPhoto;
        private List<(int msgId, Photo photo, ImageSource preview)> _viewerPhotos = new List<(int, Photo, ImageSource)>();
        private int _viewerPhotoIndex = -1;
        private readonly HashSet<long> _autoSavedPhotoIds = new HashSet<long>();
        private HashSet<int> _bookmarkedIds = new HashSet<int>();
        private Document _viewerVideoDoc;
        private string _viewerVideoPath;

        private DateTime _lastTypingSentUtc;
        private bool _isRecordingVoice;
        private bool _stoppingVoice;
        private MediaCapture _mediaCapture;
        private InMemoryRandomAccessStream _voiceRecordStream;
        private DispatcherTimer _voiceTimer;
        private DateTime _voiceStartUtc;
        private int _voiceReplyId;
        private IList<MessageBase> _scheduledMessages = new List<MessageBase>();

        public DialogDetailsView()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            MessagesListView.ItemsSource = _messages;
            StickerPackTabs.ItemsSource = _stickerTabs;
            StickerGridView.ItemsSource = _pickerStickers;
            PendingPhotosItemsControl.ItemsSource = _pendingPhotos;
            SavedTagsItemsControl.ItemsSource = _savedTags;
            ForumTopicsItemsControl.ItemsSource = _forumTopics;
            GifGridView.ItemsSource = _pickerGifs;
            MessageBoxInput.PlaceholderText = AppResources.Get("YourMessage", "message...");
            Loc.MarkTreeUpToDate(this);
            _lastLocEpoch = Loc.CurrentCultureEpoch;
        }

        private void EnsureEmojiPickerInitialized()
        {
            if (_emojiInitialized) return;
            _emojiInitialized = true;
            EmojiCatIcon1.Source = EmojiHelper.GetEmojiBitmap(EmojiHelper.GetCategoryRepresentativeHex(1));
            EmojiCatIcon2.Source = EmojiHelper.GetEmojiBitmap(EmojiHelper.GetCategoryRepresentativeHex(2));
            EmojiCatIcon3.Source = EmojiHelper.GetEmojiBitmap(EmojiHelper.GetCategoryRepresentativeHex(3));
            EmojiCatIcon4.Source = EmojiHelper.GetEmojiBitmap(EmojiHelper.GetCategoryRepresentativeHex(4));
            EmojiCatIcon5.Source = EmojiHelper.GetEmojiBitmap(EmojiHelper.GetCategoryRepresentativeHex(5));
            LoadEmojiCategory(1);
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            _initialScrollSettled = false;
            _preserveUnreadPosition = false;
            _initialAnchorApplied = false;
            _initialAnchorMsgId = 0;
            _readInboxWatermarkId = 0;
            _chatUnreadCount = 0;
            int loadToken = ++_navLoadSeq;
            _suppressAutoLoadOlderUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            bool isEmbedded = Frame != App.RootFrame;
            if (BackButton != null)
                BackButton.Visibility = (isEmbedded && !Frame.CanGoBack) ? Visibility.Collapsed : Visibility.Visible;
            if (!isEmbedded)
                App.UpdateBackButtonVisibility(Frame);
            App.ActivePageBackHandler = HandleHardwareBack;
            if (_lastLocEpoch != Loc.CurrentCultureEpoch)
            {
                _lastLocEpoch = Loc.CurrentCultureEpoch;
                Loc.RefreshTree(this);
            }
            PinnedLabelRun.Text = AppResources.Get("PinnedPrefix", "Pinned: ");
            MessageBoxInput.PlaceholderText = AppResources.Get("YourMessage", "message...");

            var svc = TelegramAppService.Instance;
            if (AiToolsButton != null)
                AiToolsButton.Visibility = svc.AiAssistantEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (MenuAiAssistantItem != null)
                MenuAiAssistantItem.Visibility = svc.AiAssistantEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (DictateButton != null)
                DictateButton.Visibility = svc.VoiceDictationEnabled ? Visibility.Visible : Visibility.Collapsed;
            _peer = svc.SelectedPeer;
            _with = svc.SelectedWith ?? svc.GetPeerObject(_peer);
            svc.CachePeerObject(_with);
            string peerKeyNow = _peer != null ? TelegramAppService.GetPeerKey(_peer) : null;
            svc.ActiveChatPeerKey = peerKeyNow;
            if (!string.IsNullOrEmpty(peerKeyNow))
            {
                svc.LastOpenPeerKey = peerKeyNow;
                _bookmarkedIds = svc.GetChatBookmarks(peerKeyNow);
            }
            else
            {
                _bookmarkedIds = new HashSet<int>();
            }
            if (_peer != null) svc.ClearToastsForPeer(_peer);

            int savedAnchor = svc.GetSavedScrollAnchor(_peer);
            var readState = svc.GetDialogReadState(_peer);
            _readInboxWatermarkId = readState.readInboxMaxId;
            _chatUnreadCount = Math.Max(0, readState.unreadCount);
            if (savedAnchor > 0)
            {
                _initialAnchorMsgId = savedAnchor;
                _preserveUnreadPosition = true;
            }
            else if (_chatUnreadCount > 0 && _readInboxWatermarkId > 0)
            {
                _initialAnchorMsgId = _readInboxWatermarkId;
                _preserveUnreadPosition = true;
            }

            var inputPane = InputPane.GetForCurrentView();
            inputPane.Showing += InputPane_Showing;
            inputPane.Hiding += InputPane_Hiding;
            App.VisibleBoundsUpdated += OnVisibleBoundsUpdated;

            svc.MessageReceived += OnLiveMessageReceived;
            svc.UserStatusUpdated += OnUserStatusUpdated;
            svc.OutboxReadUpdated += OnOutboxReadUpdated;
            svc.TypingStatusChanged += OnTypingStatusChanged;
            svc.ActiveChatRefreshRequested += OnActiveChatRefreshRequested;
            svc.ScheduledMessagesUpdated += OnScheduledMessagesUpdated;
            svc.TranscriptionUpdated += OnTranscriptionUpdated;
            NetworkQualityMonitor.Instance.StateChanged += RefreshDialogNetworkBanner;
            NetworkQualityMonitor.Instance.Start();
            RefreshDialogNetworkBanner();
            if (App.MusicPlayer != null)
                App.MusicPlayer.PlaybackStateChanged += OnMusicPlayerPlaybackStateChanged;
            try
            {
                if (Window.Current != null)
                {
                    Window.Current.VisibilityChanged -= OnDialogWindowVisibilityChanged;
                    Window.Current.VisibilityChanged += OnDialogWindowVisibilityChanged;
                }
                if (Window.Current?.CoreWindow != null)
                    Window.Current.CoreWindow.KeyDown += OnDialogCoreWindowKeyDown;
            }
            catch { }

            if (svc.PowerSavingAnimations)
                Controls.AnimatedStickerControl.PauseAll();
            else
                Controls.AnimatedStickerControl.ResumeAll();

            _hasMoreOlderHistory = true;
            _pendingPhotos.Clear();
            PendingPhotosBar.Visibility = Visibility.Collapsed;
            _scheduledMessages = new List<MessageBase>();
            ScheduledMessagesBanner.Visibility = Visibility.Collapsed;
            MessageBoxInput.Text = svc.GetDraft(_peer) ?? string.Empty;
            UpdateSendOrMicButton();

            ClearReplyOrEdit();
            ChatSearchBar.Visibility = Visibility.Collapsed;
            PhotoViewerOverlay.Visibility = Visibility.Collapsed;
            VideoViewerOverlay.Visibility = Visibility.Collapsed;
            StickerEmojiPanel.Visibility = Visibility.Collapsed;
            VoiceErrorBanner.Visibility = Visibility.Collapsed;
            if (!string.Equals(svc.ActiveChatPeerKey ?? string.Empty, _loadedPeerKey, StringComparison.Ordinal))
                PinnedMessageBanner.Visibility = Visibility.Collapsed;

            BindHeader();
            UpdateBottomBarMode();
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                if (loadToken == _navLoadSeq && _peer != null)
                    LoadCachedHistory();
            });
            _gifsLoaded = false;
            _activeForumTopicId = 0;
            _replyQuoteText = null;
            _replyQuoteOffset = 0;
            _forumTopics.Clear();
            ForumTopicsBar.Visibility = Visibility.Collapsed;
            _savedTags.Clear();
            SavedTagsBar.Visibility = Visibility.Collapsed;
            MessageActionOverlay.Visibility = Visibility.Collapsed;
            InAppCameraOverlay.Visibility = Visibility.Collapsed;
            BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
            BotKeyboardToggleButton.Visibility = Visibility.Collapsed;
            MentionsFloatingPanel.Visibility = Visibility.Collapsed;
            UnpinBannerButton.Visibility = Visibility.Collapsed;
            _unreadMentionsQueue.Clear();
            WireHardwareCameraButton();
            UpdateScrollDownFloatingUi();
            _ = StartInitialLoadsDeferredAsync(loadToken);
        }

        private async System.Threading.Tasks.Task StartInitialLoadsDeferredAsync(int loadToken)
        {
            await System.Threading.Tasks.Task.Delay(340);
            if (loadToken != _navLoadSeq || _peer == null) return;
            FetchRemoteHistoryAsync();
            LoadPinnedMessageAsync();
            _ = LoadScheduledCountAsync();
            _ = LoadForumTopicsAsync();
            _ = LoadSavedReactionTagsAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            ++_navLoadSeq;
            App.ActivePageBackHandler = null;
            var inputPane = InputPane.GetForCurrentView();
            inputPane.Showing -= InputPane_Showing;
            inputPane.Hiding -= InputPane_Hiding;
            App.VisibleBoundsUpdated -= OnVisibleBoundsUpdated;

            var svc = TelegramAppService.Instance;
            if (_peer != null)
            {
                if (_preserveUnreadPosition || IsScrolledAwayFromBottom())
                    SaveCurrentScrollAnchor();
                else
                    svc.SetSavedScrollAnchor(_peer, 0);
            }
            svc.ActiveChatPeerKey = null;
            ++_draftSyncSeq;
            if (_peer != null) _ = svc.SaveCloudDraftAsync(_peer, MessageBoxInput.Text, _replyTarget?.MessageId ?? 0);
            UnwireHardwareCameraButton();
            ExitMultiSelectMode();
            MessageActionOverlay.Visibility = Visibility.Collapsed;
            BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
            _ = CloseInAppCameraAsync();
            svc.MessageReceived -= OnLiveMessageReceived;
            svc.UserStatusUpdated -= OnUserStatusUpdated;
            svc.OutboxReadUpdated -= OnOutboxReadUpdated;
            svc.TypingStatusChanged -= OnTypingStatusChanged;
            svc.ActiveChatRefreshRequested -= OnActiveChatRefreshRequested;
            svc.ScheduledMessagesUpdated -= OnScheduledMessagesUpdated;
            svc.TranscriptionUpdated -= OnTranscriptionUpdated;
            NetworkQualityMonitor.Instance.StateChanged -= RefreshDialogNetworkBanner;
            if (App.MusicPlayer != null)
                App.MusicPlayer.PlaybackStateChanged -= OnMusicPlayerPlaybackStateChanged;
            try
            {
                if (Window.Current != null)
                    Window.Current.VisibilityChanged -= OnDialogWindowVisibilityChanged;
                if (Window.Current?.CoreWindow != null)
                    Window.Current.CoreWindow.KeyDown -= OnDialogCoreWindowKeyDown;
            }
            catch { }
            Controls.AnimatedStickerControl.PauseAll();
            _pendingPhotos.Clear();
            PendingPhotosBar.Visibility = Visibility.Collapsed;

            _typingSubtitleTimer?.Stop();
            _ = CancelVoiceRecordingAsync();
            StopVoicePlayback();
            CloseVideoViewer();
        }

        private void OnDialogWindowVisibilityChanged(object sender, Windows.UI.Core.VisibilityChangedEventArgs e)
        {
            if (e != null && !e.Visible)
            {
                Controls.AnimatedStickerControl.PauseAll();
                try { if (FullScreenVideoPlayer != null) FullScreenVideoPlayer.Pause(); } catch { }
            }
            else if (!TelegramAppService.Instance.PowerSavingAnimations)
            {
                Controls.AnimatedStickerControl.ResumeAll();
            }
        }

        private void RefreshDialogNetworkBanner()
        {
            if (NetworkQualityBanner == null) return;
            var mon = NetworkQualityMonitor.Instance;
            if (mon.IsBannerVisible)
            {
                NetworkQualityBadgeText.Text = string.IsNullOrEmpty(mon.BadgeText) ? "NET" : mon.BadgeText;
                NetworkQualityMessageText.Text = mon.MessageText;
                NetworkQualityBanner.Visibility = Visibility.Visible;
            }
            else
            {
                NetworkQualityBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void DismissNetworkWarningButton_Click(object sender, RoutedEventArgs e)
        {
            NetworkQualityMonitor.Instance.DismissCurrentWarning();
        }

        private bool HandleHardwareBack()
        {
            if (InAppCameraOverlay.Visibility == Visibility.Visible)
            {
                _ = CloseInAppCameraAsync();
                return true;
            }
            if (MessageActionOverlay.Visibility == Visibility.Visible)
            {
                CloseFastMessageActionPopup();
                return true;
            }
            if (_isMultiSelectMode)
            {
                ExitMultiSelectMode();
                return true;
            }
            if (BotReplyKeyboardPanel.Visibility == Visibility.Visible)
            {
                BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
                return true;
            }
            if (_isRecordingVoice)
            {
                _ = CancelVoiceRecordingAsync();
                return true;
            }
            if (VideoViewerOverlay.Visibility == Visibility.Visible)
            {
                CloseVideoViewer();
                return true;
            }
            if (PhotoViewerOverlay.Visibility == Visibility.Visible)
            {
                PhotoViewerOverlay.Visibility = Visibility.Collapsed;
                return true;
            }
            if (ChatSearchBar.Visibility == Visibility.Visible)
            {
                ChatSearchBar.Visibility = Visibility.Collapsed;
                return true;
            }
            if (StickerEmojiPanel.Visibility == Visibility.Visible)
            {
                HideStickerPanel();
                return true;
            }
            if (Frame != App.RootFrame && Frame.CanGoBack)
            {
                MetroAnimationHelper.GoBackTurnstile(Frame);
                return true;
            }
            return false;
        }

        private static bool IsDialogDescendant(DependencyObject child, DependencyObject ancestor)
        {
            var cur = child;
            while (cur != null)
            {
                if (ReferenceEquals(cur, ancestor)) return true;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return false;
        }

        private void OnDialogCoreWindowKeyDown(Windows.UI.Core.CoreWindow sender, Windows.UI.Core.KeyEventArgs e)
        {
            if (e.Handled) return;
            if (TelegramAppService.Instance.IsAppLocked) return;

            var focused = FocusManager.GetFocusedElement() as DependencyObject;
            bool isActive = (Frame == App.RootFrame && Frame?.Content == this) || IsDialogDescendant(focused, this);
            if (!isActive) return;

            if (e.VirtualKey == VirtualKey.Escape)
            {
                if (HandleHardwareBack())
                    e.Handled = true;
                return;
            }

            bool ctrlDown = false;
            try
            {
                ctrlDown = (sender.GetKeyState(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down)
                    == Windows.UI.Core.CoreVirtualKeyStates.Down;
            }
            catch { }
            if (ctrlDown && e.VirtualKey == VirtualKey.F)
            {
                OpenInChatSearch();
                e.Handled = true;
            }
        }

        private void InputPane_Showing(InputPane sender, InputPaneVisibilityEventArgs args)
        {
            args.EnsuredFocusedElementInView = true;
            HideStickerPanel();
            UpdateKeyboardSpacerHeight(sender.OccludedRect);
            ScrollToBottom();
        }

        private void InputPane_Hiding(InputPane sender, InputPaneVisibilityEventArgs args)
        {
            KeyboardSpacer.Height = 0;
        }

        private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            try
            {
                UpdateKeyboardSpacerHeight(InputPane.GetForCurrentView().OccludedRect);
            }
            catch { }
        }

        private void OnVisibleBoundsUpdated(object sender, EventArgs e)
        {
            try
            {
                UpdateKeyboardSpacerHeight(InputPane.GetForCurrentView().OccludedRect);
            }
            catch { }
        }

        private void UpdateKeyboardSpacerHeight(Windows.Foundation.Rect occluded)
        {
            if (occluded.Height <= 0)
            {
                KeyboardSpacer.Height = 0;
                return;
            }

            double inset = 0;
            try
            {
                if (RootGrid != null && RootGrid.ActualHeight > 0)
                {
                    var pt = RootGrid.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(0, RootGrid.ActualHeight));
                    inset = pt.Y - occluded.Top;
                }
                else
                {
                    var vis = ApplicationView.GetForCurrentView().VisibleBounds;
                    inset = vis.Height > 0 ? (vis.Bottom - occluded.Top) : occluded.Height;
                }
            }
            catch
            {
                var vis = ApplicationView.GetForCurrentView().VisibleBounds;
                inset = vis.Height > 0 ? (vis.Bottom - occluded.Top) : occluded.Height;
            }

            KeyboardSpacer.Height = Math.Min(Math.Max(0, inset), 520);
        }

        private void OnUserStatusUpdated(object sender, long userId)
        {
            if (_peer is PeerUser pu && pu.user_id == userId && pu.user_id != TelegramAppService.Instance.CurrentUserId)
            {
                _with = TelegramAppService.Instance.GetUser(userId) ?? _with;
                if (_with is UserBase u)
                {
                    _defaultSubtitleText = PeerUiHelper.FormatUserStatus(u);
                    if (_typingSubtitleTimer == null || !_typingSubtitleTimer.IsEnabled)
                        PeerSubtitleText.Text = _defaultSubtitleText;
                }
            }
        }

        private void OnTypingStatusChanged(object sender, (string peerKey, string text) args)
        {
            if (_peer == null || args.peerKey != TelegramAppService.GetPeerKey(_peer)) return;
            if (string.IsNullOrEmpty(args.text))
            {
                _typingSubtitleTimer?.Stop();
                PeerSubtitleText.Text = _defaultSubtitleText;
                return;
            }

            PeerSubtitleText.Text = args.text;
            if (_typingSubtitleTimer == null)
            {
                _typingSubtitleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.5) };
                _typingSubtitleTimer.Tick += (s, a) =>
                {
                    _typingSubtitleTimer.Stop();
                    PeerSubtitleText.Text = _defaultSubtitleText;
                };
            }
            _typingSubtitleTimer.Stop();
            _typingSubtitleTimer.Start();
        }

        private async void BindHeader()
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;
            bool isSaved = _peer is PeerUser && _peer.ID == selfId;
            _with = svc.GetPeerObject(_peer) ?? _with;
            _isChannel = PeerUiHelper.IsBroadcastChannel(_with);

            bool isSecret = TelegramAppService.IsSecretChatPeer(_peer);
            var secretRec = isSecret ? svc.GetSecretChatInfo(_peer) : null;
            var partnerUser = isSecret && secretRec != null ? svc.GetUser(secretRec.PartnerUserId) : null;

            PeerAvatarBrush.ImageSource = null;
            var title = isSecret && partnerUser != null
                ? "\U0001F512 " + PeerUiHelper.GetTitle(partnerUser, selfId)
                : PeerUiHelper.GetTitle(_with, selfId);
            _rawPeerTitle = title;
            PeerTitleText.Text = (title ?? "Chat").ToUpper();
            PeerInitialsText.Text = PeerUiHelper.GetInitials(title, false);
            PeerInitialsText.Visibility = isSaved ? Visibility.Collapsed : Visibility.Visible;
            PeerSavedIcon.Visibility = isSaved ? Visibility.Visible : Visibility.Collapsed;
            PeerAvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(_peer != null ? _peer.ID : 0, isSaved);
            HeaderVerifiedIcon.Visibility = !isSecret && PeerUiHelper.IsVerified(_with) ? Visibility.Visible : Visibility.Collapsed;
            bool canVoiceCall = !isSecret && _peer is PeerUser cpu && cpu.user_id != selfId && _with is User cu && !cu.IsBot && !cu.flags.HasFlag(User.Flags.deleted);
            CallPeerButton.Visibility = canVoiceCall ? Visibility.Visible : Visibility.Collapsed;

            if (isSecret)
            {
                if (secretRec == null || secretRec.State == SecretChatState.Discarded)
                    _defaultSubtitleText = AppResources.Get("SecretChatDiscardedStatus", "Secret chat closed");
                else if (secretRec.State == SecretChatState.Waiting)
                    _defaultSubtitleText = AppResources.Get("SecretChatWaitingStatus", "Waiting for partner to accept...");
                else if (secretRec.TtlSeconds > 0)
                    _defaultSubtitleText = AppResources.Get("SecretChatEncryptedStatus", "End-to-end encrypted") + " · " + secretRec.TtlSeconds + "s";
                else
                    _defaultSubtitleText = AppResources.Get("SecretChatEncryptedStatus", "End-to-end encrypted");
            }
            else if (isSaved)
            {
                _defaultSubtitleText = string.Empty;
            }
            else if (_with is UserBase u)
            {
                _defaultSubtitleText = PeerUiHelper.FormatUserStatus(u);
            }
            else if (_with is Channel ch)
            {
                if (ch.flags.HasFlag(Channel.Flags.megagroup))
                    _defaultSubtitleText = ch.participants_count > 0
                        ? AppResources.Format("MembersCountFmt", "{0} members", ch.participants_count)
                        : AppResources.Get("Supergroup", "supergroup");
                else
                    _defaultSubtitleText = ch.participants_count > 0
                        ? AppResources.Format("SubscribersCountFmt", "{0} subscribers", ch.participants_count)
                        : AppResources.Get("ChannelLower", "channel");
            }
            else if (_with is Chat c)
            {
                _defaultSubtitleText = c.participants_count > 0
                    ? AppResources.Format("MembersCountFmt", "{0} members", c.participants_count)
                    : AppResources.Get("GroupDefault", "group");
            }
            else
            {
                _defaultSubtitleText = string.Empty;
            }

            if (_typingSubtitleTimer == null || !_typingSubtitleTimer.IsEnabled)
                PeerSubtitleText.Text = _defaultSubtitleText;

            if (!isSaved)
            {
                var photoId = PeerUiHelper.GetPhotoId(_with);
                if (photoId != 0 && _with != null)
                {
                    var bmp = await svc.LoadProfilePhotoAsync(_with, photoId);
                    if (bmp != null)
                    {
                        PeerAvatarBrush.ImageSource = bmp;
                        PeerInitialsText.Visibility = Visibility.Collapsed;
                    }
                }
            }
        }

        private void UpdateBottomBarMode()
        {
            var svc = TelegramAppService.Instance;
            _with = svc.GetPeerObject(_peer) ?? _with;
            _isChannel = PeerUiHelper.IsBroadcastChannel(_with);

            bool isSecret = TelegramAppService.IsSecretChatPeer(_peer);
            bool needJoin = !isSecret && PeerUiHelper.NeedJoinPeer(_with);
            bool canSend = isSecret
                ? (svc.GetSecretChatInfo(_peer)?.State == SecretChatState.Active)
                : PeerUiHelper.CanSendMessages(_with, _peer);
            MenuSendSilentItem.Visibility = canSend ? Visibility.Visible : Visibility.Collapsed;
            MenuScheduleItem.Visibility = (canSend && !isSecret) ? Visibility.Visible : Visibility.Collapsed;
            MenuAutoDeleteItem.Visibility = (canSend && !needJoin) ? Visibility.Visible : Visibility.Collapsed;
            AttachChecklistItem.Visibility = (canSend && !isSecret && svc.IsCurrentUserPremium) ? Visibility.Visible : Visibility.Collapsed;
            AttachPollItem.Visibility = (canSend && !isSecret && !(_peer is PeerUser cpu && cpu.user_id != svc.CurrentUserId))
                ? Visibility.Visible
                : Visibility.Collapsed;

            var dlg = svc.GetDialog(_peer);
            _isMuted = false;
            if (dlg?.notify_settings != null)
            {
                var ns = dlg.notify_settings;
                _isMuted = (ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && ns.silent)
                        || (ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && ns.mute_until > DateTime.UtcNow);
            }

            ComposerPanel.Visibility = Visibility.Collapsed;
            ChannelMuteBar.Visibility = Visibility.Collapsed;
            JoinPeerBar.Visibility = Visibility.Collapsed;
            ReadOnlyBar.Visibility = Visibility.Collapsed;

            if (needJoin)
            {
                HideStickerPanel();
                JoinPeerButton.Content = _isChannel
                    ? AppResources.Get("JoinChannelUpper", "JOIN CHANNEL")
                    : AppResources.Get("JoinGroupUpper", "JOIN GROUP");
                JoinPeerBar.Visibility = Visibility.Visible;
            }
            else if (canSend)
            {
                ComposerPanel.Visibility = Visibility.Visible;
            }
            else if (_isChannel)
            {
                HideStickerPanel();
                RefreshMuteButtonUi();
                ChannelMuteBar.Visibility = Visibility.Visible;
            }
            else
            {
                HideStickerPanel();
                ReadOnlyBar.Visibility = Visibility.Visible;
            }
        }

        private void RefreshMuteButtonUi()
        {
            ChannelMuteText.Text = _isMuted
                ? AppResources.Get("Unmute", "UNMUTE").ToUpper()
                : AppResources.Get("Mute", "MUTE").ToUpper();
            ChannelMuteIcon.Source = new BitmapImage(new Uri(_isMuted
                ? "ms-appx:///Assets/Images/W10M/ic_unmutechannel_2x.png"
                : "ms-appx:///Assets/Images/W10M/ic_mutechannel_2x.png"));
        }

        private static string FormatSlowModeShort(int seconds)
        {
            if (seconds < 60) return seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "s";
            if (seconds < 3600) return (seconds / 60).ToString(System.Globalization.CultureInfo.InvariantCulture) + "m";
            return (seconds / 3600).ToString(System.Globalization.CultureInfo.InvariantCulture) + "h";
        }

        private async void LoadPinnedMessageAsync()
        {
            try
            {
                if (!(_with is ChatBase chat)) return;
                var full = await TelegramAppService.Instance.GetFullChatOrChannelAsync(chat);
                if (full?.full_chat == null) return;

                if (full.full_chat is ChannelFull cf && cf.participants_count > 0)
                {
                    if (_with is Channel ch)
                    {
                        ch.participants_count = cf.participants_count;
                        if (ch.flags.HasFlag(Channel.Flags.megagroup))
                        {
                            _defaultSubtitleText = cf.online_count > 0
                                ? AppResources.Format("MembersOnlineCountFmt", "{0} members, {1} online", cf.participants_count, cf.online_count)
                                : AppResources.Format("MembersCountFmt", "{0} members", cf.participants_count);
                            if (cf.flags.HasFlag(ChannelFull.Flags.has_slowmode_seconds) && cf.slowmode_seconds > 0)
                                _defaultSubtitleText += " · \u23F1 " + FormatSlowModeShort(cf.slowmode_seconds);
                        }
                        else
                        {
                            _defaultSubtitleText = AppResources.Format("SubscribersCountFmt", "{0} subscribers", cf.participants_count);
                        }
                        if (_typingSubtitleTimer == null || !_typingSubtitleTimer.IsEnabled)
                            PeerSubtitleText.Text = _defaultSubtitleText;
                    }
                }

                int pinId = full.full_chat.PinnedMsg;
                if (pinId > 0)
                {
                    var pinned = await TelegramAppService.Instance.GetSingleMessageAsync(_peer, pinId);
                    if (pinned != null)
                    {
                        _pinnedMsgId = pinId;
                        PinnedMessageRun.Text = TelegramAppService.Instance.FormatMessagePreviewResolved(pinned);
                        UnpinBannerButton.Visibility = CanPinMessages() ? Visibility.Visible : Visibility.Collapsed;
                        PinnedMessageBanner.Visibility = Visibility.Visible;
                    }
                }
                else
                {
                    _pinnedMsgId = 0;
                    UnpinBannerButton.Visibility = Visibility.Collapsed;
                    PinnedMessageBanner.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadPinnedMessageAsync warning: " + ex.Message);
            }
        }

        private void PinnedMessageBanner_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (_pinnedMsgId <= 0) return;
            var target = _messages.FirstOrDefault(m => m.MessageId == _pinnedMsgId);
            if (target != null)
                MessagesListView.ScrollIntoView(target);
        }

        private void DismissPinnedButton_Click(object sender, RoutedEventArgs e)
        {
            PinnedMessageBanner.Visibility = Visibility.Collapsed;
        }

        private async void UnpinBannerButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null || _pinnedMsgId <= 0) return;
            try
            {
                await TelegramAppService.Instance.PinMessageAsync(_peer, _pinnedMsgId, unpin: true);
                _pinnedMsgId = 0;
                PinnedMessageBanner.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                Log.Write("UnpinBannerButton_Click error: " + ex);
            }
        }

        private void LoadCachedHistory()
        {
            if (_peer == null) return;
            var history = TelegramAppService.Instance.GetCachedHistory(_peer);
            PopulateHistory(history, scrollToBottom: !_preserveUnreadPosition);
            if (_preserveUnreadPosition && _messages.Count > 0)
            {
                _initialAnchorApplied = true;
                ScrollToSavedAnchorOrUnread();
            }
            UpdateScrollDownFloatingUi();
        }

        private void OnActiveChatRefreshRequested(object sender, EventArgs e)
        {
            if (_peer == null) return;
            FetchRemoteHistoryAsync(silent: true);
            LoadPinnedMessageAsync();
            var syncedDraft = TelegramAppService.Instance.GetDraft(_peer);
            if (string.IsNullOrEmpty(MessageBoxInput.Text) && !string.IsNullOrWhiteSpace(syncedDraft))
                MessageBoxInput.Text = syncedDraft;
        }

        private async void FetchRemoteHistoryAsync(bool silent = false)
        {
            if (_peer == null) return;
            bool showBar = !silent && _messages.Count == 0;
            if (showBar) HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                IList<MessageBase> updatedHistory;
                if (_activeForumTopicId > 0)
                {
                    updatedHistory = await svc.GetTopicMessagesAsync(_peer, _activeForumTopicId, 50);
                }
                else
                {
                    await svc.GetHistoryAsync(_peer, 0, 50);
                    updatedHistory = svc.GetCachedHistory(_peer);
                }

                BindHeader();
                UpdateBottomBarMode();

                bool nearBottom = _messagesScrollViewer == null
                    || _messagesScrollViewer.ScrollableHeight <= 10
                    || (_messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset) < 160;
                bool shouldAutoBottom = !_preserveUnreadPosition && (!silent || nearBottom);
                PopulateHistory(updatedHistory, scrollToBottom: shouldAutoBottom);

                if (_preserveUnreadPosition)
                {
                    if (!_initialAnchorApplied && _messages.Count > 0)
                    {
                        _initialAnchorApplied = true;
                        ScrollToSavedAnchorOrUnread();
                    }
                    UpdateListUpdatingScrollMode(false);
                    var rState = svc.GetDialogReadState(_peer);
                    _chatUnreadCount = Math.Max(_chatUnreadCount, rState.unreadCount);
                }
                else if (shouldAutoBottom)
                {
                    var latest = updatedHistory?.FirstOrDefault(m => m.ID > 0);
                    if (latest != null && _activeForumTopicId == 0)
                    {
                        svc.ReadHistoryAsync(_peer, latest.ID);
                        _chatUnreadCount = 0;
                    }
                }

                UpdateScrollDownFloatingUi();

                if (!_preserveUnreadPosition && _activeForumTopicId == 0 && _messagesScrollViewer != null && _messagesScrollViewer.ScrollableHeight < 20 && _hasMoreOlderHistory && _messages.Count >= 5 && _messages.Count < 25)
                    LoadEarlierAsync();
            }
            catch (Exception ex)
            {
                Log.Write("DialogDetailsView.FetchRemoteHistoryAsync error: " + ex);
            }
            finally
            {
                if (showBar) HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateListUpdatingScrollMode(bool stickToBottom)
        {
            try
            {
                if (MessagesListView.ItemsPanelRoot is ItemsStackPanel isp)
                {
                    string modeName = stickToBottom ? "KeepLastItemInView" : "KeepItemsInView";
                    if (Windows.Foundation.Metadata.ApiInformation.IsEnumNamedValuePresent("Windows.UI.Xaml.Controls.ItemsUpdatingScrollMode", modeName))
                        isp.ItemsUpdatingScrollMode = (ItemsUpdatingScrollMode)Enum.Parse(typeof(ItemsUpdatingScrollMode), modeName);
                }
            }
            catch { }
        }

        private bool IsScrolledAwayFromBottom()
        {
            return _messagesScrollViewer != null
                && _messagesScrollViewer.ScrollableHeight > 60
                && (_messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset) > 140;
        }

        private void SaveCurrentScrollAnchor()
        {
            if (_peer == null || _messages.Count == 0) return;
            int idx = -1;
            try
            {
                if (MessagesListView.ItemsPanelRoot is ItemsStackPanel isp)
                    idx = isp.FirstVisibleIndex;
            }
            catch { }

            if (idx < 0 || idx >= _messages.Count)
            {
                if (_messagesScrollViewer != null && _messagesScrollViewer.ScrollableHeight > 0)
                {
                    double ratio = Math.Max(0.0, Math.Min(1.0, _messagesScrollViewer.VerticalOffset / Math.Max(1.0, _messagesScrollViewer.ExtentHeight)));
                    idx = Math.Min(_messages.Count - 1, Math.Max(0, (int)(ratio * _messages.Count)));
                }
                else
                {
                    return;
                }
            }

            int anchorId = 0;
            for (int i = idx; i < _messages.Count; i++)
            {
                if (_messages[i].MessageId > 0)
                {
                    anchorId = _messages[i].MessageId;
                    break;
                }
            }
            if (anchorId <= 0)
            {
                for (int i = idx; i >= 0; i--)
                {
                    if (_messages[i].MessageId > 0)
                    {
                        anchorId = _messages[i].MessageId;
                        break;
                    }
                }
            }
            if (anchorId > 0)
                TelegramAppService.Instance.SetSavedScrollAnchor(_peer, anchorId);
        }

        private void ScrollToSavedAnchorOrUnread()
        {
            if (_messages.Count == 0) return;
            MessageItem anchorItem = null;
            if (_initialAnchorMsgId > 0)
            {
                if (_initialAnchorMsgId == _readInboxWatermarkId && _chatUnreadCount > 0)
                {
                    anchorItem = _messages.FirstOrDefault(m => m.MessageId > _readInboxWatermarkId)
                              ?? _messages.FirstOrDefault(m => m.MessageId >= _initialAnchorMsgId || (m.AlbumMessageIds != null && m.AlbumMessageIds.Any(id => id >= _initialAnchorMsgId)));
                }
                else
                {
                    anchorItem = _messages.FirstOrDefault(m => m.MessageId == _initialAnchorMsgId || (m.AlbumMessageIds != null && m.AlbumMessageIds.Contains(_initialAnchorMsgId)))
                              ?? _messages.FirstOrDefault(m => m.MessageId > _initialAnchorMsgId);
                }
            }
            if (anchorItem == null)
                anchorItem = _messages.FirstOrDefault(m => m.MessageId > 0);
            if (anchorItem == null) return;

            _suppressAutoLoadOlderUntilUtc = DateTime.UtcNow.AddMilliseconds(900);
            try { MessagesListView.ScrollIntoView(anchorItem, ScrollIntoViewAlignment.Leading); } catch { }
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    if (_messages.Count == 0 || !_preserveUnreadPosition) return;
                    MessagesListView.ScrollIntoView(anchorItem, ScrollIntoViewAlignment.Leading);
                    _initialScrollSettled = true;
                    UpdateScrollDownFloatingUi();
                }
                catch { }
            });
        }

        private void UpdateScrollDownFloatingUi()
        {
            if (ScrollDownFloatingPanel == null) return;
            double dist = _messagesScrollViewer != null
                ? Math.Max(0.0, _messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset)
                : 0.0;
            bool show = _preserveUnreadPosition || dist > 150 || _chatUnreadCount > 0;
            ScrollDownFloatingPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && _chatUnreadCount > 0)
            {
                ScrollDownUnreadText.Text = _chatUnreadCount > 999 ? "999+" : _chatUnreadCount.ToString(CultureInfo.InvariantCulture);
                ScrollDownUnreadBadge.Visibility = Visibility.Visible;
            }
            else
            {
                ScrollDownUnreadBadge.Visibility = Visibility.Collapsed;
            }
            RefreshMentionsFloatingUi();
        }

        private void ReadLatestVisibleOrTail()
        {
            if (_peer == null || _activeForumTopicId != 0) return;
            int latestId = 0;
            for (int i = _messages.Count - 1; i >= 0; i--)
            {
                if (_messages[i].MessageId > 0)
                {
                    latestId = _messages[i].MessageId;
                    break;
                }
                if (_messages[i].AlbumMessageIds != null && _messages[i].AlbumMessageIds.Count > 0)
                {
                    latestId = _messages[i].AlbumMessageIds.Max();
                    break;
                }
            }
            if (latestId > 0)
            {
                TelegramAppService.Instance.ClearToastsForPeer(_peer);
                TelegramAppService.Instance.ReadHistoryAsync(_peer, latestId);
            }
        }

        private void ScrollDownButton_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            _preserveUnreadPosition = false;
            _chatUnreadCount = 0;
            if (_peer != null)
                TelegramAppService.Instance.SetSavedScrollAnchor(_peer, 0);
            UpdateListUpdatingScrollMode(true);
            ScrollToBottom();
            ReadLatestVisibleOrTail();
            UpdateScrollDownFloatingUi();
        }

        private void MessagesListView_Loaded(object sender, RoutedEventArgs e)
        {
            UpdateListUpdatingScrollMode(!_preserveUnreadPosition);

            if (_messagesScrollViewer == null)
            {
                _messagesScrollViewer = FindVisualChild<ScrollViewer>(MessagesListView);
                if (_messagesScrollViewer != null)
                    _messagesScrollViewer.ViewChanged += MessagesScrollViewer_ViewChanged;
            }
            if (!_initialScrollSettled && _messages.Count > 0)
            {
                if (_preserveUnreadPosition)
                    ScrollToSavedAnchorOrUnread();
                else
                    ScrollToBottom();
            }
            UpdateScrollDownFloatingUi();
        }

        private static T FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var nested = FindVisualChild<T>(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private void MessagesScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_initialScrollSettled
                && DateTime.UtcNow >= _suppressAutoLoadOlderUntilUtc
                && !_loadingOlder
                && _hasMoreOlderHistory
                && _messages.Count >= 10
                && _messagesScrollViewer != null
                && _messagesScrollViewer.ScrollableHeight > 140
                && _messagesScrollViewer.VerticalOffset < 140)
            {
                LoadEarlierAsync();
            }

            if (_messagesScrollViewer != null)
            {
                double dist = Math.Max(0.0, _messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset);
                if (dist < 75 && (_initialScrollSettled || _messagesScrollViewer.ScrollableHeight > 0))
                {
                    bool wasPreserving = _preserveUnreadPosition || _chatUnreadCount > 0;
                    _preserveUnreadPosition = false;
                    if (_peer != null) TelegramAppService.Instance.SetSavedScrollAnchor(_peer, 0);
                    UpdateListUpdatingScrollMode(true);
                    if (wasPreserving)
                    {
                        _chatUnreadCount = 0;
                        ReadLatestVisibleOrTail();
                    }
                }
                else if (_initialScrollSettled && dist >= 150)
                {
                    _preserveUnreadPosition = true;
                    UpdateListUpdatingScrollMode(false);
                    if (e == null || !e.IsIntermediate)
                        SaveCurrentScrollAnchor();
                }
                UpdateScrollDownFloatingUi();
            }
        }

        private async void LoadEarlierAsync()
        {
            if (_loadingOlder || !_hasMoreOlderHistory || _peer == null) return;
            var firstReal = _messages.FirstOrDefault(m => m.MessageId > 0);
            if (firstReal == null) return;

            _loadingOlder = true;
            OlderHistorySpinner.Visibility = Visibility.Visible;
            int anchorId = firstReal.MessageId;
            try
            {
                var svc = TelegramAppService.Instance;
                var existingIds = new HashSet<int>();
                foreach (var m in _messages)
                {
                    if (m.MessageId > 0) existingIds.Add(m.MessageId);
                    if (m.AlbumMessageIds != null)
                        foreach (var aid in m.AlbumMessageIds)
                            if (aid > 0) existingIds.Add(aid);
                }
                var res = await svc.GetHistoryAsync(_peer, anchorId, 40);
                var fetched = res?.Messages;
                int newOlderCount = fetched != null
                    ? fetched.Count(m => m != null && m.ID > 0 && m.ID < anchorId && !existingIds.Contains(m.ID))
                    : 0;

                if (newOlderCount == 0)
                {
                    _hasMoreOlderHistory = false;
                }
                else
                {
                    var updated = svc.GetCachedHistory(_peer);
                    double oldScrollable = _messagesScrollViewer != null ? _messagesScrollViewer.ScrollableHeight : 0;
                    double oldOffset = _messagesScrollViewer != null ? _messagesScrollViewer.VerticalOffset : 0;

                    PopulateHistory(updated, scrollToBottom: false);

                    if (_messagesScrollViewer != null)
                    {
                        MessagesListView.UpdateLayout();
                        double delta = _messagesScrollViewer.ScrollableHeight - oldScrollable;
                        if (delta > 0)
                        {
                            _messagesScrollViewer.ChangeView(null, oldOffset + delta, null, disableAnimation: true);
                        }
                        else
                        {
                            var anchorItem = _messages.FirstOrDefault(m => m.MessageId == anchorId || (m.AlbumMessageIds != null && m.AlbumMessageIds.Contains(anchorId)));
                            if (anchorItem != null)
                                MessagesListView.ScrollIntoView(anchorItem, ScrollIntoViewAlignment.Leading);
                        }
                    }
                    else
                    {
                        var anchorItem = _messages.FirstOrDefault(m => m.MessageId == anchorId || (m.AlbumMessageIds != null && m.AlbumMessageIds.Contains(anchorId)));
                        if (anchorItem != null)
                            MessagesListView.ScrollIntoView(anchorItem, ScrollIntoViewAlignment.Leading);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadEarlier error: " + ex);
            }
            finally
            {
                _loadingOlder = false;
                OlderHistorySpinner.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateHistory(IList<MessageBase> raw, bool scrollToBottom)
        {
            SyncHistoryInPlace(raw, scrollToBottom);
        }

        private void SyncHistoryInPlace(IList<MessageBase> raw, bool scrollToBottom)
        {
            var currentPeerKey = _peer != null ? TelegramAppService.GetPeerKey(_peer) : string.Empty;
            bool samePeer = !string.IsNullOrEmpty(currentPeerKey)
                && string.Equals(_loadedPeerKey, currentPeerKey, StringComparison.Ordinal);

            if (raw == null || raw.Count == 0)
            {
                _messages.Clear();
                _loadedPeerKey = currentPeerKey;
                OlderHistorySpinner.Visibility = Visibility.Collapsed;
                return;
            }

            var cachedState = new Dictionary<int, (ImageSource img, bool revealed, string transcribed, Uri inlineUri)>();
            var cachedSlotThumbs = new Dictionary<int, ImageSource>();
            if (samePeer)
            {
                foreach (var existing in _messages)
                {
                    if (existing.MessageId > 0)
                        cachedState[existing.MessageId] = (existing.MediaImage, existing.SpoilersRevealed, existing.TranscribedText, existing.InlineVideoUri);
                    if (existing.FullAlbumSlots != null)
                    {
                        foreach (var slot in existing.FullAlbumSlots)
                            if (slot.MessageId > 0 && slot.Thumbnail != null)
                                cachedSlotThumbs[slot.MessageId] = slot.Thumbnail;
                    }
                }
            }

            var ordered = raw.Reverse().ToList();
            var desired = new List<MessageItem>(ordered.Count + 8);
            DateTime? lastDate = null;
            foreach (var m in ordered)
            {
                var localDay = m.Date != default(DateTime)
                    ? (m.Date.Kind == DateTimeKind.Utc ? m.Date.ToLocalTime() : m.Date).Date
                    : (DateTime?)null;

                if (localDay.HasValue && (!lastDate.HasValue || lastDate.Value != localDay.Value))
                {
                    lastDate = localDay.Value;
                    desired.Add(new MessageItem
                    {
                        IsDateSeparator = true,
                        DateSeparatorText = PeerUiHelper.FormatDateHeader(m.Date)
                    });
                }

                var item = BuildMessageItem(m);
                if (item.MessageId > 0 && cachedState.TryGetValue(item.MessageId, out var prevState))
                {
                    if (prevState.img != null) item.MediaImage = prevState.img;
                    if (prevState.revealed) item.SpoilersRevealed = true;
                    if (!string.IsNullOrEmpty(prevState.transcribed)) item.TranscribedText = prevState.transcribed;
                    if (prevState.inlineUri != null) item.InlineVideoUri = prevState.inlineUri;
                }
                else if (item.MessageId > 0 && item.MediaImage == null && cachedSlotThumbs.TryGetValue(item.MessageId, out var slotImg))
                {
                    item.MediaImage = slotImg;
                }
                desired.Add(item);
            }

            CoalesceAlbums(desired, cachedSlotThumbs);
            RecomputeGrouping(desired);

            if (!samePeer || _messages.Count == 0)
            {
                _messages.Clear();
                foreach (var item in desired)
                {
                    _messages.Add(item);
                    if (item.AlbumGridVisibility == Visibility.Visible || item.HasServiceCardImage || (item.MediaImage == null && (item.PhotoMedia != null || item.DocumentMedia != null)))
                        LoadMessageMediaAsync(item);
                }
                _loadedPeerKey = currentPeerKey;
            }
            else
            {
                var pendingOptimistic = _messages
                    .Where(m => m.IsOut && m.MessageId == 0 && !m.IsDateSeparator && !m.IsService)
                    .Where(p => !desired.Any(d => d.IsOut && string.Equals(d.Text, p.Text, StringComparison.Ordinal)))
                    .ToList();
                foreach (var p in pendingOptimistic)
                    desired.Add(p);
                if (pendingOptimistic.Count > 0)
                    RecomputeGrouping(desired);

                var desiredKeys = new HashSet<string>(desired.Select(GetItemSyncKey));
                for (int i = _messages.Count - 1; i >= 0; i--)
                {
                    if (!desiredKeys.Contains(GetItemSyncKey(_messages[i])))
                        _messages.RemoveAt(i);
                }

                for (int i = 0; i < desired.Count; i++)
                {
                    var target = desired[i];
                    var targetKey = GetItemSyncKey(target);

                    if (i < _messages.Count && GetItemSyncKey(_messages[i]) == targetKey)
                    {
                        if (!PatchOrReplaceSlot(i, _messages[i], target) && (target.AlbumGridVisibility == Visibility.Visible || (target.MediaImage == null && (target.PhotoMedia != null || target.DocumentMedia != null))))
                            LoadMessageMediaAsync(target);
                        continue;
                    }

                    int foundIdx = -1;
                    for (int j = i + 1; j < _messages.Count; j++)
                    {
                        if (GetItemSyncKey(_messages[j]) == targetKey)
                        {
                            foundIdx = j;
                            break;
                        }
                    }

                    if (foundIdx >= 0)
                    {
                        var existing = _messages[foundIdx];
                        _messages.Move(foundIdx, i);
                        if (!PatchOrReplaceSlot(i, existing, target) && (target.AlbumGridVisibility == Visibility.Visible || (target.MediaImage == null && (target.PhotoMedia != null || target.DocumentMedia != null))))
                            LoadMessageMediaAsync(target);
                    }
                    else
                    {
                        _messages.Insert(i, target);
                        if (target.AlbumGridVisibility == Visibility.Visible || (target.MediaImage == null && (target.PhotoMedia != null || target.DocumentMedia != null)))
                            LoadMessageMediaAsync(target);
                    }
                }
            }

            if (scrollToBottom) ScrollToBottom();
            RefreshSmartRepliesBar();
            RefreshBotReplyKeyboardFromHistory();
        }

        private static void CoalesceAlbums(List<MessageItem> items, Dictionary<int, ImageSource> cachedSlotThumbs)
        {
            if (items == null || items.Count < 2) return;
            for (int i = 0; i < items.Count; i++)
            {
                var head = items[i];
                if (head == null || head.IsDateSeparator || head.IsService || head.GroupedId == 0 || head.PhotoMedia == null)
                    continue;

                var groupMembers = new List<MessageItem> { head };
                int j = i + 1;
                while (j < items.Count)
                {
                    var cand = items[j];
                    if (cand != null && !cand.IsDateSeparator && !cand.IsService && cand.GroupedId == head.GroupedId && cand.PhotoMedia != null)
                    {
                        groupMembers.Add(cand);
                        items.RemoveAt(j);
                        continue;
                    }
                    break;
                }

                if (groupMembers.Count < 2) continue;

                var fullSlots = new List<AlbumPhotoSlot>(groupMembers.Count);
                var visibleSlots = new ObservableCollection<AlbumPhotoSlot>();
                var ids = new List<int>(groupMembers.Count);
                foreach (var gm in groupMembers)
                {
                    ids.Add(gm.MessageId);
                    ImageSource thumb = gm.MediaImage;
                    if (thumb == null && cachedSlotThumbs != null && gm.MessageId > 0)
                        cachedSlotThumbs.TryGetValue(gm.MessageId, out thumb);

                    var slot = new AlbumPhotoSlot
                    {
                        MessageId = gm.MessageId,
                        Photo = gm.PhotoMedia,
                        Thumbnail = thumb
                    };
                    fullSlots.Add(slot);
                    if (visibleSlots.Count < 6)
                        visibleSlots.Add(slot);

                    if (string.IsNullOrWhiteSpace(head.Text) && !string.IsNullOrWhiteSpace(gm.Text))
                    {
                        head.Text = gm.Text;
                        head.Entities = gm.Entities;
                        head.HasSpoilers = gm.HasSpoilers;
                    }
                    if (head.Reactions == null && gm.Reactions != null)
                        head.Reactions = gm.Reactions;
                }

                if (fullSlots.Count > 6)
                    visibleSlots[5].OverlayText = "+" + (fullSlots.Count - 5).ToString(CultureInfo.InvariantCulture);

                head.FullAlbumSlots = fullSlots;
                head.AlbumItems = visibleSlots;
                head.AlbumMessageIds = ids;
            }
        }

        private bool PatchOrReplaceSlot(int index, MessageItem existing, MessageItem target)
        {
            if (ReferenceEquals(existing, target)) return true;
            if (existing.IsDateSeparator && target.IsDateSeparator) return true;

            bool structuralChange = existing.IsService != target.IsService
                || existing.IsOut != target.IsOut
                || existing.MediaKind != target.MediaKind
                || existing.SenderVisibility != target.SenderVisibility
                || existing.AlbumGridVisibility != target.AlbumGridVisibility
                || (existing.FullAlbumSlots?.Count ?? 0) != (target.FullAlbumSlots?.Count ?? 0)
                || existing.TodoCardVisibility != target.TodoCardVisibility
                || (target.MediaKind == MessageMediaKind.Todo && !TodoMatches(existing.TodoItems, target.TodoItems))
                || (target.MediaKind == MessageMediaKind.Poll && existing.PollMetaText != target.PollMetaText);

            if (structuralChange)
            {
                _messages[index] = target;
                return false;
            }

            existing.RawMessage = target.RawMessage;
            existing.Entities = target.Entities;
            existing.HasSpoilers = target.HasSpoilers;
            if (target.SpoilersRevealed && !existing.SpoilersRevealed)
                existing.SpoilersRevealed = true;
            if (!string.Equals(existing.Text, target.Text, StringComparison.Ordinal))
                existing.Text = target.Text;
            if (!string.Equals(existing.EditedText, target.EditedText, StringComparison.Ordinal))
                existing.EditedText = target.EditedText;
            if (!string.Equals(existing.ViewsText, target.ViewsText, StringComparison.Ordinal))
                existing.ViewsText = target.ViewsText;
            if (existing.ReplyToMessageId != target.ReplyToMessageId)
                existing.ReplyToMessageId = target.ReplyToMessageId;
            if (!string.Equals(existing.ReplySender, target.ReplySender, StringComparison.Ordinal))
                existing.ReplySender = target.ReplySender;
            if (!string.Equals(existing.ReplyText, target.ReplyText, StringComparison.Ordinal))
                existing.ReplyText = target.ReplyText;
            if (!ReactionsMatch(existing.Reactions, target.Reactions))
                existing.Reactions = target.Reactions;
            if ((existing.TimestampChips?.Count ?? 0) != (target.TimestampChips?.Count ?? 0))
                existing.TimestampChips = target.TimestampChips;
            if (!string.Equals(existing.StatusGlyph, target.StatusGlyph, StringComparison.Ordinal))
                existing.StatusGlyph = target.StatusGlyph;
            if (existing.IsFailed != target.IsFailed)
                existing.IsFailed = target.IsFailed;
            if (existing.IsGroupedWithPrevious != target.IsGroupedWithPrevious)
                existing.IsGroupedWithPrevious = target.IsGroupedWithPrevious;
            if ((existing.HasServiceCardImage && existing.ServiceImage == null)
                || (existing.MediaImage == null && (existing.PhotoMedia != null || existing.DocumentMedia != null)))
                LoadMessageMediaAsync(existing);
            return true;
        }

        private static bool ReactionsMatch(ObservableCollection<ReactionChipItem> a, ObservableCollection<ReactionChipItem> b)
        {
            int ca = a?.Count ?? 0;
            int cb = b?.Count ?? 0;
            if (ca != cb) return false;
            for (int i = 0; i < ca; i++)
            {
                if (a[i].Emoji != b[i].Emoji || a[i].Count != b[i].Count || a[i].IsChosen != b[i].IsChosen)
                    return false;
            }
            return true;
        }

        private static bool TodoMatches(ObservableCollection<TodoRowItem> a, ObservableCollection<TodoRowItem> b)
        {
            int ca = a?.Count ?? 0;
            int cb = b?.Count ?? 0;
            if (ca != cb) return false;
            for (int i = 0; i < ca; i++)
            {
                if (a[i].ItemId != b[i].ItemId || a[i].IsCompleted != b[i].IsCompleted)
                    return false;
            }
            return true;
        }

        private static string GetItemSyncKey(MessageItem item)
        {
            if (item == null) return string.Empty;
            if (item.IsDateSeparator) return "D:" + (item.DateSeparatorText ?? string.Empty);
            if (item.GroupedId != 0 && item.AlbumGridVisibility == Visibility.Visible) return "G:" + item.GroupedId;
            if (item.MessageId > 0) return "M:" + item.MessageId;
            return "O:" + item.GetHashCode();
        }

        private static long GetSenderKey(MessageItem item)
        {
            if (item == null || item.IsOut) return -1;
            if (item.IsChannelPost) return -2;
            var msg = item.RawMessage as Message;
            if (msg?.From != null) return msg.From.ID;
            return -3;
        }

        private static bool WithinFiveMinutes(MessageItem prev, MessageItem cur)
        {
            DateTime d1 = prev?.RawMessage != null && prev.RawMessage.Date != default(DateTime)
                ? (prev.RawMessage.Date.Kind == DateTimeKind.Utc ? prev.RawMessage.Date.ToLocalTime() : prev.RawMessage.Date)
                : (prev != null && prev.OptimisticUtc != default(DateTime) ? prev.OptimisticUtc.ToLocalTime() : default(DateTime));
            DateTime d2 = cur?.RawMessage != null && cur.RawMessage.Date != default(DateTime)
                ? (cur.RawMessage.Date.Kind == DateTimeKind.Utc ? cur.RawMessage.Date.ToLocalTime() : cur.RawMessage.Date)
                : (cur != null && cur.OptimisticUtc != default(DateTime) ? cur.OptimisticUtc.ToLocalTime() : default(DateTime));
            if (d1 == default(DateTime) || d2 == default(DateTime)) return true;
            return Math.Abs((d2 - d1).TotalMinutes) <= 5.0;
        }

        private void RecomputeGroupingRange(int startIndex)
        {
            if (_messages.Count == 0) return;
            int start = Math.Max(0, startIndex);
            MessageItem prev = start > 0 ? _messages[start - 1] : null;
            if (prev != null && (prev.IsDateSeparator || prev.IsService))
                prev = null;

            for (int i = start; i < _messages.Count; i++)
            {
                var cur = _messages[i];
                if (cur == null || cur.IsDateSeparator || cur.IsService)
                {
                    prev = null;
                    continue;
                }
                bool grouped = prev != null
                    && prev.IsOut == cur.IsOut
                    && prev.IsChannelPost == cur.IsChannelPost
                    && GetSenderKey(prev) == GetSenderKey(cur)
                    && WithinFiveMinutes(prev, cur);
                cur.IsGroupedWithPrevious = grouped;
                cur.SenderVisibility = (grouped || string.IsNullOrEmpty(cur.SenderName))
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                prev = cur;
            }
        }

        private void ApplySentMessageInPlace(MessageItem target, Message sent)
        {
            if (target == null || sent == null) return;
            var built = BuildMessageItem(sent);
            target.RawMessage = sent;
            target.MessageId = sent.ID;
            target.Entities = built.Entities;
            target.HasSpoilers = built.HasSpoilers;
            if (!string.Equals(target.Text, built.Text, StringComparison.Ordinal))
                target.Text = built.Text;
            if (!string.IsNullOrEmpty(built.TimeText))
                target.TimeText = built.TimeText;
            target.IsFailed = false;
            target.StatusGlyph = !string.IsNullOrEmpty(built.StatusGlyph) ? built.StatusGlyph : "\u2713";
            if (built.EffectId != 0 && target.EffectId == 0)
                target.EffectId = built.EffectId;
            if (!string.IsNullOrEmpty(built.EffectEmoticon) && string.IsNullOrEmpty(target.EffectEmoticon))
                target.EffectEmoticon = built.EffectEmoticon;
            if (built.DocumentMedia != null && target.DocumentMedia == null)
                target.DocumentMedia = built.DocumentMedia;
            if (!string.IsNullOrEmpty(built.DurationText))
                target.DurationText = built.DurationText;
            if (!string.IsNullOrEmpty(built.AudioSubtitle))
                target.AudioSubtitle = built.AudioSubtitle;
        }

        private void RecomputeGrouping(IList<MessageItem> items)
        {
            MessageItem prev = null;
            for (int i = 0; i < items.Count; i++)
            {
                var cur = items[i];
                if (cur == null || cur.IsDateSeparator || cur.IsService)
                {
                    prev = null;
                    continue;
                }

                bool grouped = prev != null
                    && prev.IsOut == cur.IsOut
                    && prev.IsChannelPost == cur.IsChannelPost
                    && GetSenderKey(prev) == GetSenderKey(cur)
                    && WithinFiveMinutes(prev, cur);

                cur.IsGroupedWithPrevious = grouped;
                cur.SenderVisibility = (grouped || string.IsNullOrEmpty(cur.SenderName))
                    ? Visibility.Collapsed
                    : Visibility.Visible;

                prev = cur;
            }
        }

        private MessageItem BuildMessageItem(MessageBase mBase)
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;

            if (mBase is MessageService srv)
            {
                string actorName = null;
                if (srv.From != null)
                {
                    var actor = svc.GetPeerObject(srv.From);
                    if (actor != null) actorName = PeerUiHelper.GetTitle(actor, selfId);
                }

                long commId = 0;
                if (srv.action is MessageActionChangeCommunity chgComm && chgComm.flags.HasFlag(MessageActionChangeCommunity.Flags.has_community_id) && chgComm.community_id != 0)
                    commId = chgComm.community_id;
                else if (srv.action is MessageActionChatJoinedViaCommunity jvc && jvc.community_id != 0)
                    commId = jvc.community_id;

                Photo srvPhoto = null;
                if (srv.action is MessageActionChatEditPhoto editPhoto && editPhoto.photo is Photo ep)
                    srvPhoto = ep;
                else if (srv.action is MessageActionSuggestProfilePhoto sugPhoto && sugPhoto.photo is Photo sp)
                    srvPhoto = sp;

                bool hasCardImg = commId != 0 || srvPhoto != null;
                string srvInit = string.Empty;
                SolidColorBrush srvBrush = null;
                if (commId != 0)
                {
                    var commTitle = svc.ResolveChatOrChannelTitle(commId) ?? PeerUiHelper.GetTitle(_with, selfId);
                    srvInit = PeerUiHelper.GetInitials(commTitle, false);
                    srvBrush = PeerUiHelper.GetAvatarBrush(commId, false);
                }
                else if (srvPhoto != null)
                {
                    var peerTitle = PeerUiHelper.GetTitle(_with, selfId);
                    srvInit = PeerUiHelper.GetInitials(peerTitle, false);
                    srvBrush = PeerUiHelper.GetAvatarBrush(_peer?.ID ?? 0, false);
                }

                return new MessageItem
                {
                    RawMessage = srv,
                    MessageId = srv.ID,
                    IsService = true,
                    IsOut = false,
                    ServiceCommunityId = commId,
                    ServiceTargetPeer = commId != 0 ? new PeerChannel { channel_id = commId } : null,
                    PhotoMedia = srvPhoto,
                    HasServiceCardImage = hasCardImg,
                    ServiceInitials = srvInit,
                    ServiceAvatarBrush = srvBrush,
                    Text = PeerUiHelper.FormatServiceAction(
                        srv.action,
                        uid => svc.ResolveUserTitle(uid) ?? ("User " + uid),
                        actorName,
                        cid => svc.ResolveChatOrChannelTitle(cid),
                        srv.flags.HasFlag(MessageService.Flags.out_),
                        _isChannel || PeerUiHelper.IsBroadcastChannel(_with))
                };
            }

            var msg = mBase as Message;
            bool isChannelPost = _isChannel || PeerUiHelper.IsBroadcastChannel(_with);
            bool isOut = msg != null && msg.flags.HasFlag(Message.Flags.out_) && !isChannelPost;

            var bubbleBg = isOut
                ? PeerUiHelper.GetThemeBrush("OutgoingBubbleBrush", Color.FromArgb(255, 38, 38, 38))
                : PeerUiHelper.GetThemeBrush("IncomingBubbleBrush", Color.FromArgb(255, 27, 27, 27));
            var bubbleBorder = isOut
                ? PeerUiHelper.GetThemeBrush("OutgoingBubbleBorderBrush", Color.FromArgb(255, 58, 58, 58))
                : PeerUiHelper.GetThemeBrush("IncomingBubbleBorderBrush", Color.FromArgb(255, 50, 50, 50));
            var textFg = isOut
                ? PeerUiHelper.GetThemeBrush("OutgoingBubbleForegroundBrush", Colors.White)
                : PeerUiHelper.GetThemeBrush("IncomingBubbleForegroundBrush", Colors.White);
            var metaFg = isOut
                ? PeerUiHelper.GetThemeBrush("OutgoingMetaBrush", Color.FromArgb(255, 154, 154, 154))
                : PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));

            string senderName = string.Empty;
            var senderBrush = PeerUiHelper.TelegramAccentBrush;
            if (isChannelPost)
            {
                senderName = PeerUiHelper.GetTitle(_with, selfId);
                if (msg != null && !string.IsNullOrEmpty(msg.post_author))
                    senderName += " • " + msg.post_author;
            }
            else if (!isOut && PeerUiHelper.IsGroup(_with) && msg?.From != null)
            {
                var fromObj = svc.GetPeerObject(msg.From);
                senderName = fromObj != null ? PeerUiHelper.GetTitle(fromObj, selfId) : ("User " + msg.From.ID);
                senderBrush = PeerUiHelper.GetAvatarBrush(msg.From.ID);
            }

            string fwdFrom = null;
            if (msg?.fwd_from != null)
            {
                string fName = null;
                if (msg.fwd_from.from_id != null)
                {
                    var fp = svc.GetPeerObject(msg.fwd_from.from_id);
                    if (fp != null) fName = PeerUiHelper.GetTitle(fp, selfId);
                }
                if (string.IsNullOrEmpty(fName)) fName = msg.fwd_from.from_name;
                if (!string.IsNullOrEmpty(fName)) fwdFrom = AppResources.Format("ForwardedFromFmt", "Forwarded from {0}", fName);
            }

            string replySender = null;
            string replyText = null;
            MessageBase repliedForMeta = null;
            var replyMsgId = msg?.ReplyHeader != null ? msg.ReplyHeader.reply_to_msg_id : 0;
            if (replyMsgId > 0)
            {
                var replied = svc.GetCachedMessage(_peer, replyMsgId);
                repliedForMeta = replied;
                if (replied != null)
                {
                    var rFrom = replied.From != null ? svc.GetPeerObject(replied.From) : null;
                    replySender = rFrom != null ? PeerUiHelper.GetTitle(rFrom, selfId) : PeerUiHelper.GetTitle(_with, selfId);
                    replyText = svc.FormatMessagePreviewResolved(replied);
                }
                else
                {
                    replySender = AppResources.Get("Reply", "Reply");
                    replyText = AppResources.Get("RepliedMessageFallback", "Replied message");
                }
                if (msg?.ReplyHeader is MessageReplyHeader mrh && !string.IsNullOrWhiteSpace(mrh.quote_text))
                {
                    string qClean = mrh.quote_text.Replace("\r\n", " ").Replace("\n", " ").Trim();
                    replyText = "«" + qClean + "»";
                }
            }

            string text = msg?.message ?? string.Empty;
            var kind = MessageMediaKind.None;
            Photo photoMedia = null;
            int photoBytes = 0;
            Document docMedia = null;
            string docName = null;
            string docSizeText = null;
            string durationText = null;
            string audioTitle = null;
            string audioSub = null;
            string stickerEmoji = "🖼";
            ObservableCollection<WaveformBarItem> waveformBars = null;
            string wpUrl = null, wpSite = null, wpTitle = null, wpDesc = null;
            string pollQ = null, pollMeta = null;
            ObservableCollection<PollOptionItem> pollOpts = null;
            string pollSolution = null;
            string todoTitle = null;
            ObservableCollection<TodoRowItem> todoItems = null;
            double photoMaxW = 256, photoMaxH = 280, photoPhW = 220, photoPhH = 148;
            double photoExactW = double.NaN, photoExactH = double.NaN;
            double stickerW = 170, stickerH = 170;
            int ttlSeconds = 0;
            string interactiveKind = null;
            Peer storyPeer = null;
            int storyId = 0;
            double geoLat = 0, geoLon = 0;
            long contactUid = 0;
            string senderRank = (msg != null && !string.IsNullOrWhiteSpace(msg.from_rank)) ? msg.from_rank.Trim() : null;
            bool isBookmarked = msg != null && _bookmarkedIds != null && _bookmarkedIds.Contains(msg.id);

            if (msg?.media != null)
            {
                if (msg.media is MessageMediaPhoto mp)
                {
                    if (mp.flags.HasFlag(MessageMediaPhoto.Flags.has_ttl_seconds) && mp.ttl_seconds > 0)
                        ttlSeconds = mp.ttl_seconds;
                    if (mp.photo is Photo tp)
                    {
                        kind = MessageMediaKind.Photo;
                        photoMedia = tp;
                        photoBytes = tp.LargestPhotoSize != null ? tp.LargestPhotoSize.FileSize : 0;
                    }
                    else if (string.IsNullOrWhiteSpace(text))
                    {
                        text = AppResources.Get("ExpiredMediaLabel", "Self-destructed media");
                    }
                }
                else if (msg.media is MessageMediaDocument md)
                {
                    if (md.flags.HasFlag(MessageMediaDocument.Flags.has_ttl_seconds) && md.ttl_seconds > 0)
                        ttlSeconds = md.ttl_seconds;
                    if (md.document is Document doc)
                    {
                        docMedia = doc;
                        docSizeText = PeerUiHelper.FormatFileSize(doc.size);
                        var st = doc.attributes?.OfType<DocumentAttributeSticker>().FirstOrDefault();
                        var anim = doc.attributes?.OfType<DocumentAttributeAnimated>().FirstOrDefault();
                        var vid = doc.attributes?.OfType<DocumentAttributeVideo>().FirstOrDefault();
                        var aud = doc.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
                        docName = PeerUiHelper.GetFriendlyDocumentTitle(doc);
                        string docMime = doc.mime_type ?? string.Empty;

                        bool isTgsMime = string.Equals(docMime, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase);
                        if (st != null || isTgsMime)
                        {
                            kind = MessageMediaKind.Sticker;
                            stickerEmoji = (st != null && !string.IsNullOrEmpty(st.alt)) ? st.alt : "🖼";
                            var imgSz = doc.attributes?.OfType<DocumentAttributeImageSize>().FirstOrDefault();
                            if (imgSz != null && imgSz.w > 0 && imgSz.h > 0 && (imgSz.w < 170 || imgSz.h < 170))
                            {
                                double sScale = Math.Min(1.0, Math.Min(170.0 / imgSz.w, 170.0 / imgSz.h));
                                stickerW = Math.Max(48.0, Math.Round(imgSz.w * sScale));
                                stickerH = Math.Max(48.0, Math.Round(imgSz.h * sScale));
                            }
                        }
                        else if (aud != null)
                        {
                            bool isVoice = aud.flags.HasFlag(DocumentAttributeAudio.Flags.voice);
                            kind = isVoice ? MessageMediaKind.Voice : MessageMediaKind.Audio;
                            audioTitle = isVoice
                                ? AppResources.Get("VoiceMessage", "Voice message")
                                : (!string.IsNullOrWhiteSpace(aud.title) ? aud.title : docName);
                            string dur = PeerUiHelper.FormatDuration(aud.duration);
                            audioSub = isVoice
                                ? (string.IsNullOrEmpty(docSizeText) ? dur : (dur + " • " + docSizeText))
                                : (string.IsNullOrWhiteSpace(aud.performer) ? dur : (aud.performer + " • " + dur));
                            if (isVoice && aud.waveform != null && aud.waveform.Length > 0)
                                waveformBars = PeerUiHelper.DecodeWaveformBars(aud.waveform);
                        }
                        else if (vid != null)
                        {
                            if (vid.flags.HasFlag(DocumentAttributeVideo.Flags.round_message))
                                kind = MessageMediaKind.RoundVideo;
                            else if (anim != null)
                                kind = MessageMediaKind.Gif;
                            else
                                kind = MessageMediaKind.Video;

                            string dur = PeerUiHelper.FormatDuration(vid.duration);
                            durationText = anim != null ? "GIF" : (string.IsNullOrEmpty(docSizeText) ? dur : (dur + " • " + docSizeText));
                        }
                        else if (anim != null)
                        {
                            kind = MessageMediaKind.Gif;
                            durationText = "GIF";
                        }
                        else if (docMime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = MessageMediaKind.Audio;
                            audioTitle = docName;
                            audioSub = docSizeText;
                        }
                        else if (docMime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = MessageMediaKind.Video;
                            durationText = docSizeText;
                        }
                        else
                        {
                            kind = MessageMediaKind.Document;
                        }
                    }
                    else if (string.IsNullOrWhiteSpace(text))
                    {
                        text = AppResources.Get("ExpiredMediaLabel", "Self-destructed media");
                    }
                }
                else if (msg.media is MessageMediaWebPage mwp && mwp.webpage is WebPage wp)
                {
                    kind = MessageMediaKind.WebPage;
                    wpUrl = wp.url;
                    wpSite = string.IsNullOrEmpty(wp.site_name) ? wp.display_url : wp.site_name;
                    wpTitle = wp.title;
                    wpDesc = wp.description;
                    if (wp.document is Document wpDoc)
                    {
                        docMedia = wpDoc;
                        docSizeText = PeerUiHelper.FormatFileSize(wpDoc.size);
                        docName = PeerUiHelper.GetFriendlyDocumentTitle(wpDoc);
                        var wpAnim = wpDoc.attributes?.OfType<DocumentAttributeAnimated>().FirstOrDefault();
                        var wpVid = wpDoc.attributes?.OfType<DocumentAttributeVideo>().FirstOrDefault();
                        var wpAud = wpDoc.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
                        string wpMime = wpDoc.mime_type ?? string.Empty;
                        if (wpAud != null || wpMime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = (wpAud != null && wpAud.flags.HasFlag(DocumentAttributeAudio.Flags.voice)) ? MessageMediaKind.Voice : MessageMediaKind.Audio;
                            audioTitle = !string.IsNullOrWhiteSpace(wpAud?.title) ? wpAud.title : docName;
                            audioSub = docSizeText;
                        }
                        else if (wpAnim != null)
                        {
                            kind = MessageMediaKind.Gif;
                            durationText = "GIF";
                        }
                        else if (wpVid != null || wpMime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = MessageMediaKind.Video;
                            durationText = wpVid != null ? PeerUiHelper.FormatDuration(wpVid.duration) : docSizeText;
                        }
                    }
                    else if (wp.photo is Photo wpp)
                    {
                        kind = MessageMediaKind.Photo;
                        photoMedia = wpp;
                    }
                    if (string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(wpTitle) && string.IsNullOrWhiteSpace(wpSite) && !string.IsNullOrWhiteSpace(wpUrl))
                        text = wpUrl;
                }
                else if (msg.media is MessageMediaPoll mmp && mmp.poll != null)
                {
                    kind = MessageMediaKind.Poll;
                    pollQ = mmp.poll.question?.text ?? AppResources.Get("Poll", "Poll");
                    int totalVoters = mmp.results != null && mmp.results.flags.HasFlag(PollResults.Flags.has_total_voters)
                        ? mmp.results.total_voters : 0;
                    bool isQuiz = mmp.poll.flags.HasFlag(Poll.Flags.quiz);
                    bool isClosed = mmp.poll.flags.HasFlag(Poll.Flags.closed);
                    string kindLabel = isClosed
                        ? AppResources.Get("ClosedPoll", "Closed Poll")
                        : (isQuiz ? AppResources.Get("QuizLabel", "Quiz") : AppResources.Get("Poll", "Poll"));
                    pollMeta = totalVoters > 0 ? AppResources.Format("PollVotesFmt", "{0} · {1} votes", kindLabel, totalVoters) : kindLabel;
                    pollOpts = new ObservableCollection<PollOptionItem>();
                    if (mmp.poll.answers != null)
                    {
                        foreach (var pa in mmp.poll.answers.OfType<PollAnswer>())
                        {
                            var voter = mmp.results?.results?.FirstOrDefault(r => r.option == pa.option);
                            bool chosen = voter != null && voter.flags.HasFlag(PollAnswerVoters.Flags.chosen);
                            int cnt = voter != null && voter.flags.HasFlag(PollAnswerVoters.Flags.has_voters) ? voter.voters : 0;
                            string pctText = totalVoters > 0 && voter != null && voter.flags.HasFlag(PollAnswerVoters.Flags.has_voters)
                                ? ((int)Math.Round(cnt * 100.0 / totalVoters) + "%")
                                : string.Empty;
                            pollOpts.Add(new PollOptionItem
                            {
                                OptionId = pa.option,
                                Text = pa.text?.text ?? string.Empty,
                                PercentText = pctText,
                                IsChosen = chosen,
                                CanVote = !isClosed,
                                MessageId = msg.id
                            });
                        }
                    }
                    if (mmp.results != null && !string.IsNullOrWhiteSpace(mmp.results.solution))
                        pollSolution = mmp.results.solution;
                }
                else if (msg.media is MessageMediaToDo mtd && mtd.todo != null)
                {
                    kind = MessageMediaKind.Todo;
                    todoTitle = mtd.todo.title?.text ?? AppResources.Get("ChecklistMenu", "Checklist");
                    var completedSet = new HashSet<int>();
                    if (mtd.completions != null)
                    {
                        foreach (var c in mtd.completions)
                            if (c != null) completedSet.Add(c.id);
                    }
                    todoItems = new ObservableCollection<TodoRowItem>();
                    bool canToggleTodo = isOut || mtd.todo.flags.HasFlag(TodoList.Flags.others_can_complete);
                    if (mtd.todo.list != null)
                    {
                        foreach (var ti in mtd.todo.list)
                        {
                            if (ti == null) continue;
                            todoItems.Add(new TodoRowItem
                            {
                                MessageId = msg.id,
                                ItemId = ti.id,
                                Title = ti.title?.text ?? string.Empty,
                                IsCompleted = completedSet.Contains(ti.id),
                                CanToggle = canToggleTodo
                            });
                        }
                    }
                }
                else if (msg.media is MessageMediaDice dice)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        string em = string.IsNullOrEmpty(dice.emoticon) ? "🎲" : dice.emoticon;
                        text = dice.value > 0 ? string.Format("{0}  {1}", em, dice.value) : em;
                    }
                }
                else if (msg.media is MessageMediaVenue venue)
                {
                    interactiveKind = "geo";
                    if (venue.geo is GeoPoint vgp)
                    {
                        geoLat = vgp.lat;
                        geoLon = vgp.lon;
                    }
                    if (string.IsNullOrWhiteSpace(text))
                        text = string.IsNullOrEmpty(venue.address)
                            ? ("📍 " + (venue.title ?? AppResources.Get("Location", "Location")))
                            : string.Format("📍 {0}\n{1}", venue.title ?? AppResources.Get("Location", "Location"), venue.address);
                }
                else if (msg.media is MessageMediaGeo geo && geo.geo is GeoPoint gp)
                {
                    interactiveKind = "geo";
                    geoLat = gp.lat;
                    geoLon = gp.lon;
                    bool isLive = msg.media is MessageMediaGeoLive;
                    if (string.IsNullOrWhiteSpace(text))
                        text = string.Format("{0} · {1:F4}, {2:F4}",
                            isLive ? AppResources.Get("LiveLocationLabel", "Live location") : AppResources.Get("Location", "Location"),
                            gp.lat,
                            gp.lon);
                }
                else if (msg.media is MessageMediaContact contact)
                {
                    interactiveKind = "contact";
                    contactUid = contact.user_id;
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        var fullName = string.Concat(contact.first_name ?? "", " ", contact.last_name ?? "").Trim();
                        text = string.IsNullOrEmpty(contact.phone_number)
                            ? (string.IsNullOrEmpty(fullName) ? AppResources.Get("Contact", "Contact") : fullName)
                            : (string.IsNullOrEmpty(fullName) ? contact.phone_number : string.Format("👤 {0}\n{1}", fullName, contact.phone_number));
                    }
                }
                else if (msg.media is MessageMediaStory mms)
                {
                    interactiveKind = "story";
                    storyPeer = mms.peer;
                    storyId = mms.id;
                    if (mms.story is StoryItem si && si.media is MessageMediaPhoto smp && smp.photo is Photo sp)
                    {
                        kind = MessageMediaKind.Photo;
                        photoMedia = sp;
                    }
                    if (string.IsNullOrWhiteSpace(text))
                        text = AppResources.Get("StoryMediaCard", "Story - tap to view");
                }
                else if (msg.media is MessageMediaGame gameMedia && gameMedia.game != null)
                {
                    if (gameMedia.game.photo is Photo gpGame)
                    {
                        kind = MessageMediaKind.Photo;
                        photoMedia = gpGame;
                    }
                    if (string.IsNullOrWhiteSpace(text))
                        text = string.IsNullOrWhiteSpace(gameMedia.game.description)
                            ? ("🎮 " + (gameMedia.game.title ?? "Game"))
                            : string.Format("🎮 {0}\n{1}", gameMedia.game.title ?? "Game", gameMedia.game.description);
                }
                else if (msg.media is MessageMediaGiveaway gw)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        string prize = gw.stars > 0
                            ? string.Format(CultureInfo.InvariantCulture, "⭐ {0} Stars", gw.stars)
                            : (gw.months > 0
                                ? string.Format(CultureInfo.InvariantCulture, "🎁 Telegram Premium x{0} · {1}m", gw.quantity, gw.months)
                                : string.Format(CultureInfo.InvariantCulture, "🎁 x{0}", gw.quantity));
                        text = string.IsNullOrWhiteSpace(gw.prize_description) ? prize : (prize + "\n" + gw.prize_description);
                    }
                }
                else if (msg.media is MessageMediaInvoice inv)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        string cur = (inv.currency ?? string.Empty).ToUpperInvariant();
                        string amt = cur == "XTR"
                            ? string.Format(CultureInfo.InvariantCulture, "{0} ★", inv.total_amount)
                            : string.Format(CultureInfo.InvariantCulture, "{0:0.##} {1}", inv.total_amount / 100.0, cur);
                        text = string.IsNullOrWhiteSpace(inv.description)
                            ? string.Format("🧾 {0} · {1}", inv.title ?? "Invoice", amt)
                            : string.Format("🧾 {0} · {1}\n{2}", inv.title ?? "Invoice", amt, inv.description);
                    }
                }
                else if (msg.media is MessageMediaPaidMedia pm)
                {
                    if (string.IsNullOrWhiteSpace(text))
                        text = string.Format(CultureInfo.InvariantCulture, "⭐ {0} Stars · {1}", pm.stars_amount, AppResources.Get("PaidMediaLabel", "Paid media"));
                }
                else if (string.IsNullOrWhiteSpace(text))
                {
                    text = PeerUiHelper.FormatMediaTag(msg.media);
                }
            }

            if (photoMedia != null)
            {
                PeerUiHelper.TryGetPhotoDimensions(photoMedia, out int pw, out int ph);
                PeerUiHelper.ComputeChatPhotoBox(pw, ph, isChannelPost, out photoExactW, out photoExactH);
                photoMaxW = photoExactW;
                photoMaxH = photoExactH;
                photoPhW = photoExactW;
                photoPhH = photoExactH;
            }

            string glyph = string.Empty;
            if (isOut && msg != null)
            {
                var dlg = svc.GetDialog(_peer);
                glyph = (dlg != null && msg.ID <= dlg.read_outbox_max_id) ? "\u2713\u2713" : "\u2713";
            }

            bool isEdited = msg != null && msg.flags.HasFlag(Message.Flags.has_edit_date) && msg.edit_date != default(DateTime);
            string viewsText = (msg != null && msg.flags.HasFlag(Message.Flags.has_views) && msg.views > 0)
                ? PeerUiHelper.FormatViews(msg.views) : null;

            ObservableCollection<ReactionChipItem> reactions = null;
            if (msg?.reactions?.results != null && msg.reactions.results.Length > 0)
            {
                reactions = new ObservableCollection<ReactionChipItem>();
                foreach (var rc in msg.reactions.results)
                {
                    if (rc?.reaction is ReactionEmoji re && !string.IsNullOrEmpty(re.emoticon) && rc.count > 0)
                    {
                        reactions.Add(new ReactionChipItem
                        {
                            MessageId = msg.id,
                            Emoji = re.emoticon,
                            Count = rc.count,
                            IsChosen = rc.flags.HasFlag(ReactionCount.Flags.has_chosen_order)
                        });
                    }
                }
                if (reactions.Count == 0) reactions = null;
            }

            ObservableCollection<TimestampChipItem> timestampChips = null;
            bool allowTimestamps = kind == MessageMediaKind.Video
                || kind == MessageMediaKind.Voice
                || kind == MessageMediaKind.Audio
                || kind == MessageMediaKind.RoundVideo
                || (repliedForMeta is Message rMsg && rMsg.media is MessageMediaDocument);
            if (allowTimestamps && !string.IsNullOrEmpty(text))
            {
                var tsMatches = SmartChatIntelligence.ExtractTimestamps(text);
                if (tsMatches.Count > 0)
                {
                    timestampChips = new ObservableCollection<TimestampChipItem>();
                    int ownerMsgId = mBase != null ? mBase.ID : 0;
                    foreach (var tm in tsMatches)
                        timestampChips.Add(new TimestampChipItem { MessageId = ownerMsgId, Label = tm.Label, Seconds = tm.Seconds });
                }
            }

            return new MessageItem
            {
                RawMessage = mBase,
                MessageId = mBase != null ? mBase.ID : 0,
                IsOut = isOut,
                IsService = false,
                IsChannelPost = isChannelPost,
                MediaKind = kind,
                BubbleBackground = bubbleBg,
                BubbleBorder = bubbleBorder,
                TextForeground = textFg,
                MetaForeground = metaFg,
                SenderName = senderName,
                SenderVisibility = string.IsNullOrEmpty(senderName) ? Visibility.Collapsed : Visibility.Visible,
                SenderBrush = senderBrush,
                SenderRank = senderRank,
                IsBookmarked = isBookmarked,
                InteractiveActionKind = interactiveKind,
                StoryPeer = storyPeer,
                StoryId = storyId,
                GeoLat = geoLat,
                GeoLon = geoLon,
                ContactUserId = contactUid,
                ForwardedFrom = fwdFrom,
                ReplyToMessageId = replyMsgId,
                ReplySender = replySender,
                ReplyText = replyText,
                Text = text,
                Entities = msg?.entities,
                HasSpoilers = msg?.entities != null && msg.entities.Any(e => e is MessageEntitySpoiler),
                Reactions = reactions,
                EffectId = (msg != null && msg.flags2.HasFlag(Message.Flags2.has_effect) && msg.effect != 0) ? msg.effect : 0L,
                EffectEmoticon = (msg != null && msg.flags2.HasFlag(Message.Flags2.has_effect) && msg.effect != 0) ? svc.GetEffectEmoticon(msg.effect) : null,
                TimeText = mBase != null ? PeerUiHelper.FormatBubbleTime(mBase.Date) : string.Empty,
                EditedText = isEdited ? AppResources.Get("EditedLabel", "edited") : null,
                ViewsText = viewsText,
                StatusGlyph = glyph,
                PhotoMedia = photoMedia,
                PhotoSizeBytes = photoBytes,
                PhotoDisplayWidth = photoExactW,
                PhotoDisplayHeight = photoExactH,
                PhotoDisplayMaxWidth = photoMaxW,
                PhotoDisplayMaxHeight = photoMaxH,
                PhotoPlaceholderWidth = photoPhW,
                PhotoPlaceholderHeight = photoPhH,
                StickerDisplayWidth = stickerW,
                StickerDisplayHeight = stickerH,
                DocumentMedia = docMedia,
                DocumentFileName = docName,
                DocumentSizeText = docSizeText,
                DurationText = durationText,
                AudioTitle = audioTitle,
                AudioSubtitle = audioSub,
                PlaybackSpeedLabel = FormatSpeedLabel(_voicePlaybackRate),
                WaveformBars = waveformBars,
                TimestampChips = timestampChips,
                StickerEmoji = stickerEmoji,
                WebPageUrl = wpUrl,
                WebPageSiteName = wpSite,
                WebPageTitle = wpTitle,
                WebPageDescription = wpDesc,
                PollQuestion = pollQ,
                PollMetaText = pollMeta,
                PollSolution = pollSolution,
                PollOptions = pollOpts,
                TodoTitle = todoTitle,
                TodoItems = todoItems,
                TtlSeconds = ttlSeconds,
                InlineButtonRows = BuildInlineButtonRows(msg),
                GroupedId = msg != null ? msg.grouped_id : 0,
                ShowTranscribeButton = svc.IsCurrentUserPremium,
                MessageFontSize = svc.MessageFontSize,
                IsPlaying = kind == MessageMediaKind.Audio && App.MusicPlayer != null && App.MusicPlayer.IsTrackPlaying(_peer, mBase != null ? mBase.ID : 0)
            };
        }

        private async void LoadMessageMediaAsync(MessageItem item)
        {
            if (item == null) return;
            var svc = TelegramAppService.Instance;

            if (item.IsService && item.HasServiceCardImage)
            {
                if (item.ServiceCommunityId != 0)
                {
                    var commChat = svc.GetChat(item.ServiceCommunityId) ?? await svc.ResolveChannelByIdAsync(item.ServiceCommunityId);
                    if (commChat != null)
                    {
                        if (!string.IsNullOrWhiteSpace(commChat.Title))
                            item.ServiceInitials = PeerUiHelper.GetInitials(commChat.Title, false);
                        if (item.RawMessage is MessageService msrv)
                        {
                            string actorName = msrv.From != null ? PeerUiHelper.GetTitle(svc.GetPeerObject(msrv.From), svc.CurrentUserId) : null;
                            item.Text = PeerUiHelper.FormatServiceAction(
                                msrv.action,
                                uid => svc.ResolveUserTitle(uid),
                                actorName,
                                cid => svc.ResolveChatOrChannelTitle(cid),
                                msrv.flags.HasFlag(MessageService.Flags.out_),
                                _isChannel || PeerUiHelper.IsBroadcastChannel(_with));
                        }
                        var img = await svc.LoadProfilePhotoAsync(commChat, big: false);
                        if (img != null) item.ServiceImage = img;
                    }
                    return;
                }
                if (item.PhotoMedia != null)
                {
                    if (item.ServiceImage == null)
                    {
                        var st = await svc.CreateStrippedPhotoThumbAsync(item.PhotoMedia);
                        if (st != null && item.ServiceImage == null)
                            item.ServiceImage = st;
                    }
                    var full = await svc.LoadPhotoAsync(item.PhotoMedia);
                    if (full != null) item.ServiceImage = full;
                    return;
                }
            }

            if (item.AlbumItems != null && item.AlbumItems.Count > 1)
            {
                var tasks = item.AlbumItems.ToList().Select(async slot =>
                {
                    if (slot?.Photo == null) return;
                    if (slot.Thumbnail == null)
                    {
                        var st = await svc.CreateStrippedPhotoThumbAsync(slot.Photo);
                        if (st != null && slot.Thumbnail == null)
                            slot.Thumbnail = st;
                    }
                    if (svc.AutoDownloadPhotos)
                    {
                        var full = await svc.LoadPhotoAsync(slot.Photo);
                        if (full != null)
                            slot.Thumbnail = full;
                    }
                }).ToList();
                await System.Threading.Tasks.Task.WhenAll(tasks);
                return;
            }

            if (item.PhotoMedia != null)
            {
                if (item.MediaImage == null)
                {
                    var thumb = await svc.CreateStrippedPhotoThumbAsync(item.PhotoMedia);
                    if (thumb != null && item.MediaImage == null)
                        item.MediaImage = thumb;
                }
                if (svc.AutoDownloadPhotos)
                {
                    var full = await svc.LoadPhotoAsync(item.PhotoMedia);
                    if (full != null)
                        item.MediaImage = full;
                }
            }
            else if (item.DocumentMedia != null)
            {
                if (item.MediaKind == MessageMediaKind.Sticker)
                {
                    var st = await svc.LoadStickerAsync(item.DocumentMedia);
                    if (st == null && item.DocumentMedia.thumbs != null && item.DocumentMedia.thumbs.Length > 0)
                        st = await svc.LoadDocumentThumbAsync(item.DocumentMedia);
                    if (st != null) item.MediaImage = st;
                }
                else if (item.MediaKind == MessageMediaKind.Video || item.MediaKind == MessageMediaKind.Gif || item.MediaKind == MessageMediaKind.RoundVideo)
                {
                    var th = await svc.LoadDocumentThumbAsync(item.DocumentMedia);
                    if (th != null) item.MediaImage = th;
                    if (item.MediaKind == MessageMediaKind.Gif && svc.AutoPlayGifs && !svc.PowerSavingAnimations && item.InlineVideoUri == null)
                    {
                        var uri = await svc.GetGifPlaybackUriAsync(item.DocumentMedia);
                        if (uri != null) item.InlineVideoUri = uri;
                    }
                }
                else if (item.MediaKind == MessageMediaKind.Voice && svc.AutoDownloadVoice)
                {
                    try { await svc.GetVoiceOrAudioFileAsync(item.DocumentMedia); } catch { }
                }
            }
        }

        private void OnOutboxReadUpdated(object sender, (string peerKey, int maxId) args)
        {
            if (_peer == null || args.peerKey != TelegramAppService.GetPeerKey(_peer)) return;
            foreach (var item in _messages)
            {
                if (item.IsOut && !item.IsFailed && item.MessageId > 0 && item.MessageId <= args.maxId && item.StatusGlyph == "\u2713")
                    item.StatusGlyph = "\u2713\u2713";
            }
        }

        private void OnLiveMessageReceived(object sender, MessageBase m)
        {
            if (m?.Peer == null || _peer == null) return;
            if (TelegramAppService.GetPeerKey(m.Peer) != TelegramAppService.GetPeerKey(_peer)) return;

            var existingIdx = -1;
            for (int i = 0; i < _messages.Count; i++)
            {
                if ((_messages[i].MessageId > 0 && _messages[i].MessageId == m.ID)
                    || (_messages[i].AlbumMessageIds != null && _messages[i].AlbumMessageIds.Contains(m.ID)))
                {
                    existingIdx = i;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                if (_messages[existingIdx].AlbumGridVisibility == Visibility.Visible)
                {
                    if (m is Message editedAlbumMsg && editedAlbumMsg.id > 0 && !string.IsNullOrWhiteSpace(editedAlbumMsg.message))
                    {
                        _messages[existingIdx].Text = editedAlbumMsg.message;
                        _messages[existingIdx].Entities = editedAlbumMsg.entities;
                    }
                    return;
                }
                var updatedItem = BuildMessageItem(m);
                updatedItem.MediaImage = _messages[existingIdx].MediaImage;
                updatedItem.SpoilersRevealed = _messages[existingIdx].SpoilersRevealed;
                updatedItem.TranscribedText = _messages[existingIdx].TranscribedText;
                updatedItem.InlineVideoUri = _messages[existingIdx].InlineVideoUri;
                if (!PatchOrReplaceSlot(existingIdx, _messages[existingIdx], updatedItem))
                    LoadMessageMediaAsync(_messages[existingIdx]);
                return;
            }

            if (m is Message liveAlbumMsg && liveAlbumMsg.grouped_id != 0 && liveAlbumMsg.media is MessageMediaPhoto liveAmp && liveAmp.photo is Photo liveAp)
            {
                for (int i = _messages.Count - 1; i >= Math.Max(0, _messages.Count - 6); i--)
                {
                    var head = _messages[i];
                    if (head != null && !head.IsDateSeparator && !head.IsService && head.GroupedId == liveAlbumMsg.grouped_id && head.PhotoMedia != null)
                    {
                        if (head.FullAlbumSlots == null)
                        {
                            head.FullAlbumSlots = new List<AlbumPhotoSlot>
                            {
                                new AlbumPhotoSlot { MessageId = head.MessageId, Photo = head.PhotoMedia, Thumbnail = head.MediaImage }
                            };
                            head.AlbumItems = new ObservableCollection<AlbumPhotoSlot>(head.FullAlbumSlots);
                            head.AlbumMessageIds = new List<int> { head.MessageId };
                        }
                        if (!head.AlbumMessageIds.Contains(liveAlbumMsg.id))
                        {
                            head.AlbumMessageIds.Add(liveAlbumMsg.id);
                            var newSlot = new AlbumPhotoSlot { MessageId = liveAlbumMsg.id, Photo = liveAp };
                            head.FullAlbumSlots.Add(newSlot);
                            if (head.AlbumItems.Count < 6)
                                head.AlbumItems.Add(newSlot);
                            else if (head.AlbumItems.Count >= 6)
                                head.AlbumItems[5].OverlayText = "+" + (head.FullAlbumSlots.Count - 5).ToString(CultureInfo.InvariantCulture);

                            if (string.IsNullOrWhiteSpace(head.Text) && !string.IsNullOrWhiteSpace(liveAlbumMsg.message))
                            {
                                head.Text = liveAlbumMsg.message;
                                head.Entities = liveAlbumMsg.entities;
                            }
                            _messages[i] = CloneAlbumRefresh(head);
                            LoadMessageMediaAsync(_messages[i]);
                            ScrollToBottom();
                        }
                        return;
                    }
                }
            }

            // Deduplicate pending optimistic message replaced by echoed MTProto update (mutate in-place, zero flicker)
            if (m is Message outMsg && outMsg.flags.HasFlag(Message.Flags.out_))
            {
                for (int i = _messages.Count - 1; i >= 0; i--)
                {
                    var cand = _messages[i];
                    if (cand.IsOut && cand.MessageId == 0 && !cand.IsFailed)
                    {
                        bool textMatch = !string.IsNullOrEmpty(cand.Text) && string.Equals(cand.Text, outMsg.message, StringComparison.Ordinal);
                        bool voiceMatch = cand.MediaKind == MessageMediaKind.Voice && outMsg.media is MessageMediaDocument;
                        if (textMatch || voiceMatch)
                        {
                            ApplySentMessageInPlace(cand, outMsg);
                            RecomputeGroupingRange(Math.Max(0, i - 1));
                            LoadMessageMediaAsync(cand);
                            return;
                        }
                    }
                }
            }

            var lastReal = _messages.LastOrDefault(x => x.RawMessage != null);
            if (m.Date != default(DateTime))
            {
                var newDay = (m.Date.Kind == DateTimeKind.Utc ? m.Date.ToLocalTime() : m.Date).Date;
                DateTime? prevDay = lastReal != null && lastReal.RawMessage.Date != default(DateTime)
                    ? (lastReal.RawMessage.Date.Kind == DateTimeKind.Utc ? lastReal.RawMessage.Date.ToLocalTime() : lastReal.RawMessage.Date).Date
                    : (DateTime?)null;
                if (!prevDay.HasValue || prevDay.Value != newDay)
                {
                    _messages.Add(new MessageItem
                    {
                        IsDateSeparator = true,
                        DateSeparatorText = PeerUiHelper.FormatDateHeader(m.Date)
                    });
                }
            }

            bool isOut = m is Message full && full.flags.HasFlag(Message.Flags.out_);
            bool nearBottom = _messagesScrollViewer == null
                || _messagesScrollViewer.ScrollableHeight <= 10
                || (_messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset) < 160;
            bool shouldAutoFollow = isOut || (!_preserveUnreadPosition && nearBottom);

            var item = BuildMessageItem(m);
            _messages.Add(item);
            RecomputeGroupingRange(Math.Max(0, _messages.Count - 2));
            LoadMessageMediaAsync(item);

            if (shouldAutoFollow)
            {
                _preserveUnreadPosition = false;
                UpdateListUpdatingScrollMode(true);
                ScrollToBottom();
                if (!isOut)
                {
                    _typingSubtitleTimer?.Stop();
                    PeerSubtitleText.Text = _defaultSubtitleText;
                    if (m.ID > 0)
                    {
                        TelegramAppService.Instance.ClearToastsForPeer(_peer);
                        TelegramAppService.Instance.ReadHistoryAsync(_peer, m.ID);
                    }
                }
            }
            else if (!isOut)
            {
                _typingSubtitleTimer?.Stop();
                PeerSubtitleText.Text = _defaultSubtitleText;
                _preserveUnreadPosition = true;
                UpdateListUpdatingScrollMode(false);
                _chatUnreadCount++;
                UpdateScrollDownFloatingUi();
            }
            RefreshSmartRepliesBar();
            RefreshBotReplyKeyboardFromHistory();
        }

        private void ScrollToBottom()
        {
            if (_messages.Count == 0) return;
            try { MessagesListView.ScrollIntoView(_messages[_messages.Count - 1], ScrollIntoViewAlignment.Default); } catch { }
            _suppressAutoLoadOlderUntilUtc = DateTime.UtcNow.AddMilliseconds(500);
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                try
                {
                    if (_messages.Count == 0) return;
                    if (_messagesScrollViewer != null && _messagesScrollViewer.ScrollableHeight > 0)
                        _messagesScrollViewer.ChangeView(null, _messagesScrollViewer.ScrollableHeight, null, true);
                    else
                        MessagesListView.ScrollIntoView(_messages[_messages.Count - 1], ScrollIntoViewAlignment.Default);
                    _initialScrollSettled = true;
                }
                catch { }
            });
        }

        private void MessageBoxInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSendOrMicButton();
            RefreshSmartRepliesBar();
            if (_peer == null) return;
            var txt = MessageBoxInput.Text ?? string.Empty;
            TelegramAppService.Instance.SetDraft(_peer, txt);
            ScheduleCloudDraftSyncAsync(_peer, txt, _replyTarget?.MessageId ?? 0);
            if (!string.IsNullOrWhiteSpace(txt) && _editTarget == null && (DateTime.UtcNow - _lastTypingSentUtc).TotalSeconds >= 4.0)
            {
                _lastTypingSentUtc = DateTime.UtcNow;
                TelegramAppService.Instance.SendTypingActionAsync(_peer, recordingVoice: false);
            }
        }

        private static MessageItem CloneAlbumRefresh(MessageItem src)
        {
            return new MessageItem
            {
                RawMessage = src.RawMessage,
                MessageId = src.MessageId,
                IsOut = src.IsOut,
                IsService = src.IsService,
                IsChannelPost = src.IsChannelPost,
                MediaKind = src.MediaKind,
                BubbleBackground = src.BubbleBackground,
                BubbleBorder = src.BubbleBorder,
                TextForeground = src.TextForeground,
                MetaForeground = src.MetaForeground,
                SenderName = src.SenderName,
                SenderVisibility = src.SenderVisibility,
                SenderBrush = src.SenderBrush,
                SenderRank = src.SenderRank,
                IsBookmarked = src.IsBookmarked,
                ForwardedFrom = src.ForwardedFrom,
                ReplyToMessageId = src.ReplyToMessageId,
                ReplySender = src.ReplySender,
                ReplyText = src.ReplyText,
                Text = src.Text,
                Entities = src.Entities,
                HasSpoilers = src.HasSpoilers,
                Reactions = src.Reactions,
                TimeText = src.TimeText,
                EditedText = src.EditedText,
                ViewsText = src.ViewsText,
                StatusGlyph = src.StatusGlyph,
                PhotoMedia = src.PhotoMedia,
                PhotoSizeBytes = src.PhotoSizeBytes,
                PhotoDisplayWidth = src.PhotoDisplayWidth,
                PhotoDisplayHeight = src.PhotoDisplayHeight,
                PhotoDisplayMaxWidth = src.PhotoDisplayMaxWidth,
                PhotoDisplayMaxHeight = src.PhotoDisplayMaxHeight,
                PhotoPlaceholderWidth = src.PhotoPlaceholderWidth,
                PhotoPlaceholderHeight = src.PhotoPlaceholderHeight,
                GroupedId = src.GroupedId,
                AlbumMessageIds = src.AlbumMessageIds,
                FullAlbumSlots = src.FullAlbumSlots,
                AlbumItems = src.AlbumItems,
                ShowTranscribeButton = src.ShowTranscribeButton,
                MessageFontSize = src.MessageFontSize,
                IsGroupedWithPrevious = src.IsGroupedWithPrevious,
                TranslatedText = src.TranslatedText,
                EffectId = src.EffectId,
                EffectEmoticon = src.EffectEmoticon
            };
        }

        private void UpdateSendOrMicButton()
        {
            bool showSend = _editTarget != null || _pendingPhotos.Count > 0 || !string.IsNullOrWhiteSpace(MessageBoxInput.Text);
            SendButton.Visibility = showSend ? Visibility.Visible : Visibility.Collapsed;
            MicButton.Visibility = showSend ? Visibility.Collapsed : Visibility.Visible;
        }

        private DateTime _suppressNextSendClickUntilUtc;

        private void MessageBoxInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            bool shiftDown = false;
            bool ctrlDown = false;
            try
            {
                var cw = Windows.UI.Core.CoreWindow.GetForCurrentThread();
                if (cw != null)
                {
                    shiftDown = (cw.GetKeyState(VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
                    ctrlDown = (cw.GetKeyState(VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
                }
            }
            catch { }

            if (ctrlDown)
            {
                if (e.Key == VirtualKey.B) { e.Handled = true; ApplyMarkdownToken("**"); return; }
                if (e.Key == VirtualKey.I) { e.Handled = true; ApplyMarkdownToken("__"); return; }
                if (e.Key == VirtualKey.K) { e.Handled = true; _ = InsertMarkdownLinkAsync(); return; }
                if (e.Key == VirtualKey.F) { e.Handled = true; OpenInChatSearch(); return; }
            }

            if (e.Key == VirtualKey.Up && string.IsNullOrEmpty(MessageBoxInput.Text) && _editTarget == null && !TelegramAppService.IsSecretChatPeer(_peer))
            {
                var lastOut = _messages.LastOrDefault(m => m != null && m.IsOut && !m.IsService && m.MessageId > 0 && !string.IsNullOrEmpty(m.Text));
                if (lastOut != null)
                {
                    e.Handled = true;
                    StartEditingMessageItem(lastOut);
                    return;
                }
            }

            if (e.Key == VirtualKey.Enter && TelegramAppService.Instance.SendByEnter)
            {
                if (!shiftDown)
                {
                    e.Handled = true;
                    SendCurrentText();
                }
            }
        }

        private void SendButton_Click(object sender, RoutedEventArgs e)
        {
            if (DateTime.UtcNow < _suppressNextSendClickUntilUtc) return;
            SendCurrentText();
        }

        private DateTime _lastSendOptionsHoldUtc;

        private void SendButton_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
                _lastSendOptionsHoldUtc = DateTime.UtcNow;
                _suppressNextSendClickUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
                ShowSendOptionsMenu();
            }
        }

        private void SendButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if ((DateTime.UtcNow - _lastSendOptionsHoldUtc).TotalMilliseconds < 900)
                return;
            _suppressNextSendClickUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
            ShowSendOptionsMenu();
        }

        private void ShowSendOptionsMenu()
        {
            var flyout = new MenuFlyout();
            var silentItem = new MenuFlyoutItem { Text = AppResources.Get("SendSilentMenu", "Send without sound") };
            silentItem.Click += (s, a) => SendCurrentText(silent: true);
            flyout.Items.Add(silentItem);

            bool isSaved = _peer is PeerUser spu && spu.user_id == TelegramAppService.Instance.CurrentUserId;
            var schedItem = new MenuFlyoutItem
            {
                Text = isSaved
                    ? AppResources.Get("SetReminderMenu", "Set reminder")
                    : AppResources.Get("ScheduleMessageMenu", "Schedule message")
            };
            schedItem.Click += (s, a) => ShowScheduleDialogAsync();
            flyout.Items.Add(schedItem);

            if (!string.IsNullOrWhiteSpace(MessageBoxInput.Text))
            {
                var effectItem = new MenuFlyoutItem { Text = AppResources.Get("SendWithEffectMenu", "Отправить с эффектом") };
                effectItem.Click += (s, a) => ShowEffectPickerAndSendAsync();
                flyout.Items.Add(effectItem);
            }

            FlyoutBase.SetAttachedFlyout(SendButton, flyout);
            flyout.ShowAt(SendButton);
        }

        private void MenuSendSilentItem_Click(object sender, RoutedEventArgs e)
        {
            SendCurrentText(silent: true);
        }

        private void MenuScheduleItem_Click(object sender, RoutedEventArgs e)
        {
            ShowScheduleDialogAsync();
        }

        private void OnScheduledMessagesUpdated(object sender, Peer peer)
        {
            if (_peer == null || peer == null) return;
            if (TelegramAppService.GetPeerKey(_peer) == TelegramAppService.GetPeerKey(peer))
                _ = LoadScheduledCountAsync();
        }

        private async System.Threading.Tasks.Task LoadScheduledCountAsync()
        {
            if (_peer == null || !PeerUiHelper.CanSendMessages(_with, _peer))
            {
                _scheduledMessages = new List<MessageBase>();
                ScheduledMessagesBanner.Visibility = Visibility.Collapsed;
                return;
            }

            string expectedKey = TelegramAppService.GetPeerKey(_peer);
            try
            {
                var list = await TelegramAppService.Instance.GetScheduledHistoryAsync(_peer);
                if (_peer == null || TelegramAppService.GetPeerKey(_peer) != expectedKey) return;
                _scheduledMessages = list ?? new List<MessageBase>();
                int n = _scheduledMessages.Count;
                if (n > 0)
                {
                    bool isSaved = _peer is PeerUser spu && spu.user_id == TelegramAppService.Instance.CurrentUserId;
                    ScheduledBannerText.Text = isSaved
                        ? AppResources.Format("RemindersCountFmt", "{0} reminders", n)
                        : AppResources.Format("ScheduledCountFmt", "{0} scheduled", n);
                    ScheduledMessagesBanner.Visibility = Visibility.Visible;
                }
                else
                {
                    ScheduledMessagesBanner.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadScheduledCountAsync warning: " + ex.Message);
            }
        }

        private async void ShowScheduleDialogAsync()
        {
            if (_peer == null || !PeerUiHelper.CanSendMessages(_with, _peer)) return;

            var svc = TelegramAppService.Instance;
            bool isSaved = _peer is PeerUser spu && spu.user_id == svc.CurrentUserId;
            string initialText = (MessageBoxInput.Text ?? string.Empty).Trim();

            var now = DateTime.Now;
            var defaultLocal = now.AddMinutes(30);
            var eveningLocal = now.Date.AddHours(20);
            if (eveningLocal <= now.AddMinutes(5))
                eveningLocal = eveningLocal.AddDays(1);
            var tomorrowMorning = now.Date.AddDays(1).AddHours(9);

            var msgBox = new TextBox
            {
                PlaceholderText = isSaved
                    ? AppResources.Get("ReminderTextPlaceholder", "Reminder text")
                    : AppResources.Get("MessageTextPlaceholder", "Message text"),
                Text = initialText,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 88,
                Margin = new Thickness(0, 0, 0, 10)
            };

            var datePicker = new DatePicker
            {
                Date = new DateTimeOffset(defaultLocal.Date),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 4, 0, 6)
            };
            var timePicker = new TimePicker
            {
                Time = defaultLocal.TimeOfDay,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4)
            };

            void ApplyPreset(DateTime localDt)
            {
                datePicker.Date = new DateTimeOffset(localDt.Date);
                timePicker.Time = localDt.TimeOfDay;
            }

            var presetGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            presetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            presetGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Button MakePresetButton(string label, DateTime target, int row, int col)
            {
                var btn = new Button
                {
                    Content = label,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    FontSize = 13,
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(col == 0 ? 0 : 4, 0, col == 0 ? 4 : 0, 6)
                };
                btn.Click += (s, a) => ApplyPreset(target);
                Grid.SetRow(btn, row);
                Grid.SetColumn(btn, col);
                return btn;
            }

            presetGrid.Children.Add(MakePresetButton(AppResources.Get("PresetIn30Min", "In 30 min"), now.AddMinutes(30), 0, 0));
            presetGrid.Children.Add(MakePresetButton(AppResources.Get("PresetIn1Hour", "In 1 hour"), now.AddHours(1), 0, 1));
            presetGrid.Children.Add(MakePresetButton(eveningLocal.Date == now.Date ? AppResources.Get("PresetTodayEvening", "Today 20:00") : AppResources.Get("PresetTomorrowEvening", "Tomorrow 20:00"), eveningLocal, 1, 0));
            presetGrid.Children.Add(MakePresetButton(AppResources.Get("PresetTomorrowMorning", "Tomorrow 09:00"), tomorrowMorning, 1, 1));

            var panel = new StackPanel();
            panel.Children.Add(msgBox);
            panel.Children.Add(presetGrid);
            panel.Children.Add(datePicker);
            panel.Children.Add(timePicker);

            var dlg = new ContentDialog
            {
                Title = isSaved
                    ? AppResources.Get("SetReminderTitle", "Set reminder")
                    : AppResources.Get("ScheduleMessageMenu", "Schedule message"),
                Content = new ScrollViewer { MaxHeight = 380, Content = panel },
                PrimaryButtonText = AppResources.Get("ScheduleAction", "Schedule"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            string textToSend = (msgBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(textToSend)) return;

            var chosenDate = datePicker.Date.LocalDateTime.Date;
            var localTarget = new DateTime(
                chosenDate.Year, chosenDate.Month, chosenDate.Day,
                timePicker.Time.Hours, timePicker.Time.Minutes, 0, DateTimeKind.Local);
            if (localTarget <= DateTime.Now.AddMinutes(1))
                localTarget = DateTime.Now.AddMinutes(2);

            var targetUtc = localTarget.ToUniversalTime();
            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;

            try
            {
                await svc.SendScheduledTextMessageAsync(_peer, textToSend, targetUtc, replyId);
                if (string.Equals((MessageBoxInput.Text ?? string.Empty).Trim(), textToSend, StringComparison.Ordinal))
                {
                    MessageBoxInput.Text = string.Empty;
                    ++_draftSyncSeq;
                    _ = svc.SaveCloudDraftAsync(_peer, string.Empty);
                }
                ClearReplyOrEdit();
                UpdateSendOrMicButton();
                await LoadScheduledCountAsync();
            }
            catch (Exception ex)
            {
                Log.Write("SendScheduledTextMessageAsync error: " + ex);
                var err = new ContentDialog
                {
                    Title = isSaved
                        ? AppResources.Get("SetReminderTitle", "Set reminder")
                        : AppResources.Get("ScheduleMessageMenu", "Schedule message"),
                    Content = new TextBlock { Text = AppResources.Get("ScheduleFailed", "Unable to schedule message right now."), TextWrapping = TextWrapping.Wrap },
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                };
                try { await err.ShowAsync(); } catch { }
            }
        }

        private async void ScheduledMessagesBanner_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (_peer == null) return;
            await LoadScheduledCountAsync();
            if (_scheduledMessages == null || _scheduledMessages.Count == 0) return;

            var svc = TelegramAppService.Instance;
            bool isSaved = _peer is PeerUser spu && spu.user_id == svc.CurrentUserId;

            var stack = new StackPanel();
            var dlg = new ContentDialog
            {
                Title = isSaved
                    ? AppResources.Get("RemindersTitle", "Reminders")
                    : AppResources.Get("ScheduledMessagesTitle", "Scheduled messages"),
                Content = new ScrollViewer { MaxHeight = 360, Content = stack },
                PrimaryButtonText = AppResources.Get("Close", "Close")
            };

            var subtleBrush = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
            var dividerBrush = PeerUiHelper.GetThemeBrush("AppDividerBrush", Color.FromArgb(40, 128, 128, 128));

            foreach (var sm in _scheduledMessages)
            {
                if (sm == null || sm.ID <= 0) continue;
                int msgId = sm.ID;
                var targetPeer = _peer;

                var preview = TelegramAppService.Instance.FormatMessagePreviewResolved(sm);
                if (string.IsNullOrWhiteSpace(preview)) preview = AppResources.Get("ScheduleMessageMenu", "Scheduled message");

                var localDt = sm.Date.Kind == DateTimeKind.Utc ? sm.Date.ToLocalTime() : sm.Date;
                string timeLabel = localDt.ToString("dd MMM yyyy · HH:mm", AppResources.GetCurrentCulture());

                var itemPanel = new StackPanel();
                itemPanel.Children.Add(new TextBlock
                {
                    Text = preview,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 14,
                    MaxLines = 3
                });
                itemPanel.Children.Add(new TextBlock
                {
                    Text = timeLabel,
                    FontSize = 12,
                    Foreground = subtleBrush,
                    Margin = new Thickness(0, 3, 0, 6)
                });

                var btnRow = new StackPanel { Orientation = Orientation.Horizontal };
                var sendNowBtn = new Button
                {
                    Content = AppResources.Get("SendNowAction", "Send now"),
                    FontSize = 13,
                    Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 8, 0)
                };
                sendNowBtn.Click += async (s, a) =>
                {
                    try { dlg.Hide(); } catch { }
                    try
                    {
                        await svc.SendScheduledNowAsync(targetPeer, msgId);
                        await LoadScheduledCountAsync();
                        FetchRemoteHistoryAsync(silent: true);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("SendScheduledNowAsync error: " + ex);
                    }
                };

                var delBtn = new Button
                {
                    Content = AppResources.Get("Delete", "Delete"),
                    FontSize = 13,
                    Padding = new Thickness(10, 4, 10, 4)
                };
                delBtn.Click += async (s, a) =>
                {
                    try { dlg.Hide(); } catch { }
                    try
                    {
                        await svc.DeleteScheduledMessageAsync(targetPeer, msgId);
                        await LoadScheduledCountAsync();
                    }
                    catch (Exception ex)
                    {
                        Log.Write("DeleteScheduledMessageAsync error: " + ex);
                    }
                };

                btnRow.Children.Add(sendNowBtn);
                btnRow.Children.Add(delBtn);
                itemPanel.Children.Add(btnRow);

                stack.Children.Add(new Border
                {
                    BorderBrush = dividerBrush,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 8, 0, 8),
                    Child = itemPanel
                });
            }

            try { await dlg.ShowAsync(); } catch { }
        }

        private async void SendCurrentText(bool silent = false, long? effectId = null, string effectEmoticon = null)
        {
            if (_peer == null) return;

            if (_editTarget == null && _pendingPhotos.Count > 0)
            {
                var photosToSend = _pendingPhotos.ToList();
                _pendingPhotos.Clear();
                PendingPhotosBar.Visibility = Visibility.Collapsed;

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                int photoReplyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReplyOrEdit();
                MessageBoxInput.Focus(FocusState.Programmatic);
                MessageBoxInput.Text = string.Empty;
                ++_draftSyncSeq;
                _ = TelegramAppService.Instance.SaveCloudDraftAsync(_peer, string.Empty);
                UpdateSendOrMicButton();

                HistoryLoadingBar.Visibility = Visibility.Visible;
                try
                {
                    var svc = TelegramAppService.Instance;
                    var jpegs = photosToSend.Select(p => p.JpegBytes).Where(b => b != null && b.Length > 0).ToList();
                    if (jpegs.Count == 1)
                        await svc.SendPhotoAsync(_peer, jpegs[0], caption, photoReplyId, silent: silent);
                    else if (jpegs.Count > 1)
                        await svc.SendPhotoAlbumAsync(_peer, jpegs, caption, photoReplyId, silent: silent);

                    var updatedHistory = svc.GetCachedHistory(_peer);
                    PopulateHistory(updatedHistory, scrollToBottom: true);
                }
                catch (Exception ex)
                {
                    Log.Write("SendPendingPhotos error: " + ex);
                    ShowVoiceError(AppResources.Format("AttachFailedFmt", "Could not attach media: {0}", ex.Message));
                }
                finally
                {
                    HistoryLoadingBar.Visibility = Visibility.Collapsed;
                }
                return;
            }

            var text = (MessageBoxInput.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) return;

            if (_editTarget != null)
            {
                var editItem = _editTarget;
                ClearReplyOrEdit();
                MessageBoxInput.Focus(FocusState.Programmatic);
                MessageBoxInput.Text = string.Empty;
                TelegramAppService.Instance.SetDraft(_peer, string.Empty);
                try
                {
                    await TelegramAppService.Instance.EditMessageAsync(_peer, editItem.MessageId, text);
                    editItem.Text = text;
                    editItem.EditedText = AppResources.Get("EditedLabel", "edited");
                }
                catch (Exception ex)
                {
                    Log.Write("EditMessageAsync error: " + ex);
                }
                return;
            }

            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            var replyRef = _replyTarget;
            string quoteText = _replyQuoteText;
            int quoteOffset = _replyQuoteOffset;
            int topicId = _activeForumTopicId;
            ClearReplyOrEdit();
            SmartChatIntelligence.ParseFormattedEntities(text, out string cleanText, out MessageEntity[] parsedEntities);
            if (string.IsNullOrWhiteSpace(cleanText))
            {
                cleanText = text;
                parsedEntities = null;
            }
            MessageBoxInput.Focus(FocusState.Programmatic);
            MessageBoxInput.Text = string.Empty;
            ++_draftSyncSeq;
            _ = TelegramAppService.Instance.SaveCloudDraftAsync(_peer, string.Empty);
            UpdateSendOrMicButton();
            RefreshSmartRepliesBar();

            var optimistic = new MessageItem
            {
                MessageId = 0,
                OptimisticUtc = DateTime.UtcNow,
                IsOut = !_isChannel,
                IsChannelPost = _isChannel,
                BubbleBackground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBrush" : "OutgoingBubbleBrush", Color.FromArgb(255, 38, 38, 38)),
                BubbleBorder = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBorderBrush" : "OutgoingBubbleBorderBrush", Color.FromArgb(255, 58, 58, 58)),
                TextForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleForegroundBrush" : "OutgoingBubbleForegroundBrush", Colors.White),
                MetaForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "AppSubtleBrush" : "OutgoingMetaBrush", Color.FromArgb(255, 154, 154, 154)),
                SenderName = _isChannel ? _rawPeerTitle : null,
                SenderVisibility = _isChannel ? Visibility.Visible : Visibility.Collapsed,
                SenderBrush = PeerUiHelper.TelegramAccentBrush,
                Text = cleanText,
                Entities = parsedEntities,
                HasSpoilers = parsedEntities != null && parsedEntities.Any(ent => ent is MessageEntitySpoiler),
                ReplyToMessageId = replyId,
                ReplySender = replyRef != null ? (string.IsNullOrEmpty(replyRef.SenderName) ? _rawPeerTitle : replyRef.SenderName) : null,
                ReplyText = !string.IsNullOrWhiteSpace(quoteText) ? ("«" + quoteText + "»") : (replyRef != null ? replyRef.Text : null),
                TimeText = DateTime.Now.ToString("HH:mm"),
                StatusGlyph = "\u23F0",
                MessageFontSize = TelegramAppService.Instance.MessageFontSize,
                EffectId = effectId ?? 0L,
                EffectEmoticon = effectEmoticon
            };
            _messages.Add(optimistic);
            RecomputeGroupingRange(Math.Max(0, _messages.Count - 2));
            _preserveUnreadPosition = false;
            _chatUnreadCount = 0;
            if (_peer != null) TelegramAppService.Instance.SetSavedScrollAnchor(_peer, 0);
            UpdateListUpdatingScrollMode(true);
            ScrollToBottom();
            UpdateScrollDownFloatingUi();
            if (!string.IsNullOrEmpty(effectEmoticon))
                App.PlayMessageEffect(effectEmoticon);

            await SendOptimisticTextAsync(optimistic, replyId, silent, effectId, quoteText, quoteOffset, topicId);
        }

        private async System.Threading.Tasks.Task SendOptimisticTextAsync(MessageItem optimistic, int replyId, bool silent = false, long? effectId = null, string quoteText = null, int quoteOffset = 0, int topicId = 0)
        {
            optimistic.IsFailed = false;
            optimistic.StatusGlyph = "\u23F0";
            try
            {
                var sent = await TelegramAppService.Instance.SendTextMessageAsync(_peer, optimistic.Text, replyId, silent: silent, effectId: effectId, quoteText: quoteText, quoteOffset: quoteOffset, topicId: topicId, entities: optimistic.Entities);
                if (sent != null)
                {
                    int idx = _messages.IndexOf(optimistic);
                    ApplySentMessageInPlace(optimistic, sent);
                    if (idx >= 0) RecomputeGroupingRange(Math.Max(0, idx - 1));
                }
            }
            catch (Exception ex)
            {
                optimistic.IsFailed = true;
                optimistic.StatusGlyph = "!";
                Log.Write("SendTextMessageAsync error: " + ex);
            }
        }

        private void MessageRow_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (!_isMultiSelectMode) return;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null || item.MessageId <= 0 || item.IsDateSeparator || item.IsService) return;
            e.Handled = true;
            ToggleMessageSelection(item);
        }

        private async void StickerBubble_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item?.DocumentMedia == null) return;
            if (_isMultiSelectMode && item.MessageId > 0)
            {
                e.Handled = true;
                ToggleMessageSelection(item);
                return;
            }
            string mime = item.DocumentMedia.mime_type ?? string.Empty;
            if (mime.IndexOf("webm", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                e.Handled = true;
                await OpenVideoForItemAsync(item, 0);
            }
        }

        private async void MessageBubble_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null || _peer == null || item.MessageId <= 0 || item.IsService || item.IsDateSeparator || _isMultiSelectMode) return;
            if (TelegramAppService.IsSecretChatPeer(_peer)) return;
            e.Handled = true;
            string emoji = TelegramAppService.Instance.DoubleTapReactionEmoji;
            if (string.IsNullOrEmpty(emoji)) emoji = "❤️";
            try
            {
                await TelegramAppService.Instance.SendReactionAsync(_peer, item.MessageId, emoji);
            }
            catch (Exception ex)
            {
                Log.Write("DoubleTap reaction error: " + ex.Message);
            }
        }

        private async System.Threading.Tasks.Task OpenStoryFromMessageAsync(Peer storyPeer, int storyId)
        {
            try
            {
                var si = await TelegramAppService.Instance.GetStoryItemAsync(storyPeer, storyId);
                if (si == null)
                {
                    await UiDialogHelper.ShowMessageAsync(AppResources.Get("StoryLabel", "Story"), AppResources.Get("StoryUnavailable", "Story is no longer available"));
                    return;
                }
                if (si.media is MessageMediaPhoto smp && smp.photo is Photo sp)
                {
                    _viewerPhotos = new List<(int, Photo, ImageSource)> { (0, sp, null) };
                    _viewerPhotoIndex = 0;
                    await ShowViewerPhotoAtIndexAsync(0);
                    return;
                }
                if (si.media is MessageMediaDocument smd && smd.document is Document sd)
                {
                    await OpenVideoForDocumentAsync(sd, null, 0);
                    return;
                }
                if (!string.IsNullOrWhiteSpace(si.caption))
                {
                    await UiDialogHelper.ShowMessageAsync(AppResources.Get("StoryLabel", "Story"), si.caption);
                }
            }
            catch (Exception ex)
            {
                Log.Write("OpenStory error: " + ex.Message);
            }
        }

        private async void MessageBubble_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null) return;
            if (_isMultiSelectMode && item.MessageId > 0 && !item.IsDateSeparator && !item.IsService)
            {
                e.Handled = true;
                ToggleMessageSelection(item);
                return;
            }
            if (item.HasSpoilers && !item.SpoilersRevealed)
            {
                item.SpoilersRevealed = true;
                e.Handled = true;
                return;
            }
            if (item.IsFailed && !string.IsNullOrEmpty(item.Text) && _peer != null)
            {
                e.Handled = true;
                await SendOptimisticTextAsync(item, item.ReplyToMessageId);
                return;
            }
            if (string.Equals(item.InteractiveActionKind, "story", StringComparison.Ordinal) && item.StoryPeer != null && item.StoryId > 0)
            {
                e.Handled = true;
                await OpenStoryFromMessageAsync(item.StoryPeer, item.StoryId);
                return;
            }
            if (string.Equals(item.InteractiveActionKind, "geo", StringComparison.Ordinal) && (item.GeoLat != 0 || item.GeoLon != 0))
            {
                e.Handled = true;
                try
                {
                    var mapUri = new Uri(string.Format(CultureInfo.InvariantCulture, "bingmaps:?cp={0}~{1}&lvl=16", item.GeoLat, item.GeoLon));
                    await Launcher.LaunchUriAsync(mapUri);
                }
                catch { }
                return;
            }
            if (string.Equals(item.InteractiveActionKind, "contact", StringComparison.Ordinal) && item.ContactUserId > 0)
            {
                e.Handled = true;
                var svc = TelegramAppService.Instance;
                var contactPeer = new PeerUser { user_id = item.ContactUserId };
                svc.SelectedPeer = contactPeer;
                svc.SelectedWith = svc.GetPeerObject(contactPeer);
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
            }
        }

        private async void ReactionChip_Click(object sender, RoutedEventArgs e)
        {
            var chip = (sender as FrameworkElement)?.DataContext as ReactionChipItem;
            if (chip == null || _peer == null || chip.MessageId <= 0 || string.IsNullOrEmpty(chip.Emoji)) return;
            try
            {
                await TelegramAppService.Instance.SendReactionAsync(_peer, chip.MessageId, chip.Emoji);
            }
            catch (Exception ex)
            {
                Log.Write("SendReactionAsync error: " + ex);
            }
        }

        // --- Voice Message Recording (WP Recording Bar + Pure-C# Ogg/Opus) ---

        private void ShowVoiceError(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            VoiceErrorText.Text = message;
            VoiceErrorBanner.Visibility = Visibility.Visible;
        }

        private void DismissVoiceError_Click(object sender, RoutedEventArgs e)
        {
            VoiceErrorBanner.Visibility = Visibility.Collapsed;
        }

        private async void MicButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRecordingVoice || _stoppingVoice || _peer == null) return;
            VoiceErrorBanner.Visibility = Visibility.Collapsed;
            HideStickerPanel();
            StopVoicePlayback();

            try
            {
                var capture = new MediaCapture();
                var settings = new MediaCaptureInitializationSettings
                {
                    StreamingCaptureMode = StreamingCaptureMode.Audio
                };
                await capture.InitializeAsync(settings);

                var stream = new InMemoryRandomAccessStream();
                var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
                await capture.StartRecordToStreamAsync(profile, stream);

                _mediaCapture = capture;
                _voiceRecordStream = stream;
                _voiceReplyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                _voiceStartUtc = DateTime.UtcNow;
                _isRecordingVoice = true;

                VoiceTimerText.Text = AppResources.Get("RecordingPrefix", "Recording") + " 0:00";
                ComposerPanel.Visibility = Visibility.Collapsed;
                VoiceRecordPanel.Visibility = Visibility.Visible;

                TelegramAppService.Instance.SendTypingActionAsync(_peer, recordingVoice: true);

                if (_voiceTimer == null)
                {
                    _voiceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                    _voiceTimer.Tick += (s, a) =>
                    {
                        if (!_isRecordingVoice) return;
                        var elapsed = DateTime.UtcNow - _voiceStartUtc;
                        VoiceTimerText.Text = AppResources.Get("RecordingPrefix", "Recording") + " " + PeerUiHelper.FormatDuration(elapsed.TotalSeconds);
                        if ((DateTime.UtcNow - _lastTypingSentUtc).TotalSeconds >= 4.0)
                        {
                            _lastTypingSentUtc = DateTime.UtcNow;
                            TelegramAppService.Instance.SendTypingActionAsync(_peer, recordingVoice: true);
                        }
                    };
                }
                _voiceTimer.Start();
            }
            catch (UnauthorizedAccessException)
            {
                await CancelVoiceRecordingAsync();
                ShowVoiceError(AppResources.Get("MicPermissionDenied", "Microphone permission denied. Enable Microphone in Settings."));
            }
            catch (Exception ex)
            {
                await CancelVoiceRecordingAsync();
                Log.Write("StartVoiceRecording error: " + ex);
                ShowVoiceError(AppResources.Get("VoiceRecordFailed", "Unable to record voice message on this device."));
            }
        }

        private async void CancelVoiceButton_Click(object sender, RoutedEventArgs e)
        {
            await CancelVoiceRecordingAsync();
        }

        private async System.Threading.Tasks.Task CancelVoiceRecordingAsync()
        {
            _isRecordingVoice = false;
            try { _voiceTimer?.Stop(); } catch { }
            if (_mediaCapture != null)
            {
                try { await _mediaCapture.StopRecordAsync(); } catch { }
                try { _mediaCapture.Dispose(); } catch { }
                _mediaCapture = null;
            }
            if (_voiceRecordStream != null)
            {
                try { _voiceRecordStream.Dispose(); } catch { }
                _voiceRecordStream = null;
            }
            if (VoiceRecordPanel != null) VoiceRecordPanel.Visibility = Visibility.Collapsed;
            if (ComposerPanel != null && PeerUiHelper.CanSendMessages(_with, _peer))
                ComposerPanel.Visibility = Visibility.Visible;
        }

        private async void SendVoiceButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_isRecordingVoice || _stoppingVoice || _peer == null) return;
            _stoppingVoice = true;
            _isRecordingVoice = false;
            try { _voiceTimer?.Stop(); } catch { }

            byte[] wavBytes = null;
            double recordedSec = (DateTime.UtcNow - _voiceStartUtc).TotalSeconds;
            int replyId = _voiceReplyId;
            ClearReplyOrEdit();

            try
            {
                if (_mediaCapture != null)
                {
                    try { await _mediaCapture.StopRecordAsync(); } catch { }
                    try { _mediaCapture.Dispose(); } catch { }
                    _mediaCapture = null;
                }

                if (_voiceRecordStream != null)
                {
                    _voiceRecordStream.Seek(0);
                    using (var rs = _voiceRecordStream.AsStreamForRead())
                    using (var ms = new MemoryStream())
                    {
                        await rs.CopyToAsync(ms);
                        wavBytes = ms.ToArray();
                    }
                    try { _voiceRecordStream.Dispose(); } catch { }
                    _voiceRecordStream = null;
                }
            }
            finally
            {
                VoiceRecordPanel.Visibility = Visibility.Collapsed;
                if (PeerUiHelper.CanSendMessages(_with, _peer))
                    ComposerPanel.Visibility = Visibility.Visible;
                _stoppingVoice = false;
            }

            if (wavBytes == null || wavBytes.Length <= 44 || recordedSec < 0.35)
            {
                ShowVoiceError(AppResources.Get("VoiceTooShort", "Voice message too short."));
                return;
            }

            var optimistic = new MessageItem
            {
                MessageId = 0,
                OptimisticUtc = DateTime.UtcNow,
                IsOut = !_isChannel,
                IsChannelPost = _isChannel,
                MediaKind = MessageMediaKind.Voice,
                BubbleBackground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBrush" : "OutgoingBubbleBrush", Color.FromArgb(255, 38, 38, 38)),
                BubbleBorder = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBorderBrush" : "OutgoingBubbleBorderBrush", Color.FromArgb(255, 58, 58, 58)),
                TextForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleForegroundBrush" : "OutgoingBubbleForegroundBrush", Colors.White),
                MetaForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "AppSubtleBrush" : "OutgoingMetaBrush", Color.FromArgb(255, 154, 154, 154)),
                AudioTitle = AppResources.Get("VoiceMessage", "Voice message"),
                AudioSubtitle = PeerUiHelper.FormatDuration(recordedSec),
                TimeText = DateTime.Now.ToString("HH:mm"),
                StatusGlyph = "\u23F0",
                MessageFontSize = TelegramAppService.Instance.MessageFontSize
            };
            _messages.Add(optimistic);
            RecomputeGroupingRange(Math.Max(0, _messages.Count - 2));
            _preserveUnreadPosition = false;
            UpdateListUpdatingScrollMode(true);
            ScrollToBottom();
            UpdateScrollDownFloatingUi();

            try
            {
                var (oggBytes, durationSec, waveform) = await System.Threading.Tasks.Task.Run(() =>
                    OpusWavEncoder.EncodeWavBytesToOggOpus(wavBytes));

                var sent = await TelegramAppService.Instance.SendVoiceMessageAsync(_peer, oggBytes, durationSec, waveform, replyId);
                if (sent != null)
                {
                    int idx = _messages.IndexOf(optimistic);
                    ApplySentMessageInPlace(optimistic, sent);
                    if (idx >= 0) RecomputeGroupingRange(Math.Max(0, idx - 1));
                }
            }
            catch (Exception ex)
            {
                optimistic.IsFailed = true;
                optimistic.StatusGlyph = "!";
                Log.Write("SendVoiceMessageAsync error: " + ex);
                ShowVoiceError(AppResources.Get("VoiceEncodeFailed", "Failed to encode/send voice message."));
            }
        }

        // --- Emoji & Sticker Picker ---

        private async void EmojiToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (StickerEmojiPanel.Visibility == Visibility.Visible)
            {
                HideStickerPanel();
                MessageBoxInput.Focus(FocusState.Programmatic);
                return;
            }

            EnsureEmojiPickerInitialized();
            try { InputPane.GetForCurrentView().TryHide(); } catch { }
            KeyboardSpacer.Height = 0;
            StickerEmojiPanel.Visibility = Visibility.Visible;
            MetroAnimationHelper.PlaySwivelPopup(StickerEmojiPanel);
            EmojiToggleIcon.Source = new BitmapImage(new Uri("ms-appx:///Assets/Images/W10M/ic_keyboard_2x.png"));
            ShowEmojiTab();

            if (!_stickersLoaded)
            {
                await RefreshStickerTabsAsync();
            }
        }

        private async System.Threading.Tasks.Task RefreshStickerTabsAsync()
        {
            _stickersLoaded = true;
            StickerLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var sets = await TelegramAppService.Instance.GetInstalledStickerSetsAsync();
                _stickerTabs.Clear();
                if (sets != null)
                {
                    foreach (var s in sets.Take(20))
                    {
                        _stickerTabs.Add(new StickerPackTabItem
                        {
                            StickerSet = s,
                            Title = string.IsNullOrWhiteSpace(s.title) ? "Stickers" : s.title,
                            IsEmojiTab = false
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadStickerSets error: " + ex.Message);
            }
            finally
            {
                StickerLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void FeaturedStickersButton_Click(object sender, RoutedEventArgs e)
        {
            if (FeaturedStickersButton != null) FeaturedStickersButton.IsEnabled = false;
            try
            {
                if (await UiDialogHelper.ShowFeaturedStickersDialogAsync())
                {
                    _stickerSetsAutoOpened = false;
                    await RefreshStickerTabsAsync();
                    if (_stickerTabs.Count > 0)
                        await LoadStickerSetIntoGridAsync(_stickerTabs[0].StickerSet);
                }
            }
            finally
            {
                if (FeaturedStickersButton != null) FeaturedStickersButton.IsEnabled = true;
            }
        }

        private void HideStickerPanel()
        {
            StickerEmojiPanel.Visibility = Visibility.Collapsed;
            BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
            EmojiToggleIcon.Source = new BitmapImage(new Uri("ms-appx:///Assets/Images/W10M/ic_emoji_2x.png"));
        }

        private void ShowEmojiTab()
        {
            EmojiGridView.Visibility = Visibility.Visible;
            EmojiCategoryStrip.Visibility = Visibility.Visible;
            StickerGridView.Visibility = Visibility.Collapsed;
            StickerPackStrip.Visibility = Visibility.Collapsed;
            GifPanelGrid.Visibility = Visibility.Collapsed;
            EmojiModeIndicator.Visibility = Visibility.Visible;
            StickersModeIndicator.Visibility = Visibility.Collapsed;
            GifModeIndicator.Visibility = Visibility.Collapsed;
            EmojiModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            StickersModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
            GifModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
            if (_activeEmojiCategory == 0)
                LoadEmojiCategory(0);
        }

        private void LoadEmojiCategory(int cat)
        {
            if (cat < 0 || cat > 5) cat = 1;
            _activeEmojiCategory = cat;
            EmojiGridView.ItemsSource = EmojiHelper.GetCategoryItems(cat);
            EmojiCatInd0.Visibility = cat == 0 ? Visibility.Visible : Visibility.Collapsed;
            EmojiCatInd1.Visibility = cat == 1 ? Visibility.Visible : Visibility.Collapsed;
            EmojiCatInd2.Visibility = cat == 2 ? Visibility.Visible : Visibility.Collapsed;
            EmojiCatInd3.Visibility = cat == 3 ? Visibility.Visible : Visibility.Collapsed;
            EmojiCatInd4.Visibility = cat == 4 ? Visibility.Visible : Visibility.Collapsed;
            EmojiCatInd5.Visibility = cat == 5 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void EmojiCategoryButton_Click(object sender, RoutedEventArgs e)
        {
            var tag = (sender as FrameworkElement)?.Tag as string;
            if (int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cat))
                LoadEmojiCategory(cat);
        }

        private void EmojiBackspaceButton_Click(object sender, RoutedEventArgs e)
        {
            var cur = MessageBoxInput.Text ?? string.Empty;
            if (cur.Length == 0) return;
            MessageBoxInput.Text = EmojiHelper.DeleteLastGrapheme(cur);
            MessageBoxInput.SelectionStart = MessageBoxInput.Text.Length;
        }

        private async void EmojiModeButton_Click(object sender, RoutedEventArgs e)
        {
            ShowEmojiTab();
            await System.Threading.Tasks.Task.CompletedTask;
        }

        private async void StickersModeButton_Click(object sender, RoutedEventArgs e)
        {
            EmojiGridView.Visibility = Visibility.Collapsed;
            EmojiCategoryStrip.Visibility = Visibility.Collapsed;
            StickerGridView.Visibility = Visibility.Visible;
            StickerPackStrip.Visibility = Visibility.Visible;
            GifPanelGrid.Visibility = Visibility.Collapsed;
            EmojiModeIndicator.Visibility = Visibility.Collapsed;
            StickersModeIndicator.Visibility = Visibility.Visible;
            GifModeIndicator.Visibility = Visibility.Collapsed;
            StickersModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            EmojiModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
            GifModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));

            if (!_stickerSetsAutoOpened && _stickerTabs.Count > 0)
            {
                _stickerSetsAutoOpened = true;
                await LoadStickerSetIntoGridAsync(_stickerTabs[0].StickerSet);
            }
        }

        private async void GifModeButton_Click(object sender, RoutedEventArgs e)
        {
            EmojiGridView.Visibility = Visibility.Collapsed;
            EmojiCategoryStrip.Visibility = Visibility.Collapsed;
            StickerGridView.Visibility = Visibility.Collapsed;
            StickerPackStrip.Visibility = Visibility.Collapsed;
            GifPanelGrid.Visibility = Visibility.Visible;
            EmojiModeIndicator.Visibility = Visibility.Collapsed;
            StickersModeIndicator.Visibility = Visibility.Collapsed;
            GifModeIndicator.Visibility = Visibility.Visible;
            GifModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            EmojiModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
            StickersModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));

            if (!_gifsLoaded)
            {
                await LoadGifPickerAsync(GifSearchBox.Text);
            }
        }

        private async void StickerPackTab_Click(object sender, RoutedEventArgs e)
        {
            var tab = (sender as FrameworkElement)?.DataContext as StickerPackTabItem;
            if (tab?.StickerSet == null) return;
            await LoadStickerSetIntoGridAsync(tab.StickerSet);
        }

        private async System.Threading.Tasks.Task LoadStickerSetIntoGridAsync(StickerSet set)
        {
            if (set == null) return;
            EmojiGridView.Visibility = Visibility.Collapsed;
            StickerGridView.Visibility = Visibility.Visible;
            StickerLoadingBar.Visibility = Visibility.Visible;
            _pickerStickers.Clear();

            try
            {
                var setRes = await TelegramAppService.Instance.GetStickerSetAsync(set);
                if (setRes?.documents != null)
                {
                    foreach (var doc in setRes.documents.OfType<Document>())
                    {
                        var stAttr = doc.attributes?.OfType<DocumentAttributeSticker>().FirstOrDefault();
                        var item = new StickerPickerItem
                        {
                            Document = doc,
                            Emoji = !string.IsNullOrEmpty(stAttr?.alt) ? stAttr.alt : "🖼"
                        };
                        _pickerStickers.Add(item);
                        _ = LoadPickerStickerAsync(item);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("GetStickerSet error: " + ex);
            }
            finally
            {
                StickerLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async System.Threading.Tasks.Task LoadPickerStickerAsync(StickerPickerItem item)
        {
            var bmp = await TelegramAppService.Instance.LoadStickerAsync(item.Document);
            if (bmp != null) item.ImageSource = bmp;
        }

        private void EmojiGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as EmojiPickerItem;
            if (item == null || string.IsNullOrEmpty(item.EmojiString)) return;

            var text = MessageBoxInput.Text ?? string.Empty;
            int selStart = MessageBoxInput.SelectionStart;
            if (selStart < 0) selStart = 0;
            if (selStart > text.Length) selStart = text.Length;

            MessageBoxInput.Text = text.Substring(0, selStart) + item.EmojiString + text.Substring(selStart);
            MessageBoxInput.SelectionStart = selStart + item.EmojiString.Length;
            EmojiHelper.AddRecent(item.Hex);
        }

        private async void StickerGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as StickerPickerItem;
            if (item?.Document == null || _peer == null) return;

            if (TelegramAppService.Instance.ConfirmStickerSend)
            {
                var confirmDlg = new ContentDialog
                {
                    Title = AppResources.Get("ConfirmStickerTitle", "Send sticker?"),
                    Content = AppResources.Get("ConfirmStickerBody", "Send the selected sticker to this chat?"),
                    PrimaryButtonText = AppResources.Get("Send", "Send"),
                    SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
                };
                if (await UiDialogHelper.ShowSafeAsync(confirmDlg) != ContentDialogResult.Primary)
                    return;
            }

            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            ClearReplyOrEdit();
            HideStickerPanel();

            try
            {
                var sent = await TelegramAppService.Instance.SendStickerAsync(_peer, item.Document, replyId);
                if (sent != null)
                {
                    var built = BuildMessageItem(sent);
                    built.MediaImage = item.ImageSource;
                    _messages.Add(built);
                    RecomputeGrouping(_messages);
                    LoadMessageMediaAsync(built);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("SendStickerAsync error: " + ex);
            }
        }

        // --- Attachments (Photo / Video / Document / Poll / Checklist) & Premium ---

        private async void EditPendingPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            var att = (sender as FrameworkElement)?.DataContext as PendingPhotoAttachment;
            if (att?.JpegBytes == null || att.JpegBytes.Length == 0) return;

            var edited = await PhotoEditorDialog.EditPhotoAsync(att.JpegBytes);
            if (edited == null || edited.Length == 0) return;

            att.JpegBytes = edited;
            var previewBmp = new BitmapImage { DecodePixelWidth = 120 };
            using (var rms = new InMemoryRandomAccessStream())
            {
                await rms.WriteAsync(edited.AsBuffer());
                rms.Seek(0);
                await previewBmp.SetSourceAsync(rms);
            }
            att.Preview = previewBmp;
        }

        private void RemovePendingPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            var att = (sender as FrameworkElement)?.DataContext as PendingPhotoAttachment;
            if (att != null) _pendingPhotos.Remove(att);
            PendingPhotosBar.Visibility = _pendingPhotos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateSendOrMicButton();
        }

        private async void AttachPhotoItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var svc = TelegramAppService.Instance;
            try
            {
                await System.Threading.Tasks.Task.Delay(80);
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".bmp");

                IReadOnlyList<StorageFile> files;
                svc.IsPickerOpen = true;
                try
                {
                    files = await picker.PickMultipleFilesAsync();
                }
                finally
                {
                    svc.IsPickerOpen = false;
                }

                if (files == null || files.Count == 0) return;

                HistoryLoadingBar.Visibility = Visibility.Visible;
                foreach (var file in files.Take(10))
                {
                    if (_pendingPhotos.Count >= 10) break;
                    var jpegBytes = await svc.TranscodePhotoForUploadAsync(file);
                    if (jpegBytes == null || jpegBytes.Length == 0) continue;

                    var previewBmp = new BitmapImage { DecodePixelWidth = 120 };
                    using (var rms = new InMemoryRandomAccessStream())
                    {
                        await rms.WriteAsync(jpegBytes.AsBuffer());
                        rms.Seek(0);
                        await previewBmp.SetSourceAsync(rms);
                    }
                    _pendingPhotos.Add(new PendingPhotoAttachment
                    {
                        File = file,
                        JpegBytes = jpegBytes,
                        Preview = previewBmp
                    });
                }

                PendingPhotosBar.Visibility = _pendingPhotos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateSendOrMicButton();
                MessageBoxInput.Focus(FocusState.Programmatic);
            }
            catch (Exception ex)
            {
                Log.Write("AttachPhoto error: " + ex);
                ShowVoiceError(AppResources.Format("AttachFailedFmt", "Could not attach media: {0}", ex.Message));
            }
            finally
            {
                svc.IsPickerOpen = false;
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AttachVideoItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var svc = TelegramAppService.Instance;
            try
            {
                await System.Threading.Tasks.Task.Delay(80);
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.VideosLibrary
                };
                picker.FileTypeFilter.Add(".mp4");
                picker.FileTypeFilter.Add(".mov");
                picker.FileTypeFilter.Add(".wmv");

                StorageFile file;
                svc.IsPickerOpen = true;
                try
                {
                    file = await picker.PickSingleFileAsync();
                }
                finally
                {
                    svc.IsPickerOpen = false;
                }
                if (file == null) return;

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                MessageBoxInput.Text = string.Empty;
                int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReplyOrEdit();

                HistoryLoadingBar.Visibility = Visibility.Visible;
                using (var stream = await file.OpenStreamForReadAsync())
                {
                    var sent = await svc.SendVideoAsync(_peer, stream, file.Name, caption, replyId);
                    if (sent != null)
                    {
                        var built = BuildMessageItem(sent);
                        _messages.Add(built);
                        RecomputeGrouping(_messages);
                        LoadMessageMediaAsync(built);
                        ScrollToBottom();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("AttachVideo error: " + ex);
                ShowVoiceError(AppResources.Format("AttachFailedFmt", "Could not attach media: {0}", ex.Message));
            }
            finally
            {
                svc.IsPickerOpen = false;
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AttachFileItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var svc = TelegramAppService.Instance;
            try
            {
                await System.Threading.Tasks.Task.Delay(80);
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add("*");

                StorageFile file;
                svc.IsPickerOpen = true;
                try
                {
                    file = await picker.PickSingleFileAsync();
                }
                finally
                {
                    svc.IsPickerOpen = false;
                }
                if (file == null) return;

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                MessageBoxInput.Text = string.Empty;
                int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReplyOrEdit();

                HistoryLoadingBar.Visibility = Visibility.Visible;
                using (var stream = await file.OpenStreamForReadAsync())
                {
                    var sent = await svc.SendDocumentAsync(_peer, stream, file.Name, file.ContentType, caption, replyId);
                    if (sent != null)
                    {
                        var built = BuildMessageItem(sent);
                        _messages.Add(built);
                        RecomputeGrouping(_messages);
                        ScrollToBottom();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("AttachFile error: " + ex);
                ShowVoiceError(AppResources.Format("AttachFailedFmt", "Could not attach media: {0}", ex.Message));
            }
            finally
            {
                svc.IsPickerOpen = false;
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AttachPollItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;

            var questionBox = new TextBox
            {
                PlaceholderText = AppResources.Get("PollQuestionPlaceholder", "Ask a question..."),
                MaxLength = 255,
                Margin = new Thickness(0, 0, 0, 10)
            };

            var optionBoxes = new List<TextBox>();
            var optionsStack = new StackPanel();
            var correctCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 8) };

            void RebuildCorrectOptions()
            {
                int prev = correctCombo.SelectedIndex;
                correctCombo.Items.Clear();
                for (int i = 0; i < optionBoxes.Count; i++)
                {
                    var lbl = string.IsNullOrWhiteSpace(optionBoxes[i].Text) ? string.Format("#{0}", i + 1) : optionBoxes[i].Text.Trim();
                    correctCombo.Items.Add(lbl);
                }
                if (correctCombo.Items.Count > 0)
                    correctCombo.SelectedIndex = (prev >= 0 && prev < correctCombo.Items.Count) ? prev : 0;
            }

            void AddOptionBox()
            {
                if (optionBoxes.Count >= 8) return;
                var tb = new TextBox
                {
                    PlaceholderText = AppResources.Get("PollOptionPlaceholder", "Option"),
                    MaxLength = 100,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                tb.TextChanged += (s, a) => RebuildCorrectOptions();
                optionBoxes.Add(tb);
                optionsStack.Children.Add(tb);
                RebuildCorrectOptions();
            }

            AddOptionBox();
            AddOptionBox();

            var addOptBtn = new Button
            {
                Content = AppResources.Get("AddOptionPlus", "+ Add option"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10)
            };
            addOptBtn.Click += (s, a) => AddOptionBox();

            var anonSwitch = new ToggleSwitch { Header = AppResources.Get("PollAnonymous", "Anonymous voting"), IsOn = true, Margin = new Thickness(0, 0, 0, 6) };
            var multiSwitch = new ToggleSwitch { Header = AppResources.Get("PollMultipleChoice", "Multiple answers"), IsOn = false, Margin = new Thickness(0, 0, 0, 6) };
            var quizSwitch = new ToggleSwitch { Header = AppResources.Get("PollQuizMode", "Quiz mode"), IsOn = false, Margin = new Thickness(0, 0, 0, 6) };
            var solBox = new TextBox
            {
                PlaceholderText = AppResources.Get("PollExplanationPlaceholder", "Explanation (optional)"),
                MaxLength = 200,
                Visibility = Visibility.Collapsed
            };

            correctCombo.Header = AppResources.Get("PollCorrectAnswer", "Correct answer");
            quizSwitch.Toggled += (s, a) =>
            {
                bool q = quizSwitch.IsOn;
                multiSwitch.IsEnabled = !q;
                if (q) multiSwitch.IsOn = false;
                correctCombo.Visibility = q ? Visibility.Visible : Visibility.Collapsed;
                solBox.Visibility = q ? Visibility.Visible : Visibility.Collapsed;
                RebuildCorrectOptions();
            };

            var rootStack = new StackPanel();
            rootStack.Children.Add(questionBox);
            rootStack.Children.Add(optionsStack);
            rootStack.Children.Add(addOptBtn);
            rootStack.Children.Add(anonSwitch);
            rootStack.Children.Add(multiSwitch);
            rootStack.Children.Add(quizSwitch);
            rootStack.Children.Add(correctCombo);
            rootStack.Children.Add(solBox);
            Loc.RefreshTree(rootStack);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("CreatePollTitle", "New poll"),
                Content = new ScrollViewer { MaxHeight = 400, Content = rootStack },
                PrimaryButtonText = AppResources.Get("CreateAction", "Create"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;

            var qText = (questionBox.Text ?? string.Empty).Trim();
            var opts = optionBoxes.Select(b => (b.Text ?? string.Empty).Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
            if (string.IsNullOrEmpty(qText) || opts.Count < 2) return;

            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            ClearReplyOrEdit();
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                int correctIdx = 0;
                if (quizSwitch.IsOn && correctCombo.SelectedIndex >= 0)
                {
                    int mapped = 0;
                    for (int i = 0; i < optionBoxes.Count; i++)
                    {
                        if (string.IsNullOrWhiteSpace(optionBoxes[i].Text)) continue;
                        if (i == correctCombo.SelectedIndex) { correctIdx = mapped; break; }
                        mapped++;
                    }
                }
                var sent = await TelegramAppService.Instance.SendPollAsync(
                    _peer,
                    qText,
                    opts,
                    anonSwitch.IsOn,
                    multiSwitch.IsOn,
                    quizSwitch.IsOn,
                    correctIdx,
                    solBox.Text,
                    replyId);
                if (sent != null)
                {
                    var built = BuildMessageItem(sent);
                    _messages.Add(built);
                    RecomputeGrouping(_messages);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("SendPollAsync error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AttachChecklistItem_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (_peer == null || !svc.IsCurrentUserPremium) return;

            var titleBox = new TextBox
            {
                PlaceholderText = AppResources.Get("ChecklistTitlePlaceholder", "Checklist title..."),
                MaxLength = 128,
                Margin = new Thickness(0, 0, 0, 10)
            };

            var itemBoxes = new List<TextBox>();
            var itemsStack = new StackPanel();
            void AddChecklistBox()
            {
                if (itemBoxes.Count >= 10) return;
                var tb = new TextBox
                {
                    PlaceholderText = AppResources.Get("ChecklistItemPlaceholder", "Task"),
                    MaxLength = 128,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                itemBoxes.Add(tb);
                itemsStack.Children.Add(tb);
            }

            AddChecklistBox();
            AddChecklistBox();

            var addBtn = new Button
            {
                Content = AppResources.Get("AddItemPlus", "+ Add item"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 0, 0, 10)
            };
            addBtn.Click += (s, a) => AddChecklistBox();

            var allowCompleteSwitch = new ToggleSwitch { Header = AppResources.Get("AllowOthersComplete", "Others can mark tasks"), IsOn = true, Margin = new Thickness(0, 0, 0, 6) };
            var allowAppendSwitch = new ToggleSwitch { Header = AppResources.Get("AllowOthersAppend", "Others can add tasks"), IsOn = false };

            var root = new StackPanel();
            root.Children.Add(titleBox);
            root.Children.Add(itemsStack);
            root.Children.Add(addBtn);
            root.Children.Add(allowCompleteSwitch);
            root.Children.Add(allowAppendSwitch);
            Loc.RefreshTree(root);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("CreateChecklistTitle", "New checklist"),
                Content = new ScrollViewer { MaxHeight = 380, Content = root },
                PrimaryButtonText = AppResources.Get("CreateAction", "Create"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
            var t = (titleBox.Text ?? string.Empty).Trim();
            var entries = itemBoxes.Select(b => (b.Text ?? string.Empty).Trim()).Where(s => !string.IsNullOrEmpty(s)).ToList();
            if (string.IsNullOrEmpty(t) || entries.Count == 0) return;

            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            ClearReplyOrEdit();
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var sent = await svc.SendChecklistAsync(_peer, t, entries, allowCompleteSwitch.IsOn, allowAppendSwitch.IsOn, replyId);
                if (sent != null)
                {
                    var built = BuildMessageItem(sent);
                    _messages.Add(built);
                    RecomputeGrouping(_messages);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("SendChecklistAsync error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void TodoItem_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var row = (sender as FrameworkElement)?.DataContext as TodoRowItem;
            if (row == null || !row.CanToggle || _peer == null || row.MessageId <= 0) return;
            bool nextState = !row.IsCompleted;
            row.IsCompleted = nextState;
            try
            {
                await TelegramAppService.Instance.ToggleTodoItemAsync(_peer, row.MessageId, row.ItemId, nextState);
            }
            catch (Exception ex)
            {
                row.IsCompleted = !nextState;
                Log.Write("ToggleTodoItem error: " + ex);
            }
        }

        private async void TranscribeVoiceButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (_peer == null) return;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null || item.MessageId <= 0) return;

            item.TranscribedText = AppResources.Get("TranscribingLabel", "Transcribing...");
            try
            {
                var (text, pending, _) = await svc.TranscribeVoiceAsync(_peer, item.MessageId);
                if (!string.IsNullOrWhiteSpace(text))
                    item.TranscribedText = text;
                else if (!pending)
                    item.TranscribedText = AppResources.Get("TranscribeFailed", "Unable to transcribe audio");
            }
            catch
            {
                item.TranscribedText = AppResources.Get("TranscribeFailed", "Unable to transcribe audio");
            }
        }

        private void OnTranscriptionUpdated(object sender, (Peer peer, int msgId, string text, bool pending) args)
        {
            if (_peer == null || args.peer == null) return;
            if (TelegramAppService.GetPeerKey(args.peer) != TelegramAppService.GetPeerKey(_peer)) return;
            var item = _messages.FirstOrDefault(m => m.MessageId == args.msgId);
            if (item != null && !string.IsNullOrWhiteSpace(args.text))
                item.TranscribedText = args.text;
        }

        // --- Channel Mute / Join Actions ---

        private async void ChannelMuteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            ChannelMuteButton.IsEnabled = false;
            try
            {
                bool targetMute = !_isMuted;
                await TelegramAppService.Instance.SetMutePeerAsync(_peer, targetMute);
                _isMuted = targetMute;
                RefreshMuteButtonUi();
            }
            catch (Exception ex)
            {
                Log.Write("ChannelMuteButton error: " + ex);
            }
            finally
            {
                ChannelMuteButton.IsEnabled = true;
            }
        }

        private async void JoinPeerButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(_with is Channel ch)) return;
            JoinPeerButton.IsEnabled = false;
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                _with = await TelegramAppService.Instance.JoinChannelAsync(ch);
                BindHeader();
                UpdateBottomBarMode();
            }
            catch (Exception ex)
            {
                Log.Write("JoinPeer error: " + ex);
            }
            finally
            {
                JoinPeerButton.IsEnabled = true;
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        // --- Media Players (Voice Opus WAV / Video / Docs / Links / Polls) ---

        private void OnMusicPlayerPlaybackStateChanged(object sender, EventArgs e)
        {
            var mp = App.MusicPlayer;
            if (mp == null) return;
            for (int i = 0; i < _messages.Count; i++)
            {
                var m = _messages[i];
                if (m != null && m.MediaKind == MessageMediaKind.Audio)
                    m.IsPlaying = mp.IsTrackPlaying(_peer, m.MessageId);
            }
        }

        private async void AudioMedia_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item?.DocumentMedia == null) return;

            if (item.MediaKind == MessageMediaKind.Audio && App.MusicPlayer != null)
            {
                if (App.MusicPlayer.IsTrackCurrent(_peer, item.MessageId))
                {
                    App.MusicPlayer.TogglePlayPause();
                    return;
                }

                StopVoicePlayback();
                var queue = new List<Controls.MusicTrackEntry>();
                int startIdx = 0;
                for (int i = 0; i < _messages.Count; i++)
                {
                    var cand = _messages[i];
                    if (cand != null && cand.MediaKind == MessageMediaKind.Audio && cand.DocumentMedia != null)
                    {
                        var audAttr = cand.DocumentMedia.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
                        if (ReferenceEquals(cand, item) || (cand.MessageId > 0 && cand.MessageId == item.MessageId))
                            startIdx = queue.Count;
                        queue.Add(new Controls.MusicTrackEntry
                        {
                            Peer = _peer,
                            MessageId = cand.MessageId,
                            Document = cand.DocumentMedia,
                            Title = cand.AudioTitle,
                            Performer = audAttr?.performer,
                            DurationSeconds = audAttr != null ? audAttr.duration : 0
                        });
                    }
                }
                if (queue.Count > 0)
                    await App.MusicPlayer.PlayQueueAsync(queue, startIdx);
                return;
            }

            if (_playingAudioItem == item)
            {
                StopVoicePlayback();
                return;
            }

            await PlayAudioItemAsync(item);
        }

        private async System.Threading.Tasks.Task PlayAudioItemAsync(MessageItem item, int seekSeconds = 0)
        {
            if (item?.DocumentMedia == null) return;
            _pendingAudioSeekSeconds = Math.Max(0, seekSeconds);
            StopVoicePlayback();
            item.IsDownloading = true;
            item.DownloadProgress = 0;

            var progress = new Progress<double>(pct =>
                Execute.BeginOnUIThread(() => item.DownloadProgress = pct));

            try
            {
                var (path, mime) = await TelegramAppService.Instance.GetVoiceOrAudioFileAsync(item.DocumentMedia, progress);
                item.IsDownloading = false;
                if (string.IsNullOrEmpty(path))
                {
                    _pendingAudioSeekSeconds = 0;
                    return;
                }

                var file = await StorageFile.GetFileFromPathAsync(path);
                _activeAudioStream = await file.OpenAsync(FileAccessMode.Read);
                _playingAudioItem = item;
                item.IsPlaying = true;
                VoiceAudioElement.SetSource(_activeAudioStream, mime);
                VoiceAudioElement.Play();
            }
            catch (Exception ex)
            {
                item.IsDownloading = false;
                item.IsPlaying = false;
                _pendingAudioSeekSeconds = 0;
                Log.Write("Voice/Audio playback error: " + ex);
            }
        }

        private void StopVoicePlayback()
        {
            try { VoiceAudioElement.Stop(); } catch { }
            try { VoiceAudioElement.Source = null; } catch { }
            if (_playingAudioItem != null)
            {
                _playingAudioItem.IsPlaying = false;
                _playingAudioItem = null;
            }
            if (_activeAudioStream != null)
            {
                try { _activeAudioStream.Dispose(); } catch { }
                _activeAudioStream = null;
            }
        }

        private static string FormatSpeedLabel(double rate)
        {
            if (rate >= 1.9) return "2x";
            if (rate >= 1.4) return "1.5x";
            return "1x";
        }

        private void VoiceSpeedButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe)
            {
                // Keep row tap from toggling playback simultaneously
            }
            if (_voicePlaybackRate < 1.4) _voicePlaybackRate = 1.5;
            else if (_voicePlaybackRate < 1.9) _voicePlaybackRate = 2.0;
            else _voicePlaybackRate = 1.0;

            try
            {
                VoiceAudioElement.DefaultPlaybackRate = _voicePlaybackRate;
                VoiceAudioElement.PlaybackRate = _voicePlaybackRate;
            }
            catch { }

            string lbl = FormatSpeedLabel(_voicePlaybackRate);
            foreach (var m in _messages)
                if (m != null) m.PlaybackSpeedLabel = lbl;
        }

        private void VoiceAudioElement_MediaOpened(object sender, RoutedEventArgs e)
        {
            try
            {
                VoiceAudioElement.DefaultPlaybackRate = _voicePlaybackRate;
                VoiceAudioElement.PlaybackRate = _voicePlaybackRate;
                if (_pendingAudioSeekSeconds > 0 && VoiceAudioElement.CanSeek)
                {
                    VoiceAudioElement.Position = TimeSpan.FromSeconds(_pendingAudioSeekSeconds);
                    _pendingAudioSeekSeconds = 0;
                }
            }
            catch { }
        }

        private async void VoiceAudioElement_MediaEnded(object sender, RoutedEventArgs e)
        {
            var endedItem = _playingAudioItem;
            StopVoicePlayback();

            if (endedItem != null && endedItem.MediaKind == MessageMediaKind.Voice)
            {
                int idx = _messages.IndexOf(endedItem);
                if (idx >= 0)
                {
                    for (int i = idx + 1; i < _messages.Count; i++)
                    {
                        var cand = _messages[i];
                        if (cand != null && cand.MediaKind == MessageMediaKind.Voice && cand.DocumentMedia != null)
                        {
                            await PlayAudioItemAsync(cand);
                            break;
                        }
                    }
                }
            }
        }

        private void VoiceAudioElement_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            Log.Write("VoiceAudioElement failed: " + e.ErrorMessage);
            StopVoicePlayback();
        }

        private async void VideoMedia_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (_isMultiSelectMode && item != null && item.MessageId > 0)
            {
                ToggleMessageSelection(item);
                return;
            }
            await OpenVideoForItemAsync(item, 0);
        }

        private System.Threading.Tasks.Task OpenVideoForItemAsync(MessageItem item, int seekSeconds)
        {
            return OpenVideoForDocumentAsync(item?.DocumentMedia, item, seekSeconds);
        }

        private async System.Threading.Tasks.Task OpenVideoForDocumentAsync(Document doc, MessageItem progressItem, int seekSeconds)
        {
            if (doc == null) return;
            _pendingVideoSeekSeconds = Math.Max(0, seekSeconds);

            string ext = TelegramClient.UWP.Models.PeerUiHelper.InferExtensionFromDocument(doc, ".mp4");
            if (string.IsNullOrEmpty(ext) || ext == ".bin") ext = ".mp4";

            if (progressItem != null)
            {
                progressItem.IsDownloading = true;
                progressItem.DownloadProgress = 0;
            }
            var progress = progressItem != null
                ? new Progress<double>(pct => Execute.BeginOnUIThread(() => progressItem.DownloadProgress = pct))
                : null;

            try
            {
                var path = await TelegramAppService.Instance.GetDocumentFileAsync(doc, ext, progress);
                if (progressItem != null) progressItem.IsDownloading = false;
                if (string.IsNullOrEmpty(path))
                {
                    _pendingVideoSeekSeconds = 0;
                    return;
                }

                _viewerVideoDoc = doc;
                _viewerVideoPath = path;

                var file = await StorageFile.GetFileFromPathAsync(path);
                _activeVideoStream?.Dispose();
                _activeVideoStream = await file.OpenAsync(FileAccessMode.Read);
                VideoViewerOverlay.Visibility = Visibility.Visible;
                if (VideoSpeedButton != null)
                    VideoSpeedButton.Content = FormatSpeedLabel(_videoPlaybackRate);
                FullScreenVideoPlayer.SetSource(_activeVideoStream, string.IsNullOrEmpty(doc.mime_type) ? "video/mp4" : doc.mime_type);
                FullScreenVideoPlayer.Play();
            }
            catch (Exception ex)
            {
                if (progressItem != null) progressItem.IsDownloading = false;
                _pendingVideoSeekSeconds = 0;
                Log.Write("Video playback error: " + ex);
            }
        }

        private async void FullScreenVideoPlayer_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            string path = _viewerVideoPath;
            CloseVideoViewer();
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                try
                {
                    var file = await StorageFile.GetFileFromPathAsync(path);
                    await Launcher.LaunchFileAsync(file);
                }
                catch { }
            }
        }

        private void FullScreenVideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
        {
            try
            {
                FullScreenVideoPlayer.DefaultPlaybackRate = _videoPlaybackRate;
                FullScreenVideoPlayer.PlaybackRate = _videoPlaybackRate;
                if (_pendingVideoSeekSeconds > 0 && FullScreenVideoPlayer.CanSeek)
                {
                    FullScreenVideoPlayer.Position = TimeSpan.FromSeconds(_pendingVideoSeekSeconds);
                    _pendingVideoSeekSeconds = 0;
                }
            }
            catch { }
        }

        private void VideoSpeedButton_Click(object sender, RoutedEventArgs e)
        {
            if (_videoPlaybackRate < 1.4) _videoPlaybackRate = 1.5;
            else if (_videoPlaybackRate < 1.9) _videoPlaybackRate = 2.0;
            else _videoPlaybackRate = 1.0;

            try
            {
                FullScreenVideoPlayer.DefaultPlaybackRate = _videoPlaybackRate;
                FullScreenVideoPlayer.PlaybackRate = _videoPlaybackRate;
            }
            catch { }

            if (VideoSpeedButton != null)
                VideoSpeedButton.Content = FormatSpeedLabel(_videoPlaybackRate);
        }

        private async void TimestampChip_Click(object sender, RoutedEventArgs e)
        {
            var chip = (sender as FrameworkElement)?.DataContext as TimestampChipItem;
            if (chip == null) return;

            MessageItem sourceMsg = _messages.FirstOrDefault(m => m.MessageId > 0 && m.MessageId == chip.MessageId);
            MessageItem targetMedia = null;
            if (sourceMsg != null && (sourceMsg.MediaKind == MessageMediaKind.Video || sourceMsg.MediaKind == MessageMediaKind.RoundVideo || sourceMsg.MediaKind == MessageMediaKind.Voice || sourceMsg.MediaKind == MessageMediaKind.Audio))
            {
                targetMedia = sourceMsg;
            }
            else if (sourceMsg != null && sourceMsg.ReplyToMessageId > 0)
            {
                targetMedia = _messages.FirstOrDefault(m => m.MessageId == sourceMsg.ReplyToMessageId);
            }
            if (targetMedia == null && sourceMsg != null)
            {
                int idx = _messages.IndexOf(sourceMsg);
                for (int i = idx - 1; i >= 0; i--)
                {
                    var cand = _messages[i];
                    if (cand != null && (cand.MediaKind == MessageMediaKind.Video || cand.MediaKind == MessageMediaKind.RoundVideo || cand.MediaKind == MessageMediaKind.Voice || cand.MediaKind == MessageMediaKind.Audio))
                    {
                        targetMedia = cand;
                        break;
                    }
                }
            }

            if (targetMedia?.DocumentMedia == null) return;
            if (targetMedia.MediaKind == MessageMediaKind.Video || targetMedia.MediaKind == MessageMediaKind.RoundVideo)
            {
                await OpenVideoForItemAsync(targetMedia, chip.Seconds);
            }
            else if (_playingAudioItem == targetMedia)
            {
                try
                {
                    if (VoiceAudioElement.CanSeek)
                        VoiceAudioElement.Position = TimeSpan.FromSeconds(chip.Seconds);
                    VoiceAudioElement.Play();
                }
                catch { }
            }
            else
            {
                await PlayAudioItemAsync(targetMedia, chip.Seconds);
            }
        }

        private async void DocMedia_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null) return;
            if (_isMultiSelectMode && item.MessageId > 0)
            {
                ToggleMessageSelection(item);
                return;
            }
            if (item.DocumentMedia == null) return;

            string ext = TelegramClient.UWP.Models.PeerUiHelper.InferExtensionFromDocument(item.DocumentMedia, item.DocumentFileName);

            item.IsDownloading = true;
            item.DownloadProgress = 0;
            var progress = new Progress<double>(pct =>
                Execute.BeginOnUIThread(() => item.DownloadProgress = pct));

            try
            {
                var path = await TelegramAppService.Instance.GetDocumentFileAsync(item.DocumentMedia, ext, progress);
                item.IsDownloading = false;
                if (string.IsNullOrEmpty(path)) return;

                var file = await StorageFile.GetFileFromPathAsync(path);
                await Launcher.LaunchFileAsync(file);
            }
            catch (Exception ex)
            {
                item.IsDownloading = false;
                Log.Write("Doc open error: " + ex);
            }
        }

        private async void WebPage_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (string.IsNullOrEmpty(item?.WebPageUrl)) return;
            try
            {
                if (Uri.TryCreate(item.WebPageUrl, UriKind.Absolute, out var uri))
                    await App.OpenOrHandleTelegramUriAsync(uri);
            }
            catch { }
        }

        private async void PollOptionButton_Click(object sender, RoutedEventArgs e)
        {
            var opt = (sender as FrameworkElement)?.DataContext as PollOptionItem;
            if (opt == null || !opt.CanVote || _peer == null) return;

            var btn = sender as Button;
            if (btn != null) btn.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.VotePollAsync(_peer, opt.MessageId, opt.OptionId);
            }
            catch (Exception ex)
            {
                Log.Write("VotePoll error: " + ex);
            }
            finally
            {
                if (btn != null) btn.IsEnabled = true;
            }
        }

        // --- Fast Zero-Lag Metro Hold Action Overlay & Actions ---

        private DateTime _lastMessageHoldUtc;
        private MessageItem _contextMenuTarget;

        private void MessageRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
                _lastMessageHoldUtc = DateTime.UtcNow;
                OpenFastMessageActionPopup(sender as FrameworkElement);
            }
        }

        private void MessageRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if ((DateTime.UtcNow - _lastMessageHoldUtc).TotalMilliseconds < 900)
                return;
            OpenFastMessageActionPopup(sender as FrameworkElement);
        }

        private bool CanPinMessages()
        {
            if (_peer == null || TelegramAppService.IsSecretChatPeer(_peer)) return false;
            if (_peer is PeerUser || _peer is PeerChat) return true;
            if (_with is Channel ch)
            {
                if (ch.flags.HasFlag(Channel.Flags.megagroup) && (ch.banned_rights == null || !ch.banned_rights.flags.HasFlag(ChatBannedRights.Flags.pin_messages)))
                    return true;
                if (ch.flags.HasFlag(Channel.Flags.creator)) return true;
                if (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.pin_messages))
                    return true;
            }
            return false;
        }

        private void OpenFastMessageActionPopup(FrameworkElement anchor)
        {
            var item = anchor?.DataContext as MessageItem;
            if (item == null || item.IsService || item.IsDateSeparator) return;

            _contextMenuTarget = item;
            bool isSecret = TelegramAppService.IsSecretChatPeer(_peer);
            bool canSend = isSecret
                ? (TelegramAppService.Instance.GetSecretChatInfo(_peer)?.State == SecretChatState.Active)
                : PeerUiHelper.CanSendMessages(_with, _peer);

            MsgActRetryBtn.Visibility = (item.IsFailed && !string.IsNullOrEmpty(item.Text)) ? Visibility.Visible : Visibility.Collapsed;

            string otpCode = !string.IsNullOrEmpty(item.Text) ? SmartChatIntelligence.ExtractOtpCode(item.Text) : null;
            if (!string.IsNullOrEmpty(otpCode))
            {
                MsgActSmartCodeBtn.Content = AppResources.Format("SmartCopyCodeFmt", "Copy code {0}", otpCode);
                MsgActSmartCodeBtn.Tag = otpCode;
                MsgActSmartCodeBtn.Visibility = Visibility.Visible;
            }
            else
            {
                MsgActSmartCodeBtn.Visibility = Visibility.Collapsed;
            }

            MsgActReplyBtn.Visibility = (canSend && !isSecret && item.MessageId > 0) ? Visibility.Visible : Visibility.Collapsed;
            MsgActQuoteBtn.Visibility = (canSend && !isSecret && item.MessageId > 0 && !string.IsNullOrWhiteSpace(item.Text)) ? Visibility.Visible : Visibility.Collapsed;
            MsgActForwardBtn.Visibility = (!isSecret && item.MessageId > 0) ? Visibility.Visible : Visibility.Collapsed;
            MsgActSaveToCloudBtn.Visibility = (!isSecret && item.MessageId > 0 && !(_peer is PeerUser puSelf && puSelf.user_id == TelegramAppService.Instance.CurrentUserId))
                ? Visibility.Visible : Visibility.Collapsed;
            MsgActSelectBtn.Visibility = (!isSecret && item.MessageId > 0 && !item.IsDateSeparator && !item.IsService)
                ? Visibility.Visible : Visibility.Collapsed;
            MsgActCopyBtn.Visibility = !string.IsNullOrEmpty(item.Text) ? Visibility.Visible : Visibility.Collapsed;
            MsgActCopyLinkBtn.Visibility = (item.MessageId > 0 && _peer is PeerChannel) ? Visibility.Visible : Visibility.Collapsed;

            if (item.MessageId > 0 && CanPinMessages())
            {
                MsgActPinBtn.Content = (item.MessageId == _pinnedMsgId)
                    ? AppResources.Get("UnpinMessageMenu", "Unpin")
                    : AppResources.Get("PinMessageMenu", "Pin");
                MsgActPinBtn.Visibility = Visibility.Visible;
            }
            else
            {
                MsgActPinBtn.Visibility = Visibility.Collapsed;
            }

            if (item.MessageId != 0 && !item.IsDateSeparator && !item.IsService)
            {
                MsgActBookmarkBtn.Content = item.IsBookmarked
                    ? AppResources.Get("RemoveBookmarkAction", "Remove bookmark")
                    : AppResources.Get("AddBookmarkAction", "Bookmark message");
                MsgActBookmarkBtn.Visibility = Visibility.Visible;
            }
            else
            {
                MsgActBookmarkBtn.Visibility = Visibility.Collapsed;
            }

            var reminderHint = !string.IsNullOrEmpty(item.Text) ? SmartChatIntelligence.ExtractReminderHint(item.Text) : null;
            if (reminderHint != null)
            {
                MsgActReminderBtn.Content = AppResources.Format("SmartReminderAtFmt", "Remind at {0}", reminderHint.Label);
                MsgActReminderBtn.Visibility = Visibility.Visible;
            }
            else
            {
                MsgActReminderBtn.Visibility = Visibility.Collapsed;
            }

            if (item.MessageId > 0 && !string.IsNullOrEmpty(item.Text) && TelegramAppService.Instance.TranslateMessagesEnabled)
            {
                MsgActTranslateBtn.Content = string.IsNullOrEmpty(item.TranslatedText)
                    ? AppResources.Get("Translate", "Translate")
                    : AppResources.Get("HideTranslation", "Hide translation");
                MsgActTranslateBtn.Visibility = Visibility.Visible;
            }
            else
            {
                MsgActTranslateBtn.Visibility = Visibility.Collapsed;
            }

            MsgActEditBtn.Visibility = (canSend && !isSecret && item.MessageId > 0 && item.IsOut && !string.IsNullOrEmpty(item.Text)) ? Visibility.Visible : Visibility.Collapsed;
            MsgActReplaceMediaBtn.Visibility = (canSend && !isSecret && item.MessageId > 0 && item.IsOut && (item.MediaKind == MessageMediaKind.Photo || item.MediaKind == MessageMediaKind.Video || item.MediaKind == MessageMediaKind.Document)) ? Visibility.Visible : Visibility.Collapsed;
            MsgActSaveMediaBtn.Visibility = (item.PhotoMedia != null || item.DocumentMedia != null) ? Visibility.Visible : Visibility.Collapsed;
            MsgActSaveGifBtn.Visibility = (item.MediaKind == MessageMediaKind.Gif && item.DocumentMedia != null) ? Visibility.Visible : Visibility.Collapsed;

            bool canDelete = item.MessageId > 0 && (item.IsOut || !PeerUiHelper.IsBroadcastChannel(_with)
                || (_with is Channel ch && (ch.flags.HasFlag(Channel.Flags.creator) || (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.delete_messages)))));
            MsgActDeleteBtn.Visibility = canDelete ? Visibility.Visible : Visibility.Collapsed;

            MessageActionOverlay.Visibility = Visibility.Visible;
            MetroAnimationHelper.PlaySwivelPopup(MessageActionSheet);
        }

        private void CloseFastMessageActionPopup()
        {
            MessageActionOverlay.Visibility = Visibility.Collapsed;
        }

        private void MessageActionOverlay_BackdropTapped(object sender, TappedRoutedEventArgs e)
        {
            CloseFastMessageActionPopup();
        }

        private void MessageActionSheet_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
        }

        private async void MsgQuickReaction_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            var emoji = (sender as FrameworkElement)?.Tag as string;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0 || string.IsNullOrEmpty(emoji)) return;
            try
            {
                await TelegramAppService.Instance.SendReactionAsync(_peer, item.MessageId, emoji);
            }
            catch (Exception ex)
            {
                Log.Write("SendReactionAsync menu error: " + ex);
            }
        }

        private void MsgActSmartCodeBtn_Click(object sender, RoutedEventArgs e)
        {
            var code = MsgActSmartCodeBtn.Tag as string;
            CloseFastMessageActionPopup();
            if (string.IsNullOrEmpty(code)) return;
            var pkg = new DataPackage();
            pkg.SetText(code);
            Clipboard.SetContent(pkg);
        }

        private async void MsgActRetryBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item != null && item.IsFailed && !string.IsNullOrEmpty(item.Text))
                await SendOptimisticTextAsync(item, item.ReplyToMessageId);
        }

        private void MsgActReplyBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0) return;
            _editTarget = null;
            _replyQuoteText = null;
            _replyQuoteOffset = 0;
            _replyTarget = item;
            ReplyBannerTitle.Text = AppResources.Format("ReplyToFmt", "Reply to {0}", string.IsNullOrEmpty(item.SenderName) ? _rawPeerTitle : item.SenderName);
            ReplyBannerBody.Text = !string.IsNullOrEmpty(item.Text) ? item.Text : PeerUiHelper.FormatMediaTag((item.RawMessage as Message)?.media);
            ReplyBanner.Visibility = Visibility.Visible;
            MessageBoxInput.Focus(FocusState.Programmatic);
            UpdateSendOrMicButton();
        }

        private void MsgActQuoteBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item != null && !string.IsNullOrWhiteSpace(item.Text))
                _ = ShowQuoteReplyDialogAsync(item);
        }

        private bool _isMultiSelectMode;

        private void EnterMultiSelectMode(MessageItem initialItem)
        {
            _isMultiSelectMode = true;
            if (initialItem != null && initialItem.MessageId > 0)
                initialItem.IsMultiSelected = true;
            MultiSelectBar.Visibility = Visibility.Visible;
            UpdateMultiSelectCount();
        }

        private void ExitMultiSelectMode()
        {
            _isMultiSelectMode = false;
            if (_messages != null)
            {
                foreach (var m in _messages)
                {
                    if (m != null && m.IsMultiSelected)
                        m.IsMultiSelected = false;
                }
            }
            if (MultiSelectBar != null)
                MultiSelectBar.Visibility = Visibility.Collapsed;
        }

        private void ToggleMessageSelection(MessageItem item)
        {
            if (item == null || item.MessageId <= 0 || item.IsDateSeparator || item.IsService) return;
            item.IsMultiSelected = !item.IsMultiSelected;
            UpdateMultiSelectCount();
        }

        private void UpdateMultiSelectCount()
        {
            int cnt = _messages?.Count(m => m != null && m.IsMultiSelected) ?? 0;
            if (cnt <= 0)
            {
                ExitMultiSelectMode();
                return;
            }
            MultiSelectCountText.Text = AppResources.Format("SelectedCountFmt", "Selected: {0}", cnt);
        }

        private void MsgActForwardBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item != null && item.MessageId > 0)
                ShowForwardDialogAsync(item);
        }

        private async void MsgActSaveToCloudBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0 || _peer == null) return;
            try
            {
                var svc = TelegramAppService.Instance;
                var savedPeer = new PeerUser { user_id = svc.CurrentUserId };
                var ids = (item.AlbumMessageIds != null && item.AlbumMessageIds.Count > 1)
                    ? item.AlbumMessageIds.ToArray()
                    : new[] { item.MessageId };
                await svc.ForwardMessagesAsync(_peer, ids, savedPeer, dropAuthor: false);
            }
            catch (Exception ex)
            {
                Log.Write("SaveToCloud error: " + ex);
            }
        }

        private void MsgActSelectBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item != null && item.MessageId > 0)
                EnterMultiSelectMode(item);
        }

        private void MultiCancelBtn_Click(object sender, RoutedEventArgs e)
        {
            ExitMultiSelectMode();
        }

        private void MultiCopyBtn_Click(object sender, RoutedEventArgs e)
        {
            var selected = _messages?.Where(m => m != null && m.IsMultiSelected && !string.IsNullOrEmpty(m.Text)).ToList();
            if (selected != null && selected.Count > 0)
            {
                var pkg = new DataPackage();
                pkg.SetText(string.Join("\n\n", selected.Select(m => m.Text)));
                Clipboard.SetContent(pkg);
            }
            ExitMultiSelectMode();
        }

        private void MultiForwardBtn_Click(object sender, RoutedEventArgs e)
        {
            var selected = _messages?.Where(m => m != null && m.IsMultiSelected && m.MessageId > 0).ToList();
            if (selected != null && selected.Count > 0)
                ShowForwardDialogAsync(selected);
        }

        private async void MultiDeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            var selected = _messages?.Where(m => m != null && m.IsMultiSelected && m.MessageId > 0).ToList();
            if (selected == null || selected.Count == 0 || _peer == null) return;

            bool isBroadcast = PeerUiHelper.IsBroadcastChannel(_with);
            bool canAdminDel = _with is Channel ch && (ch.flags.HasFlag(Channel.Flags.creator) || (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.delete_messages)));
            var deletable = selected.Where(m => m.IsOut || !isBroadcast || canAdminDel).ToList();
            if (deletable.Count == 0)
            {
                ExitMultiSelectMode();
                return;
            }

            try
            {
                var ids = new List<int>();
                foreach (var m in deletable)
                {
                    if (m.AlbumMessageIds != null && m.AlbumMessageIds.Count > 1)
                        ids.AddRange(m.AlbumMessageIds);
                    else
                        ids.Add(m.MessageId);
                }
                foreach (int delId in ids.Distinct())
                    await TelegramAppService.Instance.DeleteMessagesAsync(_peer, delId, true);
                foreach (var m in deletable)
                    _messages.Remove(m);
                RecomputeGrouping(_messages);
            }
            catch (Exception ex)
            {
                Log.Write("MultiDelete error: " + ex);
            }
            finally
            {
                ExitMultiSelectMode();
            }
        }

        private void MsgActCopyBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || string.IsNullOrEmpty(item.Text)) return;
            var pkg = new DataPackage();
            pkg.SetText(item.Text);
            Clipboard.SetContent(pkg);
        }

        private async void MsgActCopyLinkBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0 || _peer == null) return;
            try
            {
                var link = await TelegramAppService.Instance.ExportMessageLinkAsync(_peer, item.MessageId);
                if (!string.IsNullOrWhiteSpace(link))
                {
                    var pkg = new DataPackage();
                    pkg.SetText(link);
                    Clipboard.SetContent(pkg);
                }
            }
            catch (Exception ex)
            {
                Log.Write("ExportMessageLinkAsync error: " + ex);
            }
        }

        private async void MsgActPinBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0 || _peer == null) return;
            bool unpin = (item.MessageId == _pinnedMsgId);
            try
            {
                await TelegramAppService.Instance.PinMessageAsync(_peer, item.MessageId, unpin: unpin);
                if (unpin)
                {
                    _pinnedMsgId = 0;
                    PinnedMessageBanner.Visibility = Visibility.Collapsed;
                }
                else
                {
                    _pinnedMsgId = item.MessageId;
                    PinnedMessageRun.Text = TelegramAppService.Instance.FormatMessagePreviewResolved(item.RawMessage);
                    UnpinBannerButton.Visibility = Visibility.Visible;
                    PinnedMessageBanner.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                Log.Write("PinMessageAsync error: " + ex);
            }
        }

        private async void MsgActReminderBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || string.IsNullOrEmpty(item.Text)) return;
            var hint = SmartChatIntelligence.ExtractReminderHint(item.Text);
            if (hint == null) return;
            try
            {
                var svc = TelegramAppService.Instance;
                var selfPeer = new PeerUser { user_id = svc.CurrentUserId };
                string snippet = item.Text.Replace("\r\n", " ").Replace("\n", " ").Trim();
                if (snippet.Length > 180) snippet = snippet.Substring(0, 177) + "...";
                string note = string.Format("⏰ {0} — {1}", hint.Label, snippet);
                await svc.SendTextMessageAsync(selfPeer, note);
            }
            catch { }
        }

        private void MsgActTranslateBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item != null) TranslateMessageItemAsync(item);
        }

        private void MsgActEditBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            StartEditingMessageItem(item);
        }

        private void StartEditingMessageItem(MessageItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Text)) return;
            _replyTarget = null;
            _editTarget = item;
            ReplyBannerTitle.Text = AppResources.Get("EditingMessage", "Editing message");
            ReplyBannerBody.Text = item.Text;
            ReplyBanner.Visibility = Visibility.Visible;
            MessageBoxInput.Text = item.Text;
            MessageBoxInput.Focus(FocusState.Programmatic);
            UpdateSendOrMicButton();
        }

        private async void MsgActReplaceMediaBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0 || _peer == null || TelegramAppService.IsSecretChatPeer(_peer))
                return;

            var svc = TelegramAppService.Instance;
            StorageFile pickedFile = null;
            try
            {
                await System.Threading.Tasks.Task.Delay(80);
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add("*");

                svc.IsPickerOpen = true;
                try { pickedFile = await picker.PickSingleFileAsync(); }
                finally { svc.IsPickerOpen = false; }
            }
            catch (Exception ex)
            {
                Log.Write("ReplaceMedia picker error: " + ex.Message);
                return;
            }
            if (pickedFile == null) return;

            var captionBox = new TextBox
            {
                Header = AppResources.Get("CaptionOptional", "Caption"),
                Text = item.Text ?? string.Empty,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap
            };
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("ReplaceMediaMenu", "Replace media"),
                Content = captionBox,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary)
                return;

            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                await svc.ReplaceMessageMediaAsync(_peer, item.MessageId, pickedFile, captionBox.Text);
                FetchRemoteHistoryAsync(silent: true);
            }
            catch (Exception ex)
            {
                Log.Write("ReplaceMessageMediaAsync error: " + ex.Message);
                ShowVoiceError(ex.Message);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void MsgActSaveMediaBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item != null) SaveMessageMediaAsync(item);
        }

        private async void MsgActSaveGifBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item?.DocumentMedia == null) return;
            try
            {
                if (await TelegramAppService.Instance.SaveGifAsync(item.DocumentMedia, false))
                    _gifsLoaded = false;
            }
            catch { }
        }

        private async void MsgActDeleteBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId <= 0) return;
            try
            {
                var delIds = (item.AlbumMessageIds != null && item.AlbumMessageIds.Count > 1)
                    ? item.AlbumMessageIds
                    : new List<int> { item.MessageId };
                foreach (int delId in delIds)
                    await TelegramAppService.Instance.DeleteMessagesAsync(_peer, delId, true);
                _messages.Remove(item);
                RecomputeGrouping(_messages);
            }
            catch (Exception ex)
            {
                Log.Write("DeleteMessagesAsync error: " + ex);
            }
        }

        private async void TranslateMessageItemAsync(MessageItem item)
        {
            if (item == null || item.MessageId <= 0 || _peer == null) return;
            if (!string.IsNullOrEmpty(item.TranslatedText))
            {
                item.TranslatedText = null;
                return;
            }

            var svc = TelegramAppService.Instance;
            string targetLang = svc.LanguageOverride;
            if (!string.IsNullOrWhiteSpace(targetLang))
            {
                int dash = targetLang.IndexOf('-');
                if (dash > 0) targetLang = targetLang.Substring(0, dash);
            }
            else
            {
                targetLang = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
            }
            if (string.IsNullOrWhiteSpace(targetLang) || targetLang.Length < 2)
                targetLang = "ru";

            string translated = null;
            try
            {
                translated = await svc.TranslateMessageAsync(_peer, item.MessageId, targetLang);
            }
            catch (Exception ex)
            {
                Log.Write("TranslateMessageAsync error: " + ex);
            }

            if (!string.IsNullOrWhiteSpace(translated))
            {
                item.TranslatedText = translated;
                return;
            }

            await UiDialogHelper.ShowSafeAsync(new ContentDialog
            {
                Title = AppResources.Get("Translate", "Перевод"),
                Content = new TextBlock
                {
                    Text = AppResources.Get("TranslateUnavailable", "Не удалось перевести сообщение."),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            });
        }

        private void ShowForwardDialogAsync(MessageItem item)
        {
            if (item == null) return;
            ShowForwardDialogAsync(new List<MessageItem> { item });
        }

        private async void ShowForwardDialogAsync(IList<MessageItem> items)
        {
            if (items == null || items.Count == 0) return;
            var svc = TelegramAppService.Instance;
            var dialogs = svc.GetCachedDialogs();
            var selfId = svc.CurrentUserId;

            var allChoices = new List<DialogItem>
            {
                new DialogItem
                {
                    Peer = new PeerUser { user_id = selfId },
                    Title = AppResources.Get("SavedMessages", "Saved Messages")
                }
            };

            foreach (var d in dialogs)
            {
                if (d?.peer == null) continue;
                if (d.peer is PeerUser pu && pu.user_id == selfId) continue;
                var w = svc.GetPeerObject(d.peer);
                if (!PeerUiHelper.CanSendMessages(w, d.peer)) continue;
                allChoices.Add(new DialogItem
                {
                    Peer = d.peer,
                    Title = PeerUiHelper.GetTitle(w, selfId)
                });
            }

            var panel = new StackPanel();
            var searchBox = new TextBox
            {
                PlaceholderText = AppResources.Get("SearchChatsPlaceholder", "Search chats..."),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var list = new ListView
            {
                ItemsSource = allChoices,
                DisplayMemberPath = "Title",
                SelectionMode = ListViewSelectionMode.Single,
                Height = 200
            };
            searchBox.TextChanged += (s, a) =>
            {
                string q = (searchBox.Text ?? string.Empty).Trim();
                list.ItemsSource = string.IsNullOrEmpty(q)
                    ? allChoices
                    : allChoices.Where(c => !string.IsNullOrEmpty(c.Title) && c.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            };

            var hideSenderBox = new CheckBox
            {
                Content = AppResources.Get("HideSenderOption", "Hide sender name"),
                Margin = new Thickness(0, 8, 0, 0)
            };

            panel.Children.Add(searchBox);
            panel.Children.Add(list);
            panel.Children.Add(hideSenderBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("Forward", "Forward to"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Send", "Send"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await TelegramClient.UWP.Utils.UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary
                && list.SelectedItem is DialogItem target)
            {
                try
                {
                    var ids = new List<int>();
                    foreach (var it in items)
                    {
                        if (it == null || it.MessageId <= 0) continue;
                        if (it.AlbumMessageIds != null && it.AlbumMessageIds.Count > 1)
                            ids.AddRange(it.AlbumMessageIds);
                        else
                            ids.Add(it.MessageId);
                    }
                    int[] arr = ids.Distinct().OrderBy(x => x).ToArray();
                    if (arr.Length > 0)
                        await svc.ForwardMessagesAsync(_peer, arr, target.Peer, dropAuthor: hideSenderBox.IsChecked == true);
                }
                catch (Exception ex)
                {
                    Log.Write("Forward error: " + ex);
                }
                finally
                {
                    if (_isMultiSelectMode)
                        ExitMultiSelectMode();
                }
            }
        }

        private async void SaveMessageMediaAsync(MessageItem item)
        {
            try
            {
                string srcPath = null;
                string suggestedName = "telegram_media";
                string ext = ".jpg";

                if (item.PhotoMedia != null)
                {
                    srcPath = await TelegramAppService.Instance.GetCachedPhotoPathAsync(item.PhotoMedia);
                    suggestedName = "photo_" + item.PhotoMedia.id;
                    ext = ".jpg";
                }
                else if (item.DocumentMedia != null)
                {
                    string realName = PeerUiHelper.GetRealDocumentFileName(item.DocumentMedia, item.DocumentFileName);
                    suggestedName = Path.GetFileNameWithoutExtension(realName);
                    ext = Path.GetExtension(realName);
                    if (string.IsNullOrEmpty(ext)) ext = ".bin";
                    srcPath = await TelegramAppService.Instance.GetDocumentFileAsync(item.DocumentMedia, realName);
                }

                if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return;

                string extLow = ext.ToLowerInvariant();
                var startLoc = PickerLocationId.DocumentsLibrary;
                if (extLow == ".mp4" || extLow == ".mov" || extLow == ".webm" || extLow == ".mkv" || extLow == ".avi")
                    startLoc = PickerLocationId.VideosLibrary;
                else if (extLow == ".mp3" || extLow == ".wav" || extLow == ".m4a" || extLow == ".ogg" || extLow == ".flac" || extLow == ".aac" || extLow == ".opus")
                    startLoc = PickerLocationId.MusicLibrary;
                else if (extLow == ".jpg" || extLow == ".jpeg" || extLow == ".png" || extLow == ".webp" || extLow == ".gif" || extLow == ".bmp")
                    startLoc = PickerLocationId.PicturesLibrary;

                var savePicker = new FileSavePicker
                {
                    SuggestedStartLocation = startLoc,
                    SuggestedFileName = suggestedName
                };
                savePicker.FileTypeChoices.Add("Media File", new List<string> { ext });
                var dest = await savePicker.PickSaveFileAsync();
                if (dest == null) return;

                var bytes = File.ReadAllBytes(srcPath);
                await FileIO.WriteBytesAsync(dest, bytes);
            }
            catch (Exception ex)
            {
                Log.Write("SaveMessageMedia error: " + ex);
            }
        }

        private void CancelReplyButton_Click(object sender, RoutedEventArgs e)
        {
            ClearReplyOrEdit();
        }

        private void ClearReplyOrEdit()
        {
            _replyTarget = null;
            _editTarget = null;
            _replyQuoteText = null;
            _replyQuoteOffset = 0;
            ReplyBanner.Visibility = Visibility.Collapsed;
            UpdateSendOrMicButton();
        }

        private void ReplyQuote_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null || item.ReplyToMessageId <= 0) return;
            var target = _messages.FirstOrDefault(m => m.MessageId == item.ReplyToMessageId);
            if (target != null)
            {
                e.Handled = true;
                MessagesListView.ScrollIntoView(target);
            }
        }

        // --- Overlays (Photo / Video) & Header Menus ---

        private List<(int msgId, Photo photo, ImageSource preview)> CollectAllChatPhotos()
        {
            var list = new List<(int, Photo, ImageSource)>();
            foreach (var m in _messages)
            {
                if (m.FullAlbumSlots != null && m.FullAlbumSlots.Count > 0)
                {
                    foreach (var s in m.FullAlbumSlots)
                        if (s?.Photo != null) list.Add((s.MessageId, s.Photo, s.Thumbnail));
                }
                else if (m.PhotoMedia != null)
                {
                    list.Add((m.MessageId, m.PhotoMedia, m.MediaImage));
                }
            }
            return list;
        }

        private async void MessageImage_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null) return;
            if (_isMultiSelectMode && item.MessageId > 0)
            {
                ToggleMessageSelection(item);
                return;
            }
            if (item.PhotoMedia == null) return;

            _viewerPhotos = CollectAllChatPhotos();
            _viewerPhotoIndex = _viewerPhotos.FindIndex(x => (item.MessageId > 0 && x.msgId == item.MessageId) || x.photo.id == item.PhotoMedia.id);
            if (_viewerPhotoIndex < 0)
            {
                _viewerPhotos.Insert(0, (item.MessageId, item.PhotoMedia, item.MediaImage));
                _viewerPhotoIndex = 0;
            }
            await ShowViewerPhotoAtIndexAsync(_viewerPhotoIndex);
        }

        private async void AlbumSlot_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var slot = (sender as FrameworkElement)?.DataContext as AlbumPhotoSlot;
            if (slot == null) return;
            if (_isMultiSelectMode)
            {
                var parent = _messages?.FirstOrDefault(m => m.MessageId == slot.MessageId || (m.AlbumMessageIds != null && m.AlbumMessageIds.Contains(slot.MessageId)));
                if (parent != null) ToggleMessageSelection(parent);
                return;
            }
            if (slot.Photo == null) return;

            _viewerPhotos = CollectAllChatPhotos();
            _viewerPhotoIndex = _viewerPhotos.FindIndex(x => (slot.MessageId > 0 && x.msgId == slot.MessageId) || x.photo.id == slot.Photo.id);
            if (_viewerPhotoIndex < 0)
            {
                _viewerPhotos.Insert(0, (slot.MessageId, slot.Photo, slot.Thumbnail));
                _viewerPhotoIndex = 0;
            }
            await ShowViewerPhotoAtIndexAsync(_viewerPhotoIndex);
        }

        private async System.Threading.Tasks.Task ShowViewerPhotoAtIndexAsync(int index)
        {
            if (_viewerPhotos == null || index < 0 || index >= _viewerPhotos.Count) return;
            _viewerPhotoIndex = index;
            var entry = _viewerPhotos[index];
            _viewerPhoto = entry.photo;

            string counterDim = PeerUiHelper.TryGetPhotoDimensions(entry.photo, out int cpw, out int cph) && cpw > 0 && cph > 0
                ? string.Format(CultureInfo.InvariantCulture, " · {0}×{1}", cpw, cph)
                : string.Empty;
            PhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}{2}", index + 1, _viewerPhotos.Count, counterDim);
            PrevPhotoButton.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
            NextPhotoButton.Visibility = (index + 1) < _viewerPhotos.Count ? Visibility.Visible : Visibility.Collapsed;

            if (entry.preview != null)
            {
                ApplyFullScreenPhotoBounds(FullScreenPhotoImage, entry.preview, entry.photo);
                FullScreenPhotoImage.Source = entry.preview;
            }
            else
            {
                ApplyFullScreenPhotoBounds(FullScreenPhotoImage, null, entry.photo);
            }
            SyncPhotoViewerViewport();
            bool wasOpen = PhotoViewerOverlay.Visibility == Visibility.Visible;
            PhotoViewerOverlay.Visibility = Visibility.Visible;
            try { PhotoZoomScrollViewer?.ChangeView(0, 0, 1.0f, true); } catch { }
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                SyncPhotoViewerViewport();
                try { PhotoZoomScrollViewer?.ChangeView(0, 0, 1.0f, true); } catch { }
            });
            if (!wasOpen)
                MetroAnimationHelper.PlaySwivelPopup(PhotoViewerOverlay);

            if (entry.photo != null)
            {
                var photoRef = entry.photo;
                var full = await TelegramAppService.Instance.LoadPhotoAsync(photoRef, fullRes: true);
                if (full != null)
                {
                    _viewerPhotos[index] = (entry.msgId, entry.photo, full);
                    if (_viewerPhotoIndex == index)
                    {
                        ApplyFullScreenPhotoBounds(FullScreenPhotoImage, full, photoRef);
                        FullScreenPhotoImage.Source = full;
                        if (full.PixelWidth > 0 && full.PixelHeight > 0)
                            PhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1} · {2}×{3}", index + 1, _viewerPhotos.Count, full.PixelWidth, full.PixelHeight);
                    }
                    _ = TryAutoSavePhotoToGalleryAsync(photoRef);
                }
            }
        }

        private void FullScreenPhotoImage_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (PhotoZoomScrollViewer == null) return;
            float nextZoom = PhotoZoomScrollViewer.ZoomFactor > 1.4f ? 1.0f : 2.5f;
            try { PhotoZoomScrollViewer.ChangeView(null, null, nextZoom, false); } catch { }
        }

        private void PhotoZoomScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SyncPhotoViewerViewport();
        }

        private void SyncPhotoViewerViewport()
        {
            if (PhotoZoomViewport == null) return;
            double w = PhotoZoomScrollViewer != null && PhotoZoomScrollViewer.ActualWidth > 0 ? PhotoZoomScrollViewer.ActualWidth : 0;
            double h = PhotoZoomScrollViewer != null && PhotoZoomScrollViewer.ActualHeight > 0 ? PhotoZoomScrollViewer.ActualHeight : 0;
            if (w <= 0 || h <= 0)
            {
                if (RootGrid != null && RootGrid.ActualWidth > 0 && RootGrid.ActualHeight > 0)
                {
                    w = RootGrid.ActualWidth;
                    h = RootGrid.ActualHeight;
                }
                else
                {
                    var bounds = Window.Current != null ? Window.Current.Bounds : new Windows.Foundation.Rect(0, 0, 360, 640);
                    w = bounds.Width > 0 ? bounds.Width : 360;
                    h = bounds.Height > 0 ? bounds.Height : 640;
                }
            }
            PhotoZoomViewport.Width = w;
            PhotoZoomViewport.Height = h;
        }

        private static void ApplyFullScreenPhotoBounds(Image img, ImageSource src, Photo photo)
        {
            if (img == null) return;
            double maxW = double.PositiveInfinity;
            double maxH = double.PositiveInfinity;
            int pxW = 0, pxH = 0;
            if (src is BitmapImage bmp && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
            {
                pxW = bmp.PixelWidth;
                pxH = bmp.PixelHeight;
            }
            else if (PeerUiHelper.TryGetPhotoDimensions(photo, out int pw, out int ph))
            {
                pxW = pw;
                pxH = ph;
            }
            if (pxW > 0 && pxW < 360 && pxH > 0 && pxH < 360)
            {
                maxW = Math.Max(48, pxW);
                maxH = Math.Max(48, pxH);
            }
            img.MaxWidth = maxW;
            img.MaxHeight = maxH;
        }

        private async System.Threading.Tasks.Task TryAutoSavePhotoToGalleryAsync(Photo photo)
        {
            if (photo == null || !TelegramAppService.Instance.SavePhotosToGallery) return;
            lock (_autoSavedPhotoIds)
            {
                if (!_autoSavedPhotoIds.Add(photo.id)) return;
            }
            try
            {
                var path = await TelegramAppService.Instance.GetCachedPhotoPathAsync(photo);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var pics = KnownFolders.PicturesLibrary;
                var sub = await pics.CreateFolderAsync("Telegram", CreationCollisionOption.OpenIfExists);
                var dest = await sub.CreateFileAsync("Telegram_" + photo.id + ".jpg", CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(dest, File.ReadAllBytes(path));
            }
            catch { }
        }

        private async void PrevPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerPhotoIndex > 0)
                await ShowViewerPhotoAtIndexAsync(_viewerPhotoIndex - 1);
        }

        private async void NextPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerPhotos != null && _viewerPhotoIndex + 1 < _viewerPhotos.Count)
                await ShowViewerPhotoAtIndexAsync(_viewerPhotoIndex + 1);
        }

        private async void ServiceCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null || !item.HasServiceCardImage) return;
            e.Handled = true;
            if (item.ServiceTargetPeer != null)
            {
                var svc = TelegramAppService.Instance;
                var targetObj = svc.GetPeerObject(item.ServiceTargetPeer) ?? await svc.ResolveChannelByIdAsync(item.ServiceCommunityId);
                svc.SelectedPeer = item.ServiceTargetPeer;
                svc.SelectedWith = targetObj;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
            }
            else if (item.PhotoMedia != null)
            {
                _viewerPhotos = new List<(int msgId, Photo photo, ImageSource preview)>
                {
                    (item.MessageId, item.PhotoMedia, item.ServiceImage)
                };
                _viewerPhotoIndex = 0;
                await ShowViewerPhotoAtIndexAsync(0);
            }
        }

        private async void SaveViewerPhoto_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerPhoto == null) return;
            await SaveFileHelperAsync(() => TelegramAppService.Instance.GetCachedPhotoPathAsync(_viewerPhoto), "photo_" + _viewerPhoto.id, ".jpg", PickerLocationId.PicturesLibrary);
        }

        private void ClosePhotoViewer_Click(object sender, RoutedEventArgs e)
        {
            PhotoViewerOverlay.Visibility = Visibility.Collapsed;
        }

        private async void SaveViewerVideo_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_viewerVideoPath) || !File.Exists(_viewerVideoPath)) return;
            string ext = Path.GetExtension(_viewerVideoPath);
            if (string.IsNullOrEmpty(ext)) ext = ".mp4";
            await SaveFileHelperAsync(() => System.Threading.Tasks.Task.FromResult(_viewerVideoPath), "video_" + (_viewerVideoDoc != null ? _viewerVideoDoc.id : 0), ext, PickerLocationId.VideosLibrary);
        }

        private async System.Threading.Tasks.Task SaveFileHelperAsync(Func<System.Threading.Tasks.Task<string>> getPath, string name, string ext, PickerLocationId loc)
        {
            var svc = TelegramAppService.Instance;
            try
            {
                var path = await getPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var picker = new FileSavePicker { SuggestedStartLocation = loc, SuggestedFileName = name };
                picker.FileTypeChoices.Add("Media", new List<string> { ext });
                svc.IsPickerOpen = true;
                StorageFile dest;
                try
                {
                    dest = await picker.PickSaveFileAsync();
                }
                finally
                {
                    svc.IsPickerOpen = false;
                }
                if (dest != null)
                    await FileIO.WriteBytesAsync(dest, File.ReadAllBytes(path));
            }
            catch (Exception ex)
            {
                Log.Write("SaveFileHelper error: " + ex);
            }
        }

        private void CloseVideoViewer_Click(object sender, RoutedEventArgs e)
        {
            CloseVideoViewer();
        }

        private void CloseVideoViewer()
        {
            try { FullScreenVideoPlayer.Stop(); } catch { }
            try { FullScreenVideoPlayer.Source = null; } catch { }
            if (_activeVideoStream != null)
            {
                try { _activeVideoStream.Dispose(); } catch { }
                _activeVideoStream = null;
            }
            VideoViewerOverlay.Visibility = Visibility.Collapsed;
        }

        private void MenuInfoItem_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(PeerDetailsView));
        }

        private void MsgActBookmarkBtn_Click(object sender, RoutedEventArgs e)
        {
            var item = _contextMenuTarget;
            CloseFastMessageActionPopup();
            if (item == null || item.MessageId == 0 || _peer == null) return;
            string peerKey = TelegramAppService.GetPeerKey(_peer);
            bool added = TelegramAppService.Instance.ToggleChatBookmark(peerKey, item.MessageId);
            item.IsBookmarked = added;
            if (added) _bookmarkedIds.Add(item.MessageId);
            else _bookmarkedIds.Remove(item.MessageId);
        }

        private async void MenuBookmarksItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            string peerKey = TelegramAppService.GetPeerKey(_peer);
            _bookmarkedIds = TelegramAppService.Instance.GetChatBookmarks(peerKey);
            var bookmarked = _messages.Where(m => m != null && m.MessageId != 0 && _bookmarkedIds.Contains(m.MessageId)).ToList();
            if (bookmarked.Count == 0)
            {
                await UiDialogHelper.ShowMessageAsync(
                    AppResources.Get("ChatBookmarksMenu", "Chat Bookmarks"),
                    AppResources.Get("NoBookmarksHint", "No bookmarked messages in this chat yet."));
                return;
            }

            ContentDialog dlg = null;
            var panel = new StackPanel { MinWidth = 260 };
            foreach (var bm in bookmarked)
            {
                string preview = !string.IsNullOrWhiteSpace(bm.Text)
                    ? bm.Text.Replace("\r", " ").Replace("\n", " ")
                    : AppResources.Get("MediaItemLabel", "Media");
                if (preview.Length > 72) preview = preview.Substring(0, 72) + "...";
                var btn = new Button
                {
                    Content = bm.TimeText + " - " + preview,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var captured = bm;
                btn.Click += (_, __) =>
                {
                    try { dlg?.Hide(); } catch { }
                    try { MessagesListView.ScrollIntoView(captured); } catch { }
                };
                panel.Children.Add(btn);
            }
            dlg = new ContentDialog
            {
                Title = AppResources.Get("ChatBookmarksMenu", "Chat Bookmarks"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };
            await UiDialogHelper.ShowSafeAsync(dlg);
        }

        private async void AiToolsButton_Click(object sender, RoutedEventArgs e)
        {
            HideStickerPanel();
            string resultText = await AiAssistantHelper.ShowChatAiMenuAsync(_messages, _readInboxWatermarkId, MessageBoxInput?.Text, _rawPeerTitle);
            if (!string.IsNullOrWhiteSpace(resultText) && MessageBoxInput != null)
            {
                MessageBoxInput.Text = resultText;
                MessageBoxInput.SelectionStart = MessageBoxInput.Text.Length;
                MessageBoxInput.Focus(FocusState.Programmatic);
            }
        }

        private async void DictateButton_Click(object sender, RoutedEventArgs e)
        {
            HideStickerPanel();
            var spoken = await VoiceDictationHelper.DictateTextAsync();
            if (string.IsNullOrWhiteSpace(spoken) || MessageBoxInput == null) return;
            string cur = MessageBoxInput.Text ?? string.Empty;
            MessageBoxInput.Text = string.IsNullOrWhiteSpace(cur) ? spoken.Trim() : (cur.TrimEnd() + " " + spoken.Trim());
            MessageBoxInput.SelectionStart = MessageBoxInput.Text.Length;
            MessageBoxInput.Focus(FocusState.Programmatic);
        }

        private async void AttachQuickRepliesItem_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var templates = svc.GetQuickReplyTemplates();
            ContentDialog dlg = null;
            var panel = new StackPanel { MinWidth = 260 };
            foreach (var t in templates)
            {
                var btn = new Button
                {
                    Content = t,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var captured = t;
                btn.Click += (_, __) =>
                {
                    try { dlg?.Hide(); } catch { }
                    if (MessageBoxInput != null)
                    {
                        MessageBoxInput.Text = captured;
                        MessageBoxInput.SelectionStart = MessageBoxInput.Text.Length;
                        MessageBoxInput.Focus(FocusState.Programmatic);
                    }
                };
                panel.Children.Add(btn);
            }
            dlg = new ContentDialog
            {
                Title = AppResources.Get("QuickRepliesMenu", "Quick reply templates"),
                Content = new ScrollViewer { Content = panel, MaxHeight = 360 },
                PrimaryButtonText = AppResources.Get("Edit", "Edit"),
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                var box = new TextBox
                {
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 140,
                    MaxHeight = 260,
                    Text = string.Join("\n", templates)
                };
                var editDlg = new ContentDialog
                {
                    Title = AppResources.Get("QuickRepliesMenu", "Quick reply templates"),
                    Content = box,
                    PrimaryButtonText = AppResources.Get("Save", "Save"),
                    SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
                };
                if (await UiDialogHelper.ShowSafeAsync(editDlg) == ContentDialogResult.Primary)
                    svc.SaveQuickReplyTemplates((box.Text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            }
        }

        private async void MenuSmartSummaryItem_Click(object sender, RoutedEventArgs e)
        {
            string summary = SmartChatIntelligence.BuildSmartSummary(_messages, _readInboxWatermarkId);
            var body = new ScrollViewer
            {
                MaxHeight = 360,
                Content = new TextBlock
                {
                    Text = summary,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    FontSize = 14
                }
            };
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("SmartSummaryTitle", "Smart Summary"),
                Content = body,
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await UiDialogHelper.ShowSafeAsync(dlg);
        }

        private void FormatToggleButton_Click(object sender, RoutedEventArgs e)
        {
            bool show = FormattingBar.Visibility != Visibility.Visible;
            FormattingBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (FormatToggleButton != null)
            {
                FormatToggleButton.Foreground = show
                    ? (Brush)PeerUiHelper.TelegramAccentBrush
                    : PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 140, 140, 140));
            }
        }

        private void FormatTokenButton_Click(object sender, RoutedEventArgs e)
        {
            var token = (sender as FrameworkElement)?.Tag as string;
            ApplyMarkdownToken(token);
        }

        private void ApplyMarkdownToken(string token)
        {
            if (string.IsNullOrEmpty(token) || MessageBoxInput == null) return;

            string text = MessageBoxInput.Text ?? string.Empty;
            int selStart = Math.Max(0, Math.Min(text.Length, MessageBoxInput.SelectionStart));
            int selLen = Math.Max(0, Math.Min(text.Length - selStart, MessageBoxInput.SelectionLength));

            if (token == "> ")
            {
                int lineStart = text.LastIndexOf('\n', Math.Max(0, selStart - 1));
                int insertAt = lineStart < 0 ? 0 : lineStart + 1;
                MessageBoxInput.Text = text.Insert(insertAt, "> ");
                MessageBoxInput.SelectionStart = selStart + 2;
                MessageBoxInput.SelectionLength = 0;
            }
            else if (token == "```")
            {
                if (selLen > 0)
                {
                    string selected = text.Substring(selStart, selLen);
                    string wrapped = "```\n" + selected + "\n```";
                    MessageBoxInput.Text = text.Substring(0, selStart) + wrapped + text.Substring(selStart + selLen);
                    MessageBoxInput.SelectionStart = selStart + 4;
                    MessageBoxInput.SelectionLength = selLen;
                }
                else
                {
                    MessageBoxInput.Text = text.Insert(selStart, "```\n\n```");
                    MessageBoxInput.SelectionStart = selStart + 4;
                    MessageBoxInput.SelectionLength = 0;
                }
            }
            else if (selLen > 0)
            {
                string selected = text.Substring(selStart, selLen);
                string wrapped = token + selected + token;
                MessageBoxInput.Text = text.Substring(0, selStart) + wrapped + text.Substring(selStart + selLen);
                MessageBoxInput.SelectionStart = selStart + token.Length;
                MessageBoxInput.SelectionLength = selLen;
            }
            else
            {
                string pair = token + token;
                MessageBoxInput.Text = text.Insert(selStart, pair);
                MessageBoxInput.SelectionStart = selStart + token.Length;
                MessageBoxInput.SelectionLength = 0;
            }
            MessageBoxInput.Focus(FocusState.Programmatic);
        }

        private void FormatLinkButton_Click(object sender, RoutedEventArgs e)
        {
            _ = InsertMarkdownLinkAsync();
        }

        private async System.Threading.Tasks.Task InsertMarkdownLinkAsync()
        {
            if (MessageBoxInput == null) return;
            string text = MessageBoxInput.Text ?? string.Empty;
            int selStart = Math.Max(0, Math.Min(text.Length, MessageBoxInput.SelectionStart));
            int selLen = Math.Max(0, Math.Min(text.Length - selStart, MessageBoxInput.SelectionLength));
            string selected = selLen > 0 ? text.Substring(selStart, selLen) : string.Empty;

            var labelBox = new TextBox
            {
                Header = AppResources.Get("FormatLinkTextLabel", "Text"),
                Text = selected,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var urlBox = new TextBox
            {
                Header = "URL",
                PlaceholderText = "https://telegram.org"
            };
            var stack = new StackPanel();
            stack.Children.Add(labelBox);
            stack.Children.Add(urlBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("FormatLinkPrompt", "Create Link"),
                Content = stack,
                PrimaryButtonText = AppResources.Get("Ok", "OK"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary)
                return;

            string url = (urlBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(url)) return;
            if (!url.Contains("://")) url = "https://" + url;
            string label = string.IsNullOrWhiteSpace(labelBox.Text) ? url : labelBox.Text.Trim();
            string md = "[" + label + "](" + url + ")";
            MessageBoxInput.Text = text.Substring(0, selStart) + md + text.Substring(selStart + selLen);
            MessageBoxInput.SelectionStart = selStart + md.Length;
            MessageBoxInput.SelectionLength = 0;
            MessageBoxInput.Focus(FocusState.Programmatic);
        }

        private void RefreshSmartRepliesBar()
        {
            if (SmartRepliesBar == null || SmartRepliesStack == null || MessageBoxInput == null) return;
            var svc = TelegramAppService.Instance;
            string draft = MessageBoxInput.Text ?? string.Empty;
            bool isQuickTemplateTrigger = draft == "/";

            if (!isQuickTemplateTrigger
                && (!svc.SmartRepliesEnabled
                    || ComposerPanel.Visibility != Visibility.Visible
                    || _editTarget != null
                    || !string.IsNullOrEmpty(draft)
                    || _isChannel))
            {
                SmartRepliesBar.Visibility = Visibility.Collapsed;
                return;
            }
            if (ComposerPanel.Visibility != Visibility.Visible || _editTarget != null)
            {
                SmartRepliesBar.Visibility = Visibility.Collapsed;
                return;
            }

            List<string> suggestions;
            if (isQuickTemplateTrigger)
            {
                suggestions = svc.GetQuickReplyTemplates();
            }
            else
            {
                MessageItem lastMsg = null;
                for (int i = _messages.Count - 1; i >= 0; i--)
                {
                    var cand = _messages[i];
                    if (cand != null && !cand.IsDateSeparator && !cand.IsService)
                    {
                        lastMsg = cand;
                        break;
                    }
                }
                if (lastMsg == null || lastMsg.IsOut || string.IsNullOrWhiteSpace(lastMsg.Text))
                {
                    SmartRepliesBar.Visibility = Visibility.Collapsed;
                    return;
                }
                suggestions = SmartChatIntelligence.SuggestSmartReplies(lastMsg.Text, _isChannel);
            }
            SmartRepliesStack.Children.Clear();
            if (suggestions.Count == 0)
            {
                SmartRepliesBar.Visibility = Visibility.Collapsed;
                return;
            }

            var accent = PeerUiHelper.TelegramAccentBrush;
            var bg = new SolidColorBrush(Color.FromArgb(30, 25, 137, 205));
            foreach (var reply in suggestions)
            {
                var btn = new Button
                {
                    Content = reply,
                    FontSize = 13,
                    Padding = new Thickness(12, 5, 12, 5),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = bg,
                    BorderBrush = accent,
                    BorderThickness = new Thickness(1),
                    Foreground = accent
                };
                var captured = reply;
                btn.Click += (s, a) =>
                {
                    MessageBoxInput.Text = captured;
                    if (isQuickTemplateTrigger)
                    {
                        MessageBoxInput.SelectionStart = MessageBoxInput.Text.Length;
                        MessageBoxInput.Focus(FocusState.Programmatic);
                    }
                    else
                    {
                        SendCurrentText();
                    }
                };
                SmartRepliesStack.Children.Add(btn);
            }
            SmartRepliesBar.Visibility = Visibility.Visible;
        }

        private void OpenInChatSearch()
        {
            ChatSearchBar.Visibility = Visibility.Visible;
            ChatSearchBox.Focus(FocusState.Programmatic);
        }

        private void MenuSearchItem_Click(object sender, RoutedEventArgs e)
        {
            OpenInChatSearch();
        }

        private void CloseChatSearchButton_Click(object sender, RoutedEventArgs e)
        {
            ChatSearchBar.Visibility = Visibility.Collapsed;
            ChatSearchBox.Text = string.Empty;
        }

        private void ChatSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                RunChatSearchAsync();
            }
        }

        private void ChatSearchGoButton_Click(object sender, RoutedEventArgs e)
        {
            RunChatSearchAsync();
        }

        private async void RunChatSearchAsync()
        {
            var q = (ChatSearchBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(q) || _peer == null) return;

            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var res = await TelegramAppService.Instance.SearchMessagesAsync(_peer, q, 0, 30);
                var msgs = res?.Messages;
                if (msgs != null && msgs.Length > 0)
                {
                    var hit = msgs[0];
                    var existing = _messages.FirstOrDefault(m => m.MessageId == hit.ID);
                    if (existing != null)
                    {
                        MessagesListView.ScrollIntoView(existing);
                    }
                    else
                    {
                        await TelegramAppService.Instance.GetHistoryAsync(_peer, hit.ID + 10, 40);
                        PopulateHistory(TelegramAppService.Instance.GetCachedHistory(_peer), scrollToBottom: false);
                        var loadedHit = _messages.FirstOrDefault(m => m.MessageId == hit.ID);
                        if (loadedHit != null) MessagesListView.ScrollIntoView(loadedHit);
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("ChatSearch error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void MenuAutoDeleteItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var svc = TelegramAppService.Instance;
            int currentTtl = await svc.GetPeerHistoryTtlAsync(_peer);
            bool isSecret = TelegramAppService.IsSecretChatPeer(_peer);

            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Items.Add(new ComboBoxItem { Tag = "0", Content = AppResources.Get("AutoDeleteOff", "Off") });
            if (isSecret)
            {
                combo.Items.Add(new ComboBoxItem { Tag = "5", Content = "5s" });
                combo.Items.Add(new ComboBoxItem { Tag = "15", Content = "15s" });
                combo.Items.Add(new ComboBoxItem { Tag = "30", Content = "30s" });
                combo.Items.Add(new ComboBoxItem { Tag = "60", Content = "1m" });
                combo.Items.Add(new ComboBoxItem { Tag = "3600", Content = "1h" });
                combo.Items.Add(new ComboBoxItem { Tag = "86400", Content = AppResources.Get("AutoDelete1Day", "24 hours") });
                int sel = 0;
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (int.TryParse((combo.Items[i] as ComboBoxItem)?.Tag as string, out int v) && v == currentTtl)
                    {
                        sel = i;
                        break;
                    }
                }
                combo.SelectedIndex = sel;
            }
            else
            {
                combo.Items.Add(new ComboBoxItem { Tag = "86400", Content = AppResources.Get("AutoDelete1Day", "24 hours") });
                combo.Items.Add(new ComboBoxItem { Tag = "604800", Content = AppResources.Get("AutoDelete1Week", "7 days") });
                combo.Items.Add(new ComboBoxItem { Tag = "2678400", Content = AppResources.Get("AutoDelete1Month", "1 month") });

                int selIdx = 0;
                if (currentTtl > 0 && currentTtl <= 129600) selIdx = 1;
                else if (currentTtl > 129600 && currentTtl <= 1209600) selIdx = 2;
                else if (currentTtl > 1209600) selIdx = 3;
                combo.SelectedIndex = selIdx;
            }

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("AutoDeleteTitle", "Auto-Delete Messages"),
                Content = combo,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                var tag = (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? "0";
                if (int.TryParse(tag, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int secs))
                {
                    try
                    {
                        await svc.SetPeerHistoryTtlAsync(_peer, secs);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("SetPeerHistoryTtl error: " + ex);
                    }
                }
            }
        }

        private async void MenuMuteItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            try
            {
                _isMuted = !_isMuted;
                await TelegramAppService.Instance.SetMutePeerAsync(_peer, _isMuted);
                RefreshMuteButtonUi();
            }
            catch { }
        }

        private async void MenuJumpDateItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var picker = new DatePicker
            {
                Date = DateTimeOffset.Now,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("JumpToDateMenu", "Jump to date"),
                Content = picker,
                PrimaryButtonText = AppResources.Get("JumpBtn", "Go"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await TelegramClient.UWP.Utils.UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary)
                return;

            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                DateTime endUtc = picker.Date.LocalDateTime.Date.AddDays(1).AddSeconds(-1).ToUniversalTime();
                var res = await TelegramAppService.Instance.GetHistoryAtDateAsync(_peer, endUtc, 40);
                var msgs = res?.Messages?.Where(m => m != null).Reverse().ToList();
                if (msgs != null && msgs.Count > 0)
                {
                    _preserveUnreadPosition = true;
                    var desired = new List<MessageItem>(msgs.Count + 8);
                    DateTime? lastDate = null;
                    foreach (var m in msgs)
                    {
                        var localDay = m.Date != default(DateTime)
                            ? (m.Date.Kind == DateTimeKind.Utc ? m.Date.ToLocalTime() : m.Date).Date
                            : (DateTime?)null;
                        if (localDay.HasValue && (!lastDate.HasValue || lastDate.Value != localDay.Value))
                        {
                            lastDate = localDay.Value;
                            desired.Add(new MessageItem
                            {
                                IsDateSeparator = true,
                                DateSeparatorText = PeerUiHelper.FormatDateHeader(m.Date)
                            });
                        }
                        desired.Add(BuildMessageItem(m));
                    }
                    CoalesceAlbums(desired, new Dictionary<int, ImageSource>());
                    RecomputeGrouping(desired);
                    _messages.Clear();
                    foreach (var item in desired)
                    {
                        _messages.Add(item);
                        if (item.AlbumGridVisibility == Visibility.Visible || item.HasServiceCardImage || (item.MediaImage == null && (item.PhotoMedia != null || item.DocumentMedia != null)))
                            LoadMessageMediaAsync(item);
                    }
                    var anchor = _messages.FirstOrDefault(m => !m.IsDateSeparator) ?? _messages.FirstOrDefault();
                    if (anchor != null)
                        MessagesListView.ScrollIntoView(anchor, ScrollIntoViewAlignment.Leading);
                }
            }
            catch (Exception ex)
            {
                Log.Write("MenuJumpDateItem error: " + ex.Message);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void MenuClearHistoryItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var svc = TelegramAppService.Instance;
            bool isOneToOne = _with is User u && u.id != svc.CurrentUserId && !u.IsBot;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = AppResources.Get("ClearHistoryConfirm", "Delete all messages in this chat?"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, isOneToOne ? 10 : 0)
            });

            CheckBox revokeBox = null;
            if (isOneToOne)
            {
                revokeBox = new CheckBox
                {
                    Content = AppResources.Get("AlsoDeleteForOther", "Also delete for the other person")
                };
                panel.Children.Add(revokeBox);
            }

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("ClearHistoryMenu", "Clear history"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Delete", "Delete"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await TelegramClient.UWP.Utils.UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                try
                {
                    await svc.ClearOrDeleteHistoryAsync(_peer, deleteChat: false, revoke: revokeBox != null && revokeBox.IsChecked == true);
                    _messages.Clear();
                }
                catch (Exception ex)
                {
                    Log.Write("MenuClearHistory error: " + ex.Message);
                }
            }
        }

        private void HeaderPeer_Tapped(object sender, TappedRoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(PeerDetailsView));
        }

        private async void CallPeerButton_Click(object sender, RoutedEventArgs e)
        {
            if (_with is User u && _peer is PeerUser pu && pu.user_id != TelegramAppService.Instance.CurrentUserId)
                await VoipCallService.Instance.StartOutgoingCallAsync(u);
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.GoBackTurnstile(Frame);
        }

        private async void RefreshChatButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                await svc.ForceRefreshAsync(_peer);
                BindHeader();
                UpdateBottomBarMode();
                var updated = svc.GetCachedHistory(_peer);
                bool nearBottom = _messagesScrollViewer == null
                    || _messagesScrollViewer.ScrollableHeight <= 10
                    || (_messagesScrollViewer.ScrollableHeight - _messagesScrollViewer.VerticalOffset) < 160;
                PopulateHistory(updated, scrollToBottom: nearBottom);
            }
            catch (Exception ex)
            {
                Log.Write("RefreshChatButton error: " + ex.Message);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void EffectBadge_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item != null && !string.IsNullOrEmpty(item.EffectEmoticon))
            {
                e.Handled = true;
                App.PlayMessageEffect(item.EffectEmoticon);
            }
        }

        private async void ShowEffectPickerAndSendAsync()
        {
            var svc = TelegramAppService.Instance;
            List<(long id, string emoticon)> effects = null;
            try { effects = await svc.GetAvailableEffectsAsync(); } catch { }
            if (effects == null || effects.Count == 0)
            {
                effects = new List<(long id, string emoticon)>
                {
                    (0L, "🔥"), (0L, "❤️"), (0L, "🎉"), (0L, "👍"), (0L, "✨"), (0L, "🤩")
                };
            }

            ContentDialog dlg = null;
            (long id, string emo)? chosen = null;
            var wrap = new StackPanel();
            Grid rowGrid = null;
            int col = 0;
            foreach (var ef in effects.Take(12))
            {
                if (col == 0)
                {
                    rowGrid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                    for (int k = 0; k < 4; k++) rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    wrap.Children.Add(rowGrid);
                }
                var captured = ef;
                var btn = new Button
                {
                    Content = ef.emoticon,
                    FontSize = 24,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(3, 0, 3, 0),
                    Padding = new Thickness(4, 8, 4, 8)
                };
                btn.Click += (s, a) =>
                {
                    chosen = captured;
                    try { dlg?.Hide(); } catch { }
                };
                Grid.SetColumn(btn, col);
                rowGrid.Children.Add(btn);
                col = (col + 1) % 4;
            }

            dlg = new ContentDialog
            {
                Title = AppResources.Get("SendWithEffectMenu", "Отправить с эффектом"),
                Content = wrap,
                SecondaryButtonText = AppResources.Get("Cancel", "Отмена")
            };
            await UiDialogHelper.ShowSafeAsync(dlg);
            if (chosen.HasValue)
            {
                long? effId = chosen.Value.id > 0 ? (long?)chosen.Value.id : null;
                SendCurrentText(silent: false, effectId: effId, effectEmoticon: chosen.Value.emo);
            }
        }

        private async void GifSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            int seq = ++_gifSearchSeq;
            string q = (GifSearchBox.Text ?? string.Empty).Trim();
            if (q.Length > 0)
                await System.Threading.Tasks.Task.Delay(320);
            if (seq != _gifSearchSeq) return;
            await LoadGifPickerAsync(q);
        }

        private async System.Threading.Tasks.Task LoadGifPickerAsync(string query)
        {
            if (_peer == null) return;
            _gifsLoaded = true;
            StickerLoadingBar.Visibility = Visibility.Visible;
            _pickerGifs.Clear();
            try
            {
                var svc = TelegramAppService.Instance;
                if (string.IsNullOrWhiteSpace(query))
                {
                    var saved = await svc.GetSavedGifsAsync();
                    foreach (var doc in saved.Take(36))
                    {
                        var g = new GifPickerItem { SavedDoc = doc };
                        _pickerGifs.Add(g);
                        _ = LoadPickerGifThumbAsync(g);
                    }
                }
                else
                {
                    var res = await svc.SearchInlineGifBotAsync(_peer, query.Trim());
                    if (res?.results != null)
                    {
                        foreach (var r in res.results.Take(36))
                        {
                            if (r is BotInlineMediaResult mr && mr.document is Document doc)
                            {
                                var g = new GifPickerItem { SavedDoc = doc, InlineQueryId = res.query_id, InlineResultId = mr.id };
                                _pickerGifs.Add(g);
                                _ = LoadPickerGifThumbAsync(g);
                            }
                            else if (r is BotInlineResult br)
                            {
                                string url = (br.thumb as WebDocument)?.url ?? (br.content as WebDocument)?.url;
                                var g = new GifPickerItem { InlineQueryId = res.query_id, InlineResultId = br.id, ThumbUrl = url };
                                _pickerGifs.Add(g);
                                _ = LoadPickerGifThumbAsync(g);
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadGifPickerAsync error: " + ex.Message);
            }
            finally
            {
                StickerLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async System.Threading.Tasks.Task LoadPickerGifThumbAsync(GifPickerItem item)
        {
            try
            {
                var svc = TelegramAppService.Instance;
                BitmapImage bmp = item.SavedDoc != null
                    ? await svc.LoadDocumentThumbAsync(item.SavedDoc)
                    : (!string.IsNullOrEmpty(item.ThumbUrl) ? await svc.LoadWebThumbAsync(item.ThumbUrl) : null);
                if (bmp != null) item.PreviewImage = bmp;
            }
            catch { }
        }

        private async void GifGridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var gif = e.ClickedItem as GifPickerItem;
            if (gif == null || _peer == null) return;
            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            ClearReplyOrEdit();
            HideStickerPanel();

            try
            {
                var svc = TelegramAppService.Instance;
                if (gif.SavedDoc != null)
                {
                    var sent = await svc.SendStickerAsync(_peer, gif.SavedDoc, replyId);
                    if (sent != null)
                    {
                        var built = BuildMessageItem(sent);
                        if (gif.PreviewImage != null) built.MediaImage = gif.PreviewImage;
                        _messages.Add(built);
                        RecomputeGrouping(_messages);
                        LoadMessageMediaAsync(built);
                        ScrollToBottom();
                    }
                }
                else if (gif.InlineQueryId != 0 && !string.IsNullOrEmpty(gif.InlineResultId))
                {
                    await svc.SendInlineGifResultAsync(_peer, gif.InlineQueryId, gif.InlineResultId, replyId);
                    FetchRemoteHistoryAsync();
                }
            }
            catch (Exception ex)
            {
                Log.Write("GifGridView_ItemClick error: " + ex.Message);
            }
        }

        private async System.Threading.Tasks.Task LoadSavedReactionTagsAsync()
        {
            var svc = TelegramAppService.Instance;
            if (!(_peer is PeerUser spu && spu.user_id == svc.CurrentUserId)) return;
            try
            {
                var tags = await svc.GetSavedReactionTagsAsync();
                _savedTags.Clear();
                foreach (var t in tags)
                {
                    string emo = t.reaction is ReactionEmoji re ? re.emoticon : "⭐";
                    _savedTags.Add(new SavedReactionTagItem
                    {
                        Reaction = t.reaction,
                        Emoticon = string.IsNullOrEmpty(emo) ? "⭐" : emo,
                        Title = t.title,
                        Count = t.count
                    });
                }
                SavedTagsBar.Visibility = _savedTags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private async void SavedTagChip_Click(object sender, RoutedEventArgs e)
        {
            if (DateTime.UtcNow < _suppressTagClickUntilUtc) return;
            var tag = (sender as FrameworkElement)?.DataContext as SavedReactionTagItem;
            if (tag?.Reaction == null || _peer == null) return;

            bool select = !tag.IsSelected;
            foreach (var item in _savedTags)
                item.IsSelected = ReferenceEquals(item, tag) && select;

            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                if (select)
                {
                    var found = await TelegramAppService.Instance.SearchSavedMessagesByTagAsync(tag.Reaction);
                    PopulateHistory(found, scrollToBottom: false);
                }
                else
                {
                    FetchRemoteHistoryAsync();
                }
            }
            catch (Exception ex)
            {
                Log.Write("SavedTagChip_Click error: " + ex.Message);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private DateTime _lastSavedTagHoldUtc;

        private void SavedTagChip_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if ((DateTime.UtcNow - _lastSavedTagHoldUtc).TotalMilliseconds < 900)
                return;
            _suppressTagClickUntilUtc = DateTime.UtcNow.AddSeconds(1.2);
            var tag = (sender as FrameworkElement)?.DataContext as SavedReactionTagItem;
            if (tag != null) _ = RenameSavedTagAsync(tag);
        }

        private void SavedTagChip_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
                _lastSavedTagHoldUtc = DateTime.UtcNow;
                _suppressTagClickUntilUtc = DateTime.UtcNow.AddSeconds(1.2);
                var tag = (sender as FrameworkElement)?.DataContext as SavedReactionTagItem;
                if (tag != null) _ = RenameSavedTagAsync(tag);
            }
        }

        private async System.Threading.Tasks.Task RenameSavedTagAsync(SavedReactionTagItem tag)
        {
            var box = new TextBox
            {
                MaxLength = 12,
                Text = tag.Title ?? string.Empty,
                PlaceholderText = AppResources.Get("RenameTagPlaceholder", "Название тега")
            };
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("RenameTagTitle", "Название тега"),
                Content = box,
                PrimaryButtonText = AppResources.Get("SaveBtnLabel", "Сохранить"),
                SecondaryButtonText = AppResources.Get("Cancel", "Отмена")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                try
                {
                    if (await TelegramAppService.Instance.UpdateSavedReactionTagAsync(tag.Reaction, box.Text))
                        await LoadSavedReactionTagsAsync();
                }
                catch { }
            }
        }

        private async System.Threading.Tasks.Task ShowQuoteReplyDialogAsync(MessageItem item)
        {
            if (item == null || string.IsNullOrWhiteSpace(item.Text)) return;
            var box = new TextBox
            {
                Text = item.Text,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 150
            };
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = AppResources.Get("QuoteSelectHint", "Оставьте нужный фрагмент сообщения для цитаты"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8),
                Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147))
            });
            stack.Children.Add(box);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("QuoteReplyMenu", "Цитировать отрывок"),
                Content = stack,
                PrimaryButtonText = AppResources.Get("Reply", "Ответить"),
                SecondaryButtonText = AppResources.Get("Cancel", "Отмена")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            string snippet = (box.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(snippet)) return;

            _editTarget = null;
            _replyTarget = item;
            _replyQuoteText = snippet;
            int off = item.Text.IndexOf(snippet, StringComparison.Ordinal);
            _replyQuoteOffset = off > 0 ? off : 0;
            ReplyBannerTitle.Text = AppResources.Format("ReplyToFmt", "Reply to {0}", string.IsNullOrEmpty(item.SenderName) ? _rawPeerTitle : item.SenderName);
            ReplyBannerBody.Text = "«" + snippet.Replace("\r\n", " ").Replace("\n", " ") + "»";
            ReplyBanner.Visibility = Visibility.Visible;
            MessageBoxInput.Focus(FocusState.Programmatic);
            UpdateSendOrMicButton();
        }

        private async System.Threading.Tasks.Task LoadForumTopicsAsync()
        {
            if (!(_with is Channel ch) || !ch.flags.HasFlag(Channel.Flags.forum) || _peer == null)
            {
                _forumTopics.Clear();
                ForumTopicsBar.Visibility = Visibility.Collapsed;
                return;
            }
            try
            {
                var res = await TelegramAppService.Instance.GetForumTopicsAsync(_peer);
                if (res?.topics == null || res.topics.Length == 0)
                {
                    ForumTopicsBar.Visibility = Visibility.Collapsed;
                    return;
                }
                _forumTopics.Clear();
                _forumTopics.Add(new ForumTopicChipItem
                {
                    TopicId = 0,
                    Title = AppResources.Get("AllTopicsChip", "Все темы"),
                    IsSelected = _activeForumTopicId == 0
                });
                foreach (var tBase in res.topics)
                {
                    if (tBase is ForumTopic ft && !string.IsNullOrWhiteSpace(ft.title))
                    {
                        _forumTopics.Add(new ForumTopicChipItem
                        {
                            TopicId = ft.id,
                            Title = ft.title.Trim(),
                            UnreadCount = ft.unread_count,
                            IsSelected = _activeForumTopicId == ft.id
                        });
                    }
                }
                ForumTopicsBar.Visibility = _forumTopics.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch { }
        }

        private async void ForumTopicChip_Click(object sender, RoutedEventArgs e)
        {
            var chip = (sender as FrameworkElement)?.DataContext as ForumTopicChipItem;
            if (chip == null || _peer == null) return;
            _activeForumTopicId = chip.TopicId;
            foreach (var t in _forumTopics)
                t.IsSelected = t.TopicId == _activeForumTopicId;

            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                if (_activeForumTopicId <= 0)
                {
                    FetchRemoteHistoryAsync();
                }
                else
                {
                    var topicMsgs = await TelegramAppService.Instance.GetTopicMessagesAsync(_peer, _activeForumTopicId, 50);
                    PopulateHistory(topicMsgs, scrollToBottom: true);
                }
            }
            catch (Exception ex)
            {
                Log.Write("ForumTopicChip_Click error: " + ex.Message);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        // --- Bot Inline & Reply Keyboards ---

        private static ObservableCollection<InlineBotButtonRowItem> BuildInlineButtonRows(Message msg)
        {
            if (!(msg?.reply_markup is ReplyInlineMarkup rim) || rim.rows == null || rim.rows.Length == 0)
                return null;
            var rows = new ObservableCollection<InlineBotButtonRowItem>();
            foreach (var r in rim.rows)
            {
                if (r?.buttons == null || r.buttons.Length == 0) continue;
                var rowItem = new InlineBotButtonRowItem();
                foreach (var b in r.buttons)
                {
                    if (b == null || string.IsNullOrEmpty(b.text)) continue;
                    rowItem.Buttons.Add(new InlineBotButtonItem
                    {
                        MessageId = msg.id,
                        Text = b.text,
                        RawButton = b
                    });
                }
                if (rowItem.Buttons.Count > 0)
                    rows.Add(rowItem);
            }
            return rows.Count > 0 ? rows : null;
        }

        private bool _botReplySingleUse;
        private int _botReplySourceMsgId;

        private void RefreshBotReplyKeyboardFromHistory()
        {
            if (BotKeyboardToggleButton == null || BotReplyKeyboardRowsControl == null) return;
            ReplyKeyboardMarkup activeRkm = null;
            int sourceMsgId = 0;
            bool hiddenByCommand = false;

            int scanned = 0;
            for (int i = _messages.Count - 1; i >= 0 && scanned < 40; i--)
            {
                scanned++;
                if (!(_messages[i]?.RawMessage is Message m)) continue;
                if (m.reply_markup is ReplyKeyboardHide)
                {
                    hiddenByCommand = true;
                    break;
                }
                if (m.reply_markup is ReplyKeyboardMarkup rkm && rkm.rows != null && rkm.rows.Length > 0)
                {
                    activeRkm = rkm;
                    sourceMsgId = m.id;
                    break;
                }
            }

            if (hiddenByCommand || activeRkm == null || !PeerUiHelper.CanSendMessages(_with, _peer))
            {
                BotKeyboardToggleButton.Visibility = Visibility.Collapsed;
                BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
                BotReplyKeyboardRowsControl.ItemsSource = null;
                _botReplySourceMsgId = 0;
                return;
            }

            var rows = new ObservableCollection<ReplyKeyboardButtonRowItem>();
            foreach (var r in activeRkm.rows)
            {
                if (r?.buttons == null || r.buttons.Length == 0) continue;
                var rowItem = new ReplyKeyboardButtonRowItem();
                foreach (var b in r.buttons)
                {
                    if (b != null && !string.IsNullOrEmpty(b.text))
                        rowItem.Buttons.Add(b.text);
                }
                if (rowItem.Buttons.Count > 0)
                    rows.Add(rowItem);
            }

            if (rows.Count == 0)
            {
                BotKeyboardToggleButton.Visibility = Visibility.Collapsed;
                BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
                return;
            }

            _botReplySingleUse = activeRkm.flags.HasFlag(ReplyKeyboardMarkup.Flags.single_use);
            BotReplyKeyboardRowsControl.ItemsSource = rows;
            BotKeyboardToggleButton.Visibility = Visibility.Visible;
            if (sourceMsgId > _botReplySourceMsgId)
            {
                _botReplySourceMsgId = sourceMsgId;
            }
        }

        private void BotKeyboardToggleButton_Click(object sender, RoutedEventArgs e)
        {
            if (BotReplyKeyboardPanel.Visibility == Visibility.Visible)
            {
                BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
            }
            else
            {
                StickerEmojiPanel.Visibility = Visibility.Collapsed;
                EmojiToggleIcon.Source = new BitmapImage(new Uri("ms-appx:///Assets/Images/W10M/ic_emoji_2x.png"));
                BotReplyKeyboardPanel.Visibility = Visibility.Visible;
            }
        }

        private async void BotReplyKeyboardButton_Click(object sender, RoutedEventArgs e)
        {
            var text = (sender as FrameworkElement)?.DataContext as string;
            if (string.IsNullOrEmpty(text) || _peer == null) return;
            if (_botReplySingleUse)
                BotReplyKeyboardPanel.Visibility = Visibility.Collapsed;
            try
            {
                await TelegramAppService.Instance.SendTextMessageAsync(_peer, text);
            }
            catch (Exception ex)
            {
                Log.Write("BotReplyKeyboardButton_Click error: " + ex);
            }
        }

        private async void InlineBotButton_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as InlineBotButtonItem;
            var btn = item?.RawButton;
            if (btn == null || _peer == null || item.MessageId <= 0) return;

            try
            {
                if (btn.type is InlineButtonTypeCallback cb)
                {
                    var ans = await TelegramAppService.Instance.ClickInlineButtonAsync(_peer, item.MessageId, cb.data, isGame: false);
                    await HandleBotCallbackAnswerAsync(ans);
                }
                else if (btn.type is InlineButtonTypeGame)
                {
                    var ans = await TelegramAppService.Instance.ClickInlineButtonAsync(_peer, item.MessageId, null, isGame: true);
                    await HandleBotCallbackAnswerAsync(ans);
                }
                else if (btn.type is InlineButtonTypeUrl urlBtn && Uri.TryCreate(urlBtn.url, UriKind.Absolute, out var u1))
                {
                    await Launcher.LaunchUriAsync(u1);
                }
                else if (btn.type is InlineButtonTypeWebView wvBtn && Uri.TryCreate(wvBtn.url, UriKind.Absolute, out var u2))
                {
                    await Launcher.LaunchUriAsync(u2);
                }
                else if (btn.type is InlineButtonTypeUrlAuth uaBtn && Uri.TryCreate(uaBtn.url, UriKind.Absolute, out var u3))
                {
                    await Launcher.LaunchUriAsync(u3);
                }
                else if (btn.type is InlineButtonTypeCopy cpBtn && !string.IsNullOrEmpty(cpBtn.copy_text))
                {
                    var pkg = new DataPackage();
                    pkg.SetText(cpBtn.copy_text);
                    Clipboard.SetContent(pkg);
                    ShowTransientSubtitle(AppResources.Get("CopiedLabel", "Copied"));
                }
                else if (btn.type is InlineButtonTypeSwitchInline swBtn)
                {
                    var msgObj = _messages.FirstOrDefault(m => m.MessageId == item.MessageId)?.RawMessage as Message;
                    string botAt = string.Empty;
                    if (msgObj?.from_id is PeerUser bpu && TelegramAppService.Instance.GetUser(bpu.user_id) is User bu && !string.IsNullOrEmpty(bu.MainUsername))
                        botAt = "@" + bu.MainUsername + " ";
                    MessageBoxInput.Text = botAt + (swBtn.query ?? string.Empty);
                    MessageBoxInput.Focus(FocusState.Programmatic);
                    MessageBoxInput.Select(MessageBoxInput.Text.Length, 0);
                }
            }
            catch (Exception ex)
            {
                Log.Write("InlineBotButton_Click error: " + ex.Message);
            }
        }

        private async System.Threading.Tasks.Task HandleBotCallbackAnswerAsync(Messages_BotCallbackAnswer ans)
        {
            if (ans == null) return;
            if (!string.IsNullOrEmpty(ans.message))
            {
                if (ans.flags.HasFlag(Messages_BotCallbackAnswer.Flags.alert))
                {
                    var dlg = new Windows.UI.Popups.MessageDialog(ans.message, _rawPeerTitle ?? "Telegram");
                    await dlg.ShowAsync();
                }
                else
                {
                    ShowTransientSubtitle(ans.message);
                }
            }
            if (ans.flags.HasFlag(Messages_BotCallbackAnswer.Flags.has_url) && Uri.TryCreate(ans.url, UriKind.Absolute, out var targetUri))
            {
                await Launcher.LaunchUriAsync(targetUri);
            }
        }

        private void ShowTransientSubtitle(string msg)
        {
            if (string.IsNullOrWhiteSpace(msg)) return;
            PeerSubtitleText.Text = msg;
            if (_typingSubtitleTimer == null)
            {
                _typingSubtitleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                _typingSubtitleTimer.Tick += (s, a) =>
                {
                    _typingSubtitleTimer.Stop();
                    PeerSubtitleText.Text = _defaultSubtitleText;
                };
            }
            _typingSubtitleTimer.Stop();
            _typingSubtitleTimer.Interval = TimeSpan.FromSeconds(2.5);
            _typingSubtitleTimer.Start();
        }

        // --- Floating @ Unread Mentions ---

        private readonly Queue<int> _unreadMentionsQueue = new Queue<int>();
        private DateTime _lastMentionHoldUtc;

        private void RefreshMentionsFloatingUi()
        {
            if (MentionsFloatingPanel == null || _peer == null) return;
            if (_peer is PeerUser)
            {
                MentionsFloatingPanel.Visibility = Visibility.Collapsed;
                return;
            }
            int cnt = Math.Max(TelegramAppService.Instance.GetUnreadMentionsCount(_peer), _unreadMentionsQueue.Count);
            if (cnt <= 0)
            {
                MentionsFloatingPanel.Visibility = Visibility.Collapsed;
                return;
            }
            MentionsUnreadText.Text = cnt > 99 ? "99+" : cnt.ToString(CultureInfo.InvariantCulture);
            double bottomMargin = (ScrollDownFloatingPanel != null && ScrollDownFloatingPanel.Visibility == Visibility.Visible) ? 60 : 12;
            MentionsFloatingPanel.Margin = new Thickness(0, 0, 12, bottomMargin);
            MentionsFloatingPanel.Visibility = Visibility.Visible;
        }

        private async void MentionsButton_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            if (_peer == null) return;
            try
            {
                if (_unreadMentionsQueue.Count == 0)
                {
                    var msgs = await TelegramAppService.Instance.GetUnreadMentionsAsync(_peer, 20);
                    if (msgs != null)
                    {
                        foreach (var m in msgs.OrderBy(x => x.ID))
                        {
                            if (m != null && m.ID > 0)
                                _unreadMentionsQueue.Enqueue(m.ID);
                        }
                    }
                }
                if (_unreadMentionsQueue.Count == 0)
                {
                    await TelegramAppService.Instance.MarkMentionsReadAsync(_peer);
                    RefreshMentionsFloatingUi();
                    return;
                }

                int targetId = _unreadMentionsQueue.Dequeue();
                var item = _messages.FirstOrDefault(x => x.MessageId == targetId);
                if (item != null)
                {
                    MessagesListView.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
                }
                else
                {
                    var mb = await TelegramAppService.Instance.GetSingleMessageAsync(_peer, targetId);
                    if (mb != null)
                    {
                        var built = BuildMessageItem(mb);
                        int insertIdx = 0;
                        while (insertIdx < _messages.Count && _messages[insertIdx].MessageId > 0 && _messages[insertIdx].MessageId < targetId)
                            insertIdx++;
                        _messages.Insert(insertIdx, built);
                        RecomputeGrouping(_messages);
                        LoadMessageMediaAsync(built);
                        MessagesListView.ScrollIntoView(built, ScrollIntoViewAlignment.Leading);
                    }
                }

                if (_unreadMentionsQueue.Count == 0)
                    await TelegramAppService.Instance.MarkMentionsReadAsync(_peer);

                RefreshMentionsFloatingUi();
            }
            catch (Exception ex)
            {
                Log.Write("MentionsButton_Click error: " + ex.Message);
            }
        }

        private void MentionsButton_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
                _lastMentionHoldUtc = DateTime.UtcNow;
                _ = MarkAllMentionsReadUiAsync();
            }
        }

        private void MentionsButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if ((DateTime.UtcNow - _lastMentionHoldUtc).TotalMilliseconds < 900)
                return;
            _ = MarkAllMentionsReadUiAsync();
        }

        private async System.Threading.Tasks.Task MarkAllMentionsReadUiAsync()
        {
            _unreadMentionsQueue.Clear();
            await TelegramAppService.Instance.MarkMentionsReadAsync(_peer);
            RefreshMentionsFloatingUi();
        }

        // --- Animated Games (Dice, Darts, Basketball, Football, Bowling) ---

        private async void SendGameEmoji_Click(object sender, RoutedEventArgs e)
        {
            var emoji = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(emoji) || _peer == null) return;
            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            ClearReplyOrEdit();
            try
            {
                var sent = await TelegramAppService.Instance.SendDiceAsync(_peer, emoji, replyId);
                if (sent != null && !_messages.Any(m => m.MessageId == sent.ID))
                {
                    var built = BuildMessageItem(sent);
                    _messages.Add(built);
                    RecomputeGroupingRange(Math.Max(0, _messages.Count - 2));
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("SendGameEmoji_Click error: " + ex.Message);
            }
        }

        // --- Debounced Cloud Draft Sync ---

        private int _draftSyncSeq;

        private async void ScheduleCloudDraftSyncAsync(Peer peer, string text, int replyToId)
        {
            int seq = ++_draftSyncSeq;
            await System.Threading.Tasks.Task.Delay(1800);
            if (seq != _draftSyncSeq || _peer == null || peer == null) return;
            if (TelegramAppService.GetPeerKey(_peer) != TelegramAppService.GetPeerKey(peer)) return;
            await TelegramAppService.Instance.SaveCloudDraftAsync(peer, text, replyToId);
        }

        // --- Built-In In-App Camera (Photo, HD Video, Round Video Notes, Self-Destruct TTL) ---

        private MediaCapture _inAppCam;
        private DeviceInformation _inAppCamDevice;
        private int _cameraDevicesCount;
        private bool _cameraUseFront;
        private string _cameraMode = "photo";
        private string _cameraFlashMode = "auto";
        private int _cameraTtlSeconds;
        private bool _isCameraRecording;
        private bool _isInAppCamClosing;
        private DateTime _cameraRecordStartUtc;
        private DispatcherTimer _cameraRecordTimer;
        private StorageFile _capturedCameraFile;
        private bool _capturedIsVideo;
        private bool _capturedIsRound;
        private int _capturedVideoDurationSec;
        private IRandomAccessStream _cameraPreviewVideoStream;
        private bool _hardwareCamHooked;

        private async void CameraQuickButton_Click(object sender, RoutedEventArgs e)
        {
            HideStickerPanel();
            _cameraMode = "photo";
            _cameraUseFront = false;
            _cameraTtlSeconds = 0;
            _capturedCameraFile = null;
            _capturedIsVideo = false;
            _capturedIsRound = false;
            CameraCapturedReviewPanel.Visibility = Visibility.Collapsed;
            CameraTopToolbar.Visibility = Visibility.Visible;
            CameraBottomControls.Visibility = Visibility.Visible;
            InAppCameraOverlay.Visibility = Visibility.Visible;
            UpdateCameraModeUi();
            UpdateCameraTtlUi();
            UpdateCameraFlashIcon();
            MetroAnimationHelper.PlayTurnstileEnter(InAppCameraOverlay, isBack: false);
            await InitializeInAppCameraAsync();
        }

        private async void CameraCloseButton_Click(object sender, RoutedEventArgs e)
        {
            await CloseInAppCameraAsync();
        }

        private async System.Threading.Tasks.Task CloseInAppCameraAsync()
        {
            if (_isInAppCamClosing) return;
            _isInAppCamClosing = true;
            try
            {
                _cameraRecordTimer?.Stop();
                if (_isCameraRecording && _inAppCam != null)
                {
                    _isCameraRecording = false;
                    try { await _inAppCam.StopRecordAsync(); } catch { }
                }

                try
                {
                    CameraCapturedVideoPlayer.Stop();
                    CameraCapturedVideoPlayer.Source = null;
                }
                catch { }
                if (_cameraPreviewVideoStream != null)
                {
                    try { _cameraPreviewVideoStream.Dispose(); } catch { }
                    _cameraPreviewVideoStream = null;
                }
                CameraCapturedImage.Source = null;

                var cam = _inAppCam;
                _inAppCam = null;
                if (cam != null)
                {
                    try { InAppCameraPreview.Source = null; } catch { }
                    try { await cam.StopPreviewAsync(); } catch { }
                    try { cam.Dispose(); } catch { }
                }

                InAppCameraOverlay.Visibility = Visibility.Collapsed;
                CameraCapturedReviewPanel.Visibility = Visibility.Collapsed;
                CameraErrorText.Visibility = Visibility.Collapsed;
            }
            catch { }
            finally
            {
                _isInAppCamClosing = false;
            }
        }

        private async System.Threading.Tasks.Task InitializeInAppCameraAsync()
        {
            CameraErrorText.Visibility = Visibility.Collapsed;
            var oldCam = _inAppCam;
            _inAppCam = null;
            if (oldCam != null)
            {
                try { InAppCameraPreview.Source = null; } catch { }
                try { await oldCam.StopPreviewAsync(); } catch { }
                try { oldCam.Dispose(); } catch { }
            }

            try
            {
                var devices = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                _cameraDevicesCount = devices?.Count ?? 0;
                CameraSwitchButton.Visibility = _cameraDevicesCount > 1 ? Visibility.Visible : Visibility.Collapsed;

                if (devices == null || devices.Count == 0)
                {
                    CameraErrorText.Text = AppResources.Get("NoCameraFoundMsg", "Camera is unavailable on this device.");
                    CameraErrorText.Visibility = Visibility.Visible;
                    return;
                }

                var desiredPanel = _cameraUseFront
                    ? Windows.Devices.Enumeration.Panel.Front
                    : Windows.Devices.Enumeration.Panel.Back;
                _inAppCamDevice = devices.FirstOrDefault(d => d.EnclosureLocation != null && d.EnclosureLocation.Panel == desiredPanel)
                    ?? devices.FirstOrDefault();

                var cam = new MediaCapture();
                try
                {
                    await cam.InitializeAsync(new MediaCaptureInitializationSettings
                    {
                        VideoDeviceId = _inAppCamDevice.Id,
                        StreamingCaptureMode = StreamingCaptureMode.AudioAndVideo
                    });
                }
                catch
                {
                    cam.Dispose();
                    cam = new MediaCapture();
                    await cam.InitializeAsync(new MediaCaptureInitializationSettings
                    {
                        VideoDeviceId = _inAppCamDevice.Id,
                        StreamingCaptureMode = StreamingCaptureMode.Video
                    });
                }

                _inAppCam = cam;
                InAppCameraPreview.Source = _inAppCam;
                ApplyCameraRotation();
                ApplyFlashSettings();
                await _inAppCam.StartPreviewAsync();
            }
            catch (Exception ex)
            {
                Log.Write("InitializeInAppCameraAsync error: " + ex.Message);
                CameraErrorText.Text = AppResources.Get("NoCameraFoundMsg", "Camera is unavailable on this device.");
                CameraErrorText.Visibility = Visibility.Visible;
            }
        }

        private VideoRotation GetCurrentVideoRotation()
        {
            bool hasEnclosure = _inAppCamDevice?.EnclosureLocation != null && _inAppCamDevice.EnclosureLocation.Panel != Windows.Devices.Enumeration.Panel.Unknown;
            if (!hasEnclosure) return VideoRotation.None;
            try
            {
                var ori = DisplayInformation.GetForCurrentView().CurrentOrientation;
                if (ori == DisplayOrientations.Portrait)
                    return _cameraUseFront ? VideoRotation.Clockwise270Degrees : VideoRotation.Clockwise90Degrees;
                if (ori == DisplayOrientations.PortraitFlipped)
                    return _cameraUseFront ? VideoRotation.Clockwise90Degrees : VideoRotation.Clockwise270Degrees;
                if (ori == DisplayOrientations.LandscapeFlipped)
                    return VideoRotation.Clockwise180Degrees;
            }
            catch { }
            return VideoRotation.None;
        }

        private void ApplyCameraRotation()
        {
            if (_inAppCam == null) return;
            try
            {
                var rot = GetCurrentVideoRotation();
                _inAppCam.SetPreviewRotation(rot);
                _inAppCam.SetRecordRotation(rot);
                InAppCameraPreview.FlowDirection = _cameraUseFront ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            }
            catch { }
        }

        private async void CameraSwitchButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isCameraRecording) return;
            _cameraUseFront = !_cameraUseFront;
            await InitializeInAppCameraAsync();
        }

        private void CameraFlashButton_Click(object sender, RoutedEventArgs e)
        {
            if (_cameraFlashMode == "auto") _cameraFlashMode = "on";
            else if (_cameraFlashMode == "on") _cameraFlashMode = "off";
            else _cameraFlashMode = "auto";
            ApplyFlashSettings();
            UpdateCameraFlashIcon();
        }

        private void ApplyFlashSettings()
        {
            if (_inAppCam == null) return;
            try
            {
                var fc = _inAppCam.VideoDeviceController.FlashControl;
                if (fc == null || !fc.Supported)
                {
                    CameraFlashButton.Visibility = Visibility.Collapsed;
                    return;
                }
                CameraFlashButton.Visibility = Visibility.Visible;
                if (_cameraFlashMode == "on")
                {
                    fc.Auto = false;
                    fc.Enabled = true;
                }
                else if (_cameraFlashMode == "off")
                {
                    fc.Auto = false;
                    fc.Enabled = false;
                }
                else
                {
                    fc.Auto = true;
                    fc.Enabled = true;
                }
            }
            catch
            {
                CameraFlashButton.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateCameraFlashIcon()
        {
            string icon = "ms-appx:///Assets/Images/W10M/ic_flash_auto_2x.png";
            if (_cameraFlashMode == "on") icon = "ms-appx:///Assets/Images/W10M/ic_flash_enabled_2x.png";
            else if (_cameraFlashMode == "off") icon = "ms-appx:///Assets/Images/W10M/ic_flash_disabled_2x.png";
            CameraFlashIcon.Source = new BitmapImage(new Uri(icon));
        }

        private async void CameraModeBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_isCameraRecording) return;
            var mode = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(mode) || string.Equals(mode, _cameraMode, StringComparison.Ordinal)) return;

            bool prevFront = _cameraUseFront;
            _cameraMode = mode;
            if (_cameraMode == "round")
            {
                _cameraUseFront = true;
                _cameraTtlSeconds = 0;
            }
            else if (prevFront && _cameraDevicesCount > 1)
            {
                _cameraUseFront = false;
            }
            UpdateCameraModeUi();
            UpdateCameraTtlUi();
            if (_cameraUseFront != prevFront)
                await InitializeInAppCameraAsync();
        }

        private void UpdateCameraModeUi()
        {
            var accent = new SolidColorBrush(Color.FromArgb(255, 25, 137, 205));
            var clear = new SolidColorBrush(Colors.Transparent);
            CameraModePhotoBtn.Background = _cameraMode == "photo" ? accent : clear;
            CameraModeVideoBtn.Background = _cameraMode == "video" ? accent : clear;
            CameraModeRoundBtn.Background = _cameraMode == "round" ? accent : clear;
            CameraRoundGuideEllipse.Visibility = _cameraMode == "round" ? Visibility.Visible : Visibility.Collapsed;

            string shutter = _isCameraRecording
                ? "ms-appx:///Assets/Images/W10M/ic_camera_stop_2x.png"
                : (_cameraMode == "photo"
                    ? "ms-appx:///Assets/Images/W10M/ic_camera_photo_2x.png"
                    : "ms-appx:///Assets/Images/W10M/ic_camera_video_2x.png");
            CameraShutterIcon.Source = new BitmapImage(new Uri(shutter));
            CameraRecordStatusPanel.Visibility = _isCameraRecording ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CameraTtlButton_Click(object sender, RoutedEventArgs e)
        {
            if (_cameraTtlSeconds == 0) _cameraTtlSeconds = 0x7FFFFFFF;
            else if (_cameraTtlSeconds == 0x7FFFFFFF) _cameraTtlSeconds = 5;
            else if (_cameraTtlSeconds == 5) _cameraTtlSeconds = 10;
            else if (_cameraTtlSeconds == 10) _cameraTtlSeconds = 30;
            else _cameraTtlSeconds = 0;
            UpdateCameraTtlUi();
        }

        private void UpdateCameraTtlUi()
        {
            bool isPrivate = _peer is PeerUser && _peer.ID != TelegramAppService.Instance.CurrentUserId && _cameraMode != "round";
            CameraTtlButton.Visibility = isPrivate ? Visibility.Visible : Visibility.Collapsed;
            if (_cameraTtlSeconds == 0)
                CameraTtlLabel.Text = AppResources.Get("TtlOff", "Off");
            else if (_cameraTtlSeconds == 0x7FFFFFFF)
                CameraTtlLabel.Text = AppResources.Get("TtlViewOnce", "1x");
            else
                CameraTtlLabel.Text = _cameraTtlSeconds.ToString(CultureInfo.InvariantCulture) + "s";
        }

        private async void CameraShutterButton_Click(object sender, RoutedEventArgs e)
        {
            if (_inAppCam == null) return;
            CameraShutterButton.IsEnabled = false;
            try
            {
                if (_cameraMode == "photo")
                {
                    var tempFolder = ApplicationData.Current.TemporaryFolder;
                    var outFile = await tempFolder.CreateFileAsync("tgcam_" + DateTime.UtcNow.Ticks + ".jpg", CreationCollisionOption.GenerateUniqueName);
                    var rot = GetCurrentVideoRotation();
                    await _inAppCam.CapturePhotoToStorageFileAsync(ImageEncodingProperties.CreateJpeg(), outFile);
                    await NormalizeCapturedPhotoOrientationAsync(outFile, rot);
                    _capturedCameraFile = outFile;
                    _capturedIsVideo = false;
                    _capturedIsRound = false;
                    _capturedVideoDurationSec = 0;
                    CameraCaptionBox.Text = string.Empty;
                    CameraCaptionBox.Visibility = Visibility.Visible;
                    CameraCapturedVideoPlayer.Visibility = Visibility.Collapsed;
                    CameraCapturedImage.Visibility = Visibility.Visible;
                    if (CameraEditPhotoButton != null)
                        CameraEditPhotoButton.Visibility = Visibility.Visible;
                    using (var st = await outFile.OpenReadAsync())
                    {
                        var bmp = new BitmapImage();
                        await bmp.SetSourceAsync(st);
                        CameraCapturedImage.Source = bmp;
                    }
                    CameraTopToolbar.Visibility = Visibility.Collapsed;
                    CameraBottomControls.Visibility = Visibility.Collapsed;
                    CameraCapturedReviewPanel.Visibility = Visibility.Visible;
                }
                else
                {
                    if (!_isCameraRecording)
                        await StartCameraVideoRecordAsync();
                    else
                        await StopCameraVideoRecordAsync();
                }
            }
            catch (Exception ex)
            {
                Log.Write("CameraShutterButton_Click error: " + ex.Message);
            }
            finally
            {
                CameraShutterButton.IsEnabled = true;
            }
        }

        private static async System.Threading.Tasks.Task NormalizeCapturedPhotoOrientationAsync(StorageFile photoFile, VideoRotation rot)
        {
            if (photoFile == null || rot == VideoRotation.None) return;
            try
            {
                BitmapRotation bRot = BitmapRotation.None;
                if (rot == VideoRotation.Clockwise90Degrees) bRot = BitmapRotation.Clockwise90Degrees;
                else if (rot == VideoRotation.Clockwise180Degrees) bRot = BitmapRotation.Clockwise180Degrees;
                else if (rot == VideoRotation.Clockwise270Degrees) bRot = BitmapRotation.Clockwise270Degrees;
                if (bRot == BitmapRotation.None) return;

                byte[] encodedBytes;
                using (IRandomAccessStream inStream = await photoFile.OpenAsync(FileAccessMode.Read))
                {
                    var decoder = await BitmapDecoder.CreateAsync(inStream);
                    var transform = new BitmapTransform { Rotation = bRot };
                    var pixels = await decoder.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Ignore,
                        transform,
                        ExifOrientationMode.IgnoreExifOrientation,
                        ColorManagementMode.DoNotColorManage);
                    uint outW = (bRot == BitmapRotation.Clockwise90Degrees || bRot == BitmapRotation.Clockwise270Degrees) ? decoder.PixelHeight : decoder.PixelWidth;
                    uint outH = (bRot == BitmapRotation.Clockwise90Degrees || bRot == BitmapRotation.Clockwise270Degrees) ? decoder.PixelWidth : decoder.PixelHeight;
                    using (var mem = new InMemoryRandomAccessStream())
                    {
                        var props = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(0.90f, Windows.Foundation.PropertyType.Single) } };
                        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, mem, props);
                        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, outW, outH, 96, 96, pixels.DetachPixelData());
                        await enc.FlushAsync();
                        mem.Seek(0);
                        encodedBytes = new byte[mem.Size];
                        await mem.AsStreamForRead().ReadAsync(encodedBytes, 0, encodedBytes.Length);
                    }
                }
                await FileIO.WriteBytesAsync(photoFile, encodedBytes);
            }
            catch { }
        }

        private async System.Threading.Tasks.Task StartCameraVideoRecordAsync()
        {
            if (_inAppCam == null || _isCameraRecording) return;
            var tempFolder = ApplicationData.Current.TemporaryFolder;
            _capturedCameraFile = await tempFolder.CreateFileAsync("tgvid_" + DateTime.UtcNow.Ticks + ".mp4", CreationCollisionOption.GenerateUniqueName);
            _capturedIsVideo = true;
            _capturedIsRound = string.Equals(_cameraMode, "round", StringComparison.Ordinal);

            var quality = _capturedIsRound ? VideoEncodingQuality.Qvga : VideoEncodingQuality.HD720p;
            MediaEncodingProfile profile;
            try
            {
                profile = MediaEncodingProfile.CreateMp4(quality);
            }
            catch
            {
                profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Vga);
            }

            try
            {
                await _inAppCam.StartRecordToStorageFileAsync(profile, _capturedCameraFile);
            }
            catch
            {
                profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.Qvga);
                await _inAppCam.StartRecordToStorageFileAsync(profile, _capturedCameraFile);
            }

            _isCameraRecording = true;
            _cameraRecordStartUtc = DateTime.UtcNow;
            CameraRecordTimerText.Text = "0:00";
            UpdateCameraModeUi();

            if (_cameraRecordTimer == null)
            {
                _cameraRecordTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
                _cameraRecordTimer.Tick += async (s, a) =>
                {
                    if (!_isCameraRecording) return;
                    int elapsed = (int)(DateTime.UtcNow - _cameraRecordStartUtc).TotalSeconds;
                    CameraRecordTimerText.Text = PeerUiHelper.FormatDuration(elapsed);
                    if (_capturedIsRound && elapsed >= 60)
                        await StopCameraVideoRecordAsync();
                };
            }
            _cameraRecordTimer.Start();
        }

        private async System.Threading.Tasks.Task StopCameraVideoRecordAsync()
        {
            if (!_isCameraRecording) return;
            _isCameraRecording = false;
            _cameraRecordTimer?.Stop();
            _capturedVideoDurationSec = Math.Max(1, (int)Math.Round((DateTime.UtcNow - _cameraRecordStartUtc).TotalSeconds));
            if (_inAppCam != null)
            {
                try { await _inAppCam.StopRecordAsync(); } catch { }
            }
            UpdateCameraModeUi();

            if (_capturedCameraFile != null)
            {
                CameraCapturedImage.Visibility = Visibility.Collapsed;
                CameraCapturedVideoPlayer.Visibility = Visibility.Visible;
                if (CameraEditPhotoButton != null)
                    CameraEditPhotoButton.Visibility = Visibility.Collapsed;
                CameraCaptionBox.Text = string.Empty;
                CameraCaptionBox.Visibility = _capturedIsRound ? Visibility.Collapsed : Visibility.Visible;
                if (_cameraPreviewVideoStream != null)
                {
                    try { _cameraPreviewVideoStream.Dispose(); } catch { }
                    _cameraPreviewVideoStream = null;
                }
                _cameraPreviewVideoStream = await _capturedCameraFile.OpenReadAsync();
                CameraCapturedVideoPlayer.SetSource(_cameraPreviewVideoStream, "video/mp4");
                CameraCapturedVideoPlayer.Play();
                CameraTopToolbar.Visibility = Visibility.Collapsed;
                CameraBottomControls.Visibility = Visibility.Collapsed;
                CameraCapturedReviewPanel.Visibility = Visibility.Visible;
            }
        }

        private void CameraRetakeButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CameraCapturedVideoPlayer.Stop();
                CameraCapturedVideoPlayer.Source = null;
            }
            catch { }
            if (_cameraPreviewVideoStream != null)
            {
                try { _cameraPreviewVideoStream.Dispose(); } catch { }
                _cameraPreviewVideoStream = null;
            }
            CameraCapturedImage.Source = null;
            if (CameraEditPhotoButton != null)
                CameraEditPhotoButton.Visibility = Visibility.Collapsed;
            CameraCapturedReviewPanel.Visibility = Visibility.Collapsed;
            CameraTopToolbar.Visibility = Visibility.Visible;
            CameraBottomControls.Visibility = Visibility.Visible;
        }

        private async void CameraEditPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_capturedCameraFile == null || _capturedIsVideo) return;
            try
            {
                var buf = await FileIO.ReadBufferAsync(_capturedCameraFile);
                var bytes = buf != null ? buf.ToArray() : null;
                if (bytes == null || bytes.Length == 0) return;

                var edited = await PhotoEditorDialog.EditPhotoAsync(bytes);
                if (edited == null || edited.Length == 0) return;

                await FileIO.WriteBytesAsync(_capturedCameraFile, edited);
                using (var ms = new InMemoryRandomAccessStream())
                {
                    await ms.WriteAsync(edited.AsBuffer());
                    ms.Seek(0);
                    var bmp = new BitmapImage();
                    await bmp.SetSourceAsync(ms);
                    CameraCapturedImage.Source = bmp;
                }
            }
            catch (Exception ex)
            {
                Log.Write("CameraEditPhotoButton_Click error: " + ex.Message);
            }
        }

        private async void CameraConfirmSendButton_Click(object sender, RoutedEventArgs e)
        {
            var file = _capturedCameraFile;
            bool isVid = _capturedIsVideo;
            bool isRound = _capturedIsRound;
            int durSec = _capturedVideoDurationSec;
            string caption = (CameraCaptionBox.Text ?? string.Empty).Trim();
            int ttl = isRound ? 0 : _cameraTtlSeconds;
            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;

            if (file == null || _peer == null) return;
            CameraConfirmSendButton.IsEnabled = false;
            ClearReplyOrEdit();
            await CloseInAppCameraAsync();

            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                Message sent = null;
                if (!isVid)
                {
                    var jpegBytes = await svc.TranscodePhotoForUploadAsync(file);
                    if (jpegBytes != null && jpegBytes.Length > 0)
                        sent = await svc.SendPhotoAsync(_peer, jpegBytes, caption, replyId, silent: false, ttlSeconds: ttl);
                }
                else
                {
                    int w = isRound ? 360 : 640;
                    int h = isRound ? 360 : 480;
                    try
                    {
                        var vp = await file.Properties.GetVideoPropertiesAsync();
                        if (!isRound && vp.Width > 0 && vp.Height > 0)
                        {
                            w = (int)vp.Width;
                            h = (int)vp.Height;
                        }
                        if (vp.Duration.TotalSeconds > 0.5)
                            durSec = Math.Max(1, (int)Math.Round(vp.Duration.TotalSeconds));
                    }
                    catch { }
                    sent = await svc.SendCapturedVideoAsync(_peer, file, caption, isRound, durSec, w, h, replyId, silent: false, ttlSeconds: ttl);
                }

                if (sent != null && !_messages.Any(m => m.MessageId == sent.ID))
                {
                    var built = BuildMessageItem(sent);
                    _messages.Add(built);
                    RecomputeGroupingRange(Math.Max(0, _messages.Count - 2));
                    LoadMessageMediaAsync(built);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("CameraConfirmSendButton_Click error: " + ex);
            }
            finally
            {
                CameraConfirmSendButton.IsEnabled = true;
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void WireHardwareCameraButton()
        {
#if HAS_WINDOWS_MOBILE
            if (_hardwareCamHooked) return;
            try
            {
                if (ApiInformation.IsEventPresent("Windows.Phone.UI.Input.HardwareButtons", "CameraPressed"))
                    SubscribeHardwareCameraPressed();
            }
            catch { }
#endif
        }

        private void UnwireHardwareCameraButton()
        {
#if HAS_WINDOWS_MOBILE
            if (!_hardwareCamHooked) return;
            try
            {
                if (ApiInformation.IsEventPresent("Windows.Phone.UI.Input.HardwareButtons", "CameraPressed"))
                    UnsubscribeHardwareCameraPressed();
            }
            catch { }
#endif
        }

#if HAS_WINDOWS_MOBILE
        [MethodImpl(MethodImplOptions.NoInlining)]
        private void SubscribeHardwareCameraPressed()
        {
            Windows.Phone.UI.Input.HardwareButtons.CameraPressed += OnHardwareCameraPressed;
            _hardwareCamHooked = true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void UnsubscribeHardwareCameraPressed()
        {
            Windows.Phone.UI.Input.HardwareButtons.CameraPressed -= OnHardwareCameraPressed;
            _hardwareCamHooked = false;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void OnHardwareCameraPressed(object sender, Windows.Phone.UI.Input.CameraEventArgs e)
        {
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                if (InAppCameraOverlay.Visibility == Visibility.Visible && CameraCapturedReviewPanel.Visibility != Visibility.Visible)
                    CameraShutterButton_Click(CameraShutterButton, new RoutedEventArgs());
            });
        }
#endif
    }
}
