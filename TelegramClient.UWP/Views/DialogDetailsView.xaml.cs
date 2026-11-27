using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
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

        private MessageItem _playingAudioItem;
        private IRandomAccessStream _activeAudioStream;
        private IRandomAccessStream _activeVideoStream;
        private Photo _viewerPhoto;
        private List<(int msgId, Photo photo, ImageSource preview)> _viewerPhotos = new List<(int, Photo, ImageSource)>();
        private int _viewerPhotoIndex = -1;
        private readonly HashSet<long> _autoSavedPhotoIds = new HashSet<long>();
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
            MessagesListView.ItemsSource = _messages;
            StickerPackTabs.ItemsSource = _stickerTabs;
            StickerGridView.ItemsSource = _pickerStickers;
            PendingPhotosItemsControl.ItemsSource = _pendingPhotos;
            SavedTagsItemsControl.ItemsSource = _savedTags;
            ForumTopicsItemsControl.ItemsSource = _forumTopics;
            GifGridView.ItemsSource = _pickerGifs;
            MessageBoxInput.PlaceholderText = AppResources.Get("YourMessage", "message...");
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
            bool isEmbedded = Frame != (Window.Current.Content as Frame);
            if (BackButton != null)
                BackButton.Visibility = (isEmbedded && !Frame.CanGoBack) ? Visibility.Collapsed : Visibility.Visible;
            if (!isEmbedded)
                App.UpdateBackButtonVisibility(Frame);
            App.ActivePageBackHandler = HandleHardwareBack;
            Loc.RefreshTree(this);
            PinnedLabelRun.Text = AppResources.Get("PinnedPrefix", "Pinned: ");
            MessageBoxInput.PlaceholderText = AppResources.Get("YourMessage", "message...");

            var svc = TelegramAppService.Instance;
            _peer = svc.SelectedPeer;
            _with = svc.SelectedWith ?? svc.GetPeerObject(_peer);
            svc.CachePeerObject(_with);
            svc.ActiveChatPeerKey = _peer != null ? TelegramAppService.GetPeerKey(_peer) : null;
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

            _hasMoreOlderHistory = true;
            _pendingPhotos.Clear();
            PendingPhotosBar.Visibility = Visibility.Collapsed;
            _scheduledMessages = new List<MessageBase>();
            ScheduledMessagesBanner.Visibility = Visibility.Collapsed;
            MessageBoxInput.Text = svc.GetDraft(_peer) ?? string.Empty;
            UpdateSendOrMicButton();

            BindHeader();
            UpdateBottomBarMode();
            LoadCachedHistory();
            _gifsLoaded = false;
            _activeForumTopicId = 0;
            _replyQuoteText = null;
            _replyQuoteOffset = 0;
            _forumTopics.Clear();
            ForumTopicsBar.Visibility = Visibility.Collapsed;
            _savedTags.Clear();
            SavedTagsBar.Visibility = Visibility.Collapsed;
            UpdateScrollDownFloatingUi();
            _ = StartInitialLoadsDeferredAsync(loadToken);
        }

        private async System.Threading.Tasks.Task StartInitialLoadsDeferredAsync(int loadToken)
        {
            await System.Threading.Tasks.Task.Delay(65);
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
            if (_peer != null) svc.SetDraft(_peer, MessageBoxInput.Text);
            svc.FlushDrafts();
            svc.MessageReceived -= OnLiveMessageReceived;
            svc.UserStatusUpdated -= OnUserStatusUpdated;
            svc.OutboxReadUpdated -= OnOutboxReadUpdated;
            svc.TypingStatusChanged -= OnTypingStatusChanged;
            svc.ActiveChatRefreshRequested -= OnActiveChatRefreshRequested;
            svc.ScheduledMessagesUpdated -= OnScheduledMessagesUpdated;
            svc.TranscriptionUpdated -= OnTranscriptionUpdated;
            _pendingPhotos.Clear();
            PendingPhotosBar.Visibility = Visibility.Collapsed;

            _typingSubtitleTimer?.Stop();
            _ = CancelVoiceRecordingAsync();
            StopVoicePlayback();
            CloseVideoViewer();
        }

        private bool HandleHardwareBack()
        {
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
            if (Frame != (Window.Current.Content as Frame) && Frame.CanGoBack)
            {
                Frame.GoBack();
                return true;
            }
            return false;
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

            PeerAvatarBrush.ImageSource = null;
            var title = PeerUiHelper.GetTitle(_with, selfId);
            _rawPeerTitle = title;
            PeerTitleText.Text = (title ?? "Chat").ToUpper();
            PeerInitialsText.Text = PeerUiHelper.GetInitials(title, false);
            PeerInitialsText.Visibility = isSaved ? Visibility.Collapsed : Visibility.Visible;
            PeerSavedIcon.Visibility = isSaved ? Visibility.Visible : Visibility.Collapsed;
            PeerAvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(_peer != null ? _peer.ID : 0, isSaved);
            HeaderVerifiedIcon.Visibility = PeerUiHelper.IsVerified(_with) ? Visibility.Visible : Visibility.Collapsed;
            bool canVoiceCall = _peer is PeerUser cpu && cpu.user_id != selfId && _with is User cu && !cu.IsBot && !cu.flags.HasFlag(User.Flags.deleted);
            CallPeerButton.Visibility = canVoiceCall ? Visibility.Visible : Visibility.Collapsed;

            if (isSaved)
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

            bool needJoin = PeerUiHelper.NeedJoinPeer(_with);
            bool canSend = PeerUiHelper.CanSendMessages(_with, _peer);
            MenuSendSilentItem.Visibility = canSend ? Visibility.Visible : Visibility.Collapsed;
            MenuScheduleItem.Visibility = canSend ? Visibility.Visible : Visibility.Collapsed;
            MenuAutoDeleteItem.Visibility = (canSend && !needJoin) ? Visibility.Visible : Visibility.Collapsed;
            AttachChecklistItem.Visibility = (canSend && svc.IsCurrentUserPremium) ? Visibility.Visible : Visibility.Collapsed;
            AttachPollItem.Visibility = (canSend && !(_peer is PeerUser cpu && cpu.user_id != svc.CurrentUserId))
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
                        PinnedMessageBanner.Visibility = Visibility.Visible;
                    }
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

        private void ScrollDownButton_Click(object sender, RoutedEventArgs e)
        {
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
            string todoTitle = null;
            ObservableCollection<TodoRowItem> todoItems = null;
            double photoMaxW = 256, photoMaxH = 280, photoPhW = 220, photoPhH = 148;
            double photoExactW = double.NaN, photoExactH = double.NaN;
            double stickerW = 170, stickerH = 170;

            if (msg?.media != null)
            {
                if (msg.media is MessageMediaPhoto mp && mp.photo is Photo tp)
                {
                    kind = MessageMediaKind.Photo;
                    photoMedia = tp;
                    photoBytes = tp.LargestPhotoSize != null ? tp.LargestPhotoSize.FileSize : 0;
                }
                else if (msg.media is MessageMediaDocument md && md.document is Document doc)
                {
                    docMedia = doc;
                    docSizeText = PeerUiHelper.FormatFileSize(doc.size);
                    var st = doc.attributes?.OfType<DocumentAttributeSticker>().FirstOrDefault();
                    var anim = doc.attributes?.OfType<DocumentAttributeAnimated>().FirstOrDefault();
                    var vid = doc.attributes?.OfType<DocumentAttributeVideo>().FirstOrDefault();
                    var aud = doc.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();
                    docName = PeerUiHelper.GetFriendlyDocumentTitle(doc);

                    bool isTgsMime = string.Equals(doc.mime_type, "application/x-tgsticker", StringComparison.OrdinalIgnoreCase);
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
                    else
                    {
                        kind = MessageMediaKind.Document;
                    }
                }
                else if (msg.media is MessageMediaWebPage mwp && mwp.webpage is WebPage wp)
                {
                    kind = MessageMediaKind.WebPage;
                    wpUrl = wp.url;
                    wpSite = string.IsNullOrEmpty(wp.site_name) ? wp.display_url : wp.site_name;
                    wpTitle = wp.title;
                    wpDesc = wp.description;
                    if (wp.photo is Photo wpp)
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
                        text = string.Format("{0}  {1}", string.IsNullOrEmpty(dice.emoticon) ? "🎲" : dice.emoticon, dice.value);
                }
                else if (msg.media is MessageMediaVenue venue)
                {
                    if (string.IsNullOrWhiteSpace(text))
                        text = string.IsNullOrEmpty(venue.address)
                            ? (venue.title ?? AppResources.Get("Location", "Location"))
                            : string.Format("{0}\n{1}", venue.title ?? AppResources.Get("Location", "Location"), venue.address);
                }
                else if (msg.media is MessageMediaGeo geo && geo.geo is GeoPoint gp)
                {
                    if (string.IsNullOrWhiteSpace(text))
                        text = string.Format("{0} · {1:F4}, {2:F4}", AppResources.Get("Location", "Location"), gp.lat, gp.lon);
                }
                else if (msg.media is MessageMediaContact contact)
                {
                    if (string.IsNullOrWhiteSpace(text))
                    {
                        var fullName = string.Concat(contact.first_name ?? "", " ", contact.last_name ?? "").Trim();
                        text = string.IsNullOrEmpty(contact.phone_number)
                            ? (string.IsNullOrEmpty(fullName) ? AppResources.Get("Contact", "Contact") : fullName)
                            : (string.IsNullOrEmpty(fullName) ? contact.phone_number : string.Format("{0}\n{1}", fullName, contact.phone_number));
                    }
                }
                else if (string.IsNullOrWhiteSpace(text))
                {
                    text = PeerUiHelper.FormatMediaTag(msg.media);
                }
            }

            if (photoMedia != null && PeerUiHelper.TryGetPhotoDimensions(photoMedia, out int pw, out int ph))
            {
                double scale = Math.Min(1.0, Math.Min(256.0 / pw, 280.0 / ph));
                photoMaxW = Math.Max(36.0, Math.Round(pw * scale));
                photoMaxH = Math.Max(36.0, Math.Round(ph * scale));
                photoPhW = Math.Max(72.0, photoMaxW);
                photoPhH = Math.Max(56.0, photoMaxH);
                if (pw < 256 && ph < 280)
                {
                    photoExactW = Math.Max(36.0, pw);
                    photoExactH = Math.Max(36.0, ph);
                }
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
                PollOptions = pollOpts,
                TodoTitle = todoTitle,
                TodoItems = todoItems,
                GroupedId = msg != null ? msg.grouped_id : 0,
                ShowTranscribeButton = svc.IsCurrentUserPremium,
                MessageFontSize = svc.MessageFontSize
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
                    if (st != null) item.MediaImage = st;
                }
                else if (item.MediaKind == MessageMediaKind.Video || item.MediaKind == MessageMediaKind.Gif || item.MediaKind == MessageMediaKind.RoundVideo)
                {
                    var th = await svc.LoadDocumentThumbAsync(item.DocumentMedia);
                    if (th != null) item.MediaImage = th;
                    if (item.MediaKind == MessageMediaKind.Gif && svc.AutoPlayGifs && item.InlineVideoUri == null)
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
            if (e.Key == VirtualKey.Enter && TelegramAppService.Instance.SendByEnter)
            {
                bool shiftDown = false;
                try
                {
                    var cw = Windows.UI.Core.CoreWindow.GetForCurrentThread();
                    if (cw != null)
                        shiftDown = (cw.GetKeyState(VirtualKey.Shift) & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down;
                }
                catch { }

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

        private void SendButton_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
                _suppressNextSendClickUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
                ShowSendOptionsMenu();
            }
        }

        private void SendButton_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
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
                    svc.SetDraft(_peer, string.Empty);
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
                TelegramAppService.Instance.SetDraft(_peer, string.Empty);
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
            TelegramAppService.Instance.SetDraft(_peer, string.Empty);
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

        private async void MessageBubble_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null) return;
            if (item.HasSpoilers && !item.SpoilersRevealed)
            {
                item.SpoilersRevealed = true;
                e.Handled = true;
                return;
            }
            if (!item.IsFailed || string.IsNullOrEmpty(item.Text) || _peer == null) return;
            e.Handled = true;
            await SendOptimisticTextAsync(item, item.ReplyToMessageId);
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
            MetroAnimationHelper.PlayContinuumEnter(StickerEmojiPanel, offsetX: 0, offsetY: 24, durationMs: 180);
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
            if (!svc.IsCurrentUserPremium || _peer == null) return;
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

        private async void AudioMedia_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item?.DocumentMedia == null) return;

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
            await OpenVideoForItemAsync(item, 0);
        }

        private async System.Threading.Tasks.Task OpenVideoForItemAsync(MessageItem item, int seekSeconds)
        {
            if (item?.DocumentMedia == null) return;
            _pendingVideoSeekSeconds = Math.Max(0, seekSeconds);

            string ext = Path.GetExtension(item.DocumentFileName ?? string.Empty);
            if (string.IsNullOrEmpty(ext)) ext = ".mp4";

            item.IsDownloading = true;
            item.DownloadProgress = 0;
            var progress = new Progress<double>(pct =>
                Execute.BeginOnUIThread(() => item.DownloadProgress = pct));

            try
            {
                var path = await TelegramAppService.Instance.GetDocumentFileAsync(item.DocumentMedia, ext, progress);
                item.IsDownloading = false;
                if (string.IsNullOrEmpty(path))
                {
                    _pendingVideoSeekSeconds = 0;
                    return;
                }

                _viewerVideoDoc = item.DocumentMedia;
                _viewerVideoPath = path;

                var file = await StorageFile.GetFileFromPathAsync(path);
                _activeVideoStream?.Dispose();
                _activeVideoStream = await file.OpenAsync(FileAccessMode.Read);
                VideoViewerOverlay.Visibility = Visibility.Visible;
                if (VideoSpeedButton != null)
                    VideoSpeedButton.Content = FormatSpeedLabel(_videoPlaybackRate);
                FullScreenVideoPlayer.SetSource(_activeVideoStream, string.IsNullOrEmpty(item.DocumentMedia.mime_type) ? "video/mp4" : item.DocumentMedia.mime_type);
                FullScreenVideoPlayer.Play();
            }
            catch (Exception ex)
            {
                item.IsDownloading = false;
                _pendingVideoSeekSeconds = 0;
                Log.Write("Video playback error: " + ex);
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
            if (item?.DocumentMedia == null) return;

            string ext = Path.GetExtension(item.DocumentFileName ?? string.Empty);
            if (string.IsNullOrEmpty(ext)) ext = ".bin";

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
                    await Launcher.LaunchUriAsync(uri);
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

        // --- Context Menu & Actions ---

        private void MessageRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
                ShowMessageContextMenu(sender as FrameworkElement);
        }

        private void MessageRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            ShowMessageContextMenu(sender as FrameworkElement);
        }

        private void ShowMessageContextMenu(FrameworkElement anchor)
        {
            var item = anchor?.DataContext as MessageItem;
            if (item == null || item.IsService || item.IsDateSeparator) return;

            var menu = new MenuFlyout();
            bool canSend = PeerUiHelper.CanSendMessages(_with, _peer);

            if (item.IsFailed && !string.IsNullOrEmpty(item.Text))
            {
                var retryItem = new MenuFlyoutItem { Text = AppResources.Get("Retry", "Retry send") };
                retryItem.Click += async (s, a) => await SendOptimisticTextAsync(item, item.ReplyToMessageId);
                menu.Items.Add(retryItem);
            }

            if (canSend && item.MessageId > 0)
            {
                var replyItem = new MenuFlyoutItem { Text = AppResources.Get("Reply", "Reply") };
                replyItem.Click += (s, a) =>
                {
                    _editTarget = null;
                    _replyQuoteText = null;
                    _replyQuoteOffset = 0;
                    _replyTarget = item;
                    ReplyBannerTitle.Text = AppResources.Format("ReplyToFmt", "Reply to {0}", string.IsNullOrEmpty(item.SenderName) ? _rawPeerTitle : item.SenderName);
                    ReplyBannerBody.Text = !string.IsNullOrEmpty(item.Text) ? item.Text : PeerUiHelper.FormatMediaTag((item.RawMessage as Message)?.media);
                    ReplyBanner.Visibility = Visibility.Visible;
                    MessageBoxInput.Focus(FocusState.Programmatic);
                    UpdateSendOrMicButton();
                };
                menu.Items.Add(replyItem);

                if (!string.IsNullOrWhiteSpace(item.Text))
                {
                    var quoteItem = new MenuFlyoutItem { Text = AppResources.Get("QuoteReplyMenu", "Цитировать отрывок") };
                    quoteItem.Click += (s, a) => _ = ShowQuoteReplyDialogAsync(item);
                    menu.Items.Add(quoteItem);
                }
            }

            if (item.MessageId > 0)
            {
                var reactSub = new MenuFlyoutSubItem { Text = AppResources.Get("ReactMenu", "React") };
                string[] quickReactions = { "👍", "❤️", "🔥", "😂", "😮", "😢", "👏", "🎉" };
                foreach (var emoji in quickReactions)
                {
                    var capturedEmoji = emoji;
                    var rItem = new MenuFlyoutItem { Text = capturedEmoji };
                    rItem.Click += async (s, a) =>
                    {
                        try
                        {
                            await TelegramAppService.Instance.SendReactionAsync(_peer, item.MessageId, capturedEmoji);
                        }
                        catch (Exception ex)
                        {
                            Log.Write("SendReactionAsync menu error: " + ex);
                        }
                    };
                    reactSub.Items.Add(rItem);
                }
                menu.Items.Add(reactSub);
            }

            if (item.MessageId > 0)
            {
                var fwdItem = new MenuFlyoutItem { Text = AppResources.Get("Forward", "Forward") };
                fwdItem.Click += (s, a) => ShowForwardDialogAsync(item);
                menu.Items.Add(fwdItem);
            }

            if (!string.IsNullOrEmpty(item.Text))
            {
                var copyItem = new MenuFlyoutItem { Text = AppResources.Get("Copy", "Copy") };
                copyItem.Click += (s, a) =>
                {
                    var pkg = new DataPackage();
                    pkg.SetText(item.Text);
                    Clipboard.SetContent(pkg);
                };
                menu.Items.Add(copyItem);

                var otpCode = SmartChatIntelligence.ExtractOtpCode(item.Text);
                if (!string.IsNullOrEmpty(otpCode))
                {
                    var codeItem = new MenuFlyoutItem { Text = AppResources.Format("SmartCopyCodeFmt", "Copy code {0}", otpCode) };
                    codeItem.Click += (s, a) =>
                    {
                        var pkg = new DataPackage();
                        pkg.SetText(otpCode);
                        Clipboard.SetContent(pkg);
                    };
                    menu.Items.Insert(0, codeItem);
                }

                var reminderHint = SmartChatIntelligence.ExtractReminderHint(item.Text);
                if (reminderHint != null)
                {
                    var remItem = new MenuFlyoutItem { Text = AppResources.Format("SmartReminderAtFmt", "Remind at {0}", reminderHint.Label) };
                    remItem.Click += async (s, a) =>
                    {
                        try
                        {
                            var svc = TelegramAppService.Instance;
                            var selfPeer = new PeerUser { user_id = svc.CurrentUserId };
                            string snippet = item.Text.Replace("\r\n", " ").Replace("\n", " ").Trim();
                            if (snippet.Length > 180) snippet = snippet.Substring(0, 177) + "...";
                            string note = string.Format("⏰ {0} — {1}", reminderHint.Label, snippet);
                            await svc.SendTextMessageAsync(selfPeer, note);
                        }
                        catch { }
                    };
                    menu.Items.Add(remItem);
                }

                if (item.MessageId > 0 && TelegramAppService.Instance.TranslateMessagesEnabled)
                {
                    var translateItem = new MenuFlyoutItem
                    {
                        Text = string.IsNullOrEmpty(item.TranslatedText)
                            ? AppResources.Get("Translate", "Перевести")
                            : AppResources.Get("HideTranslation", "Скрыть перевод")
                    };
                    translateItem.Click += (s, a) => TranslateMessageItemAsync(item);
                    menu.Items.Add(translateItem);
                }
            }

            if (canSend && item.MessageId > 0 && item.IsOut && !string.IsNullOrEmpty(item.Text))
            {
                var editItem = new MenuFlyoutItem { Text = AppResources.Get("Edit", "Edit") };
                editItem.Click += (s, a) =>
                {
                    _replyTarget = null;
                    _editTarget = item;
                    ReplyBannerTitle.Text = AppResources.Get("EditingMessage", "Editing message");
                    ReplyBannerBody.Text = item.Text;
                    ReplyBanner.Visibility = Visibility.Visible;
                    MessageBoxInput.Text = item.Text;
                    MessageBoxInput.Focus(FocusState.Programmatic);
                    UpdateSendOrMicButton();
                };
                menu.Items.Add(editItem);
            }

            if (item.PhotoMedia != null || item.DocumentMedia != null)
            {
                var saveItem = new MenuFlyoutItem { Text = AppResources.Get("SaveMediaMenu", "Save media") };
                saveItem.Click += (s, a) => SaveMessageMediaAsync(item);
                menu.Items.Add(saveItem);
            }

            if (item.MediaKind == MessageMediaKind.Gif && item.DocumentMedia != null)
            {
                var saveGifItem = new MenuFlyoutItem { Text = AppResources.Get("SaveGifMenu", "Сохранить в GIF") };
                saveGifItem.Click += async (s, a) =>
                {
                    try
                    {
                        if (await TelegramAppService.Instance.SaveGifAsync(item.DocumentMedia, false))
                            _gifsLoaded = false;
                    }
                    catch { }
                };
                menu.Items.Add(saveGifItem);
            }

            if (item.MessageId > 0 && (item.IsOut || !PeerUiHelper.IsBroadcastChannel(_with) || (_with is Channel ch && (ch.flags.HasFlag(Channel.Flags.creator) || (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.delete_messages))))))
            {
                var delItem = new MenuFlyoutItem { Text = AppResources.Get("Delete", "Delete") };
                delItem.Click += async (s, a) =>
                {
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
                };
                menu.Items.Add(delItem);
            }

            if (menu.Items.Count > 0)
            {
                FlyoutBase.SetAttachedFlyout(anchor, menu);
                menu.ShowAt(anchor);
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

        private async void ShowForwardDialogAsync(MessageItem item)
        {
            var svc = TelegramAppService.Instance;
            var dialogs = svc.GetCachedDialogs();
            var selfId = svc.CurrentUserId;

            var choices = new List<DialogItem>();
            foreach (var d in dialogs.Take(25))
            {
                if (d?.peer == null) continue;
                var w = svc.GetPeerObject(d.peer);
                if (!PeerUiHelper.CanSendMessages(w, d.peer)) continue;
                choices.Add(new DialogItem
                {
                    Peer = d.peer,
                    Title = PeerUiHelper.GetTitle(w, selfId)
                });
            }

            var list = new ListView
            {
                ItemsSource = choices,
                DisplayMemberPath = "Title",
                SelectionMode = ListViewSelectionMode.Single,
                Height = 280
            };

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("Forward", "Forward to"),
                Content = list,
                PrimaryButtonText = AppResources.Get("Send", "Send"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await dlg.ShowAsync() == ContentDialogResult.Primary && list.SelectedItem is DialogItem target)
            {
                try
                {
                    var ids = (item.AlbumMessageIds != null && item.AlbumMessageIds.Count > 1)
                        ? item.AlbumMessageIds.ToArray()
                        : new[] { item.MessageId };
                    await svc.ForwardMessagesAsync(_peer, ids, target.Peer);
                }
                catch (Exception ex)
                {
                    Log.Write("Forward error: " + ex);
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
                    suggestedName = Path.GetFileNameWithoutExtension(item.DocumentFileName ?? ("doc_" + item.DocumentMedia.id));
                    ext = Path.GetExtension(item.DocumentFileName ?? string.Empty);
                    if (string.IsNullOrEmpty(ext)) ext = ".bin";
                    srcPath = await TelegramAppService.Instance.GetDocumentFileAsync(item.DocumentMedia, ext);
                }

                if (string.IsNullOrEmpty(srcPath) || !File.Exists(srcPath)) return;

                var savePicker = new FileSavePicker
                {
                    SuggestedStartLocation = ext == ".mp4" ? PickerLocationId.VideosLibrary : PickerLocationId.PicturesLibrary,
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
            if (item == null || item.PhotoMedia == null) return;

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
            if (slot?.Photo == null) return;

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

            PhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}", index + 1, _viewerPhotos.Count);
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
            bool wasOpen = PhotoViewerOverlay.Visibility == Visibility.Visible;
            PhotoViewerOverlay.Visibility = Visibility.Visible;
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
                    }
                    _ = TryAutoSavePhotoToGalleryAsync(photoRef);
                }
            }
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
                Frame.Navigate(typeof(DialogDetailsView));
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
            Frame.Navigate(typeof(PeerDetailsView));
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

        private void RefreshSmartRepliesBar()
        {
            if (SmartRepliesBar == null || SmartRepliesStack == null || MessageBoxInput == null) return;
            var svc = TelegramAppService.Instance;
            if (!svc.SmartRepliesEnabled
                || ComposerPanel.Visibility != Visibility.Visible
                || _editTarget != null
                || !string.IsNullOrEmpty(MessageBoxInput.Text)
                || _isChannel)
            {
                SmartRepliesBar.Visibility = Visibility.Collapsed;
                return;
            }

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

            var suggestions = SmartChatIntelligence.SuggestSmartReplies(lastMsg.Text, _isChannel);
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
                    SendCurrentText();
                };
                SmartRepliesStack.Children.Add(btn);
            }
            SmartRepliesBar.Visibility = Visibility.Visible;
        }

        private void MenuSearchItem_Click(object sender, RoutedEventArgs e)
        {
            ChatSearchBar.Visibility = Visibility.Visible;
            ChatSearchBox.Focus(FocusState.Programmatic);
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

            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Items.Add(new ComboBoxItem { Tag = "0", Content = AppResources.Get("AutoDeleteOff", "Off") });
            combo.Items.Add(new ComboBoxItem { Tag = "86400", Content = AppResources.Get("AutoDelete1Day", "24 hours") });
            combo.Items.Add(new ComboBoxItem { Tag = "604800", Content = AppResources.Get("AutoDelete1Week", "7 days") });
            combo.Items.Add(new ComboBoxItem { Tag = "2678400", Content = AppResources.Get("AutoDelete1Month", "1 month") });

            int selIdx = 0;
            if (currentTtl > 0 && currentTtl <= 129600) selIdx = 1;
            else if (currentTtl > 129600 && currentTtl <= 1209600) selIdx = 2;
            else if (currentTtl > 1209600) selIdx = 3;
            combo.SelectedIndex = selIdx;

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

        private void HeaderPeer_Tapped(object sender, TappedRoutedEventArgs e)
        {
            Frame.Navigate(typeof(PeerDetailsView));
        }

        private async void CallPeerButton_Click(object sender, RoutedEventArgs e)
        {
            if (_with is User u && _peer is PeerUser pu && pu.user_id != TelegramAppService.Instance.CurrentUserId)
                await VoipCallService.Instance.StartOutgoingCallAsync(u);
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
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

        private void SavedTagChip_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            _suppressTagClickUntilUtc = DateTime.UtcNow.AddSeconds(1.2);
            var tag = (sender as FrameworkElement)?.DataContext as SavedReactionTagItem;
            if (tag != null) _ = RenameSavedTagAsync(tag);
        }

        private void SavedTagChip_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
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
    }
}
