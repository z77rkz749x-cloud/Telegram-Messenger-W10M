using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using User = TL.User;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class PeerDetailsView : Page
    {
        private readonly ObservableCollection<SharedMediaItem> _sharedPhotos = new ObservableCollection<SharedMediaItem>();
        private readonly ObservableCollection<SharedMediaItem> _sharedMediaList = new ObservableCollection<SharedMediaItem>();
        private readonly ObservableCollection<MemberItem> _members = new ObservableCollection<MemberItem>();
        private Peer _peer;
        private IPeerInfo _with;
        private bool _suppressMuteEvent;
        private bool _isBlocked;
        private string _shareLink;
        private string _contactNoteText = string.Empty;
        private string _activeMediaTab = "photos";
        private int _mediaMinId;
        private bool _hasMoreMedia;
        private int _viewerPhotoIndex = -1;
        private Photo _viewerPhoto;
        private IRandomAccessStream _activeMediaStream;

        public PeerDetailsView()
        {
            InitializeComponent();
            SharedPhotosGrid.ItemsSource = _sharedPhotos;
            SharedMediaList.ItemsSource = _sharedMediaList;
            MembersList.ItemsSource = _members;
            Loc.MarkTreeUpToDate(this);
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            if (Frame == (Window.Current.Content as Frame))
                App.UpdateBackButtonVisibility(Frame);
            Loc.RefreshTree(this);
            App.ActivePageBackHandler = () =>
            {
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
                return false;
            };

            var svc = TelegramAppService.Instance;
            _peer = svc.SelectedPeer;
            _with = svc.SelectedWith ?? svc.GetPeerObject(_peer);
            var selfId = svc.CurrentUserId;
            bool isSaved = _peer is PeerUser && _peer.ID == selfId;
            var title = PeerUiHelper.GetTitle(_with, selfId);

            DisplayNameText.Text = title;
            AvatarImageBrush.ImageSource = null;
            AvatarInitials.Text = PeerUiHelper.GetInitials(title);
            AvatarInitials.Visibility = isSaved ? Visibility.Collapsed : Visibility.Visible;
            AvatarSavedIcon.Visibility = isSaved ? Visibility.Visible : Visibility.Collapsed;
            AvatarEllipse.Fill = PeerUiHelper.GetAvatarBrush(_peer != null ? _peer.ID : 0, isSaved);
            VerifiedHeaderIcon.Visibility = PeerUiHelper.IsVerified(_with) ? Visibility.Visible : Visibility.Collapsed;
            OnlineDot.Visibility = !isSaved && PeerUiHelper.IsOnline(_with) ? Visibility.Visible : Visibility.Collapsed;

            BirthdayCard.Visibility = Visibility.Collapsed;
            TabGroupsBtn.Visibility = (!isSaved && _with is User uGrp && !uGrp.IsBot) ? Visibility.Visible : Visibility.Collapsed;
            TabSimilarBtn.Visibility = (!isSaved && _with is Channel chSim && !chSim.flags.HasFlag(Channel.Flags.megagroup)) ? Visibility.Visible : Visibility.Collapsed;
            NoteCard.Visibility = Visibility.Collapsed;
            CallUserButton.Visibility = Visibility.Collapsed;
            AddEditContactButton.Visibility = Visibility.Collapsed;
            DeleteContactButton.Visibility = Visibility.Collapsed;
            AutoDeleteButton.Visibility = (_peer != null && PeerUiHelper.CanSendMessages(_with, _peer))
                ? Visibility.Visible
                : Visibility.Collapsed;
            RefreshAutoDeleteButtonText(0);

            PinToStartButton.Visibility = _peer != null ? Visibility.Visible : Visibility.Collapsed;
            bool canInvite = (_with is Channel chInv && !chInv.flags.HasFlag(Channel.Flags.left)
                    && (chInv.flags.HasFlag(Channel.Flags.creator) || (chInv.admin_rights != null && chInv.admin_rights.flags.HasFlag(ChatAdminRights.Flags.invite_users))))
                || (_with is Chat chatInv && !chatInv.flags.HasFlag(Chat.Flags.left));
            InviteLinkButton.Visibility = canInvite ? Visibility.Visible : Visibility.Collapsed;
            ResetMediaTabLabels();

            if (isSaved)
            {
                HeaderTitleText.Text = AppResources.Get("SavedMessagesUpper", "SAVED MESSAGES");
                SubtitleText.Text = AppResources.Get("CloudStorageLabel", "Cloud storage");
            }
            else if (_with is User u)
            {
                HeaderTitleText.Text = AppResources.Get("InfoUpper", "INFO");
                AboutHeaderText.Text = AppResources.Get("Bio", "Bio");
                SubtitleText.Text = PeerUiHelper.FormatUserStatus(u);
                var uname = u.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                {
                    UsernameText.Text = "@" + uname;
                    _shareLink = "https://t.me/" + uname;
                    ShareLinkText.Text = _shareLink;
                    UsernameCard.Visibility = Visibility.Visible;
                }
                if (!string.IsNullOrEmpty(u.phone))
                {
                    PhoneText.Text = "+" + u.phone;
                    PhoneCard.Visibility = Visibility.Visible;
                }
                if (!u.IsBot)
                {
                    NoteCard.Visibility = Visibility.Visible;
                    RefreshNoteDisplay();
                    if (!u.flags.HasFlag(User.Flags.deleted))
                        CallUserButton.Visibility = Visibility.Visible;
                }
                RefreshContactButtons(u);
                BlockButton.Visibility = Visibility.Visible;
            }
            else if (_with is Channel ch)
            {
                bool isMega = ch.flags.HasFlag(Channel.Flags.megagroup);
                HeaderTitleText.Text = isMega
                    ? AppResources.Get("GroupInfoUpper", "GROUP INFO")
                    : AppResources.Get("ChannelInfoUpper", "CHANNEL INFO");
                AboutHeaderText.Text = AppResources.Get("About", "Description");
                SubtitleText.Text = isMega
                    ? (ch.participants_count > 0 ? AppResources.Format("MembersCountFmt", "{0} members", ch.participants_count) : AppResources.Get("SupergroupNoun", "Supergroup"))
                    : (ch.participants_count > 0 ? AppResources.Format("SubscribersCountFmt", "{0} subscribers", ch.participants_count) : AppResources.Get("Channel", "Channel"));
                var uname = ch.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                {
                    UsernameText.Text = "@" + uname;
                    _shareLink = "https://t.me/" + uname;
                    ShareLinkText.Text = _shareLink;
                    UsernameCard.Visibility = Visibility.Visible;
                }
                JoinLeaveButton.Visibility = Visibility.Visible;
                JoinLeaveButton.Content = ch.flags.HasFlag(Channel.Flags.left)
                    ? AppResources.Get("JoinLabel", "Join")
                    : (isMega ? AppResources.Get("LeaveGroup", "Leave group") : AppResources.Get("LeaveChannel", "Leave channel"));
            }
            else if (_with is Chat c)
            {
                HeaderTitleText.Text = AppResources.Get("GroupInfoUpper", "GROUP INFO");
                AboutHeaderText.Text = AppResources.Get("About", "Description");
                SubtitleText.Text = c.participants_count > 0 ? AppResources.Format("MembersCountFmt", "{0} members", c.participants_count) : AppResources.Get("GroupNoun", "Group");
                if (!c.flags.HasFlag(Chat.Flags.left))
                {
                    JoinLeaveButton.Visibility = Visibility.Visible;
                    JoinLeaveButton.Content = AppResources.Get("LeaveGroup", "Leave group");
                }
            }

            if (_peer != null)
            {
                var d = svc.GetDialog(_peer);
                if (d?.notify_settings != null)
                {
                    var ns = d.notify_settings;
                    bool muted = (ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && ns.silent)
                        || (ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && ns.mute_until > DateTime.UtcNow);
                    _suppressMuteEvent = true;
                    MuteToggle.IsOn = muted;
                    _suppressMuteEvent = false;
                }
                SharedMediaSection.Visibility = Visibility.Visible;
            }

            if (!isSaved)
            {
                var photoId = PeerUiHelper.GetPhotoId(_with);
                if (photoId != 0 && _with != null)
                {
                    var bmp = await svc.LoadProfilePhotoAsync(_with, photoId, big: true);
                    if (bmp != null)
                    {
                        AvatarImageBrush.ImageSource = bmp;
                        AvatarInitials.Visibility = Visibility.Collapsed;
                    }
                }
            }

            LoadFullDetailsAndMediaAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            App.ActivePageBackHandler = null;
            CloseVideoViewer();
            try { VoicePlayerElement.Stop(); VoicePlayerElement.Source = null; } catch { }
            if (_activeMediaStream != null)
            {
                try { _activeMediaStream.Dispose(); } catch { }
                _activeMediaStream = null;
            }
        }

        private void RefreshNoteDisplay()
        {
            bool hasNote = !string.IsNullOrWhiteSpace(_contactNoteText);
            NoteText.Text = _contactNoteText ?? string.Empty;
            NoteText.Visibility = hasNote ? Visibility.Visible : Visibility.Collapsed;
            NoteEmptyHint.Visibility = hasNote ? Visibility.Collapsed : Visibility.Visible;
        }

        private void RefreshContactButtons(User u)
        {
            if (u == null) return;
            bool isContact = u.flags.HasFlag(User.Flags.contact) || u.flags.HasFlag(User.Flags.mutual_contact);
            AddEditContactButton.Visibility = Visibility.Visible;
            AddEditContactButton.Content = isContact
                ? AppResources.Get("EditContactAction", "Edit Contact")
                : AppResources.Get("AddContactAction", "Add Contact");
            DeleteContactButton.Visibility = isContact ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void LoadFullDetailsAndMediaAsync()
        {
            var svc = TelegramAppService.Instance;
            DetailsLoadingBar.Visibility = Visibility.Visible;
            try
            {
                if (_with is UserBase ub)
                {
                    var fullUser = await svc.GetFullUserAsync(ub);
                    if (fullUser?.full_user != null)
                    {
                        if (!string.IsNullOrWhiteSpace(fullUser.full_user.about))
                        {
                            AboutText.Text = fullUser.full_user.about;
                            AboutCard.Visibility = Visibility.Visible;
                        }
                        if (fullUser.full_user.birthday != null && fullUser.full_user.birthday.day > 0 && fullUser.full_user.birthday.month > 0)
                        {
                            BirthdayText.Text = FormatBirthdayDisplay(fullUser.full_user.birthday);
                            BirthdayCard.Visibility = Visibility.Visible;
                        }
                        if (fullUser.full_user.note != null && !string.IsNullOrEmpty(fullUser.full_user.note.text))
                        {
                            _contactNoteText = fullUser.full_user.note.text;
                            RefreshNoteDisplay();
                        }
                        _isBlocked = fullUser.full_user.flags.HasFlag(UserFull.Flags.blocked);
                        BlockButton.Content = _isBlocked
                            ? AppResources.Get("UnblockUserLabel", "Unblock User")
                            : AppResources.Get("BlockUserLabel", "Block User");
                        RefreshAutoDeleteButtonText(fullUser.full_user.ttl_period);
                    }
                }
                else if (_with is ChatBase cb)
                {
                    var fullChat = await svc.GetFullChatOrChannelAsync(cb);
                    if (fullChat?.full_chat != null)
                    {
                        RefreshAutoDeleteButtonText(fullChat.full_chat.TtlPeriod);
                        if (!string.IsNullOrWhiteSpace(fullChat.full_chat.About))
                        {
                            AboutText.Text = fullChat.full_chat.About;
                            AboutCard.Visibility = Visibility.Visible;
                        }

                        if (fullChat.full_chat is ChannelFull cf)
                        {
                            bool isMega = _with is Channel ch && ch.flags.HasFlag(Channel.Flags.megagroup);
                            if (cf.participants_count > 0)
                            {
                                SubtitleText.Text = isMega
                                    ? (cf.online_count > 0
                                        ? AppResources.Format("MembersOnlineFmt", "{0} members, {1} online", cf.participants_count, cf.online_count)
                                        : AppResources.Format("MembersCountFmt", "{0} members", cf.participants_count))
                                    : AppResources.Format("SubscribersCountFmt", "{0} subscribers", cf.participants_count);
                            }

                            if (isMega)
                            {
                                await LoadChannelMembersAsync((Channel)_with);
                            }
                        }
                        else if (fullChat.full_chat is ChatFull cFull && cFull.participants is ChatParticipants cp && cp.participants != null)
                        {
                            _members.Clear();
                            foreach (var p in cp.participants)
                            {
                                var user = svc.GetUser(p.UserId);
                                if (user == null) continue;
                                string role = p is ChatParticipantCreator ? AppResources.Get("RoleOwner", "owner") : (p is ChatParticipantAdmin ? AppResources.Get("RoleAdmin", "admin") : PeerUiHelper.FormatUserStatus(user));
                                AddMemberItem(user, role);
                            }
                            if (_members.Count > 0)
                                MembersSection.Visibility = Visibility.Visible;
                        }
                    }
                }

                if (_peer != null)
                {
                    _ = LoadSharedMediaCountsAsync();
                    await LoadSharedMediaPageAsync("photos", reset: true);
                }
            }
            catch (Exception ex)
            {
                Log.Write("PeerDetails LoadFullDetails error: " + ex.Message);
            }
            finally
            {
                DetailsLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void ResetMediaTabLabels()
        {
            TabPhotosBtn.Content = AppResources.Get("MediaTabPhotos", "PHOTOS");
            TabVideosBtn.Content = AppResources.Get("MediaTabVideos", "VIDEOS");
            TabFilesBtn.Content = AppResources.Get("MediaTabFiles", "FILES");
            TabLinksBtn.Content = AppResources.Get("MediaTabLinks", "LINKS");
            TabVoiceBtn.Content = AppResources.Get("MediaTabVoice", "VOICE");
        }

        private async System.Threading.Tasks.Task LoadSharedMediaCountsAsync()
        {
            var peerSnap = _peer;
            if (peerSnap == null) return;
            try
            {
                var counts = await TelegramAppService.Instance.GetSharedMediaCountsAsync(peerSnap);
                if (counts == null || _peer != peerSnap) return;
                if (counts.TryGetValue("photos", out int cPh) && cPh > 0)
                    TabPhotosBtn.Content = AppResources.Get("MediaTabPhotos", "PHOTOS") + " · " + cPh;
                if (counts.TryGetValue("videos", out int cVid) && cVid > 0)
                    TabVideosBtn.Content = AppResources.Get("MediaTabVideos", "VIDEOS") + " · " + cVid;
                if (counts.TryGetValue("files", out int cDoc) && cDoc > 0)
                    TabFilesBtn.Content = AppResources.Get("MediaTabFiles", "FILES") + " · " + cDoc;
                if (counts.TryGetValue("links", out int cUrl) && cUrl > 0)
                    TabLinksBtn.Content = AppResources.Get("MediaTabLinks", "LINKS") + " · " + cUrl;
                if (counts.TryGetValue("voice", out int cVoc) && cVoc > 0)
                    TabVoiceBtn.Content = AppResources.Get("MediaTabVoice", "VOICE") + " · " + cVoc;
            }
            catch { }
        }

        private async void MediaTab_Click(object sender, RoutedEventArgs e)
        {
            var tab = (sender as FrameworkElement)?.Tag as string;
            if (string.IsNullOrEmpty(tab) || tab == _activeMediaTab) return;
            await LoadSharedMediaPageAsync(tab, reset: true);
        }

        private void DetailsScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (DetailsScrollViewer == null || !_hasMoreMedia || _loadingMedia) return;
            if (DetailsScrollViewer.ScrollableHeight > 0 &&
                DetailsScrollViewer.VerticalOffset >= DetailsScrollViewer.ScrollableHeight - 220)
            {
                _ = LoadSharedMediaPageAsync(_activeMediaTab, reset: false);
            }
        }

        private void UpdateMediaTabStyles(string tab)
        {
            var accent = PeerUiHelper.TelegramAccentBrush;
            var idleBg = PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(255, 40, 40, 40));
            var idleFg = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            var white = new SolidColorBrush(Colors.White);

            Button[] btns = { TabPhotosBtn, TabVideosBtn, TabFilesBtn, TabLinksBtn, TabVoiceBtn, TabGroupsBtn, TabSimilarBtn };
            foreach (var b in btns)
            {
                bool active = string.Equals(b.Tag as string, tab, StringComparison.Ordinal);
                b.Background = active ? accent : idleBg;
                b.Foreground = active ? white : idleFg;
            }

            bool isPhotos = string.Equals(tab, "photos", StringComparison.Ordinal);
            SharedPhotosGrid.Visibility = isPhotos ? Visibility.Visible : Visibility.Collapsed;
            SharedMediaList.Visibility = isPhotos ? Visibility.Collapsed : Visibility.Visible;
        }

        private bool _loadingMedia;

        private async System.Threading.Tasks.Task LoadSharedMediaPageAsync(string tab, bool reset)
        {
            if (_peer == null || _loadingMedia) return;
            _loadingMedia = true;
            _activeMediaTab = tab ?? "photos";
            UpdateMediaTabStyles(_activeMediaTab);

            if (reset)
            {
                _mediaMinId = 0;
                _hasMoreMedia = false;
                _sharedPhotos.Clear();
                _sharedMediaList.Clear();
                SharedMediaEmptyText.Visibility = Visibility.Collapsed;
            }

            DetailsLoadingBar.Visibility = Visibility.Visible;
            try
            {
                if (_activeMediaTab == "groups" && _with is UserBase grpUser)
                {
                    var chats = await TelegramAppService.Instance.GetCommonChatsAsync(grpUser);
                    _hasMoreMedia = false;
                    foreach (var chat in chats)
                    {
                        Peer cPeer = chat is Channel chItem
                            ? (Peer)new PeerChannel { channel_id = chItem.id }
                            : new PeerChat { chat_id = chat.ID };
                        int cnt = chat is Channel chc ? chc.participants_count : (chat is Chat cg ? cg.participants_count : 0);
                        string sub = cnt > 0
                            ? AppResources.Format("MembersCountFmt", "{0} members", cnt)
                            : AppResources.Get("GroupNoun", "Group");
                        var item = new SharedMediaItem
                        {
                            Chat = chat,
                            Peer = cPeer,
                            TabKind = "groups",
                            Title = chat.Title ?? string.Empty,
                            Subtitle = sub
                        };
                        _sharedMediaList.Add(item);
                        _ = LoadSharedChatThumbAsync(item);
                    }
                    SharedMediaEmptyText.Visibility = _sharedMediaList.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    return;
                }

                if (_activeMediaTab == "similar" && _with is Channel simCh && !simCh.flags.HasFlag(Channel.Flags.megagroup))
                {
                    var sims = await TelegramAppService.Instance.GetSimilarChannelsAsync(_peer);
                    _hasMoreMedia = false;
                    foreach (var chat in sims)
                    {
                        Peer cPeer = chat is Channel chItem
                            ? (Peer)new PeerChannel { channel_id = chItem.id }
                            : new PeerChat { chat_id = chat.ID };
                        int cnt = chat is Channel chc ? chc.participants_count : 0;
                        string uname = (chat as Channel)?.MainUsername;
                        string sub = cnt > 0
                            ? AppResources.Format("SubscribersCountFmt", "{0} subscribers", cnt)
                            : (!string.IsNullOrEmpty(uname) ? ("@" + uname) : AppResources.Get("Channel", "Channel"));
                        var item = new SharedMediaItem
                        {
                            Chat = chat,
                            Peer = cPeer,
                            TabKind = "similar",
                            Title = chat.Title ?? string.Empty,
                            Subtitle = sub
                        };
                        _sharedMediaList.Add(item);
                        _ = LoadSharedChatThumbAsync(item);
                    }
                    SharedMediaEmptyText.Visibility = _sharedMediaList.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                    return;
                }

                var res = await TelegramAppService.Instance.GetSharedMediaAsync(_peer, _activeMediaTab, reset ? 0 : _mediaMinId, 36);
                var msgs = res?.Messages?.OfType<Message>().ToList() ?? new List<Message>();
                if (msgs.Count > 0)
                {
                    int minId = msgs.Min(m => m.id);
                    _mediaMinId = minId;
                    _hasMoreMedia = msgs.Count >= 30;
                }
                else
                {
                    _hasMoreMedia = false;
                }

                if (_activeMediaTab == "photos")
                {
                    foreach (var m in msgs)
                    {
                        if (m.media is MessageMediaPhoto mmp && mmp.photo is Photo ph)
                        {
                            var sp = new SharedMediaItem { MessageId = m.id, RawMessage = m, Photo = ph, TabKind = "photos" };
                            _sharedPhotos.Add(sp);
                            _ = LoadSharedPhotoThumbAsync(sp);
                        }
                    }
                    SharedMediaEmptyText.Visibility = _sharedPhotos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    foreach (var m in msgs)
                    {
                        var item = BuildSharedMediaListItem(m, _activeMediaTab);
                        if (item == null) continue;
                        _sharedMediaList.Add(item);
                        if (item.Document != null && _activeMediaTab == "videos")
                            _ = LoadSharedDocThumbAsync(item);
                    }
                    SharedMediaEmptyText.Visibility = _sharedMediaList.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Log.Write("LoadSharedMediaPage error: " + ex.Message);
            }
            finally
            {
                _loadingMedia = false;
                DetailsLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private static SharedMediaItem BuildSharedMediaListItem(Message m, string tab)
        {
            if (m == null) return null;
            string dateText = PeerUiHelper.FormatShortTime(m.Date);

            if (tab == "links")
            {
                string url = null;
                if (m.media is MessageMediaWebPage wp && wp.webpage is WebPage w) url = w.url;
                if (string.IsNullOrEmpty(url) && !string.IsNullOrEmpty(m.message))
                {
                    var tokens = m.message.Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    url = tokens.FirstOrDefault(t => t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                                                  || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
                }
                string title = (m.media is MessageMediaWebPage wp2 && wp2.webpage is WebPage w2 && !string.IsNullOrEmpty(w2.title))
                    ? w2.title : (url ?? AppResources.Get("Link", "Link"));
                return new SharedMediaItem
                {
                    MessageId = m.id,
                    RawMessage = m,
                    TabKind = "links",
                    Title = title,
                    Subtitle = url ?? m.message,
                    Url = url,
                    DateText = dateText
                };
            }

            var doc = (m.media as MessageMediaDocument)?.document as Document;
            if (doc == null) return null;

            string sizeText = PeerUiHelper.FormatFileSize(doc.size);
            var fnAttr = doc.attributes?.OfType<DocumentAttributeFilename>().FirstOrDefault();
            var vidAttr = doc.attributes?.OfType<DocumentAttributeVideo>().FirstOrDefault();
            var audAttr = doc.attributes?.OfType<DocumentAttributeAudio>().FirstOrDefault();

            string name = PeerUiHelper.GetFriendlyDocumentTitle(doc);
            string sub = sizeText;
            if (tab == "videos" && vidAttr != null)
            {
                string dur = PeerUiHelper.FormatDuration(vidAttr.duration);
                sub = string.IsNullOrEmpty(sizeText) ? dur : (dur + " · " + sizeText);
            }
            else if (tab == "voice" && audAttr != null)
            {
                name = audAttr.flags.HasFlag(DocumentAttributeAudio.Flags.voice)
                    ? AppResources.Get("VoiceMessage", "Voice message")
                    : (!string.IsNullOrWhiteSpace(audAttr.title) ? audAttr.title : name);
                string dur = PeerUiHelper.FormatDuration(audAttr.duration);
                sub = string.IsNullOrEmpty(sizeText) ? dur : (dur + " · " + sizeText);
            }

            return new SharedMediaItem
            {
                MessageId = m.id,
                RawMessage = m,
                Document = doc,
                TabKind = tab,
                Title = name,
                Subtitle = sub,
                DateText = dateText
            };
        }

        private static string FormatBirthdayDisplay(Birthday b)
        {
            if (b == null || b.day <= 0 || b.month <= 0 || b.month > 12) return string.Empty;
            var culture = AppResources.GetCurrentCulture();
            string monthName;
            try
            {
                string m = culture.DateTimeFormat.GetMonthName(b.month);
                monthName = string.IsNullOrEmpty(m) ? b.month.ToString(CultureInfo.InvariantCulture) : m;
            }
            catch { monthName = b.month.ToString(CultureInfo.InvariantCulture); }

            if (b.flags.HasFlag(Birthday.Flags.has_year) && b.year > 1900)
                return string.Format(culture, "{0} {1} {2}", b.day, monthName, b.year);
            return string.Format(culture, "{0} {1}", b.day, monthName);
        }

        private async System.Threading.Tasks.Task LoadSharedChatThumbAsync(SharedMediaItem item)
        {
            if (item?.Chat == null) return;
            var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(item.Chat, big: false);
            if (bmp != null) item.Thumbnail = bmp;
        }

        private async System.Threading.Tasks.Task LoadSharedPhotoThumbAsync(SharedMediaItem sp)
        {
            if (sp?.Photo == null) return;
            var bmp = await TelegramAppService.Instance.LoadPhotoAsync(sp.Photo);
            if (bmp != null) sp.Thumbnail = bmp;
        }

        private async System.Threading.Tasks.Task LoadSharedDocThumbAsync(SharedMediaItem item)
        {
            if (item?.Document == null) return;
            var bmp = await TelegramAppService.Instance.LoadDocumentThumbAsync(item.Document);
            if (bmp != null) item.Thumbnail = bmp;
        }

        private async void SharedPhotoGrid_ItemClick(object sender, ItemClickEventArgs e)
        {
            var sp = e.ClickedItem as SharedMediaItem;
            if (sp?.Photo == null) return;
            int idx = _sharedPhotos.IndexOf(sp);
            if (idx < 0) idx = 0;
            await ShowPhotoAtIndexAsync(idx);
        }

        private async System.Threading.Tasks.Task ShowPhotoAtIndexAsync(int index)
        {
            if (index < 0 || index >= _sharedPhotos.Count) return;
            _viewerPhotoIndex = index;
            var item = _sharedPhotos[index];
            _viewerPhoto = item.Photo;

            PhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}", index + 1, _sharedPhotos.Count);
            PrevPhotoButton.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
            NextPhotoButton.Visibility = (index + 1) < _sharedPhotos.Count ? Visibility.Visible : Visibility.Collapsed;

            if (item.Thumbnail != null)
            {
                ApplyPeerPhotoBounds(FullScreenPhotoImage, item.Thumbnail, item.Photo);
                FullScreenPhotoImage.Source = item.Thumbnail;
            }
            else
            {
                ApplyPeerPhotoBounds(FullScreenPhotoImage, null, item.Photo);
            }
            SyncPeerViewerViewport();
            bool wasVisible = PhotoViewerOverlay.Visibility == Visibility.Visible;
            PhotoViewerOverlay.Visibility = Visibility.Visible;
            try { PeerZoomScrollViewer?.ChangeView(0, 0, 1.0f, true); } catch { }
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                SyncPeerViewerViewport();
                try { PeerZoomScrollViewer?.ChangeView(0, 0, 1.0f, true); } catch { }
            });
            if (!wasVisible)
                MetroAnimationHelper.PlaySwivelPopup(PhotoViewerOverlay);

            if (item.Photo != null)
            {
                var full = await TelegramAppService.Instance.LoadPhotoAsync(item.Photo, fullRes: true);
                if (full != null && _viewerPhotoIndex == index)
                {
                    ApplyPeerPhotoBounds(FullScreenPhotoImage, full, item.Photo);
                    FullScreenPhotoImage.Source = full;
                }
            }
        }

        private void PeerZoomScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SyncPeerViewerViewport();
        }

        private void SyncPeerViewerViewport()
        {
            if (PeerZoomViewport == null) return;
            double w = PeerZoomScrollViewer != null && PeerZoomScrollViewer.ActualWidth > 0 ? PeerZoomScrollViewer.ActualWidth : 0;
            double h = PeerZoomScrollViewer != null && PeerZoomScrollViewer.ActualHeight > 0 ? PeerZoomScrollViewer.ActualHeight : 0;
            if (w <= 0 || h <= 0)
            {
                if (this.ActualWidth > 0 && this.ActualHeight > 0)
                {
                    w = this.ActualWidth;
                    h = this.ActualHeight;
                }
                else
                {
                    var bounds = Window.Current != null ? Window.Current.Bounds : new Windows.Foundation.Rect(0, 0, 360, 640);
                    w = bounds.Width > 0 ? bounds.Width : 360;
                    h = bounds.Height > 0 ? bounds.Height : 640;
                }
            }
            PeerZoomViewport.Width = w;
            PeerZoomViewport.Height = h;
        }

        private static void ApplyPeerPhotoBounds(Image img, ImageSource src, Photo photo)
        {
            if (img == null) return;
            double maxW = double.PositiveInfinity, maxH = double.PositiveInfinity;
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

        private async void PrevPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerPhotoIndex > 0)
                await ShowPhotoAtIndexAsync(_viewerPhotoIndex - 1);
        }

        private async void NextPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerPhotoIndex + 1 < _sharedPhotos.Count)
                await ShowPhotoAtIndexAsync(_viewerPhotoIndex + 1);
        }

        private async void SaveViewerPhoto_Click(object sender, RoutedEventArgs e)
        {
            if (_viewerPhoto == null) return;
            try
            {
                var path = await TelegramAppService.Instance.GetCachedPhotoPathAsync(_viewerPhoto);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = "photo_" + _viewerPhoto.id
                };
                picker.FileTypeChoices.Add("JPEG", new List<string> { ".jpg" });
                var dest = await picker.PickSaveFileAsync();
                if (dest != null)
                    await FileIO.WriteBytesAsync(dest, File.ReadAllBytes(path));
            }
            catch { }
        }

        private async void SharedMediaRow_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as SharedMediaItem;
            if (item == null) return;

            if ((item.TabKind == "groups" || item.TabKind == "similar") && item.Peer != null)
            {
                var svc = TelegramAppService.Instance;
                svc.SelectedPeer = item.Peer;
                svc.SelectedWith = item.Chat;
                Frame.Navigate(typeof(DialogDetailsView));
                return;
            }

            if (item.TabKind == "links" && !string.IsNullOrEmpty(item.Url))
            {
                try
                {
                    if (Uri.TryCreate(item.Url, UriKind.Absolute, out var uri))
                        await Launcher.LaunchUriAsync(uri);
                }
                catch { }
                return;
            }

            if (item.Document == null) return;
            DetailsLoadingBar.Visibility = Visibility.Visible;
            try
            {
                if (item.TabKind == "voice")
                {
                    var (path, mime) = await TelegramAppService.Instance.GetVoiceOrAudioFileAsync(item.Document);
                    if (!string.IsNullOrEmpty(path))
                    {
                        var f = await StorageFile.GetFileFromPathAsync(path);
                        _activeMediaStream?.Dispose();
                        _activeMediaStream = await f.OpenAsync(FileAccessMode.Read);
                        VoicePlayerElement.SetSource(_activeMediaStream, mime);
                        VoicePlayerElement.Play();
                    }
                    return;
                }

                string hint = !string.IsNullOrEmpty(item.Title) ? item.Title : (item.TabKind == "videos" ? ".mp4" : null);
                string ext = Models.PeerUiHelper.InferExtensionFromDocument(item.Document, hint);
                string filePath = await TelegramAppService.Instance.GetDocumentFileAsync(item.Document, ext);
                if (string.IsNullOrEmpty(filePath)) return;

                var file = await StorageFile.GetFileFromPathAsync(filePath);
                if (item.TabKind == "videos")
                {
                    _activeMediaStream?.Dispose();
                    _activeMediaStream = await file.OpenAsync(FileAccessMode.Read);
                    bool wasVis = VideoViewerOverlay.Visibility == Visibility.Visible;
                    VideoViewerOverlay.Visibility = Visibility.Visible;
                    if (!wasVis)
                        MetroAnimationHelper.PlaySwivelPopup(VideoViewerOverlay);
                    FullScreenVideoPlayer.SetSource(_activeMediaStream, string.IsNullOrEmpty(item.Document.mime_type) ? "video/mp4" : item.Document.mime_type);
                    FullScreenVideoPlayer.Play();
                }
                else
                {
                    await Launcher.LaunchFileAsync(file);
                }
            }
            catch (Exception ex)
            {
                Log.Write("SharedMediaRow_Tapped error: " + ex.Message);
            }
            finally
            {
                DetailsLoadingBar.Visibility = Visibility.Collapsed;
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
            if (_activeMediaStream != null)
            {
                try { _activeMediaStream.Dispose(); } catch { }
                _activeMediaStream = null;
            }
            VideoViewerOverlay.Visibility = Visibility.Collapsed;
        }

        private async void EditContactNoteButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(_with is User u)) return;

            var noteBox = new TextBox
            {
                Text = _contactNoteText ?? string.Empty,
                PlaceholderText = AppResources.Get("PrivateNoteHint", "Only visible to you"),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxLength = 128,
                Height = 96
            };

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("PrivateNoteHeader", "Private note"),
                Content = noteBox,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            string updated = (noteBox.Text ?? string.Empty).Trim();
            DetailsLoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.UpdateContactNoteAsync(u, updated);
                _contactNoteText = updated;
                RefreshNoteDisplay();
            }
            catch (Exception ex)
            {
                Log.Write("UpdateContactNoteAsync error: " + ex.Message);
            }
            finally
            {
                DetailsLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void AddEditContactButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(_with is User u)) return;

            var firstBox = new TextBox { Header = AppResources.Get("FirstName", "First name"), Text = u.first_name ?? string.Empty, Margin = new Thickness(0, 0, 0, 8) };
            var lastBox = new TextBox { Header = AppResources.Get("LastName", "Last name"), Text = u.last_name ?? string.Empty, Margin = new Thickness(0, 0, 0, 8) };
            var noteBox = new TextBox { Header = AppResources.Get("PrivateNoteHeader", "Private note"), Text = _contactNoteText ?? string.Empty, AcceptsReturn = true, MaxLength = 128 };
            var stack = new StackPanel();
            stack.Children.Add(firstBox);
            stack.Children.Add(lastBox);
            stack.Children.Add(noteBox);

            bool isContact = u.flags.HasFlag(User.Flags.contact) || u.flags.HasFlag(User.Flags.mutual_contact);
            var dlg = new ContentDialog
            {
                Title = isContact ? AppResources.Get("EditContactAction", "Edit Contact") : AppResources.Get("AddContactAction", "Add Contact"),
                Content = stack,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;
            string fn = (firstBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(fn)) return;
            string ln = (lastBox.Text ?? string.Empty).Trim();
            string nt = (noteBox.Text ?? string.Empty).Trim();

            DetailsLoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.AddOrEditContactAsync(u, fn, ln, u.phone ?? string.Empty, false, nt);
                _contactNoteText = nt;
                DisplayNameText.Text = PeerUiHelper.GetTitle(u, TelegramAppService.Instance.CurrentUserId);
                RefreshNoteDisplay();
                RefreshContactButtons(u);
            }
            catch (Exception ex)
            {
                Log.Write("AddOrEditContact error: " + ex.Message);
            }
            finally
            {
                DetailsLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void DeleteContactButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(_with is User u)) return;

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("DeleteContactAction", "Delete Contact"),
                Content = new TextBlock
                {
                    Text = AppResources.Format("ConfirmDeleteContactFmt", "Remove {0} from your Telegram contacts?", PeerUiHelper.GetTitle(u, TelegramAppService.Instance.CurrentUserId)),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = AppResources.Get("Delete", "Delete"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            DetailsLoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.DeleteContactAsync(u);
                RefreshContactButtons(u);
            }
            catch (Exception ex)
            {
                Log.Write("DeleteContact error: " + ex.Message);
            }
            finally
            {
                DetailsLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async System.Threading.Tasks.Task LoadChannelMembersAsync(Channel ch)
        {
            try
            {
                var res = await TelegramAppService.Instance.GetChannelParticipantsAsync(ch, 0, 50);
                if (res?.participants == null) return;
                _members.Clear();
                foreach (var p in res.participants)
                {
                    long uid = 0;
                    string role = null;
                    if (p is ChannelParticipant cp) uid = cp.user_id;
                    else if (p is ChannelParticipantSelf cps) uid = cps.user_id;
                    else if (p is ChannelParticipantCreator cpc) { uid = cpc.user_id; role = string.IsNullOrEmpty(cpc.rank) ? AppResources.Get("RoleOwner", "owner") : cpc.rank; }
                    else if (p is ChannelParticipantAdmin cpa) { uid = cpa.user_id; role = string.IsNullOrEmpty(cpa.rank) ? AppResources.Get("RoleAdmin", "admin") : cpa.rank; }
                    if (uid == 0) continue;

                    var u = TelegramAppService.Instance.GetUser(uid);
                    if (u != null)
                        AddMemberItem(u, role ?? PeerUiHelper.FormatUserStatus(u));
                }
                if (_members.Count > 0)
                    MembersSection.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                Log.Write("LoadChannelMembers error: " + ex.Message);
            }
        }

        private void AddMemberItem(User u, string roleOrStatus)
        {
            var title = PeerUiHelper.GetTitle(u, TelegramAppService.Instance.CurrentUserId);
            var m = new MemberItem
            {
                User = u,
                UserId = u.id,
                FullName = title,
                RoleOrStatus = roleOrStatus,
                Initials = PeerUiHelper.GetInitials(title),
                AvatarBrush = PeerUiHelper.GetAvatarBrush(u.id),
                PhotoId = PeerUiHelper.GetPhotoId(u)
            };
            _members.Add(m);
            _ = LoadMemberAvatarAsync(m);
        }

        private async System.Threading.Tasks.Task LoadMemberAvatarAsync(MemberItem m)
        {
            if (m.PhotoId == 0 || m.User == null) return;
            var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(m.User, m.PhotoId);
            if (bmp != null) m.AvatarImage = bmp;
        }

        private void ClosePhotoViewer_Click(object sender, RoutedEventArgs e)
        {
            PhotoViewerOverlay.Visibility = Visibility.Collapsed;
        }

        private void MemberRow_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var m = (sender as FrameworkElement)?.DataContext as MemberItem;
            if (m?.User == null) return;
            TelegramAppService.Instance.SelectedPeer = new PeerUser { user_id = m.User.ID };
            TelegramAppService.Instance.SelectedWith = m.User;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private void PhoneCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(PhoneText.Text)) return;
            var pkg = new DataPackage();
            pkg.SetText(PhoneText.Text);
            Clipboard.SetContent(pkg);
        }

        private void UsernameCard_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var toCopy = !string.IsNullOrEmpty(_shareLink) ? _shareLink : UsernameText.Text;
            if (string.IsNullOrEmpty(toCopy)) return;
            var pkg = new DataPackage();
            pkg.SetText(toCopy);
            Clipboard.SetContent(pkg);
        }

        private async void MuteToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (_suppressMuteEvent || _peer == null) return;
            try
            {
                await TelegramAppService.Instance.SetMutePeerAsync(_peer, MuteToggle.IsOn);
            }
            catch (Exception ex)
            {
                Log.Write("PeerDetails MuteToggle error: " + ex);
            }
        }

        private async void JoinLeaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (_with == null) return;
            JoinLeaveButton.IsEnabled = false;
            try
            {
                if (_with is Channel ch && ch.flags.HasFlag(Channel.Flags.left))
                {
                    _with = await TelegramAppService.Instance.JoinChannelAsync(ch);
                    bool isMega = ((Channel)_with).flags.HasFlag(Channel.Flags.megagroup);
                    JoinLeaveButton.Content = isMega
                        ? AppResources.Get("LeaveGroup", "Leave group")
                        : AppResources.Get("LeaveChannel", "Leave channel");
                }
                else
                {
                    await TelegramAppService.Instance.LeavePeerAsync(_with);
                    if (Frame.CanGoBack) Frame.GoBack();
                }
            }
            catch (Exception ex)
            {
                Log.Write("JoinLeave error: " + ex);
            }
            finally
            {
                JoinLeaveButton.IsEnabled = true;
            }
        }

        private async void BlockButton_Click(object sender, RoutedEventArgs e)
        {
            if (!(_with is User u)) return;
            BlockButton.IsEnabled = false;
            try
            {
                bool target = !_isBlocked;
                await TelegramAppService.Instance.BlockUserAsync(u, target);
                _isBlocked = target;
                BlockButton.Content = _isBlocked
                    ? AppResources.Get("UnblockUserLabel", "Unblock User")
                    : AppResources.Get("BlockUserLabel", "Block User");
            }
            catch (Exception ex)
            {
                Log.Write("BlockButton error: " + ex);
            }
            finally
            {
                BlockButton.IsEnabled = true;
            }
        }

        private int _ttlPeriod;

        private void RefreshAutoDeleteButtonText(int ttlSeconds)
        {
            _ttlPeriod = Math.Max(0, ttlSeconds);
            string val;
            if (_ttlPeriod <= 0)
                val = AppResources.Get("AutoDeleteOff", "Off");
            else if (_ttlPeriod <= 129600)
                val = AppResources.Get("AutoDelete1Day", "24 hours");
            else if (_ttlPeriod <= 1209600)
                val = AppResources.Get("AutoDelete1Week", "7 days");
            else
                val = AppResources.Get("AutoDelete1Month", "1 month");
            AutoDeleteButton.Content = AppResources.Format("AutoDeleteStatusFmt", "Auto-delete · {0}", val);
        }

        private async void AutoDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Items.Add(new ComboBoxItem { Tag = "0", Content = AppResources.Get("AutoDeleteOff", "Off") });
            combo.Items.Add(new ComboBoxItem { Tag = "86400", Content = AppResources.Get("AutoDelete1Day", "24 hours") });
            combo.Items.Add(new ComboBoxItem { Tag = "604800", Content = AppResources.Get("AutoDelete1Week", "7 days") });
            combo.Items.Add(new ComboBoxItem { Tag = "2678400", Content = AppResources.Get("AutoDelete1Month", "1 month") });

            int selIdx = 0;
            if (_ttlPeriod > 0 && _ttlPeriod <= 129600) selIdx = 1;
            else if (_ttlPeriod > 129600 && _ttlPeriod <= 1209600) selIdx = 2;
            else if (_ttlPeriod > 1209600) selIdx = 3;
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
                    AutoDeleteButton.IsEnabled = false;
                    try
                    {
                        await TelegramAppService.Instance.SetPeerHistoryTtlAsync(_peer, secs);
                        RefreshAutoDeleteButtonText(secs);
                    }
                    catch (Exception ex)
                    {
                        Log.Write("PeerDetails AutoDelete error: " + ex);
                    }
                    finally
                    {
                        AutoDeleteButton.IsEnabled = true;
                    }
                }
            }
        }

        private async void CallUserButton_Click(object sender, RoutedEventArgs e)
        {
            if (_with is User u && !u.IsBot && u.id != TelegramAppService.Instance.CurrentUserId)
                await VoipCallService.Instance.StartOutgoingCallAsync(u);
        }

        private void OpenChatButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack && Frame.BackStack.LastOrDefault()?.SourcePageType == typeof(DialogDetailsView))
            {
                Frame.GoBack();
                return;
            }
            TelegramAppService.Instance.SelectedPeer = _peer;
            TelegramAppService.Instance.SelectedWith = _with;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private async void InviteLinkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            InviteLinkButton.IsEnabled = false;
            try
            {
                string link = await TelegramAppService.Instance.ExportChatInviteLinkAsync(_peer);
                if (!string.IsNullOrWhiteSpace(link))
                {
                    var pkg = new DataPackage();
                    pkg.SetText(link);
                    Clipboard.SetContent(pkg);

                    var dlg = new ContentDialog
                    {
                        Title = AppResources.Get("CopyInviteLinkBtn", "Invite link"),
                        Content = new TextBlock { Text = link, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                        PrimaryButtonText = AppResources.Get("CopiedLabel", "Copied")
                    };
                    await UiDialogHelper.ShowSafeAsync(dlg);
                }
            }
            catch (Exception ex)
            {
                Log.Write("InviteLinkButton error: " + ex.Message);
            }
            finally
            {
                InviteLinkButton.IsEnabled = true;
            }
        }

        private async void PinToStartButton_Click(object sender, RoutedEventArgs e)
        {
            if (_peer == null) return;
            PinToStartButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.PinChatToStartScreenAsync(_peer, _with);
            }
            catch (Exception ex)
            {
                Log.Write("PinToStartButton error: " + ex.Message);
            }
            finally
            {
                PinToStartButton.IsEnabled = true;
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
