using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class ShellView : Page
    {
        private readonly ObservableCollection<DialogItem> _dialogs = new ObservableCollection<DialogItem>();
        private readonly ObservableCollection<ContactItem> _contacts = new ObservableCollection<ContactItem>();
        private List<User> _allContacts = new List<User>();
        private bool _loadedFromNetwork;
        private bool _contactsLoaded;
        private Peer _bannerPeer;
        private DispatcherTimer _bannerTimer;

        public ShellView()
        {
            InitializeComponent();
            DialogsListView.ItemsSource = _dialogs;
            ContactsListView.ItemsSource = _contacts;
            LoadLocalizedLabels();
        }

        private void LoadLocalizedLabels()
        {
            ChatsTabButton.Content = AppResources.Get("Dialogs", "Chats").ToUpper();
            ContactsTabButton.Content = AppResources.Get("Contacts", "Contacts").ToUpper();
            SearchAppBarButton.Label = AppResources.Get("Search", "Search");
            RefreshAppBarButton.Label = AppResources.Get("Refresh", "Refresh");
            SettingsAppBarButton.Label = AppResources.Get("Settings", "Settings");
            SavedMessagesButton.Label = AppResources.Get("SavedMessages", "Saved Messages");
            AboutMenuButton.Label = AppResources.Get("AboutApp", "About");
            RefreshThemeMenuLabel();
        }

        private bool IsCurrentlyDarkTheme()
        {
            if (Window.Current?.Content is FrameworkElement root && root.RequestedTheme != ElementTheme.Default)
                return root.RequestedTheme == ElementTheme.Dark;
            return Application.Current.RequestedTheme == ApplicationTheme.Dark;
        }

        private void RefreshThemeMenuLabel()
        {
            ThemeToggleMenuButton.Label = IsCurrentlyDarkTheme() ? "Theme: Dark (switch to Light)" : "Theme: Light (switch to Dark)";
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);
            LoadLocalizedLabels();

            var svc = TelegramAppService.Instance;
            svc.ConnectionStateChanged += OnConnectionStateChanged;
            svc.DialogsUpdated += OnDialogsUpdated;
            svc.UserStatusUpdated += OnUserStatusUpdated;
            svc.InAppNotificationRequested += OnInAppNotificationRequested;
            ConnectionBannerText.Text = svc.ConnectionStateText ?? string.Empty;

            RebuildDialogsFromCache();
            if (!_loadedFromNetwork)
            {
                _loadedFromNetwork = true;
                RefreshDialogsAsync();
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            var svc = TelegramAppService.Instance;
            svc.ConnectionStateChanged -= OnConnectionStateChanged;
            svc.DialogsUpdated -= OnDialogsUpdated;
            svc.UserStatusUpdated -= OnUserStatusUpdated;
            svc.InAppNotificationRequested -= OnInAppNotificationRequested;
            _bannerTimer?.Stop();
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
                var u = svc.GetPeerObject(msg.from_id) as User;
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

        private void InAppBanner_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (_bannerPeer == null) return;
            InAppBanner.Visibility = Visibility.Collapsed;
            _bannerTimer?.Stop();
            TelegramAppService.Instance.SelectedPeer = _bannerPeer;
            TelegramAppService.Instance.SelectedWith = TelegramAppService.Instance.GetPeerObject(_bannerPeer);
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private void DismissInAppBanner_Click(object sender, RoutedEventArgs e)
        {
            _bannerTimer?.Stop();
            InAppBanner.Visibility = Visibility.Collapsed;
        }

        private void ThemeToggleMenuButton_Click(object sender, RoutedEventArgs e)
        {
            bool nextDark = !IsCurrentlyDarkTheme();
            TelegramAppService.Instance.AppThemePreference = nextDark ? "Dark" : "Light";
            if (Window.Current?.Content is FrameworkElement root)
                root.RequestedTheme = nextDark ? ElementTheme.Dark : ElementTheme.Light;
            RefreshThemeMenuLabel();
            RebuildDialogsFromCache();
        }

        private void OnConnectionStateChanged(object sender, string text)
        {
            ConnectionBannerText.Text = text ?? string.Empty;
        }

        private void OnDialogsUpdated(object sender, EventArgs e)
        {
            RebuildDialogsFromCache();
        }

        private void OnUserStatusUpdated(object sender, long userId)
        {
            var svc = TelegramAppService.Instance;
            var u = svc.GetUser(userId);
            foreach (var d in _dialogs)
            {
                if (d.Peer is PeerUser pu && pu.user_id == userId && !d.IsSavedMessages)
                {
                    d.With = u ?? d.With;
                    d.IsOnline = PeerUiHelper.IsOnline(d.With);
                }
            }
            foreach (var c in _contacts)
            {
                if (c.UserId == userId && u != null)
                {
                    c.User = u;
                    c.StatusText = PeerUiHelper.FormatUserStatus(u);
                    c.IsOnline = PeerUiHelper.IsOnline(u);
                }
            }
        }

        private void RebuildDialogsFromCache()
        {
            var svc = TelegramAppService.Instance;
            var cached = svc.GetCachedDialogs();
            var selfId = svc.CurrentUserId;

            _dialogs.Clear();
            if (cached != null)
            {
                foreach (var d in cached)
                {
                    if (d?.peer == null) continue;
                    var item = BuildDialogItem(d, selfId, svc);
                    _dialogs.Add(item);
                    LoadAvatarAsync(item);
                }
            }

            EmptyChatsText.Visibility = _dialogs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            LoadMoreDialogsButton.Visibility = _dialogs.Count >= 20 ? Visibility.Visible : Visibility.Collapsed;
            svc.UpdateTileAndBadge();
        }

        private DialogItem BuildDialogItem(Dialog d, long selfId, TelegramAppService svc)
        {
            bool isSaved = d.peer is PeerUser pu && pu.user_id == selfId;
            var with = svc.GetPeerObject(d.peer);
            var title = PeerUiHelper.GetTitle(with, selfId);
            var msg = svc.GetCachedMessage(d.peer, d.top_message);
            var fullMsg = msg as Message;
            bool isGroup = PeerUiHelper.IsGroup(with);
            bool isChannel = PeerUiHelper.IsBroadcastChannel(with);

            string senderPrefix = string.Empty;
            if (msg != null)
            {
                bool isOut = fullMsg != null && fullMsg.flags.HasFlag(Message.Flags.out_);
                if (isOut && !isSaved && !isChannel)
                {
                    senderPrefix = "You:";
                }
                else if (isGroup && msg.From != null)
                {
                    var sender = svc.GetPeerObject(msg.From);
                    if (sender is User u && !string.IsNullOrEmpty(u.first_name))
                        senderPrefix = u.first_name + ":";
                    else if (sender != null)
                        senderPrefix = PeerUiHelper.GetTitle(sender, selfId) + ":";
                }
            }

            string statusGlyph = string.Empty;
            if (fullMsg != null && fullMsg.flags.HasFlag(Message.Flags.out_) && !isChannel)
                statusGlyph = fullMsg.id <= d.read_outbox_max_id ? "\u2713\u2713" : "\u2713";

            bool isMuted = false;
            var ns = d.notify_settings;
            if (ns != null)
            {
                if (ns.flags.HasFlag(PeerNotifySettings.Flags.has_silent) && ns.silent)
                    isMuted = true;
                else if (ns.flags.HasFlag(PeerNotifySettings.Flags.has_mute_until) && ns.mute_until > DateTime.UtcNow)
                    isMuted = true;
            }

            string preview;
            if (msg is MessageService srv && srv.From is PeerUser pSrv)
            {
                var actor = svc.GetUser(pSrv.user_id);
                var actorName = actor != null ? PeerUiHelper.GetTitle(actor, selfId) : null;
                preview = PeerUiHelper.FormatServiceAction(srv.action, uid =>
                {
                    var mu = svc.GetUser(uid);
                    return mu != null ? PeerUiHelper.GetTitle(mu, selfId) : ("User " + uid);
                }, actorName);
            }
            else
            {
                preview = PeerUiHelper.FormatMessagePreview(msg);
            }

            var timeText = msg != null ? PeerUiHelper.FormatShortTime(msg.Date) : string.Empty;

            return new DialogItem
            {
                RawDialog = d,
                Peer = d.peer,
                With = with,
                Title = title,
                SenderPrefix = senderPrefix,
                Preview = preview,
                TimeText = timeText,
                UnreadCount = d.unread_count,
                IsMuted = isMuted,
                IsPinned = d.flags.HasFlag(Dialog.Flags.pinned),
                IsChannel = isChannel,
                IsGroup = isGroup,
                IsVerified = PeerUiHelper.IsVerified(with),
                IsSavedMessages = isSaved,
                IsOnline = !isSaved && PeerUiHelper.IsOnline(with),
                StatusGlyph = statusGlyph,
                Initials = isSaved ? "\uE8F1" : PeerUiHelper.GetInitials(title, false),
                AvatarBrush = PeerUiHelper.GetAvatarBrush(d.peer.ID, isSaved),
                PhotoId = PeerUiHelper.GetPhotoId(with)
            };
        }

        private async void LoadAvatarAsync(DialogItem item)
        {
            if (item == null || item.PhotoId == 0 || item.With == null || item.IsSavedMessages) return;
            var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(item.With, item.PhotoId);
            if (bmp != null)
                item.AvatarImage = bmp;
        }

        private async void LoadContactAvatarAsync(ContactItem item)
        {
            if (item == null || item.PhotoId == 0 || item.User == null) return;
            var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(item.User, item.PhotoId);
            if (bmp != null)
                item.AvatarImage = bmp;
        }

        private async void RefreshDialogsAsync()
        {
            var svc = TelegramAppService.Instance;
            LoadingBar.Visibility = Visibility.Visible;
            ConnectionBannerText.Text = AppResources.Get("Updating", "Updating...");
            try
            {
                await svc.GetDialogsAsync(60);
                RebuildDialogsFromCache();
                ConnectionBannerText.Text = string.Empty;
            }
            catch (Exception ex)
            {
                Log.Write("ShellView.RefreshDialogsAsync error: " + ex);
                ConnectionBannerText.Text = svc.ConnectionStateText ?? string.Empty;
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void LoadMoreDialogsButton_Click(object sender, RoutedEventArgs e)
        {
            var last = _dialogs.LastOrDefault();
            if (last?.RawDialog == null) return;

            var svc = TelegramAppService.Instance;
            var msg = svc.GetCachedMessage(last.Peer, last.RawDialog.top_message);
            var offsetDate = msg != null ? msg.Date : default(DateTime);
            LoadMoreDialogsButton.IsEnabled = false;
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await svc.GetDialogsPagedAsync(offsetDate, last.RawDialog.top_message, last.Peer, 60);
                RebuildDialogsFromCache();
            }
            catch (Exception ex)
            {
                Log.Write("LoadMoreDialogs error: " + ex);
            }
            finally
            {
                LoadMoreDialogsButton.IsEnabled = true;
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void LoadContactsAsync()
        {
            var svc = TelegramAppService.Instance;
            var cached = svc.GetCachedContacts();
            if (cached != null && cached.Count > 0)
            {
                _allContacts = cached.ToList();
                ApplyContactsFilter();
            }

            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                var remote = await svc.GetContactsAsync();
                if (remote != null && remote.users != null)
                {
                    _allContacts = remote.users.Values.ToList();
                    ApplyContactsFilter();
                }
                _contactsLoaded = true;
            }
            catch (Exception ex)
            {
                Log.Write("ShellView.LoadContactsAsync error: " + ex);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyContactsFilter()
        {
            var selfId = TelegramAppService.Instance.CurrentUserId;
            var filter = (ContactFilterBox.Text ?? string.Empty).Trim();
            _contacts.Clear();

            foreach (var u in _allContacts
                .Where(x => x != null && x.id != selfId && x.IsActive)
                .OrderBy(x => PeerUiHelper.GetTitle(x, selfId)))
            {
                var fullName = PeerUiHelper.GetTitle(u, selfId);
                var uname = u.MainUsername ?? string.Empty;
                if (!string.IsNullOrEmpty(filter)
                    && fullName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0
                    && uname.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var item = new ContactItem
                {
                    User = u,
                    UserId = u.id,
                    FullName = fullName,
                    StatusText = PeerUiHelper.FormatUserStatus(u),
                    Username = !string.IsNullOrEmpty(uname) ? "@" + uname : string.Empty,
                    IsOnline = PeerUiHelper.IsOnline(u),
                    IsVerified = PeerUiHelper.IsVerified(u),
                    Initials = PeerUiHelper.GetInitials(fullName),
                    AvatarBrush = PeerUiHelper.GetAvatarBrush(u.id),
                    PhotoId = PeerUiHelper.GetPhotoId(u)
                };
                _contacts.Add(item);
                LoadContactAvatarAsync(item);
            }

            EmptyContactsText.Visibility = _contacts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ContactFilterBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyContactsFilter();
        }

        private void DialogsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as DialogItem;
            if (item == null || item.Peer == null) return;
            TelegramAppService.Instance.SelectedPeer = item.Peer;
            TelegramAppService.Instance.SelectedWith = item.With;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private void ContactsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as ContactItem;
            if (item == null || item.User == null) return;
            TelegramAppService.Instance.SelectedPeer = new PeerUser { user_id = item.User.ID };
            TelegramAppService.Instance.SelectedWith = item.User;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private void DialogRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
                ShowDialogContextMenu(sender as FrameworkElement);
        }

        private void DialogRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            ShowDialogContextMenu(sender as FrameworkElement);
        }

        private void ShowDialogContextMenu(FrameworkElement anchor)
        {
            var item = anchor != null ? anchor.DataContext as DialogItem : null;
            if (item == null) return;

            var menu = new MenuFlyout();
            var openItem = new MenuFlyoutItem { Text = "Open chat" };
            openItem.Click += (s, a) =>
            {
                TelegramAppService.Instance.SelectedPeer = item.Peer;
                TelegramAppService.Instance.SelectedWith = item.With;
                Frame.Navigate(typeof(DialogDetailsView));
            };
            menu.Items.Add(openItem);

            var infoItem = new MenuFlyoutItem { Text = AppResources.Get("Info", "Info") };
            infoItem.Click += (s, a) =>
            {
                TelegramAppService.Instance.SelectedPeer = item.Peer;
                TelegramAppService.Instance.SelectedWith = item.With;
                Frame.Navigate(typeof(PeerDetailsView));
            };
            menu.Items.Add(infoItem);

            if (item.UnreadCount > 0 && item.RawDialog != null && item.RawDialog.top_message > 0)
            {
                var markRead = new MenuFlyoutItem { Text = "Mark as read" };
                markRead.Click += (s, a) =>
                {
                    TelegramAppService.Instance.ReadHistoryAsync(item.Peer, item.RawDialog.top_message);
                    item.RawDialog.unread_count = 0;
                    RebuildDialogsFromCache();
                };
                menu.Items.Add(markRead);
            }

            var muteItem = new MenuFlyoutItem { Text = item.IsMuted ? "Unmute notifications" : "Mute notifications" };
            muteItem.Click += async (s, a) =>
            {
                try
                {
                    await TelegramAppService.Instance.SetMutePeerAsync(item.Peer, !item.IsMuted);
                    RefreshDialogsAsync();
                }
                catch (Exception ex)
                {
                    Log.Write("Mute toggle failed: " + ex);
                }
            };
            menu.Items.Add(muteItem);

            FlyoutBase.SetAttachedFlyout(anchor, menu);
            menu.ShowAt(anchor);
        }

        private void ChatsTabButton_Click(object sender, RoutedEventArgs e)
        {
            MainPivot.SelectedIndex = 0;
        }

        private void ContactsTabButton_Click(object sender, RoutedEventArgs e)
        {
            MainPivot.SelectedIndex = 1;
        }

        private void MainPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var idx = MainPivot.SelectedIndex;
            ChatsTabButton.Foreground = new SolidColorBrush(idx == 0 ? Colors.White : Color.FromArgb(160, 255, 255, 255));
            ContactsTabButton.Foreground = new SolidColorBrush(idx == 1 ? Colors.White : Color.FromArgb(160, 255, 255, 255));
            ChatsTabIndicator.Visibility = idx == 0 ? Visibility.Visible : Visibility.Collapsed;
            ContactsTabIndicator.Visibility = idx == 1 ? Visibility.Visible : Visibility.Collapsed;
            if (idx == 1 && !_contactsLoaded)
                LoadContactsAsync();
        }

        private void SearchAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SearchView));
        }

        private void RefreshAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            if (MainPivot.SelectedIndex == 1) LoadContactsAsync();
            else RefreshDialogsAsync();
        }

        private void SettingsAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SettingsView));
        }

        private void SavedMessagesButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;
            if (selfId == 0) return;
            svc.SelectedPeer = new PeerUser { user_id = selfId };
            svc.SelectedWith = svc.CurrentUser;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private async void LogMenuButton_Click(object sender, RoutedEventArgs e)
        {
            var logs = string.Join("\n", Log.GetRecentLogs());
            if (string.IsNullOrEmpty(logs)) logs = "(no log entries yet)";
            var dlg = new ContentDialog
            {
                Title = "MTProto Log",
                Content = new TextBox { Text = logs, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 320, FontSize = 11 },
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await dlg.ShowAsync();
        }

        private async void AboutMenuButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new ContentDialog
            {
                Title = "Telegram W10M",
                Content = "Version 3.5.3.0\nPure C# UWP (MinVersion 10.0.10240.0)\nMTProto 2.0 Layer " + Layer.Version + "\nPure-C# WebP Stickers & Opus Voice Codecs",
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await dlg.ShowAsync();
        }
    }
}
