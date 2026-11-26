using System;
using System.Collections.ObjectModel;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class PeerDetailsView : Page
    {
        private readonly ObservableCollection<SharedPhotoItem> _sharedPhotos = new ObservableCollection<SharedPhotoItem>();
        private readonly ObservableCollection<MemberItem> _members = new ObservableCollection<MemberItem>();
        private Peer _peer;
        private IPeerInfo _with;
        private bool _suppressMuteEvent;
        private bool _isBlocked;
        private string _shareLink;

        public PeerDetailsView()
        {
            InitializeComponent();
            SharedPhotosList.ItemsSource = _sharedPhotos;
            MembersList.ItemsSource = _members;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.UpdateBackButtonVisibility(Frame);
            Loc.RefreshTree(this);
            App.ActivePageBackHandler = () =>
            {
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
                if (!isSaved) BlockButton.Visibility = Visibility.Visible;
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
                        _isBlocked = fullUser.full_user.flags.HasFlag(UserFull.Flags.blocked);
                        BlockButton.Content = _isBlocked
                            ? AppResources.Get("UnblockUserLabel", "Unblock User")
                            : AppResources.Get("BlockUserLabel", "Block User");
                    }
                }
                else if (_with is ChatBase cb)
                {
                    var fullChat = await svc.GetFullChatOrChannelAsync(cb);
                    if (fullChat?.full_chat != null)
                    {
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
                                string role = p is ChatParticipantCreator ? "owner" : (p is ChatParticipantAdmin ? "admin" : PeerUiHelper.FormatUserStatus(user));
                                AddMemberItem(user, role);
                            }
                            if (_members.Count > 0)
                                MembersSection.Visibility = Visibility.Visible;
                        }
                    }
                }

                if (_peer != null)
                {
                    var media = await svc.GetSharedPhotosAsync(_peer, 0, 24);
                    if (media?.Messages != null)
                    {
                        _sharedPhotos.Clear();
                        foreach (var m in media.Messages.OfType<Message>())
                        {
                            if (m.media is MessageMediaPhoto mmp && mmp.photo is Photo ph)
                            {
                                var sp = new SharedPhotoItem { MessageId = m.id, Photo = ph };
                                _sharedPhotos.Add(sp);
                                _ = LoadSharedThumbAsync(sp);
                            }
                        }
                        if (_sharedPhotos.Count > 0)
                            SharedPhotosSection.Visibility = Visibility.Visible;
                    }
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
                    else if (p is ChannelParticipantCreator cpc) { uid = cpc.user_id; role = string.IsNullOrEmpty(cpc.rank) ? "owner" : cpc.rank; }
                    else if (p is ChannelParticipantAdmin cpa) { uid = cpa.user_id; role = string.IsNullOrEmpty(cpa.rank) ? "admin" : cpa.rank; }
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

        private async System.Threading.Tasks.Task LoadSharedThumbAsync(SharedPhotoItem sp)
        {
            var bmp = await TelegramAppService.Instance.LoadPhotoAsync(sp.Photo);
            if (bmp != null) sp.Thumbnail = bmp;
        }

        private async void SharedPhoto_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var sp = (sender as FrameworkElement)?.DataContext as SharedPhotoItem;
            if (sp?.Photo == null) return;
            var bmp = sp.Thumbnail ?? await TelegramAppService.Instance.LoadPhotoAsync(sp.Photo);
            if (bmp != null)
            {
                FullScreenPhotoImage.Source = bmp;
                PhotoViewerOverlay.Visibility = Visibility.Visible;
            }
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

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
