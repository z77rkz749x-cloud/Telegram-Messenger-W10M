using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using Telegram.Api.TL;
using Telegram.Logs;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;

namespace TelegramClient.UWP.Views
{
    public sealed partial class ShellView : Page
    {
        private readonly ObservableCollection<DialogItem> _dialogs = new ObservableCollection<DialogItem>();
        private readonly ObservableCollection<ContactItem> _contacts = new ObservableCollection<ContactItem>();
        private bool _loadedFromNetwork;
        private bool _contactsLoaded;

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
            AboutMenuButton.Label = AppResources.Get("AboutApp", "About");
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
        }

        private void OnConnectionStateChanged(object sender, string text)
        {
            ConnectionBannerText.Text = text ?? string.Empty;
        }

        private void OnDialogsUpdated(object sender, EventArgs e)
        {
            RebuildDialogsFromCache();
        }

        private void RebuildDialogsFromCache()
        {
            var svc = TelegramAppService.Instance;
            if (svc.CacheService == null) return;

            var cached = svc.CacheService.GetDialogs();
            var selfId = svc.CurrentUserId;

            _dialogs.Clear();
            if (cached != null)
            {
                foreach (var d in cached.OfType<TLDialog>())
                {
                    if (d.Peer == null) continue;
                    var item = BuildDialogItem(d, selfId);
                    _dialogs.Add(item);
                    LoadAvatarAsync(item);
                }
            }

            EmptyChatsText.Visibility = _dialogs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            svc.UpdateTileAndBadge();
        }

        private DialogItem BuildDialogItem(TLDialog d, int selfId)
        {
            bool isSaved = d.Peer is TLPeerUser && d.Peer.Id.Value == selfId;
            var title = PeerUiHelper.GetTitle(d.With, selfId);
            var msg = d.TopMessage;
            var mc = msg as TLMessageCommon;

            string senderPrefix = string.Empty;
            if (mc != null)
            {
                if (mc.Out != null && mc.Out.Value && !isSaved)
                {
                    senderPrefix = "You:";
                }
                else if (d.Peer is TLPeerChat && mc.From is TLUserBase u)
                {
                    var fn = !string.IsNullOrEmpty(u.ShortName) ? u.ShortName : u.FullName;
                    if (!string.IsNullOrEmpty(fn)) senderPrefix = fn + ":";
                }
            }

            string statusGlyph = string.Empty;
            if (mc != null && mc.Out != null && mc.Out.Value && !(msg is TLMessageService))
            {
                if (mc.Status == MessageStatus.Sending) statusGlyph = "\u23F0";
                else if (mc.Status == MessageStatus.Failed) statusGlyph = "!";
                else statusGlyph = (mc.Unread != null && mc.Unread.Value) ? "\u2713" : "\u2713\u2713";
            }

            bool isMuted = false;
            var ns = d.NotifySettings as TLPeerNotifySettings48;
            if (ns != null && ns.MuteUntil != null && ns.MuteUntil.Value > 0)
            {
                isMuted = true;
            }

            var preview = PeerUiHelper.FormatMessagePreview(msg);
            var timeText = mc != null && mc.Date != null ? PeerUiHelper.FormatShortTime(mc.Date.Value) : string.Empty;

            return new DialogItem
            {
                RawDialog = d,
                Peer = d.Peer,
                With = d.With,
                Title = title,
                SenderPrefix = senderPrefix,
                Preview = preview,
                TimeText = timeText,
                UnreadCount = d.UnreadCount != null ? d.UnreadCount.Value : 0,
                IsMuted = isMuted,
                IsPinned = d.IsPinned,
                StatusGlyph = statusGlyph,
                Initials = PeerUiHelper.GetInitials(title, isSaved),
                AvatarBrush = PeerUiHelper.GetAvatarBrush(d.Peer.Id.Value, isSaved),
                PhotoLocation = PeerUiHelper.GetSmallPhoto(d.With)
            };
        }

        private async void LoadAvatarAsync(DialogItem item)
        {
            if (item == null || item.PhotoLocation == null) return;
            var bmp = await TelegramAppService.Instance.LoadPhotoAsync(item.PhotoLocation);
            if (bmp != null)
            {
                item.AvatarImage = bmp;
            }
        }

        private async void LoadContactAvatarAsync(ContactItem item)
        {
            if (item == null || item.PhotoLocation == null) return;
            var bmp = await TelegramAppService.Instance.LoadPhotoAsync(item.PhotoLocation);
            if (bmp != null)
            {
                item.AvatarImage = bmp;
            }
        }

        private async void RefreshDialogsAsync()
        {
            var svc = TelegramAppService.Instance;
            LoadingBar.Visibility = Visibility.Visible;
            ConnectionBannerText.Text = AppResources.Get("Updating", "Updating...");
            try
            {
                var result = await svc.GetDialogsAsync(0, 0, 50);
                if (result != null)
                {
                    var tcsSync = new TaskCompletionSource<bool>();
                    svc.CacheService.SyncDialogs(System.Diagnostics.Stopwatch.StartNew(), result, _ => tcsSync.TrySetResult(true));
                    await tcsSync.Task;
                }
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

        private async void LoadContactsAsync()
        {
            var svc = TelegramAppService.Instance;
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                var cached = svc.CacheService.GetContacts();
                PopulateContacts(cached);

                var remote = await svc.GetContactsAsync();
                if (remote != null)
                {
                    var tcsSync = new TaskCompletionSource<bool>();
                    svc.CacheService.SyncContacts(remote, _ => tcsSync.TrySetResult(true));
                    await tcsSync.Task;
                    PopulateContacts(svc.CacheService.GetContacts());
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

        private void PopulateContacts(System.Collections.Generic.List<TLUserBase> users)
        {
            var selfId = TelegramAppService.Instance.CurrentUserId;
            _contacts.Clear();
            if (users != null)
            {
                foreach (var u in users.Where(x => x != null && x.Index != selfId && !x.IsDeleted).OrderBy(x => x.FullName))
                {
                    var item = new ContactItem
                    {
                        User = u,
                        UserId = u.Index,
                        FullName = u.FullName,
                        StatusText = PeerUiHelper.FormatUserStatus(u),
                        Username = u is IUserName un && un.UserName != null ? "@" + un.UserName : string.Empty,
                        Initials = PeerUiHelper.GetInitials(u.FullName),
                        AvatarBrush = PeerUiHelper.GetAvatarBrush(u.Index),
                        PhotoLocation = PeerUiHelper.GetSmallPhoto(u)
                    };
                    _contacts.Add(item);
                    LoadContactAvatarAsync(item);
                }
            }
            EmptyContactsText.Visibility = _contacts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
            TelegramAppService.Instance.SelectedPeer = new TLPeerUser { Id = item.User.Id };
            TelegramAppService.Instance.SelectedWith = item.User;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private void DialogRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                ShowDialogContextMenu(sender as FrameworkElement);
            }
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

            if (item.UnreadCount > 0 && item.RawDialog != null && item.RawDialog.TopMessageId != null)
            {
                var markRead = new MenuFlyoutItem { Text = "Mark as read" };
                markRead.Click += (s, a) =>
                {
                    TelegramAppService.Instance.ReadHistoryAsync(item.Peer, item.RawDialog.TopMessageId.Value);
                    item.RawDialog.UnreadCount = new TLInt(0);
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
            if (idx == 1 && !_contactsLoaded)
            {
                LoadContactsAsync();
            }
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
                Content = "Version 3.5.0.0\nPure C# UWP (MinVersion 10.0.10240.0)\nOriginal Telegram.Api Layer 85 + Compiled XAML UI",
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await dlg.ShowAsync();
        }
    }
}
