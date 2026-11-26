using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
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
        private static readonly string[] CommonEmojis =
        {
            "😀","😂","😍","🥰","😘","😎","🤔","😅",
            "😭","😡","👍","👎","❤️","🔥","🎉","🙏",
            "👏","🤝","💯","✨","⚡","🥳","🤯","😴",
            "🤗","🤭","🤫","🫡","🫠","👀","💀","🤡",
            "🚀","🎵","📷","🎬","✅","❌","⭐","🌟",
            "🍺","☕","🍕","🎂","🌍","💻","📱","💬"
        };

        private readonly ObservableCollection<MessageItem> _messages = new ObservableCollection<MessageItem>();
        private readonly ObservableCollection<StickerPackTabItem> _stickerTabs = new ObservableCollection<StickerPackTabItem>();
        private readonly ObservableCollection<StickerPickerItem> _pickerStickers = new ObservableCollection<StickerPickerItem>();

        private Peer _peer;
        private IPeerInfo _with;
        private string _rawPeerTitle = "Chat";
        private MessageItem _replyTarget;
        private MessageItem _editTarget;
        private int _pinnedMsgId;
        private bool _isMuted;
        private bool _isChannel;
        private bool _stickersLoaded;
        private bool _stickerSetsAutoOpened;
        private bool _loadingOlder;

        private MessageItem _playingAudioItem;
        private IRandomAccessStream _activeAudioStream;
        private IRandomAccessStream _activeVideoStream;
        private Photo _viewerPhoto;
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
        private Peer _bannerPeer;
        private DispatcherTimer _bannerTimer;

        public DialogDetailsView()
        {
            InitializeComponent();
            MessagesListView.ItemsSource = _messages;
            StickerPackTabs.ItemsSource = _stickerTabs;
            EmojiGridView.ItemsSource = CommonEmojis;
            StickerGridView.ItemsSource = _pickerStickers;
            MessageBoxInput.PlaceholderText = AppResources.Get("YourMessage", "message...");
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.UpdateBackButtonVisibility(Frame);
            App.ActivePageBackHandler = HandleHardwareBack;

            var svc = TelegramAppService.Instance;
            _peer = svc.SelectedPeer;
            _with = svc.SelectedWith ?? svc.GetPeerObject(_peer);
            svc.CachePeerObject(_with);
            svc.ActiveChatPeerKey = _peer != null ? TelegramAppService.GetPeerKey(_peer) : null;
            if (_peer != null) svc.ClearToastsForPeer(_peer);

            var inputPane = InputPane.GetForCurrentView();
            inputPane.Showing += InputPane_Showing;
            inputPane.Hiding += InputPane_Hiding;
            App.VisibleBoundsUpdated += OnVisibleBoundsUpdated;

            svc.MessageReceived += OnLiveMessageReceived;
            svc.UserStatusUpdated += OnUserStatusUpdated;
            svc.OutboxReadUpdated += OnOutboxReadUpdated;
            svc.InAppNotificationRequested += OnInAppNotificationRequested;

            MessageBoxInput.Text = svc.GetDraft(_peer) ?? string.Empty;
            UpdateSendOrMicButton();

            BindHeader();
            UpdateBottomBarMode();
            LoadCachedHistory();
            FetchRemoteHistoryAsync();
            LoadPinnedMessageAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            App.ActivePageBackHandler = null;
            var inputPane = InputPane.GetForCurrentView();
            inputPane.Showing -= InputPane_Showing;
            inputPane.Hiding -= InputPane_Hiding;
            App.VisibleBoundsUpdated -= OnVisibleBoundsUpdated;

            var svc = TelegramAppService.Instance;
            svc.ActiveChatPeerKey = null;
            if (_peer != null) svc.SetDraft(_peer, MessageBoxInput.Text);
            svc.MessageReceived -= OnLiveMessageReceived;
            svc.UserStatusUpdated -= OnUserStatusUpdated;
            svc.OutboxReadUpdated -= OnOutboxReadUpdated;
            svc.InAppNotificationRequested -= OnInAppNotificationRequested;

            _bannerTimer?.Stop();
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
            var vis = ApplicationView.GetForCurrentView().VisibleBounds;
            double inset = vis.Height > 0 ? Math.Max(0, vis.Bottom - occluded.Top) : occluded.Height;
            KeyboardSpacer.Height = Math.Min(Math.Max(0, inset), 520);
        }

        private void OnUserStatusUpdated(object sender, long userId)
        {
            if (_peer is PeerUser pu && pu.user_id == userId && pu.user_id != TelegramAppService.Instance.CurrentUserId)
            {
                _with = TelegramAppService.Instance.GetUser(userId) ?? _with;
                if (_with is UserBase u)
                    PeerSubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
            }
        }

        private async void BindHeader()
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;
            bool isSaved = _peer is PeerUser && _peer.ID == selfId;
            _with = svc.GetPeerObject(_peer) ?? _with;
            _isChannel = PeerUiHelper.IsBroadcastChannel(_with);

            var title = PeerUiHelper.GetTitle(_with, selfId);
            _rawPeerTitle = title;
            PeerTitleText.Text = (title ?? "Chat").ToUpper();
            PeerInitialsText.Text = isSaved ? "\uE8F1" : PeerUiHelper.GetInitials(title, false);
            PeerAvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(_peer != null ? _peer.ID : 0, isSaved);
            HeaderVerifiedIcon.Visibility = PeerUiHelper.IsVerified(_with) ? Visibility.Visible : Visibility.Collapsed;

            if (isSaved)
            {
                PeerSubtitleText.Text = string.Empty;
            }
            else if (_with is UserBase u)
            {
                PeerSubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
            }
            else if (_with is Channel ch)
            {
                if (ch.flags.HasFlag(Channel.Flags.megagroup))
                    PeerSubtitleText.Text = ch.participants_count > 0 ? (ch.participants_count + " members") : "supergroup";
                else
                    PeerSubtitleText.Text = ch.participants_count > 0 ? (ch.participants_count + " subscribers") : "channel";
            }
            else if (_with is Chat c)
            {
                PeerSubtitleText.Text = c.participants_count > 0 ? (c.participants_count + " members") : "group";
            }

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
                JoinPeerButton.Content = _isChannel ? "JOIN CHANNEL" : "JOIN GROUP";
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
                            PeerSubtitleText.Text = cf.online_count > 0
                                ? string.Format("{0} members, {1} online", cf.participants_count, cf.online_count)
                                : (cf.participants_count + " members");
                        }
                        else
                        {
                            PeerSubtitleText.Text = cf.participants_count + " subscribers";
                        }
                    }
                }

                int pinId = full.full_chat.PinnedMsg;
                if (pinId > 0)
                {
                    var pinned = await TelegramAppService.Instance.GetSingleMessageAsync(_peer, pinId);
                    if (pinned != null)
                    {
                        _pinnedMsgId = pinId;
                        PinnedMessageRun.Text = PeerUiHelper.FormatMessagePreview(pinned);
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
            PopulateHistory(history, scrollToBottom: true);
        }

        private async void FetchRemoteHistoryAsync()
        {
            if (_peer == null) return;
            HistoryLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                await svc.GetHistoryAsync(_peer, 0, 50);

                BindHeader();
                UpdateBottomBarMode();

                var updatedHistory = svc.GetCachedHistory(_peer);
                PopulateHistory(updatedHistory, scrollToBottom: true);

                var latest = updatedHistory?.FirstOrDefault(m => m.ID > 0);
                if (latest != null)
                    svc.ReadHistoryAsync(_peer, latest.ID);
            }
            catch (Exception ex)
            {
                Log.Write("DialogDetailsView.FetchRemoteHistoryAsync error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void LoadEarlierButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingOlder || _peer == null) return;
            var firstReal = _messages.FirstOrDefault(m => m.MessageId > 0);
            if (firstReal == null) return;

            _loadingOlder = true;
            HistoryLoadingBar.Visibility = Visibility.Visible;
            int anchorId = firstReal.MessageId;
            try
            {
                var svc = TelegramAppService.Instance;
                await svc.GetHistoryAsync(_peer, anchorId, 40);
                var updated = svc.GetCachedHistory(_peer);
                PopulateHistory(updated, scrollToBottom: false);

                var anchorItem = _messages.FirstOrDefault(m => m.MessageId == anchorId);
                if (anchorItem != null)
                    MessagesListView.ScrollIntoView(anchorItem, ScrollIntoViewAlignment.Leading);
            }
            catch (Exception ex)
            {
                Log.Write("LoadEarlier error: " + ex);
            }
            finally
            {
                _loadingOlder = false;
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateHistory(IList<MessageBase> raw, bool scrollToBottom)
        {
            _messages.Clear();
            if (raw == null || raw.Count == 0)
            {
                LoadEarlierButton.Visibility = Visibility.Collapsed;
                return;
            }

            var ordered = raw.Reverse().ToList();
            DateTime? lastDate = null;
            foreach (var m in ordered)
            {
                var localDay = m.Date != default(DateTime)
                    ? (m.Date.Kind == DateTimeKind.Utc ? m.Date.ToLocalTime() : m.Date).Date
                    : (DateTime?)null;

                if (localDay.HasValue && (!lastDate.HasValue || lastDate.Value != localDay.Value))
                {
                    lastDate = localDay.Value;
                    _messages.Add(new MessageItem
                    {
                        IsDateSeparator = true,
                        DateSeparatorText = PeerUiHelper.FormatDateHeader(m.Date)
                    });
                }

                var item = BuildMessageItem(m);
                _messages.Add(item);
                LoadMessageMediaAsync(item);
            }

            LoadEarlierButton.Visibility = ordered.Count >= 20 ? Visibility.Visible : Visibility.Collapsed;
            if (scrollToBottom) ScrollToBottom();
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
                return new MessageItem
                {
                    RawMessage = srv,
                    MessageId = srv.ID,
                    IsService = true,
                    IsOut = false,
                    Text = PeerUiHelper.FormatServiceAction(srv.action, uid =>
                    {
                        var u = svc.GetUser(uid);
                        return u != null ? PeerUiHelper.GetTitle(u, selfId) : ("User " + uid);
                    }, actorName)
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
            var senderBrush = new SolidColorBrush(Color.FromArgb(255, 25, 137, 205));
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
                if (!string.IsNullOrEmpty(fName)) fwdFrom = "Forwarded from " + fName;
            }

            string replySender = null;
            string replyText = null;
            var replyMsgId = msg?.ReplyHeader != null ? msg.ReplyHeader.reply_to_msg_id : 0;
            if (replyMsgId > 0)
            {
                var replied = svc.GetCachedMessage(_peer, replyMsgId);
                if (replied != null)
                {
                    var rFrom = replied.From != null ? svc.GetPeerObject(replied.From) : null;
                    replySender = rFrom != null ? PeerUiHelper.GetTitle(rFrom, selfId) : PeerUiHelper.GetTitle(_with, selfId);
                    replyText = PeerUiHelper.FormatMessagePreview(replied);
                }
                else
                {
                    replySender = "Reply";
                    replyText = "Message #" + replyMsgId;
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
            string wpUrl = null, wpSite = null, wpTitle = null, wpDesc = null;
            string pollQ = null, pollMeta = null;
            ObservableCollection<PollOptionItem> pollOpts = null;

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
                    var fn = doc.attributes?.OfType<DocumentAttributeFilename>().FirstOrDefault();
                    docName = !string.IsNullOrWhiteSpace(fn?.file_name) ? fn.file_name : ("file_" + doc.id);

                    if (st != null)
                    {
                        kind = MessageMediaKind.Sticker;
                        stickerEmoji = string.IsNullOrEmpty(st.alt) ? "🖼" : st.alt;
                    }
                    else if (aud != null)
                    {
                        bool isVoice = aud.flags.HasFlag(DocumentAttributeAudio.Flags.voice);
                        kind = isVoice ? MessageMediaKind.Voice : MessageMediaKind.Audio;
                        audioTitle = isVoice
                            ? "Voice message"
                            : (!string.IsNullOrWhiteSpace(aud.title) ? aud.title : docName);
                        string dur = PeerUiHelper.FormatDuration(aud.duration);
                        audioSub = isVoice
                            ? (string.IsNullOrEmpty(docSizeText) ? dur : (dur + " • " + docSizeText))
                            : (string.IsNullOrWhiteSpace(aud.performer) ? dur : (aud.performer + " • " + dur));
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
                }
                else if (msg.media is MessageMediaPoll mmp && mmp.poll != null)
                {
                    kind = MessageMediaKind.Poll;
                    pollQ = mmp.poll.question?.text ?? "Poll";
                    int totalVoters = mmp.results != null && mmp.results.flags.HasFlag(PollResults.Flags.has_total_voters)
                        ? mmp.results.total_voters : 0;
                    bool isQuiz = mmp.poll.flags.HasFlag(Poll.Flags.quiz);
                    bool isClosed = mmp.poll.flags.HasFlag(Poll.Flags.closed);
                    string kindLabel = isClosed ? "Closed Poll" : (isQuiz ? "Quiz" : "Poll");
                    pollMeta = totalVoters > 0 ? string.Format("{0} • {1} votes", kindLabel, totalVoters) : kindLabel;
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
                else if (string.IsNullOrWhiteSpace(text))
                {
                    text = "[" + PeerUiHelper.FormatMediaTag(msg.media) + "]";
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
                TimeText = mBase != null ? PeerUiHelper.FormatBubbleTime(mBase.Date) : string.Empty,
                EditedText = isEdited ? "edited" : null,
                ViewsText = viewsText,
                StatusGlyph = glyph,
                PhotoMedia = photoMedia,
                PhotoSizeBytes = photoBytes,
                DocumentMedia = docMedia,
                DocumentFileName = docName,
                DocumentSizeText = docSizeText,
                DurationText = durationText,
                AudioTitle = audioTitle,
                AudioSubtitle = audioSub,
                StickerEmoji = stickerEmoji,
                WebPageUrl = wpUrl,
                WebPageSiteName = wpSite,
                WebPageTitle = wpTitle,
                WebPageDescription = wpDesc,
                PollQuestion = pollQ,
                PollMetaText = pollMeta,
                PollOptions = pollOpts
            };
        }

        private async void LoadMessageMediaAsync(MessageItem item)
        {
            if (item == null) return;
            var svc = TelegramAppService.Instance;

            if (item.PhotoMedia != null)
            {
                if (item.MediaImage == null)
                {
                    var thumb = await svc.CreateStrippedPhotoThumbAsync(item.PhotoMedia);
                    if (thumb != null && item.MediaImage == null)
                        item.MediaImage = thumb;
                }
                var full = await svc.LoadPhotoAsync(item.PhotoMedia);
                if (full != null)
                    item.MediaImage = full;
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

        private void OnInAppNotificationRequested(object sender, Message msg)
        {
            if (msg?.Peer == null) return;
            var svc = TelegramAppService.Instance;
            var chatObj = svc.GetPeerObject(msg.Peer);
            var title = chatObj != null ? PeerUiHelper.GetTitle(chatObj, svc.CurrentUserId) : "Telegram";
            var body = PeerUiHelper.FormatMessagePreview(msg);
            if (PeerUiHelper.IsGroup(chatObj) && msg.from_id != null)
            {
                var u = svc.GetPeerObject(msg.from_id) as TL.User;
                if (u != null && !string.IsNullOrEmpty(u.first_name))
                    body = u.first_name + ": " + body;
            }

            _bannerPeer = msg.Peer;
            BannerTitleText.Text = title;
            BannerBodyText.Text = body;
            InAppBanner.Visibility = Visibility.Visible;

            if (_bannerTimer == null)
            {
                _bannerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
                _bannerTimer.Tick += (s, a) =>
                {
                    _bannerTimer.Stop();
                    InAppBanner.Visibility = Visibility.Collapsed;
                };
            }
            _bannerTimer.Stop();
            _bannerTimer.Start();
        }

        private async void InAppBanner_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (_bannerPeer == null) return;
            InAppBanner.Visibility = Visibility.Collapsed;
            _bannerTimer?.Stop();

            await CancelVoiceRecordingAsync();
            StopVoicePlayback();

            var svc = TelegramAppService.Instance;
            if (_peer != null) svc.SetDraft(_peer, MessageBoxInput.Text);

            _peer = _bannerPeer;
            _with = svc.GetPeerObject(_peer);
            svc.SelectedPeer = _peer;
            svc.SelectedWith = _with;
            svc.ActiveChatPeerKey = TelegramAppService.GetPeerKey(_peer);
            svc.ClearToastsForPeer(_peer);

            ClearReplyOrEdit();
            _pinnedMsgId = 0;
            PinnedMessageBanner.Visibility = Visibility.Collapsed;
            MessageBoxInput.Text = svc.GetDraft(_peer) ?? string.Empty;
            UpdateSendOrMicButton();

            BindHeader();
            UpdateBottomBarMode();
            LoadCachedHistory();
            FetchRemoteHistoryAsync();
            LoadPinnedMessageAsync();
        }

        private void DismissInAppBanner_Click(object sender, RoutedEventArgs e)
        {
            _bannerTimer?.Stop();
            InAppBanner.Visibility = Visibility.Collapsed;
        }

        private void OnLiveMessageReceived(object sender, MessageBase m)
        {
            if (m?.Peer == null || _peer == null) return;
            if (TelegramAppService.GetPeerKey(m.Peer) != TelegramAppService.GetPeerKey(_peer)) return;

            var existingIdx = -1;
            for (int i = 0; i < _messages.Count; i++)
            {
                if (_messages[i].MessageId > 0 && _messages[i].MessageId == m.ID)
                {
                    existingIdx = i;
                    break;
                }
            }

            if (existingIdx >= 0)
            {
                var updatedItem = BuildMessageItem(m);
                updatedItem.MediaImage = _messages[existingIdx].MediaImage;
                _messages[existingIdx] = updatedItem;
                LoadMessageMediaAsync(updatedItem);
                return;
            }

            // Deduplicate pending optimistic message replaced by echoed MTProto update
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
                            var replaced = BuildMessageItem(m);
                            _messages[i] = replaced;
                            LoadMessageMediaAsync(replaced);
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

            var item = BuildMessageItem(m);
            _messages.Add(item);
            LoadMessageMediaAsync(item);
            ScrollToBottom();

            bool isOut = m is Message full && full.flags.HasFlag(Message.Flags.out_);
            if (!isOut && m.ID > 0)
            {
                TelegramAppService.Instance.ClearToastsForPeer(_peer);
                TelegramAppService.Instance.ReadHistoryAsync(_peer, m.ID);
            }
        }

        private void ScrollToBottom()
        {
            if (_messages.Count > 0)
                MessagesListView.ScrollIntoView(_messages[_messages.Count - 1]);
        }

        private void MessageBoxInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateSendOrMicButton();
            if (_peer == null) return;
            var txt = MessageBoxInput.Text ?? string.Empty;
            TelegramAppService.Instance.SetDraft(_peer, txt);
            if (!string.IsNullOrWhiteSpace(txt) && _editTarget == null && (DateTime.UtcNow - _lastTypingSentUtc).TotalSeconds >= 4.0)
            {
                _lastTypingSentUtc = DateTime.UtcNow;
                TelegramAppService.Instance.SendTypingActionAsync(_peer, recordingVoice: false);
            }
        }

        private void UpdateSendOrMicButton()
        {
            bool showSend = _editTarget != null || !string.IsNullOrWhiteSpace(MessageBoxInput.Text);
            SendButton.Visibility = showSend ? Visibility.Visible : Visibility.Collapsed;
            MicButton.Visibility = showSend ? Visibility.Collapsed : Visibility.Visible;
        }

        private void MessageBoxInput_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                SendCurrentText();
            }
        }

        private void SendButton_Click(object sender, RoutedEventArgs e)
        {
            SendCurrentText();
        }

        private async void SendCurrentText()
        {
            var text = (MessageBoxInput.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(text) || _peer == null) return;

            if (_editTarget != null)
            {
                var editItem = _editTarget;
                ClearReplyOrEdit();
                MessageBoxInput.Text = string.Empty;
                TelegramAppService.Instance.SetDraft(_peer, string.Empty);
                try
                {
                    await TelegramAppService.Instance.EditMessageAsync(_peer, editItem.MessageId, text);
                    editItem.Text = text;
                    editItem.EditedText = "edited";
                }
                catch (Exception ex)
                {
                    Log.Write("EditMessageAsync error: " + ex);
                }
                return;
            }

            int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
            var replyRef = _replyTarget;
            ClearReplyOrEdit();
            MessageBoxInput.Text = string.Empty;
            TelegramAppService.Instance.SetDraft(_peer, string.Empty);
            UpdateSendOrMicButton();

            var optimistic = new MessageItem
            {
                MessageId = 0,
                IsOut = !_isChannel,
                IsChannelPost = _isChannel,
                BubbleBackground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBrush" : "OutgoingBubbleBrush", Color.FromArgb(255, 38, 38, 38)),
                BubbleBorder = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBorderBrush" : "OutgoingBubbleBorderBrush", Color.FromArgb(255, 58, 58, 58)),
                TextForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleForegroundBrush" : "OutgoingBubbleForegroundBrush", Colors.White),
                MetaForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "AppSubtleBrush" : "OutgoingMetaBrush", Color.FromArgb(255, 154, 154, 154)),
                SenderName = _isChannel ? _rawPeerTitle : null,
                SenderVisibility = _isChannel ? Visibility.Visible : Visibility.Collapsed,
                SenderBrush = new SolidColorBrush(Color.FromArgb(255, 25, 137, 205)),
                Text = text,
                ReplyToMessageId = replyId,
                ReplySender = replyRef != null ? (string.IsNullOrEmpty(replyRef.SenderName) ? _rawPeerTitle : replyRef.SenderName) : null,
                ReplyText = replyRef != null ? replyRef.Text : null,
                TimeText = DateTime.Now.ToString("HH:mm"),
                StatusGlyph = "\u23F0"
            };
            _messages.Add(optimistic);
            ScrollToBottom();

            await SendOptimisticTextAsync(optimistic, replyId);
        }

        private async System.Threading.Tasks.Task SendOptimisticTextAsync(MessageItem optimistic, int replyId)
        {
            optimistic.IsFailed = false;
            optimistic.StatusGlyph = "\u23F0";
            try
            {
                var sent = await TelegramAppService.Instance.SendTextMessageAsync(_peer, optimistic.Text, replyId);
                if (sent != null)
                {
                    var built = BuildMessageItem(sent);
                    int idx = _messages.IndexOf(optimistic);
                    if (idx >= 0) _messages[idx] = built;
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
            if (item == null || !item.IsFailed || string.IsNullOrEmpty(item.Text) || _peer == null) return;
            e.Handled = true;
            await SendOptimisticTextAsync(item, item.ReplyToMessageId);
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

                VoiceTimerText.Text = "Recording 0:00";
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
                        VoiceTimerText.Text = "Recording " + PeerUiHelper.FormatDuration(elapsed.TotalSeconds);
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
                ShowVoiceError("Microphone permission denied. Enable Microphone in Settings > Privacy.");
            }
            catch (Exception ex)
            {
                await CancelVoiceRecordingAsync();
                Log.Write("StartVoiceRecording error: " + ex);
                ShowVoiceError("Unable to record voice message on this device.");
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
                ShowVoiceError("Voice message too short.");
                return;
            }

            var optimistic = new MessageItem
            {
                MessageId = 0,
                IsOut = !_isChannel,
                IsChannelPost = _isChannel,
                MediaKind = MessageMediaKind.Voice,
                BubbleBackground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBrush" : "OutgoingBubbleBrush", Color.FromArgb(255, 38, 38, 38)),
                BubbleBorder = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleBorderBrush" : "OutgoingBubbleBorderBrush", Color.FromArgb(255, 58, 58, 58)),
                TextForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "IncomingBubbleForegroundBrush" : "OutgoingBubbleForegroundBrush", Colors.White),
                MetaForeground = PeerUiHelper.GetThemeBrush(_isChannel ? "AppSubtleBrush" : "OutgoingMetaBrush", Color.FromArgb(255, 154, 154, 154)),
                AudioTitle = "Voice message",
                AudioSubtitle = PeerUiHelper.FormatDuration(recordedSec),
                TimeText = DateTime.Now.ToString("HH:mm"),
                StatusGlyph = "\u23F0"
            };
            _messages.Add(optimistic);
            ScrollToBottom();

            try
            {
                var (oggBytes, durationSec, waveform) = await System.Threading.Tasks.Task.Run(() =>
                    OpusWavEncoder.EncodeWavBytesToOggOpus(wavBytes));

                var sent = await TelegramAppService.Instance.SendVoiceMessageAsync(_peer, oggBytes, durationSec, waveform, replyId);
                if (sent != null)
                {
                    var built = BuildMessageItem(sent);
                    int idx = _messages.IndexOf(optimistic);
                    if (idx >= 0) _messages[idx] = built;
                }
            }
            catch (Exception ex)
            {
                optimistic.IsFailed = true;
                optimistic.StatusGlyph = "!";
                Log.Write("SendVoiceMessageAsync error: " + ex);
                ShowVoiceError("Failed to encode/send voice message.");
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

            try { InputPane.GetForCurrentView().TryHide(); } catch { }
            KeyboardSpacer.Height = 0;
            StickerEmojiPanel.Visibility = Visibility.Visible;
            EmojiToggleIcon.Source = new BitmapImage(new Uri("ms-appx:///Assets/Images/W10M/ic_keyboard_2x.png"));
            ShowEmojiTab();

            if (!_stickersLoaded)
            {
                _stickersLoaded = true;
                StickerLoadingBar.Visibility = Visibility.Visible;
                try
                {
                    var sets = await TelegramAppService.Instance.GetInstalledStickerSetsAsync();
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
        }

        private void HideStickerPanel()
        {
            StickerEmojiPanel.Visibility = Visibility.Collapsed;
            EmojiToggleIcon.Source = new BitmapImage(new Uri("ms-appx:///Assets/Images/W10M/ic_emoji_2x.png"));
        }

        private void ShowEmojiTab()
        {
            EmojiGridView.Visibility = Visibility.Visible;
            StickerGridView.Visibility = Visibility.Collapsed;
            StickerPackStrip.Visibility = Visibility.Collapsed;
            EmojiModeIndicator.Visibility = Visibility.Visible;
            StickersModeIndicator.Visibility = Visibility.Collapsed;
            EmojiModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            StickersModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
        }

        private async void EmojiModeButton_Click(object sender, RoutedEventArgs e)
        {
            ShowEmojiTab();
            await System.Threading.Tasks.Task.CompletedTask;
        }

        private async void StickersModeButton_Click(object sender, RoutedEventArgs e)
        {
            EmojiGridView.Visibility = Visibility.Collapsed;
            StickerGridView.Visibility = Visibility.Visible;
            StickerPackStrip.Visibility = Visibility.Visible;
            EmojiModeIndicator.Visibility = Visibility.Collapsed;
            StickersModeIndicator.Visibility = Visibility.Visible;
            StickersModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            EmojiModeButton.Foreground = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));

            if (!_stickerSetsAutoOpened && _stickerTabs.Count > 0)
            {
                _stickerSetsAutoOpened = true;
                await LoadStickerSetIntoGridAsync(_stickerTabs[0].StickerSet);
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
            var emoji = e.ClickedItem as string;
            if (string.IsNullOrEmpty(emoji)) return;
            MessageBoxInput.Text = (MessageBoxInput.Text ?? string.Empty) + emoji;
            MessageBoxInput.SelectionStart = MessageBoxInput.Text.Length;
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
                    LoadMessageMediaAsync(built);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("SendStickerAsync error: " + ex);
            }
        }

        // --- Attachments (Photo / Video / Document) ---

        private async void AttachPhotoItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary
                };
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".png");

                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null) return;

                byte[] bytes;
                using (var stream = await file.OpenStreamForReadAsync())
                using (var ms = new MemoryStream())
                {
                    await stream.CopyToAsync(ms);
                    bytes = ms.ToArray();
                }

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                MessageBoxInput.Text = string.Empty;
                int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReplyOrEdit();

                HistoryLoadingBar.Visibility = Visibility.Visible;
                var sent = await TelegramAppService.Instance.SendPhotoAsync(_peer, bytes, caption, replyId);
                if (sent != null)
                {
                    var built = BuildMessageItem(sent);
                    _messages.Add(built);
                    LoadMessageMediaAsync(built);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                Log.Write("AttachPhoto error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AttachVideoItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            try
            {
                var picker = new FileOpenPicker
                {
                    ViewMode = PickerViewMode.Thumbnail,
                    SuggestedStartLocation = PickerLocationId.VideosLibrary
                };
                picker.FileTypeFilter.Add(".mp4");
                picker.FileTypeFilter.Add(".mov");
                picker.FileTypeFilter.Add(".wmv");

                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null) return;

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                MessageBoxInput.Text = string.Empty;
                int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReplyOrEdit();

                HistoryLoadingBar.Visibility = Visibility.Visible;
                using (var stream = await file.OpenStreamForReadAsync())
                {
                    var sent = await TelegramAppService.Instance.SendVideoAsync(_peer, stream, file.Name, caption, replyId);
                    if (sent != null)
                    {
                        var built = BuildMessageItem(sent);
                        _messages.Add(built);
                        LoadMessageMediaAsync(built);
                        ScrollToBottom();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("AttachVideo error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AttachFileItem_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add("*");
                StorageFile file = await picker.PickSingleFileAsync();
                if (file == null) return;

                var caption = (MessageBoxInput.Text ?? string.Empty).Trim();
                MessageBoxInput.Text = string.Empty;
                int replyId = _replyTarget != null && _replyTarget.MessageId > 0 ? _replyTarget.MessageId : 0;
                ClearReplyOrEdit();

                HistoryLoadingBar.Visibility = Visibility.Visible;
                using (var stream = await file.OpenStreamForReadAsync())
                {
                    var sent = await TelegramAppService.Instance.SendDocumentAsync(_peer, stream, file.Name, file.ContentType, caption, replyId);
                    if (sent != null)
                    {
                        var built = BuildMessageItem(sent);
                        _messages.Add(built);
                        ScrollToBottom();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("AttachFile error: " + ex);
            }
            finally
            {
                HistoryLoadingBar.Visibility = Visibility.Collapsed;
            }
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

            StopVoicePlayback();
            item.IsDownloading = true;
            item.DownloadProgress = 0;

            var progress = new Progress<double>(pct =>
                Execute.BeginOnUIThread(() => item.DownloadProgress = pct));

            try
            {
                var (path, mime) = await TelegramAppService.Instance.GetVoiceOrAudioFileAsync(item.DocumentMedia, progress);
                item.IsDownloading = false;
                if (string.IsNullOrEmpty(path)) return;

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

        private void VoiceAudioElement_MediaEnded(object sender, RoutedEventArgs e)
        {
            StopVoicePlayback();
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
            if (item?.DocumentMedia == null) return;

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
                if (string.IsNullOrEmpty(path)) return;

                _viewerVideoDoc = item.DocumentMedia;
                _viewerVideoPath = path;

                var file = await StorageFile.GetFileFromPathAsync(path);
                _activeVideoStream?.Dispose();
                _activeVideoStream = await file.OpenAsync(FileAccessMode.Read);
                VideoViewerOverlay.Visibility = Visibility.Visible;
                FullScreenVideoPlayer.SetSource(_activeVideoStream, string.IsNullOrEmpty(item.DocumentMedia.mime_type) ? "video/mp4" : item.DocumentMedia.mime_type);
                FullScreenVideoPlayer.Play();
            }
            catch (Exception ex)
            {
                item.IsDownloading = false;
                Log.Write("Video playback error: " + ex);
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
                    _replyTarget = item;
                    ReplyBannerTitle.Text = "Reply to " + (string.IsNullOrEmpty(item.SenderName) ? _rawPeerTitle : item.SenderName);
                    ReplyBannerBody.Text = !string.IsNullOrEmpty(item.Text) ? item.Text : PeerUiHelper.FormatMediaTag((item.RawMessage as Message)?.media);
                    ReplyBanner.Visibility = Visibility.Visible;
                    MessageBoxInput.Focus(FocusState.Programmatic);
                    UpdateSendOrMicButton();
                };
                menu.Items.Add(replyItem);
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
            }

            if (canSend && item.MessageId > 0 && item.IsOut && !string.IsNullOrEmpty(item.Text))
            {
                var editItem = new MenuFlyoutItem { Text = AppResources.Get("Edit", "Edit") };
                editItem.Click += (s, a) =>
                {
                    _replyTarget = null;
                    _editTarget = item;
                    ReplyBannerTitle.Text = "Editing message";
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
                var saveItem = new MenuFlyoutItem { Text = "Save media" };
                saveItem.Click += (s, a) => SaveMessageMediaAsync(item);
                menu.Items.Add(saveItem);
            }

            if (item.MessageId > 0 && (item.IsOut || !PeerUiHelper.IsBroadcastChannel(_with) || (_with is Channel ch && (ch.flags.HasFlag(Channel.Flags.creator) || (ch.admin_rights != null && ch.admin_rights.flags.HasFlag(ChatAdminRights.Flags.delete_messages))))))
            {
                var delItem = new MenuFlyoutItem { Text = AppResources.Get("Delete", "Delete") };
                delItem.Click += async (s, a) =>
                {
                    try
                    {
                        await TelegramAppService.Instance.DeleteMessagesAsync(_peer, item.MessageId, true);
                        _messages.Remove(item);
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
                    await svc.ForwardMessagesAsync(_peer, new[] { item.MessageId }, target.Peer);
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

        private void MessageImage_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as MessageItem;
            if (item == null) return;
            var img = sender as Image;
            if (img?.Source != null)
            {
                _viewerPhoto = item.PhotoMedia;
                FullScreenPhotoImage.Source = img.Source;
                PhotoViewerOverlay.Visibility = Visibility.Visible;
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
            try
            {
                var path = await getPath();
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var picker = new FileSavePicker { SuggestedStartLocation = loc, SuggestedFileName = name };
                picker.FileTypeChoices.Add("Media", new List<string> { ext });
                var dest = await picker.PickSaveFileAsync();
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

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        private void RefreshChatButton_Click(object sender, RoutedEventArgs e)
        {
            FetchRemoteHistoryAsync();
        }
    }
}
