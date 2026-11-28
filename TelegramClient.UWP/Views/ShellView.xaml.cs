using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Controls.Primitives;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Animation;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class ShellView : Page
    {
        private readonly ObservableCollection<FolderTabItem> _folderTabs = new ObservableCollection<FolderTabItem>();
        private readonly ObservableCollection<DialogItem> _dialogs = new ObservableCollection<DialogItem>();
        private readonly ObservableCollection<NewsFeedItem> _newsFeed = new ObservableCollection<NewsFeedItem>();
        private readonly ObservableCollection<ContactItem> _contacts = new ObservableCollection<ContactItem>();
        private readonly Dictionary<string, DialogItem> _dialogIndex = new Dictionary<string, DialogItem>();
        private readonly Dictionary<string, DispatcherTimer> _typingTimers = new Dictionary<string, DispatcherTimer>();

        private List<User> _allContacts = new List<User>();
        private IList<Authorization> _unconfirmedAuths = new List<Authorization>();
        private readonly List<int> _currentPivotFilterIds = new List<int>();
        private int _loginAlertIndex;
        private int _activeFilterId; // 0 = All chats, otherwise folder id
        private bool _showingNewsFeed;
        private bool _showingContacts;
        private bool _viewingArchive;
        private bool _loadedFromNetwork;
        private bool _loadingMoreDialogs;
        private bool _contactsLoaded;
        private bool _newsFeedLoadedOnce;
        private bool _loadingFeed;
        private bool _feedUnmutedOnly;
        private int _feedMode; // 0 = All, 1 = Unmuted, 2 = Recommended
        private string _feedSearchQuery = string.Empty;
        private bool _resumeDismissed;
        private bool _newsFeedHasMore = true;
        private bool _suppressPivotSync;
        private ScrollViewer _dialogsScrollViewer;
        private ScrollViewer _newsFeedScrollViewer;
        private DispatcherTimer _dialogsDebounceTimer;
        private List<(Photo photo, ImageSource preview)> _feedViewerPhotos = new List<(Photo, ImageSource)>();
        private int _feedViewerPhotoIndex = -1;
        private int _lastLocEpoch = -1;
        private int _lastAccountEpoch = -1;
        private string _lastFilterSignature;
        private bool _isWideLayout;

        public ShellView()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            FolderTabsControl.ItemsSource = _folderTabs;
            DialogsListView.ItemsSource = _dialogs;
            NewsFeedListView.ItemsSource = _newsFeed;
            ContactsListView.ItemsSource = _contacts;
            LoadLocalizedLabels();
            Loc.MarkTreeUpToDate(this);
            _lastLocEpoch = Loc.CurrentCultureEpoch;
            RebuildFolderTabs();
        }

        private void LoadLocalizedLabels()
        {
            if (_lastLocEpoch == Loc.CurrentCultureEpoch) return;
            _lastLocEpoch = Loc.CurrentCultureEpoch;
            Loc.RefreshTree(this);
            RefreshThemeMenuLabel();
            RefreshSortContactsLabel();
        }

        private void RefreshSortContactsLabel()
        {
            if (SortContactsButton == null) return;
            SortContactsButton.Content = TelegramAppService.Instance.ContactSortByOnline
                ? AppResources.Get("SortByOnline", "Sort: Online")
                : AppResources.Get("SortByName", "Sort: Name");
        }

        private bool IsCurrentlyDarkTheme()
        {
            if (Window.Current?.Content is FrameworkElement root && root.RequestedTheme != ElementTheme.Default)
                return root.RequestedTheme == ElementTheme.Dark;
            return Application.Current.RequestedTheme == ApplicationTheme.Dark;
        }

        private void RefreshThemeMenuLabel()
        {
            ThemeToggleMenuButton.Label = IsCurrentlyDarkTheme()
                ? AppResources.Get("LightTheme", "Light theme")
                : AppResources.Get("DarkTheme", "Dark Theme");
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = () =>
            {
                if (FeedPhotoOverlay.Visibility == Visibility.Visible)
                {
                    FeedPhotoOverlay.Visibility = Visibility.Collapsed;
                    return true;
                }
                if (_viewingArchive)
                {
                    _viewingArchive = false;
                    SyncDialogsInPlace();
                    return true;
                }
                if (_activeFilterId != 0 || _showingNewsFeed || _showingContacts)
                {
                    SelectChatFolderTab(0);
                    return true;
                }
                return false;
            };
            App.UpdateBackButtonVisibility(Frame);
            LoadLocalizedLabels();

            var svc = TelegramAppService.Instance;
            if (_lastAccountEpoch != svc.AccountEpoch)
            {
                _lastAccountEpoch = svc.AccountEpoch;
                _loadedFromNetwork = false;
                _contactsLoaded = false;
                _newsFeedLoadedOnce = false;
                _activeFilterId = 0;
                _showingNewsFeed = false;
                _showingContacts = false;
                _viewingArchive = false;
                _lastFilterSignature = null;
                _dialogs.Clear();
                _dialogIndex.Clear();
                _contacts.Clear();
                _newsFeed.Clear();
            }
            if (svc.IsAuthorized)
                _ = App.RegisterBackgroundTasksAsync();
            svc.ConnectionStateChanged += OnConnectionStateChanged;
            svc.DialogsUpdated += OnDialogsUpdated;
            svc.UserStatusUpdated += OnUserStatusUpdated;
            svc.AuthorizationsUpdated += OnAuthorizationsUpdated;
            svc.DialogFiltersUpdated += OnDialogFiltersUpdated;
            svc.TypingStatusChanged += OnTypingStatusChanged;
            svc.NewsFeedUpdated += OnNewsFeedUpdated;
            svc.PasscodeStateChanged += OnPasscodeStateChanged;
            svc.AccountSwitched += OnAccountSwitched;
            NetworkQualityMonitor.Instance.StateChanged += RefreshNetworkBanner;
            NetworkQualityMonitor.Instance.Start();
            RefreshNetworkBanner();
            RefreshResumeLastChatStrip();
            if (svc.PowerSavingAnimations)
                Controls.AnimatedStickerControl.PauseAll();
            else
                Controls.AnimatedStickerControl.ResumeAll();
            try
            {
                if (Window.Current != null)
                {
                    Window.Current.VisibilityChanged -= OnShellWindowVisibilityChanged;
                    Window.Current.VisibilityChanged += OnShellWindowVisibilityChanged;
                }
                if (Window.Current?.CoreWindow != null)
                    Window.Current.CoreWindow.KeyDown += OnShellCoreWindowKeyDown;
            }
            catch { }

            LockAppButton.Visibility = svc.HasPasscode ? Visibility.Visible : Visibility.Collapsed;
            ConnectionBannerText.Text = svc.ConnectionStateText ?? string.Empty;

            RebuildFolderTabs();
            SyncDialogsInPlace();
            RefreshLoginAlertBanner();
            PrewarmPivotCachesAsync();
            UpdateAdaptiveLayout(AdaptiveWorkspaceGrid != null ? AdaptiveWorkspaceGrid.ActualWidth : 0);

            if (!_loadedFromNetwork)
            {
                _loadedFromNetwork = true;
                RefreshAllSilentAsync();
            }
            else
            {
                _ = System.Threading.Tasks.Task.Run(async () =>
                {
                    try { await svc.RefreshAuthorizationsAsync().ConfigureAwait(false); } catch { }
                });
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            App.ActivePageBackHandler = null;
            var svc = TelegramAppService.Instance;
            svc.ConnectionStateChanged -= OnConnectionStateChanged;
            svc.DialogsUpdated -= OnDialogsUpdated;
            svc.UserStatusUpdated -= OnUserStatusUpdated;
            svc.AuthorizationsUpdated -= OnAuthorizationsUpdated;
            svc.DialogFiltersUpdated -= OnDialogFiltersUpdated;
            svc.TypingStatusChanged -= OnTypingStatusChanged;
            svc.NewsFeedUpdated -= OnNewsFeedUpdated;
            svc.PasscodeStateChanged -= OnPasscodeStateChanged;
            svc.AccountSwitched -= OnAccountSwitched;
            NetworkQualityMonitor.Instance.StateChanged -= RefreshNetworkBanner;
            try
            {
                if (Window.Current != null)
                    Window.Current.VisibilityChanged -= OnShellWindowVisibilityChanged;
                if (Window.Current?.CoreWindow != null)
                    Window.Current.CoreWindow.KeyDown -= OnShellCoreWindowKeyDown;
            }
            catch { }
            Controls.AnimatedStickerControl.PauseAll();
            FeedPhotoOverlay.Visibility = Visibility.Collapsed;
            _dialogsDebounceTimer?.Stop();
        }

        private void OnShellWindowVisibilityChanged(object sender, Windows.UI.Core.VisibilityChangedEventArgs e)
        {
            if (e != null && !e.Visible)
                Controls.AnimatedStickerControl.PauseAll();
            else if (!TelegramAppService.Instance.PowerSavingAnimations)
                Controls.AnimatedStickerControl.ResumeAll();
        }

        private void RefreshNetworkBanner()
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

        private void RefreshResumeLastChatStrip()
        {
            if (ResumeLastChatStrip == null) return;
            var svc = TelegramAppService.Instance;
            if (_resumeDismissed || _isWideLayout || !svc.ResumeWhereLeftOff || string.IsNullOrEmpty(svc.LastOpenPeerKey))
            {
                ResumeLastChatStrip.Visibility = Visibility.Collapsed;
                return;
            }
            var peer = svc.ParsePeerKey(svc.LastOpenPeerKey);
            if (peer == null)
            {
                ResumeLastChatStrip.Visibility = Visibility.Collapsed;
                return;
            }
            var obj = svc.GetPeerObject(peer);
            string title = obj != null ? PeerUiHelper.GetTitle(obj, svc.CurrentUserId) : AppResources.Get("LastChatFallback", "Last chat");
            ResumeLastChatText.Text = AppResources.Format("ResumeChatFmt", "Resume: {0}", title);
            ResumeLastChatStrip.Visibility = Visibility.Visible;
        }

        private void ResumeLastChatStrip_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (string.IsNullOrEmpty(svc.LastOpenPeerKey)) return;
            var peer = svc.ParsePeerKey(svc.LastOpenPeerKey);
            if (peer == null) return;
            svc.SelectedPeer = peer;
            svc.SelectedWith = svc.GetPeerObject(peer);
            ResumeLastChatStrip.Visibility = Visibility.Collapsed;
            OpenSelectedDialog();
        }

        private void DismissResumeStripButton_Click(object sender, RoutedEventArgs e)
        {
            _resumeDismissed = true;
            TelegramAppService.Instance.LastOpenPeerKey = string.Empty;
            if (ResumeLastChatStrip != null)
                ResumeLastChatStrip.Visibility = Visibility.Collapsed;
        }

        private void MainPivot_Loaded(object sender, RoutedEventArgs e)
        {
            CollapsePivotChrome(MainPivot);
        }

        private static void CollapsePivotChrome(DependencyObject root)
        {
            if (root == null) return;
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement fe)
                {
                    if (fe.Name == "HeaderClipper"
                        || fe.Name == "TitleContentControl"
                        || fe.Name == "LeftHeaderPresenter"
                        || fe.Name == "RightHeaderPresenter"
                        || fe.Name == "PreviousButton"
                        || fe.Name == "NextButton"
                        || fe.Name == "Header"
                        || fe.Name == "StaticHeader")
                    {
                        fe.Height = 0;
                        fe.MinHeight = 0;
                        fe.MaxHeight = 0;
                        fe.Margin = new Thickness(0);
                        fe.Opacity = 0;
                        fe.IsHitTestVisible = false;
                        fe.Visibility = Visibility.Collapsed;
                        if (fe is Control ctrl)
                            ctrl.Padding = new Thickness(0);
                        if (VisualTreeHelper.GetParent(fe) is Grid pg && pg.RowDefinitions.Count >= 2 && Grid.GetRow(fe) == 0)
                        {
                            pg.RowDefinitions[0].Height = new GridLength(0);
                            pg.RowDefinitions[0].MinHeight = 0;
                            pg.RowDefinitions[0].MaxHeight = 0;
                        }
                        continue;
                    }
                }
                CollapsePivotChrome(child);
            }
        }

        private void DialogsListView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_dialogsScrollViewer != null) return;
            _dialogsScrollViewer = FindDescendant<ScrollViewer>(DialogsListView);
            if (_dialogsScrollViewer != null)
                _dialogsScrollViewer.ViewChanged += DialogsScrollViewer_ViewChanged;
        }

        private static T FindDescendant<T>(DependencyObject parent) where T : DependencyObject
        {
            if (parent == null) return null;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var found = FindDescendant<T>(child);
                if (found != null) return found;
            }
            return null;
        }

        private void DialogsScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_dialogsScrollViewer == null || _loadingMoreDialogs || _viewingArchive || _activeFilterId != 0) return;
            if (_dialogsScrollViewer.ScrollableHeight > 0 &&
                _dialogsScrollViewer.VerticalOffset >= _dialogsScrollViewer.ScrollableHeight - 240)
            {
                LoadMoreDialogsAsync();
            }
        }

        private void OnConnectionStateChanged(object sender, string text)
        {
            ConnectionBannerText.Text = text ?? string.Empty;
        }

        private void OnDialogsUpdated(object sender, EventArgs e)
        {
            if (_dialogsDebounceTimer == null)
            {
                _dialogsDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
                _dialogsDebounceTimer.Tick += (s, a) =>
                {
                    _dialogsDebounceTimer.Stop();
                    SyncDialogsInPlace();
                    UpdateFolderTabBadges();
                };
            }
            _dialogsDebounceTimer.Stop();
            _dialogsDebounceTimer.Start();
        }

        private void OnDialogFiltersUpdated(object sender, EventArgs e)
        {
            RebuildFolderTabs();
            SyncDialogsInPlace();
        }

        private void OnAuthorizationsUpdated(object sender, EventArgs e)
        {
            RefreshLoginAlertBanner();
        }

        private void OnTypingStatusChanged(object sender, (string peerKey, string text) args)
        {
            if (string.IsNullOrEmpty(args.peerKey)) return;
            if (_dialogIndex.TryGetValue(args.peerKey, out var item))
            {
                item.TypingText = args.text ?? string.Empty;
                if (_typingTimers.TryGetValue(args.peerKey, out var t))
                    t.Stop();

                if (!string.IsNullOrEmpty(args.text))
                {
                    if (t == null)
                    {
                        t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5.5) };
                        var keyCopy = args.peerKey;
                        t.Tick += (s, a) =>
                        {
                            t.Stop();
                            if (_dialogIndex.TryGetValue(keyCopy, out var di))
                                di.TypingText = string.Empty;
                        };
                        _typingTimers[args.peerKey] = t;
                    }
                    t.Start();
                }
            }
        }

        private void ThemeToggleMenuButton_Click(object sender, RoutedEventArgs e)
        {
            bool nextDark = !IsCurrentlyDarkTheme();
            TelegramAppService.Instance.AppThemePreference = nextDark ? "Dark" : "Light";
            if (Window.Current?.Content is FrameworkElement root)
                root.RequestedTheme = nextDark ? ElementTheme.Dark : ElementTheme.Light;
            RefreshThemeMenuLabel();
            foreach (var d in _dialogs) d.IsPinned = d.IsPinned;
            _dialogIndex.Clear();
            _dialogs.Clear();
            foreach (var t in _folderTabs)
                t.FolderDialogs.Clear();
            SyncDialogsInPlace();
        }

        // --- Folder Tabs (All + Custom Folders + Contacts) ---

        private void RebuildFolderTabs()
        {
            var filters = TelegramAppService.Instance.GetCachedDialogFilters();
            bool isContactsActive = _showingContacts;
            bool isFeedActive = _showingNewsFeed;

            var parsedFilters = new List<(int id, DialogFilterBase f, string title)>();
            foreach (var f in filters)
            {
                int id = 0;
                string title = null;
                if (f is DialogFilter df)
                {
                    id = df.id;
                    title = df.title?.text;
                }
                else if (f is DialogFilterChatlist dc)
                {
                    id = dc.id;
                    title = dc.title?.text;
                }
                if (id == 0 || string.IsNullOrWhiteSpace(title)) continue;
                parsedFilters.Add((id, f, title.Trim().ToUpper()));
            }

            var newIds = parsedFilters.Select(x => x.id).ToList();
            string filterSig = Loc.CurrentCultureEpoch.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "|" + string.Join(",", parsedFilters.Select(p => p.id + ":" + p.title));
            if (_lastFilterSignature == filterSig && _folderTabs.Count == parsedFilters.Count + 3 && newIds.SequenceEqual(_currentPivotFilterIds))
            {
                UpdateFolderTabSelection();
                UpdateFolderTabBadges();
                return;
            }
            _lastFilterSignature = filterSig;

            if (_folderTabs.Count == parsedFilters.Count + 3 && newIds.SequenceEqual(_currentPivotFilterIds))
            {
                _folderTabs[0].Title = AppResources.Get("Dialogs", "Chats").ToUpper();
                _folderTabs[0].IsSelected = !isContactsActive && !isFeedActive && _activeFilterId == 0;
                for (int i = 0; i < parsedFilters.Count; i++)
                {
                    var tab = _folderTabs[i + 1];
                    tab.Filter = parsedFilters[i].f;
                    tab.Title = parsedFilters[i].title;
                    tab.IsSelected = !isContactsActive && !isFeedActive && _activeFilterId == parsedFilters[i].id;
                }
                _folderTabs[_folderTabs.Count - 2].Title = AppResources.Get("NewsFeedUpper", "FEED").ToUpper();
                _folderTabs[_folderTabs.Count - 2].IsSelected = isFeedActive;
                _folderTabs[_folderTabs.Count - 1].Title = AppResources.Get("Contacts", "Contacts").ToUpper();
                _folderTabs[_folderTabs.Count - 1].IsSelected = isContactsActive;
                UpdateFolderTabBadges();
                return;
            }

            var oldTabsById = new Dictionary<int, FolderTabItem>();
            foreach (var t in _folderTabs)
            {
                if (!t.IsAllChats && !t.IsNewsFeed && !t.IsContacts)
                    oldTabsById[t.FilterId] = t;
            }

            _folderTabs.Clear();
            _folderTabs.Add(new FolderTabItem
            {
                FilterId = 0,
                IsAllChats = true,
                Title = AppResources.Get("Dialogs", "Chats").ToUpper(),
                IsSelected = !isContactsActive && !isFeedActive && _activeFilterId == 0
            });

            var newFilterTabs = new List<FolderTabItem>();
            foreach (var pf in parsedFilters)
            {
                var folderTab = new FolderTabItem
                {
                    FilterId = pf.id,
                    Filter = pf.f,
                    Title = pf.title,
                    IsSelected = !isContactsActive && !isFeedActive && _activeFilterId == pf.id
                };
                if (oldTabsById.TryGetValue(pf.id, out var existingTab))
                {
                    foreach (var dItem in existingTab.FolderDialogs)
                        folderTab.FolderDialogs.Add(dItem);
                }
                _folderTabs.Add(folderTab);
                newFilterTabs.Add(folderTab);
            }

            _folderTabs.Add(new FolderTabItem
            {
                FilterId = -100,
                IsNewsFeed = true,
                Title = AppResources.Get("NewsFeedUpper", "FEED").ToUpper(),
                IsSelected = isFeedActive
            });

            _folderTabs.Add(new FolderTabItem
            {
                IsContacts = true,
                Title = AppResources.Get("Contacts", "Contacts").ToUpper(),
                IsSelected = isContactsActive
            });

            if (!newIds.SequenceEqual(_currentPivotFilterIds))
            {
                _currentPivotFilterIds.Clear();
                _currentPivotFilterIds.AddRange(newIds);
                RebuildCustomPivotItems(newFilterTabs);
            }

            UpdateFolderTabBadges();
        }

        private void RebuildCustomPivotItems(List<FolderTabItem> folderTabs)
        {
            if (MainPivot == null || ChatsPivotItem == null || NewsFeedPivotItem == null || ContactsPivotItem == null) return;
            _suppressPivotSync = true;
            try
            {
                for (int i = MainPivot.Items.Count - 1; i >= 0; i--)
                {
                    var pItem = MainPivot.Items[i] as PivotItem;
                    if (pItem != ChatsPivotItem && pItem != NewsFeedPivotItem && pItem != ContactsPivotItem)
                        MainPivot.Items.RemoveAt(i);
                }

                int insertIdx = 1;
                var template = Resources["DialogItemTemplate"] as DataTemplate;
                var containerStyle = Resources["DialogListItemContainerStyle"] as Style;
                foreach (var tab in folderTabs)
                {
                    var lv = new ListView
                    {
                        ItemsSource = tab.FolderDialogs,
                        ItemTemplate = template,
                        ItemContainerStyle = containerStyle,
                        ItemsPanel = DialogsListView?.ItemsPanel,
                        ItemContainerTransitions = new TransitionCollection(),
                        IsItemClickEnabled = true,
                        SelectionMode = ListViewSelectionMode.None,
                        ShowsScrollingPlaceholders = false
                    };
                    lv.ItemClick += DialogsListView_ItemClick;

                    var pi = new PivotItem
                    {
                        Margin = new Thickness(0),
                        Tag = tab.FilterId,
                        Content = lv
                    };
                    MainPivot.Items.Insert(insertIdx++, pi);
                }

                SelectPivotForCurrentState();
            }
            finally
            {
                _suppressPivotSync = false;
            }
        }

        private void SelectPivotForCurrentState()
        {
            if (MainPivot == null) return;
            if (_showingContacts)
            {
                if (MainPivot.SelectedItem != ContactsPivotItem)
                    MainPivot.SelectedItem = ContactsPivotItem;
                return;
            }
            if (_showingNewsFeed)
            {
                if (MainPivot.SelectedItem != NewsFeedPivotItem)
                    MainPivot.SelectedItem = NewsFeedPivotItem;
                return;
            }
            if (_activeFilterId != 0)
            {
                foreach (var obj in MainPivot.Items)
                {
                    if (obj is PivotItem pi && pi.Tag is int fid && fid == _activeFilterId)
                    {
                        if (MainPivot.SelectedItem != pi)
                            MainPivot.SelectedItem = pi;
                        return;
                    }
                }
            }
            if (MainPivot.SelectedItem != ChatsPivotItem)
                MainPivot.SelectedItem = ChatsPivotItem;
        }

        private void UpdateFolderTabBadges()
        {
            var svc = TelegramAppService.Instance;
            var all = svc.GetCachedDialogs();
            foreach (var tab in _folderTabs)
            {
                if (tab.IsContacts || tab.IsNewsFeed) continue;
                int unreadChats = 0;
                foreach (var d in all)
                {
                    if (d?.peer == null || d.unread_count <= 0) continue;
                    if (tab.IsAllChats)
                    {
                        if (d.folder_id == 0) unreadChats++;
                    }
                    else if (tab.Filter != null && svc.MatchesDialogFilter(d, tab.Filter))
                    {
                        unreadChats++;
                    }
                }
                tab.UnreadBadge = tab.IsAllChats ? 0 : unreadChats;
            }
        }

        private void FolderTab_Click(object sender, RoutedEventArgs e)
        {
            var tab = (sender as FrameworkElement)?.DataContext as FolderTabItem;
            if (tab == null) return;

            int idx = _folderTabs.IndexOf(tab);
            if (idx >= 0 && MainPivot != null && idx < MainPivot.Items.Count)
            {
                MainPivot.SelectedIndex = idx;
                return;
            }

            if (tab.IsContacts)
            {
                _showingContacts = true;
                _showingNewsFeed = false;
                UpdateFolderTabSelection();
                if (!_contactsLoaded)
                    LoadContactsAsync();
                return;
            }

            if (tab.IsNewsFeed)
            {
                _showingNewsFeed = true;
                _showingContacts = false;
                UpdateFolderTabSelection();
                LoadNewsFeedAsync(forceNetwork: !_newsFeedLoadedOnce);
                return;
            }

            SelectChatFolderTab(tab.FilterId);
        }

        private void SelectChatFolderTab(int filterId)
        {
            _activeFilterId = filterId;
            _viewingArchive = false;
            _showingNewsFeed = false;
            _showingContacts = false;
            SelectPivotForCurrentState();
            UpdateFolderTabSelection(scrollTabIntoView: true);
            SyncDialogsInPlace();
        }

        private async void PrewarmPivotCachesAsync()
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(420);
                var svc = TelegramAppService.Instance;
                if (_newsFeed.Count == 0)
                {
                    var cachedFeed = svc.CollectCachedNewsFeed(_feedUnmutedOnly);
                    if (cachedFeed != null && cachedFeed.Count > 0)
                        PopulateNewsFeed(cachedFeed);
                }
                if (_contacts.Count == 0)
                {
                    var cachedContacts = svc.GetCachedContacts();
                    if (cachedContacts != null && cachedContacts.Count > 0)
                    {
                        _allContacts = cachedContacts.ToList();
                        ApplyContactsFilter();
                    }
                }
            }
            catch { }
        }

        private async void MainPivot_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressPivotSync || MainPivot == null) return;
            var selected = MainPivot.SelectedItem as PivotItem;
            if (selected == null) return;

            if (selected == ContactsPivotItem)
            {
                _showingContacts = true;
                _showingNewsFeed = false;
                UpdateFolderTabSelection(scrollTabIntoView: true);
                if (!_contactsLoaded)
                {
                    await System.Threading.Tasks.Task.Delay(140);
                    if (_showingContacts && !_contactsLoaded)
                        LoadContactsAsync();
                }
            }
            else if (selected == NewsFeedPivotItem)
            {
                _showingNewsFeed = true;
                _showingContacts = false;
                UpdateFolderTabSelection(scrollTabIntoView: true);
                if (_newsFeed.Count == 0)
                {
                    var cached = TelegramAppService.Instance.CollectCachedNewsFeed(_feedUnmutedOnly);
                    if (cached != null && cached.Count > 0)
                        PopulateNewsFeed(cached);
                }
                if (!_newsFeedLoadedOnce)
                {
                    await System.Threading.Tasks.Task.Delay(160);
                    if (_showingNewsFeed && !_newsFeedLoadedOnce)
                        LoadNewsFeedAsync(forceNetwork: true);
                }
            }
            else if (selected == ChatsPivotItem)
            {
                _showingContacts = false;
                _showingNewsFeed = false;
                _activeFilterId = 0;
                UpdateFolderTabSelection(scrollTabIntoView: true);
                if (_dialogs.Count == 0 || _viewingArchive)
                    SyncDialogsInPlace();
            }
            else if (selected.Tag is int fid)
            {
                _showingContacts = false;
                _showingNewsFeed = false;
                _activeFilterId = fid;
                _viewingArchive = false;
                UpdateFolderTabSelection(scrollTabIntoView: true);
            }
        }

        private void UpdateFolderTabSelection(bool scrollTabIntoView = false)
        {
            bool isContacts = _showingContacts;
            bool isFeed = _showingNewsFeed;
            int selectedIdx = -1;
            for (int i = 0; i < _folderTabs.Count; i++)
            {
                var t = _folderTabs[i];
                bool sel = isContacts ? t.IsContacts : (isFeed ? t.IsNewsFeed : (!t.IsContacts && !t.IsNewsFeed && t.FilterId == _activeFilterId));
                t.IsSelected = sel;
                if (sel) selectedIdx = i;
            }
            if (scrollTabIntoView && selectedIdx >= 0 && FolderTabsScrollViewer != null && FolderTabsScrollViewer.ScrollableWidth > 0)
            {
                double ratio = _folderTabs.Count > 1 ? (double)selectedIdx / (_folderTabs.Count - 1) : 0;
                FolderTabsScrollViewer.ChangeView(ratio * FolderTabsScrollViewer.ScrollableWidth, null, null);
            }
        }

        // --- Unconfirmed Login Security Banner (1/N) ---

        private void RefreshLoginAlertBanner()
        {
            _unconfirmedAuths = TelegramAppService.Instance.GetUnconfirmedAuthorizations();
            if (_unconfirmedAuths == null || _unconfirmedAuths.Count == 0)
            {
                LoginAlertBanner.Visibility = Visibility.Collapsed;
                _loginAlertIndex = 0;
                return;
            }

            if (_loginAlertIndex >= _unconfirmedAuths.Count)
                _loginAlertIndex = _unconfirmedAuths.Count - 1;
            if (_loginAlertIndex < 0)
                _loginAlertIndex = 0;

            var auth = _unconfirmedAuths[_loginAlertIndex];
            LoginAlertCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0}/{1}", _loginAlertIndex + 1, _unconfirmedAuths.Count);
            LoginPagerPanel.Visibility = _unconfirmedAuths.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

            LoginAlertDeviceText.Text = string.Format(CultureInfo.InvariantCulture, "{0} • {1} {2}",
                string.IsNullOrWhiteSpace(auth.device_model) ? (auth.platform ?? "Unknown device") : auth.device_model,
                auth.app_name ?? "Telegram",
                auth.app_version ?? "").Trim();

            var parts = new[] { auth.country, auth.region }.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
            var geo = string.Join(", ", parts);
            if (!string.IsNullOrWhiteSpace(auth.ip))
                geo = string.IsNullOrEmpty(geo) ? auth.ip : (geo + " · " + auth.ip);

            var dt = auth.date_created != default(DateTime) ? auth.date_created : auth.date_active;
            string timeText = dt != default(DateTime)
                ? (dt.Kind == DateTimeKind.Utc ? dt.ToLocalTime() : dt).ToString("dd.MM HH:mm")
                : string.Empty;

            LoginAlertLocationText.Text = string.IsNullOrEmpty(geo) ? timeText : (string.IsNullOrEmpty(timeText) ? geo : (geo + " • " + timeText));
            LoginAlertBanner.Visibility = Visibility.Visible;
        }

        private void PrevLoginAlert_Click(object sender, RoutedEventArgs e)
        {
            if (_unconfirmedAuths.Count <= 1) return;
            _loginAlertIndex = (_loginAlertIndex - 1 + _unconfirmedAuths.Count) % _unconfirmedAuths.Count;
            RefreshLoginAlertBanner();
        }

        private void NextLoginAlert_Click(object sender, RoutedEventArgs e)
        {
            if (_unconfirmedAuths.Count <= 1) return;
            _loginAlertIndex = (_loginAlertIndex + 1) % _unconfirmedAuths.Count;
            RefreshLoginAlertBanner();
        }

        private async void ConfirmLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loginAlertIndex < 0 || _loginAlertIndex >= _unconfirmedAuths.Count) return;
            var hash = _unconfirmedAuths[_loginAlertIndex].hash;
            ConfirmLoginButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.ConfirmAuthorizationAsync(hash);
                RefreshLoginAlertBanner();
            }
            catch (Exception ex)
            {
                Log.Write("ConfirmLogin error: " + ex.Message);
                var dlg = new ContentDialog
                {
                    Title = AppResources.Get("Devices", "Devices"),
                    Content = ex.Message,
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                ConfirmLoginButton.IsEnabled = true;
            }
        }

        private async void RejectLoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loginAlertIndex < 0 || _loginAlertIndex >= _unconfirmedAuths.Count) return;
            var hash = _unconfirmedAuths[_loginAlertIndex].hash;
            RejectLoginButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.TerminateAuthorizationAsync(hash);
                RefreshLoginAlertBanner();
            }
            catch (Exception ex)
            {
                Log.Write("TerminateAuthorization error: " + ex.Message);
                var dlg = new ContentDialog
                {
                    Title = AppResources.Get("Devices", "Devices"),
                    Content = ex.Message,
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                RejectLoginButton.IsEnabled = true;
            }
        }

        private void OpenDevicesButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DevicesView));
        }

        // --- Archived Strip ---

        private void ArchivedStrip_Tapped(object sender, TappedRoutedEventArgs e)
        {
            _viewingArchive = !_viewingArchive;
            SyncDialogsInPlace();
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

        private void SyncDialogsInPlace()
        {
            var svc = TelegramAppService.Instance;
            var cached = svc.GetCachedDialogs();
            var selfId = svc.CurrentUserId;

            int archivedCount = cached.Count(d => d?.peer != null && d.folder_id == 1);
            if (_activeFilterId == 0 && archivedCount > 0)
            {
                ArchivedStrip.Visibility = Visibility.Visible;
                if (_viewingArchive)
                {
                    ArchivedGlyphText.Text = "\uE72B";
                    ArchivedLabelText.Text = AppResources.Get("BackToAllChats", "Back to all chats");
                    ArchivedCountText.Text = string.Empty;
                }
                else
                {
                    ArchivedGlyphText.Text = "\uE7B8";
                    ArchivedLabelText.Text = AppResources.Get("ArchivedChats", "Archived Chats");
                    ArchivedCountText.Text = archivedCount.ToString(CultureInfo.InvariantCulture);
                }
            }
            else
            {
                ArchivedStrip.Visibility = Visibility.Collapsed;
            }

            var mainFiltered = cached
                .Where(d => d?.peer != null && (_viewingArchive ? d.folder_id == 1 : d.folder_id == 0))
                .ToList();
            SyncFilteredDialogsInto(_dialogs, mainFiltered, selfId, svc);

            foreach (var tab in _folderTabs)
            {
                if (tab.IsAllChats || tab.IsContacts || tab.Filter == null) continue;
                var folderFiltered = cached
                    .Where(d => d?.peer != null && svc.MatchesDialogFilter(d, tab.Filter))
                    .ToList();
                SyncFilteredDialogsInto(tab.FolderDialogs, folderFiltered, selfId, svc);
            }

            var liveKeys = new HashSet<string>(cached.Where(d => d?.peer != null).Select(d => TelegramAppService.GetPeerKey(d.peer)));
            foreach (var staleKey in _dialogIndex.Keys.Where(k => !liveKeys.Contains(k)).ToList())
                _dialogIndex.Remove(staleKey);

            EmptyChatsText.Visibility = _dialogs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SyncFilteredDialogsInto(ObservableCollection<DialogItem> targetList, List<Dialog> rawList, long selfId, TelegramAppService svc)
        {
            var ordered = rawList
                .Select((d, idx) =>
                {
                    bool pinned = d.flags.HasFlag(Dialog.Flags.pinned);
                    var top = svc.GetCachedMessage(d.peer, d.top_message);
                    long ticks = top != null ? top.Date.Ticks : 0L;
                    return (d, pinned, idx, ticks);
                })
                .OrderByDescending(x => x.pinned)
                .ThenBy(x => x.pinned ? x.idx : 0)
                .ThenByDescending(x => x.pinned ? 0L : x.ticks)
                .Select(x => x.d)
                .ToList();

            var desiredKeys = new HashSet<string>(ordered.Select(d => TelegramAppService.GetPeerKey(d.peer)));

            for (int i = targetList.Count - 1; i >= 0; i--)
            {
                var existingKey = TelegramAppService.GetPeerKey(targetList[i].Peer);
                if (!desiredKeys.Contains(existingKey))
                    targetList.RemoveAt(i);
            }

            for (int targetIdx = 0; targetIdx < ordered.Count; targetIdx++)
            {
                var d = ordered[targetIdx];
                var key = TelegramAppService.GetPeerKey(d.peer);
                if (_dialogIndex.TryGetValue(key, out var item))
                {
                    UpdateDialogItemInPlace(item, d, selfId, svc);
                    int curIdx = targetList.IndexOf(item);
                    if (curIdx < 0)
                        targetList.Insert(targetIdx, item);
                    else if (curIdx != targetIdx)
                        targetList.Move(curIdx, targetIdx);
                }
                else
                {
                    item = BuildDialogItem(d, selfId, svc);
                    _dialogIndex[key] = item;
                    targetList.Insert(targetIdx, item);
                    LoadAvatarAsync(item);
                }
            }
        }

        private DialogItem BuildDialogItem(Dialog d, long selfId, TelegramAppService svc)
        {
            var item = new DialogItem
            {
                Peer = d.peer
            };
            UpdateDialogItemInPlace(item, d, selfId, svc);
            return item;
        }

        private void UpdateDialogItemInPlace(DialogItem item, Dialog d, long selfId, TelegramAppService svc)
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
                    senderPrefix = AppResources.Get("YouPrefix", "You:");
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

            string preview = svc.FormatMessagePreviewResolved(msg);

            var timeText = msg != null ? PeerUiHelper.FormatShortTime(msg.Date) : string.Empty;
            long newPhotoId = PeerUiHelper.GetPhotoId(with);
            bool photoChanged = item.PhotoId != newPhotoId;

            item.RawDialog = d;
            item.With = with;
            item.IsSavedMessages = isSaved;
            item.IsChannel = isChannel;
            item.IsGroup = isGroup;
            item.IsVerified = PeerUiHelper.IsVerified(with);
            item.AvatarBrush = PeerUiHelper.GetAvatarBrush(d.peer.ID, isSaved);
            item.Initials = PeerUiHelper.GetInitials(title, isSaved);
            item.PhotoId = newPhotoId;
            item.Title = title;
            item.SenderPrefix = senderPrefix;
            item.DraftText = svc.GetDraft(d.peer);
            item.Preview = preview;
            item.TimeText = timeText;
            item.UnreadCount = d.unread_count;
            item.IsMuted = isMuted;
            item.IsPinned = d.flags.HasFlag(Dialog.Flags.pinned);
            item.IsOnline = !isSaved && PeerUiHelper.IsOnline(with);
            item.StatusGlyph = statusGlyph;

            if (photoChanged && !isSaved && newPhotoId != 0)
                LoadAvatarAsync(item);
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

        private async void RefreshAllSilentAsync()
        {
            var svc = TelegramAppService.Instance;
            bool showBar = _dialogs.Count == 0;
            if (showBar) LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await svc.GetDialogsAsync(100);
                try { await svc.RefreshDialogFiltersAsync(); } catch { }
                try { await svc.RefreshAuthorizationsAsync(); } catch { }
                RebuildFolderTabs();
                SyncDialogsInPlace();
                RefreshLoginAlertBanner();
                svc.UpdateTileAndBadge();
            }
            catch (Exception ex)
            {
                Log.Write("ShellView.RefreshAllSilentAsync error: " + ex);
            }
            finally
            {
                if (showBar) LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void LoadMoreDialogsAsync()
        {
            if (_loadingMoreDialogs) return;
            var last = _dialogs.LastOrDefault();
            if (last?.RawDialog == null) return;

            _loadingMoreDialogs = true;
            try
            {
                var svc = TelegramAppService.Instance;
                var msg = svc.GetCachedMessage(last.Peer, last.RawDialog.top_message);
                var offsetDate = msg != null ? msg.Date : default(DateTime);
                await svc.GetDialogsPagedAsync(offsetDate, last.RawDialog.top_message, last.Peer, 60, _viewingArchive ? 1 : 0);
                SyncDialogsInPlace();
            }
            catch (Exception ex)
            {
                Log.Write("LoadMoreDialogs error: " + ex);
            }
            finally
            {
                _loadingMoreDialogs = false;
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

            bool showBar = _contacts.Count == 0;
            if (showBar) LoadingBar.Visibility = Visibility.Visible;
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
                if (showBar) LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void ApplyContactsFilter()
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;
            bool sortOnline = svc.ContactSortByOnline;
            var filter = (ContactFilterBox.Text ?? string.Empty).Trim();
            _contacts.Clear();

            IEnumerable<User> seq = _allContacts.Where(x => x != null && x.id != selfId && x.IsActive);
            seq = sortOnline
                ? seq.OrderByDescending(x => PeerUiHelper.IsOnline(x) ? 1 : 0).ThenBy(x => PeerUiHelper.GetTitle(x, selfId))
                : seq.OrderBy(x => PeerUiHelper.GetTitle(x, selfId));

            foreach (var u in seq)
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

        private async void AddContactButton_Click(object sender, RoutedEventArgs e)
        {
            var phoneBox = new TextBox { Header = AppResources.Get("PhoneNumber", "Phone number"), PlaceholderText = "+...", InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.TelephoneNumber) } }, Margin = new Thickness(0, 0, 0, 8) };
            var firstBox = new TextBox { Header = AppResources.Get("FirstName", "First name"), Margin = new Thickness(0, 0, 0, 8) };
            var lastBox = new TextBox { Header = AppResources.Get("LastName", "Last name") };
            var stack = new StackPanel();
            stack.Children.Add(phoneBox);
            stack.Children.Add(firstBox);
            stack.Children.Add(lastBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("AddContactAction", "Add Contact"),
                Content = stack,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;
            string phone = (phoneBox.Text ?? string.Empty).Trim();
            string fn = (firstBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(phone) || string.IsNullOrEmpty(fn)) return;

            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                var imported = await TelegramAppService.Instance.ImportPhoneContactAsync(phone, fn, lastBox.Text);
                LoadContactsAsync();
                if (imported == null)
                {
                    var notFoundDlg = new ContentDialog
                    {
                        Title = AppResources.Get("AddContactAction", "Add Contact"),
                        Content = new TextBlock { Text = AppResources.Get("ContactNotRegistered", "This user is not registered on Telegram or could not be found."), TextWrapping = TextWrapping.Wrap },
                        PrimaryButtonText = AppResources.Get("Ok", "OK")
                    };
                    await UiDialogHelper.ShowSafeAsync(notFoundDlg);
                }
            }
            catch (Exception ex)
            {
                Log.Write("ImportPhoneContact error: " + ex.Message);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void SortContactsButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            svc.ContactSortByOnline = !svc.ContactSortByOnline;
            RefreshSortContactsLabel();
            ApplyContactsFilter();
        }

        private void ContactRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
                ShowContactContextMenu(sender as FrameworkElement);
        }

        private void ContactRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            ShowContactContextMenu(sender as FrameworkElement);
        }

        private void ShowContactContextMenu(FrameworkElement anchor)
        {
            var item = anchor?.DataContext as ContactItem;
            if (item?.User == null) return;

            var menu = new MenuFlyout();
            var chatItem = new MenuFlyoutItem { Text = AppResources.Get("OpenChat", "Open chat") };
            chatItem.Click += (s, a) =>
            {
                TelegramAppService.Instance.SelectedPeer = new PeerUser { user_id = item.User.ID };
                TelegramAppService.Instance.SelectedWith = item.User;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
            };
            menu.Items.Add(chatItem);

            var infoItem = new MenuFlyoutItem { Text = AppResources.Get("Info", "Info") };
            infoItem.Click += (s, a) =>
            {
                TelegramAppService.Instance.SelectedPeer = new PeerUser { user_id = item.User.ID };
                TelegramAppService.Instance.SelectedWith = item.User;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(PeerDetailsView));
            };
            menu.Items.Add(infoItem);

            var delItem = new MenuFlyoutItem { Text = AppResources.Get("DeleteContactAction", "Delete Contact") };
            delItem.Click += async (s, a) =>
            {
                try
                {
                    LoadingBar.Visibility = Visibility.Visible;
                    await TelegramAppService.Instance.DeleteContactAsync(item.User);
                    _allContacts.RemoveAll(u => u.id == item.User.ID);
                    ApplyContactsFilter();
                }
                catch { }
                finally
                {
                    LoadingBar.Visibility = Visibility.Collapsed;
                }
            };
            menu.Items.Add(delItem);

            FlyoutBase.SetAttachedFlyout(anchor, menu);
            menu.ShowAt(anchor);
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
            OpenSelectedDialog();
        }

        private void ContactsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var item = e.ClickedItem as ContactItem;
            if (item == null || item.User == null) return;
            TelegramAppService.Instance.SelectedPeer = new PeerUser { user_id = item.User.ID };
            TelegramAppService.Instance.SelectedWith = item.User;
            OpenSelectedDialog();
        }

        private DateTime _lastDialogHoldUtc;

        private void DialogRow_Holding(object sender, HoldingRoutedEventArgs e)
        {
            if (e.HoldingState == Windows.UI.Input.HoldingState.Started)
            {
                e.Handled = true;
                _lastDialogHoldUtc = DateTime.UtcNow;
                ShowDialogContextMenu(sender as FrameworkElement);
            }
        }

        private void DialogRow_RightTapped(object sender, RightTappedRoutedEventArgs e)
        {
            e.Handled = true;
            if ((DateTime.UtcNow - _lastDialogHoldUtc).TotalMilliseconds < 900)
                return;
            ShowDialogContextMenu(sender as FrameworkElement);
        }

        private void ShowDialogContextMenu(FrameworkElement anchor)
        {
            var item = anchor != null ? anchor.DataContext as DialogItem : null;
            if (item == null) return;

            var menu = new MenuFlyout();
            var openItem = new MenuFlyoutItem { Text = AppResources.Get("OpenChat", "Open chat") };
            openItem.Click += (s, a) =>
            {
                TelegramAppService.Instance.SelectedPeer = item.Peer;
                TelegramAppService.Instance.SelectedWith = item.With;
                OpenSelectedDialog();
            };
            menu.Items.Add(openItem);

            var peekItem = new MenuFlyoutItem { Text = AppResources.Get("PeekChatMenu", "Просмотреть без прочтения") };
            peekItem.Click += async (s, a) => await ShowPeekChatDialogAsync(item);
            menu.Items.Add(peekItem);

            var pinItem = new MenuFlyoutItem { Text = item.IsPinned ? AppResources.Get("UnpinFromTop", "Unpin from top") : AppResources.Get("PinToTop", "Pin to top") };
            pinItem.Click += async (s, a) =>
            {
                try
                {
                    await TelegramAppService.Instance.ToggleDialogPinAsync(item.Peer, !item.IsPinned);
                    SyncDialogsInPlace();
                }
                catch (Exception ex)
                {
                    Log.Write("Pin toggle failed: " + ex.Message);
                }
            };
            menu.Items.Add(pinItem);

            if (item.UnreadCount > 0 && item.RawDialog != null && item.RawDialog.top_message > 0)
            {
                var markRead = new MenuFlyoutItem { Text = AppResources.Get("MarkAsRead", "Mark as read") };
                markRead.Click += (s, a) =>
                {
                    TelegramAppService.Instance.ReadHistoryAsync(item.Peer, item.RawDialog.top_message);
                    item.RawDialog.unread_count = 0;
                    SyncDialogsInPlace();
                };
                menu.Items.Add(markRead);
            }
            else
            {
                var markUnread = new MenuFlyoutItem { Text = AppResources.Get("MarkAsUnread", "Mark as unread") };
                markUnread.Click += async (s, a) =>
                {
                    try
                    {
                        await TelegramAppService.Instance.MarkDialogUnreadAsync(item.Peer, true);
                        SyncDialogsInPlace();
                    }
                    catch { }
                };
                menu.Items.Add(markUnread);
            }

            var muteItem = new MenuFlyoutItem { Text = item.IsMuted ? AppResources.Get("Unmute", "Unmute notifications") : AppResources.Get("MuteNotificationsLabel", "Mute notifications") };
            muteItem.Click += async (s, a) =>
            {
                try
                {
                    await TelegramAppService.Instance.SetMutePeerAsync(item.Peer, !item.IsMuted);
                    SyncDialogsInPlace();
                }
                catch (Exception ex)
                {
                    Log.Write("Mute toggle failed: " + ex);
                }
            };
            menu.Items.Add(muteItem);

            bool isArchived = item.RawDialog != null && item.RawDialog.folder_id == 1;
            var archiveItem = new MenuFlyoutItem
            {
                Text = isArchived
                    ? AppResources.Get("UnarchiveChat", "Unarchive chat")
                    : AppResources.Get("ArchiveChat", "Archive chat")
            };
            archiveItem.Click += async (s, a) =>
            {
                try
                {
                    await TelegramAppService.Instance.ToggleArchivePeerAsync(item.Peer, !isArchived);
                    SyncDialogsInPlace();
                }
                catch (Exception ex)
                {
                    Log.Write("Archive toggle failed: " + ex);
                }
            };
            menu.Items.Add(archiveItem);

            var infoItem = new MenuFlyoutItem { Text = AppResources.Get("Info", "Info") };
            infoItem.Click += (s, a) =>
            {
                TelegramAppService.Instance.SelectedPeer = item.Peer;
                TelegramAppService.Instance.SelectedWith = item.With;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(PeerDetailsView));
            };
            menu.Items.Add(infoItem);

            var pinStartItem = new MenuFlyoutItem { Text = AppResources.Get("PinToStartMenu", "Pin to Start") };
            pinStartItem.Click += async (s, a) =>
            {
                try
                {
                    await TelegramAppService.Instance.PinChatToStartScreenAsync(item.Peer, item.With);
                }
                catch (Exception ex)
                {
                    Log.Write("PinToStart failed: " + ex.Message);
                }
            };
            menu.Items.Add(pinStartItem);

            var clearItem = new MenuFlyoutItem { Text = AppResources.Get("ClearHistoryMenu", "Clear history") };
            clearItem.Click += async (s, a) =>
            {
                await ConfirmAndClearOrDeleteChatAsync(item, deleteChat: false);
            };
            menu.Items.Add(clearItem);

            string delLabel = item.With is Channel chDel
                ? (chDel.flags.HasFlag(Channel.Flags.megagroup) ? AppResources.Get("LeaveGroup", "Leave group") : AppResources.Get("LeaveChannel", "Leave channel"))
                : AppResources.Get("DeleteChatMenu", "Delete chat");
            var deleteItem = new MenuFlyoutItem { Text = delLabel };
            deleteItem.Click += async (s, a) =>
            {
                await ConfirmAndClearOrDeleteChatAsync(item, deleteChat: true);
            };
            menu.Items.Add(deleteItem);

            FlyoutBase.SetAttachedFlyout(anchor, menu);
            menu.ShowAt(anchor);
        }

        private async System.Threading.Tasks.Task ConfirmAndClearOrDeleteChatAsync(DialogItem item, bool deleteChat)
        {
            if (item?.Peer == null) return;
            var svc = TelegramAppService.Instance;
            bool isOneToOne = item.With is User u && u.id != svc.CurrentUserId && !u.IsBot;

            var panel = new StackPanel();
            panel.Children.Add(new TextBlock
            {
                Text = deleteChat
                    ? AppResources.Get("DeleteChatConfirm", "Leave or delete this chat from your list?")
                    : AppResources.Get("ClearHistoryConfirm", "Delete all messages in this chat?"),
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
                Title = deleteChat
                    ? AppResources.Get("DeleteChatMenu", "Delete chat")
                    : AppResources.Get("ClearHistoryMenu", "Clear history"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Delete", "Delete"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await TelegramClient.UWP.Utils.UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                try
                {
                    await svc.ClearOrDeleteHistoryAsync(item.Peer, deleteChat, revokeBox != null && revokeBox.IsChecked == true);
                    SyncDialogsInPlace();
                }
                catch (Exception ex)
                {
                    Log.Write("ClearOrDeleteHistoryAsync error: " + ex.Message);
                }
            }
        }

        private async System.Threading.Tasks.Task ShowPeekChatDialogAsync(DialogItem item)
        {
            if (item?.Peer == null) return;
            var svc = TelegramAppService.Instance;
            LoadingBar.Visibility = Visibility.Visible;
            IList<MessageBase> history = null;
            try
            {
                history = svc.GetCachedHistory(item.Peer);
                if (history == null || history.Count == 0)
                {
                    var res = await svc.GetHistoryAsync(item.Peer, 0, 12);
                    history = res?.Messages?.ToList();
                }
            }
            catch { }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }

            var listPanel = new StackPanel();
            var fg = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            var sub = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 142, 142, 147));
            var accent = PeerUiHelper.TelegramAccentBrush;

            var recent = (history ?? Array.Empty<MessageBase>()).Take(12).Reverse().ToList();
            if (recent.Count == 0)
            {
                listPanel.Children.Add(new TextBlock
                {
                    Text = AppResources.Get("PeekChatEmpty", "Сообщений пока нет"),
                    FontSize = 14,
                    Foreground = sub,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                foreach (var mb in recent)
                {
                    string senderTitle = item.Title;
                    if (mb is Message m && m.flags.HasFlag(Message.Flags.out_))
                        senderTitle = AppResources.Get("You", "Вы");
                    else if (mb.From != null)
                    {
                        var fo = svc.GetPeerObject(mb.From);
                        if (fo != null) senderTitle = PeerUiHelper.GetTitle(fo, svc.CurrentUserId);
                    }

                    string timeStr = mb.Date != default(DateTime)
                        ? (mb.Date.Kind == DateTimeKind.Utc ? mb.Date.ToLocalTime() : mb.Date).ToString("HH:mm")
                        : string.Empty;
                    string preview = svc.FormatMessagePreviewResolved(mb);

                    var msgCard = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
                    msgCard.Children.Add(new TextBlock
                    {
                        Text = string.IsNullOrEmpty(timeStr) ? senderTitle : (senderTitle + " · " + timeStr),
                        FontSize = 12,
                        FontWeight = Windows.UI.Text.FontWeights.SemiBold,
                        Foreground = accent
                    });
                    msgCard.Children.Add(new TextBlock
                    {
                        Text = preview,
                        FontSize = 14,
                        Foreground = fg,
                        TextWrapping = TextWrapping.Wrap
                    });
                    listPanel.Children.Add(msgCard);
                }
            }

            var scroll = new ScrollViewer
            {
                MaxHeight = 360,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = listPanel
            };
            var dlg = new ContentDialog
            {
                Title = item.Title,
                Content = scroll,
                PrimaryButtonText = AppResources.Get("OpenChat", "Open chat"),
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                svc.SelectedPeer = item.Peer;
                svc.SelectedWith = item.With;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
            }
        }

        private void NewChatAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            var menu = new MenuFlyout();
            var groupItem = new MenuFlyoutItem { Text = AppResources.Get("NewGroupMenu", "New group") };
            groupItem.Click += async (s, a) => await ShowCreateGroupDialogAsync();
            menu.Items.Add(groupItem);

            var channelItem = new MenuFlyoutItem { Text = AppResources.Get("NewChannelMenu", "New channel") };
            channelItem.Click += async (s, a) => await ShowCreateChannelDialogAsync();
            menu.Items.Add(channelItem);

            menu.ShowAt(NewChatAppBarButton);
        }

        private sealed class ContactPickItem
        {
            public User User { get; set; }
            public string Title { get; set; }
        }

        private async System.Threading.Tasks.Task ShowCreateGroupDialogAsync()
        {
            var svc = TelegramAppService.Instance;
            if (_allContacts == null || _allContacts.Count == 0)
            {
                var cached = svc.GetCachedContacts();
                if (cached != null && cached.Count > 0)
                    _allContacts = cached.ToList();
                else
                {
                    try
                    {
                        await svc.GetContactsAsync();
                        _allContacts = svc.GetCachedContacts().ToList();
                    }
                    catch { }
                }
            }

            long selfId = svc.CurrentUserId;
            var picks = (_allContacts ?? new List<User>())
                .Where(u => u != null && u.id != selfId && !u.IsBot && !u.flags.HasFlag(User.Flags.deleted))
                .Select(u => new ContactPickItem { User = u, Title = PeerUiHelper.GetTitle(u, selfId) })
                .OrderBy(c => c.Title)
                .ToList();

            var panel = new StackPanel();
            var titleBox = new TextBox
            {
                PlaceholderText = AppResources.Get("GroupTitlePlaceholder", "Group name"),
                Margin = new Thickness(0, 0, 0, 10)
            };
            panel.Children.Add(titleBox);

            var list = new ListView
            {
                ItemsSource = picks,
                DisplayMemberPath = "Title",
                SelectionMode = ListViewSelectionMode.Multiple,
                Height = 220
            };
            panel.Children.Add(list);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("NewGroupMenu", "New group"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("CreateBtn", "Create"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await TelegramClient.UWP.Utils.UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary
                && !string.IsNullOrWhiteSpace(titleBox.Text))
            {
                try
                {
                    var selectedUsers = list.SelectedItems.OfType<ContactPickItem>().Select(c => c.User).ToList();
                    LoadingBar.Visibility = Visibility.Visible;
                    var peer = await svc.CreateGroupChatAsync(titleBox.Text.Trim(), selectedUsers);
                    LoadingBar.Visibility = Visibility.Collapsed;
                    if (peer != null) App.NavigateToPeer(peer);
                }
                catch (Exception ex)
                {
                    LoadingBar.Visibility = Visibility.Collapsed;
                    Log.Write("CreateGroupChatAsync error: " + ex.Message);
                }
            }
        }

        private async System.Threading.Tasks.Task ShowCreateChannelDialogAsync()
        {
            var svc = TelegramAppService.Instance;
            var panel = new StackPanel();
            var titleBox = new TextBox
            {
                PlaceholderText = AppResources.Get("ChannelTitlePlaceholder", "Channel name"),
                Margin = new Thickness(0, 0, 0, 8)
            };
            var aboutBox = new TextBox
            {
                PlaceholderText = AppResources.Get("ChannelAboutPlaceholder", "Description"),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MaxHeight = 80,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var broadcastCheck = new CheckBox
            {
                Content = AppResources.Get("BroadcastChannelOption", "Broadcast channel"),
                IsChecked = true
            };
            panel.Children.Add(titleBox);
            panel.Children.Add(aboutBox);
            panel.Children.Add(broadcastCheck);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("NewChannelMenu", "New channel"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("CreateBtn", "Create"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await TelegramClient.UWP.Utils.UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary
                && !string.IsNullOrWhiteSpace(titleBox.Text))
            {
                try
                {
                    LoadingBar.Visibility = Visibility.Visible;
                    var peer = await svc.CreateChannelOrSupergroupAsync(
                        titleBox.Text.Trim(),
                        aboutBox.Text?.Trim(),
                        broadcastCheck.IsChecked == true);
                    LoadingBar.Visibility = Visibility.Collapsed;
                    if (peer != null) App.NavigateToPeer(peer);
                }
                catch (Exception ex)
                {
                    LoadingBar.Visibility = Visibility.Collapsed;
                    Log.Write("CreateChannelOrSupergroupAsync error: " + ex.Message);
                }
            }
        }

        private void SearchAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SearchView));
        }

        private async void RefreshAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await svc.ForceRefreshAsync();
                try { await svc.RefreshDialogFiltersAsync(); } catch { }
                try { await svc.RefreshAuthorizationsAsync(); } catch { }
                RebuildFolderTabs();
                SyncDialogsInPlace();
                RefreshLoginAlertBanner();
                svc.UpdateTileAndBadge();

                if (_showingNewsFeed)
                    await LoadNewsFeedCoreAsync(forceNetwork: true);

                if (_showingContacts)
                {
                    var remote = await svc.GetContactsAsync();
                    if (remote?.users != null)
                    {
                        _allContacts = remote.users.Values.ToList();
                        ApplyContactsFilter();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("RefreshAppBarButton error: " + ex.Message);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        // --- News Feed (Channels Aggregated Stream) ---

        private IList<Message> _lastFeedPosts;

        private void OnNewsFeedUpdated(object sender, EventArgs e)
        {
            if (_showingNewsFeed && _feedMode != 2)
                PopulateNewsFeed(TelegramAppService.Instance.CollectCachedNewsFeed(_feedUnmutedOnly));
        }

        private void NewsFeedListView_Loaded(object sender, RoutedEventArgs e)
        {
            if (_newsFeedScrollViewer != null) return;
            _newsFeedScrollViewer = FindDescendant<ScrollViewer>(NewsFeedListView);
            if (_newsFeedScrollViewer != null)
                _newsFeedScrollViewer.ViewChanged += NewsFeedScrollViewer_ViewChanged;
        }

        private void NewsFeedScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
        {
            if (_newsFeedScrollViewer == null || _loadingFeed || !_newsFeedHasMore || _feedMode == 2) return;
            if (_newsFeedScrollViewer.ScrollableHeight > 0 &&
                _newsFeedScrollViewer.VerticalOffset >= _newsFeedScrollViewer.ScrollableHeight - 260)
            {
                LoadOlderNewsFeedAsync();
            }
        }

        private void UpdateFeedFilterButtons()
        {
            var accent = PeerUiHelper.TelegramAccentBrush;
            var idleBg = PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(255, 40, 40, 40));
            var idleFg = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.White);
            var white = new SolidColorBrush(Colors.White);

            if (FeedFilterAllButton != null)
            {
                FeedFilterAllButton.Background = _feedMode == 0 ? accent : idleBg;
                FeedFilterAllButton.Foreground = _feedMode == 0 ? white : idleFg;
            }
            if (FeedFilterUnmutedButton != null)
            {
                FeedFilterUnmutedButton.Background = _feedMode == 1 ? accent : idleBg;
                FeedFilterUnmutedButton.Foreground = _feedMode == 1 ? white : idleFg;
            }
            if (FeedFilterRecommendedButton != null)
            {
                FeedFilterRecommendedButton.Background = _feedMode == 2 ? accent : idleBg;
                FeedFilterRecommendedButton.Foreground = _feedMode == 2 ? white : idleFg;
            }
        }

        private void FeedFilterAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (_feedMode == 0) return;
            _feedMode = 0;
            _feedUnmutedOnly = false;
            _newsFeedHasMore = true;
            UpdateFeedFilterButtons();
            LoadNewsFeedAsync(forceNetwork: false);
        }

        private void FeedFilterUnmutedButton_Click(object sender, RoutedEventArgs e)
        {
            if (_feedMode == 1) return;
            _feedMode = 1;
            _feedUnmutedOnly = true;
            _newsFeedHasMore = true;
            UpdateFeedFilterButtons();
            LoadNewsFeedAsync(forceNetwork: false);
        }

        private async void FeedFilterRecommendedButton_Click(object sender, RoutedEventArgs e)
        {
            _feedMode = 2;
            _newsFeedHasMore = false;
            UpdateFeedFilterButtons();
            if (_loadingFeed) return;
            _loadingFeed = true;
            if (FeedLoadingBar != null) FeedLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var recs = await TelegramAppService.Instance.GetRecommendedChannelsAsync();
                PopulateRecommendedChannelsFeed(recs);
            }
            catch (Exception ex)
            {
                Log.Write("FeedFilterRecommended error: " + ex.Message);
                PopulateRecommendedChannelsFeed(null);
            }
            finally
            {
                _loadingFeed = false;
                if (FeedLoadingBar != null) FeedLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void FeedSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            _feedSearchQuery = (FeedSearchBox?.Text ?? string.Empty).Trim();
            if (_feedMode == 2)
                PopulateRecommendedChannelsFeed(_lastRecommendedChannels);
            else
                PopulateNewsFeed(_lastFeedPosts ?? TelegramAppService.Instance.CollectCachedNewsFeed(_feedUnmutedOnly));
        }

        private IList<Channel> _lastRecommendedChannels;

        private void PopulateRecommendedChannelsFeed(IList<Channel> channels)
        {
            _lastRecommendedChannels = channels;
            _newsFeed.Clear();
            if (channels == null || channels.Count == 0)
            {
                if (EmptyFeedText != null) EmptyFeedText.Visibility = Visibility.Visible;
                return;
            }

            string q = _feedSearchQuery ?? string.Empty;
            var svc = TelegramAppService.Instance;
            int added = 0;
            foreach (var ch in channels)
            {
                if (ch == null) continue;
                string title = PeerUiHelper.GetTitle(ch, svc.CurrentUserId);
                string uname = ch.MainUsername;
                string info = !string.IsNullOrEmpty(uname) ? ("@" + uname) : string.Empty;
                if (ch.participants_count > 0)
                {
                    string subs = AppResources.Format("SubscribersCountFmt", "{0} subscribers", ch.participants_count);
                    info = string.IsNullOrEmpty(info) ? subs : (info + " · " + subs);
                }
                if (string.IsNullOrEmpty(info))
                    info = AppResources.Get("RecommendedChannelBadge", "Recommended");

                if (!string.IsNullOrEmpty(q)
                    && title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0
                    && info.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var item = new NewsFeedItem
                {
                    ChannelPeer = new PeerChannel { channel_id = ch.id },
                    Channel = ch,
                    MessageId = 0,
                    ChannelTitle = title,
                    Initials = PeerUiHelper.GetInitials(title),
                    AvatarBrush = PeerUiHelper.GetAvatarBrush(ch.id),
                    ChannelPhotoId = PeerUiHelper.GetPhotoId(ch),
                    IsVerified = PeerUiHelper.IsVerified(ch),
                    TimeText = AppResources.Get("RecommendedChannelBadge", "Recommended"),
                    Text = info
                };
                _newsFeed.Add(item);
                _ = LoadFeedItemMediaAsync(item);
                added++;
            }
            if (EmptyFeedText != null) EmptyFeedText.Visibility = added == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void LoadNewsFeedAsync(bool forceNetwork)
        {
            await LoadNewsFeedCoreAsync(forceNetwork);
        }

        private async System.Threading.Tasks.Task LoadNewsFeedCoreAsync(bool forceNetwork)
        {
            if (_feedMode == 2) return;
            if (_loadingFeed) return;
            _loadingFeed = true;
            UpdateFeedFilterButtons();

            var svc = TelegramAppService.Instance;
            var cached = svc.CollectCachedNewsFeed(_feedUnmutedOnly);
            if (cached != null && cached.Count > 0)
                PopulateNewsFeed(cached);

            if (FeedLoadingBar != null) FeedLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var posts = await svc.FetchNewsFeedAsync(forceNetwork, _feedUnmutedOnly, 12);
                _newsFeedLoadedOnce = true;
                _newsFeedHasMore = posts != null && posts.Count >= 6;
                PopulateNewsFeed(posts);
            }
            catch (Exception ex)
            {
                Log.Write("LoadNewsFeed error: " + ex.Message);
            }
            finally
            {
                _loadingFeed = false;
                if (FeedLoadingBar != null) FeedLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void LoadOlderNewsFeedAsync()
        {
            if (_loadingFeed || !_newsFeedHasMore || _feedMode == 2) return;
            _loadingFeed = true;
            if (FeedLoadingBar != null) FeedLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var (posts, fetchedAny) = await TelegramAppService.Instance.FetchOlderNewsFeedAsync(_feedUnmutedOnly);
                if (!fetchedAny) _newsFeedHasMore = false;
                PopulateNewsFeed(posts);
            }
            catch (Exception ex)
            {
                Log.Write("LoadOlderNewsFeed error: " + ex.Message);
            }
            finally
            {
                _loadingFeed = false;
                if (FeedLoadingBar != null) FeedLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateNewsFeed(IList<Message> posts)
        {
            _lastFeedPosts = posts;
            if (_feedMode == 2) return;
            if (posts == null || posts.Count == 0)
            {
                _newsFeed.Clear();
                if (EmptyFeedText != null) EmptyFeedText.Visibility = Visibility.Visible;
                return;
            }

            if (EmptyFeedText != null) EmptyFeedText.Visibility = Visibility.Collapsed;
            var svc = TelegramAppService.Instance;
            string searchQ = _feedSearchQuery ?? string.Empty;
            var consumed = new HashSet<string>(StringComparer.Ordinal);
            var albumGroups = new Dictionary<string, List<Message>>(StringComparer.Ordinal);
            foreach (var p in posts)
            {
                if (p?.Peer == null || p.grouped_id == 0 || !(p.media is MessageMediaPhoto)) continue;
                string gKey = TelegramAppService.GetPeerKey(p.Peer) + "|" + p.grouped_id.ToString(CultureInfo.InvariantCulture);
                if (!albumGroups.TryGetValue(gKey, out var lst))
                {
                    lst = new List<Message>();
                    albumGroups[gKey] = lst;
                }
                lst.Add(p);
            }

            var desired = new List<NewsFeedItem>(posts.Count);
            foreach (var p in posts)
            {
                if (p?.Peer == null) continue;
                var pk = TelegramAppService.GetPeerKey(p.Peer);
                string gKey = pk + "|" + p.grouped_id.ToString(CultureInfo.InvariantCulture);
                if (p.grouped_id != 0 && p.media is MessageMediaPhoto)
                {
                    if (!consumed.Add(gKey)) continue;
                }

                var ch = svc.GetPeerObject(p.Peer) as Channel;
                string title = PeerUiHelper.GetTitle(ch, svc.CurrentUserId);
                string timeText = PeerUiHelper.FormatShortTime(p.Date) + " · " + PeerUiHelper.FormatBubbleTime(p.Date);

                Photo primaryPhoto = (p.media as MessageMediaPhoto)?.photo as Photo;
                string caption = p.message ?? string.Empty;
                ObservableCollection<AlbumPhotoSlot> albumSlots = null;
                List<AlbumPhotoSlot> fullSlots = null;
                List<int> albumIds = null;

                if (p.grouped_id != 0 && albumGroups.TryGetValue(gKey, out var grp) && grp.Count > 1)
                {
                    var orderedGrp = grp.OrderBy(x => x.id).ToList();
                    albumSlots = new ObservableCollection<AlbumPhotoSlot>();
                    fullSlots = new List<AlbumPhotoSlot>(orderedGrp.Count);
                    albumIds = new List<int>(orderedGrp.Count);
                    foreach (var gm in orderedGrp)
                    {
                        albumIds.Add(gm.id);
                        if (string.IsNullOrWhiteSpace(caption) && !string.IsNullOrWhiteSpace(gm.message))
                            caption = gm.message;
                        var ph = (gm.media as MessageMediaPhoto)?.photo as Photo;
                        if (ph != null)
                        {
                            var slot = new AlbumPhotoSlot { MessageId = gm.id, Photo = ph };
                            fullSlots.Add(slot);
                            if (albumSlots.Count < 6) albumSlots.Add(slot);
                        }
                    }
                    if (fullSlots.Count > 6 && albumSlots.Count >= 6)
                        albumSlots[5].OverlayText = "+" + (fullSlots.Count - 5).ToString(CultureInfo.InvariantCulture);
                }

                string badge = null;
                if (albumSlots == null && primaryPhoto == null && p.media != null && !(p.media is MessageMediaWebPage))
                    badge = PeerUiHelper.FormatMediaTag(p.media);

                double postMaxW = 216, postMaxH = 152;
                HorizontalAlignment postAlign = HorizontalAlignment.Left;
                if (albumSlots == null && primaryPhoto != null)
                {
                    PeerUiHelper.TryGetPhotoDimensions(primaryPhoto, out int feedW, out int feedH);
                    PeerUiHelper.ComputeChatPhotoBox(feedW, feedH, isChannelPost: true, out postMaxW, out postMaxH);
                }

                if (!string.IsNullOrEmpty(searchQ)
                    && title.IndexOf(searchQ, StringComparison.OrdinalIgnoreCase) < 0
                    && (caption ?? string.Empty).IndexOf(searchQ, StringComparison.OrdinalIgnoreCase) < 0
                    && (badge ?? string.Empty).IndexOf(searchQ, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                desired.Add(new NewsFeedItem
                {
                    ChannelPeer = p.Peer,
                    Channel = ch,
                    MessageId = p.id,
                    GroupedId = p.grouped_id,
                    AlbumMessageIds = albumIds,
                    FullAlbumSlots = fullSlots,
                    AlbumItems = albumSlots,
                    RawMessage = p,
                    ChannelTitle = title,
                    Initials = PeerUiHelper.GetInitials(title),
                    AvatarBrush = PeerUiHelper.GetAvatarBrush(p.Peer.ID),
                    ChannelPhotoId = ch != null ? PeerUiHelper.GetPhotoId(ch) : 0,
                    IsVerified = PeerUiHelper.IsVerified(ch),
                    TimeText = timeText,
                    Text = caption,
                    PrimaryPhoto = primaryPhoto,
                    PostImageMaxWidth = postMaxW,
                    PostImageMaxHeight = postMaxH,
                    PostImageAlignment = postAlign,
                    MediaBadgeText = badge,
                    ViewsText = (p.flags.HasFlag(Message.Flags.has_views) && p.views > 0) ? PeerUiHelper.FormatViews(p.views) : null
                });
            }

            if (EmptyFeedText != null)
                EmptyFeedText.Visibility = desired.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            string FeedKey(NewsFeedItem fi) => (fi.ChannelPeer != null ? TelegramAppService.GetPeerKey(fi.ChannelPeer) : string.Empty) + ":" + fi.MessageId;
            var desiredMap = new HashSet<string>(desired.Select(FeedKey), StringComparer.Ordinal);
            for (int i = _newsFeed.Count - 1; i >= 0; i--)
            {
                if (!desiredMap.Contains(FeedKey(_newsFeed[i])))
                    _newsFeed.RemoveAt(i);
            }

            var existingByKey = new Dictionary<string, NewsFeedItem>(StringComparer.Ordinal);
            foreach (var cur in _newsFeed)
                existingByKey[FeedKey(cur)] = cur;

            for (int i = 0; i < desired.Count; i++)
            {
                var target = desired[i];
                var key = FeedKey(target);
                if (existingByKey.TryGetValue(key, out var existing))
                {
                    existing.ViewsText = target.ViewsText;
                    int curIdx = _newsFeed.IndexOf(existing);
                    if (curIdx >= 0 && curIdx != i)
                        _newsFeed.Move(curIdx, i);
                }
                else
                {
                    _newsFeed.Insert(Math.Min(i, _newsFeed.Count), target);
                    _ = LoadFeedItemMediaAsync(target);
                }
            }
        }

        private async System.Threading.Tasks.Task LoadFeedItemMediaAsync(NewsFeedItem item)
        {
            if (item == null) return;
            var svc = TelegramAppService.Instance;
            if (item.Channel != null && item.ChannelPhotoId != 0)
            {
                var av = await svc.LoadProfilePhotoAsync(item.Channel, item.ChannelPhotoId);
                if (av != null) item.ChannelAvatar = av;
            }
            if (item.AlbumItems != null && item.AlbumItems.Count > 1)
            {
                foreach (var slot in item.AlbumItems.ToList())
                {
                    if (slot?.Photo == null) continue;
                    var st = await svc.CreateStrippedPhotoThumbAsync(slot.Photo);
                    if (st != null && slot.Thumbnail == null) slot.Thumbnail = st;
                    if (svc.AutoDownloadPhotos)
                    {
                        var full = await svc.LoadPhotoAsync(slot.Photo);
                        if (full != null) slot.Thumbnail = full;
                    }
                }
            }
            else if (item.PrimaryPhoto != null)
            {
                var st = await svc.CreateStrippedPhotoThumbAsync(item.PrimaryPhoto);
                if (st != null && item.PostImage == null) item.PostImage = st;
                if (svc.AutoDownloadPhotos)
                {
                    var full = await svc.LoadPhotoAsync(item.PrimaryPhoto);
                    if (full != null) item.PostImage = full;
                }
            }
        }

        private void FeedChannelHeader_Tapped(object sender, TappedRoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as NewsFeedItem;
            OpenFeedChannel(item);
        }

        private void OpenFeedPostButton_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as NewsFeedItem;
            OpenFeedChannel(item);
        }

        private void OpenFeedChannel(NewsFeedItem item)
        {
            if (item?.ChannelPeer == null) return;
            var svc = TelegramAppService.Instance;
            svc.SelectedPeer = item.ChannelPeer;
            svc.SelectedWith = item.Channel ?? svc.GetPeerObject(item.ChannelPeer);
            OpenSelectedDialog();
        }

        private List<(Photo photo, ImageSource preview)> CollectAllFeedPhotos()
        {
            var list = new List<(Photo, ImageSource)>();
            foreach (var f in _newsFeed)
            {
                if (f.FullAlbumSlots != null && f.FullAlbumSlots.Count > 0)
                {
                    foreach (var s in f.FullAlbumSlots)
                        if (s?.Photo != null) list.Add((s.Photo, s.Thumbnail));
                }
                else if (f.PrimaryPhoto != null)
                {
                    list.Add((f.PrimaryPhoto, f.PostImage));
                }
            }
            return list;
        }

        private async void FeedPhoto_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var item = (sender as FrameworkElement)?.DataContext as NewsFeedItem;
            if (item?.PrimaryPhoto == null) return;
            _feedViewerPhotos = CollectAllFeedPhotos();
            _feedViewerPhotoIndex = _feedViewerPhotos.FindIndex(x => x.photo.id == item.PrimaryPhoto.id);
            if (_feedViewerPhotoIndex < 0)
            {
                _feedViewerPhotos.Insert(0, (item.PrimaryPhoto, item.PostImage));
                _feedViewerPhotoIndex = 0;
            }
            await ShowFeedViewerPhotoAtIndexAsync(_feedViewerPhotoIndex);
        }

        private async void FeedAlbumSlot_Tapped(object sender, TappedRoutedEventArgs e)
        {
            e.Handled = true;
            var slot = (sender as FrameworkElement)?.DataContext as AlbumPhotoSlot;
            if (slot?.Photo == null) return;
            _feedViewerPhotos = CollectAllFeedPhotos();
            _feedViewerPhotoIndex = _feedViewerPhotos.FindIndex(x => x.photo.id == slot.Photo.id);
            if (_feedViewerPhotoIndex < 0)
            {
                _feedViewerPhotos.Insert(0, (slot.Photo, slot.Thumbnail));
                _feedViewerPhotoIndex = 0;
            }
            await ShowFeedViewerPhotoAtIndexAsync(_feedViewerPhotoIndex);
        }

        private async System.Threading.Tasks.Task ShowFeedViewerPhotoAtIndexAsync(int index)
        {
            if (_feedViewerPhotos == null || index < 0 || index >= _feedViewerPhotos.Count) return;
            _feedViewerPhotoIndex = index;
            var entry = _feedViewerPhotos[index];

            FeedPhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}", index + 1, _feedViewerPhotos.Count);
            PrevFeedPhotoButton.Visibility = index > 0 ? Visibility.Visible : Visibility.Collapsed;
            NextFeedPhotoButton.Visibility = (index + 1) < _feedViewerPhotos.Count ? Visibility.Visible : Visibility.Collapsed;

            string dimSuffix = PeerUiHelper.TryGetPhotoDimensions(entry.photo, out int fpw, out int fph) && fpw > 0 && fph > 0
                ? string.Format(CultureInfo.InvariantCulture, " · {0}×{1}", fpw, fph)
                : string.Empty;
            FeedPhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1}{2}", index + 1, _feedViewerPhotos.Count, dimSuffix);

            if (entry.preview != null)
            {
                ApplyFeedPhotoBounds(FeedFullPhotoImage, entry.preview, entry.photo);
                FeedFullPhotoImage.Source = entry.preview;
            }
            else
            {
                ApplyFeedPhotoBounds(FeedFullPhotoImage, null, entry.photo);
            }
            SyncFeedViewerViewport();
            bool wasVisible = FeedPhotoOverlay.Visibility == Visibility.Visible;
            FeedPhotoOverlay.Visibility = Visibility.Visible;
            try { FeedZoomScrollViewer?.ChangeView(0, 0, 1.0f, true); } catch { }
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Normal, () =>
            {
                SyncFeedViewerViewport();
                try { FeedZoomScrollViewer?.ChangeView(0, 0, 1.0f, true); } catch { }
            });
            if (!wasVisible)
                MetroAnimationHelper.PlaySwivelPopup(FeedPhotoOverlay);

            var full = await TelegramAppService.Instance.LoadPhotoAsync(entry.photo, fullRes: true);
            if (full != null)
            {
                _feedViewerPhotos[index] = (entry.photo, full);
                if (_feedViewerPhotoIndex == index)
                {
                    ApplyFeedPhotoBounds(FeedFullPhotoImage, full, entry.photo);
                    FeedFullPhotoImage.Source = full;
                    if (full.PixelWidth > 0 && full.PixelHeight > 0)
                        FeedPhotoCounterText.Text = string.Format(CultureInfo.InvariantCulture, "{0} / {1} · {2}×{3}", index + 1, _feedViewerPhotos.Count, full.PixelWidth, full.PixelHeight);
                }
            }
        }

        private void FeedFullPhotoImage_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
        {
            if (FeedZoomScrollViewer == null) return;
            float nextZoom = FeedZoomScrollViewer.ZoomFactor > 1.4f ? 1.0f : 2.5f;
            try { FeedZoomScrollViewer.ChangeView(null, null, nextZoom, false); } catch { }
        }

        private void FeedZoomScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            SyncFeedViewerViewport();
        }

        private void SyncFeedViewerViewport()
        {
            if (FeedZoomViewport == null) return;
            double w = FeedZoomScrollViewer != null && FeedZoomScrollViewer.ActualWidth > 0 ? FeedZoomScrollViewer.ActualWidth : 0;
            double h = FeedZoomScrollViewer != null && FeedZoomScrollViewer.ActualHeight > 0 ? FeedZoomScrollViewer.ActualHeight : 0;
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
            FeedZoomViewport.Width = w;
            FeedZoomViewport.Height = h;
        }

        private static void ApplyFeedPhotoBounds(Image img, ImageSource src, Photo photo)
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

        private async void PrevFeedPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_feedViewerPhotoIndex > 0)
                await ShowFeedViewerPhotoAtIndexAsync(_feedViewerPhotoIndex - 1);
        }

        private async void NextFeedPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_feedViewerPhotos != null && _feedViewerPhotoIndex + 1 < _feedViewerPhotos.Count)
                await ShowFeedViewerPhotoAtIndexAsync(_feedViewerPhotoIndex + 1);
        }

        private async void SaveFeedPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            if (_feedViewerPhotoIndex < 0 || _feedViewerPhotoIndex >= _feedViewerPhotos.Count) return;
            var photo = _feedViewerPhotos[_feedViewerPhotoIndex].photo;
            if (photo == null) return;
            var svc = TelegramAppService.Instance;
            try
            {
                var path = await svc.GetCachedPhotoPathAsync(photo);
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
                var picker = new FileSavePicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    SuggestedFileName = "photo_" + photo.id
                };
                picker.FileTypeChoices.Add("JPEG", new List<string> { ".jpg" });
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
            catch { }
        }

        private void CloseFeedPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            FeedPhotoOverlay.Visibility = Visibility.Collapsed;
        }

        private void SettingsAppBarButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SettingsView));
        }

        private void SavedMessagesButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var selfId = svc.CurrentUserId;
            if (selfId == 0) return;
            svc.SelectedPeer = new PeerUser { user_id = selfId };
            svc.SelectedWith = svc.CurrentUser;
            OpenSelectedDialog();
        }

        private void AdaptiveWorkspaceGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateAdaptiveLayout(e.NewSize.Width);
        }

        private void UpdateAdaptiveLayout(double width)
        {
            if (AdaptiveWorkspaceGrid == null || LeftPaneColumn == null || RightPaneColumn == null || DetailPaneHost == null)
                return;
            bool wide = width >= 760.0;
            _isWideLayout = wide;
            if (wide)
            {
                LeftPaneColumn.Width = new GridLength(360);
                RightPaneColumn.Width = new GridLength(1, GridUnitType.Star);
                DetailPaneHost.Visibility = Visibility.Visible;
                if (DetailFrame != null && DetailFrame.Content == null && TelegramAppService.Instance.SelectedPeer != null)
                {
                    if (SelectChatPromptText != null)
                        SelectChatPromptText.Visibility = Visibility.Collapsed;
                    DetailFrame.Visibility = Visibility.Visible;
                    DetailFrame.Navigate(typeof(DialogDetailsView), DateTime.UtcNow.Ticks, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
                }
            }
            else
            {
                LeftPaneColumn.Width = new GridLength(1, GridUnitType.Star);
                RightPaneColumn.Width = new GridLength(0);
                DetailPaneHost.Visibility = Visibility.Collapsed;
            }
        }

        private static bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
        {
            var cur = child;
            while (cur != null)
            {
                if (ReferenceEquals(cur, ancestor)) return true;
                cur = VisualTreeHelper.GetParent(cur);
            }
            return false;
        }

        private void OnShellCoreWindowKeyDown(Windows.UI.Core.CoreWindow sender, Windows.UI.Core.KeyEventArgs e)
        {
            if (e.Handled) return;
            if (App.RootFrame?.Content != this) return;
            if (TelegramAppService.Instance.IsAppLocked) return;

            bool ctrlDown = false;
            try
            {
                ctrlDown = (sender.GetKeyState(Windows.System.VirtualKey.Control) & Windows.UI.Core.CoreVirtualKeyStates.Down)
                    == Windows.UI.Core.CoreVirtualKeyStates.Down;
            }
            catch { }
            if (!ctrlDown) return;

            if (e.VirtualKey == Windows.System.VirtualKey.K)
            {
                e.Handled = true;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SearchView));
            }
            else if (e.VirtualKey == Windows.System.VirtualKey.F)
            {
                var focused = FocusManager.GetFocusedElement() as DependencyObject;
                if (DetailPaneHost != null && DetailPaneHost.Visibility == Visibility.Visible && IsDescendantOf(focused, DetailPaneHost))
                    return;
                e.Handled = true;
                MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SearchView));
            }
            else if (e.VirtualKey == Windows.System.VirtualKey.N)
            {
                e.Handled = true;
                NewChatAppBarButton_Click(this, new RoutedEventArgs());
            }
            else if (e.VirtualKey == Windows.System.VirtualKey.Number1 && MainPivot != null && ChatsPivotItem != null)
            {
                e.Handled = true;
                MainPivot.SelectedItem = ChatsPivotItem;
            }
            else if (e.VirtualKey == Windows.System.VirtualKey.Number2 && MainPivot != null && NewsFeedPivotItem != null)
            {
                e.Handled = true;
                MainPivot.SelectedItem = NewsFeedPivotItem;
            }
            else if (e.VirtualKey == Windows.System.VirtualKey.Number3 && MainPivot != null && ContactsPivotItem != null)
            {
                e.Handled = true;
                MainPivot.SelectedItem = ContactsPivotItem;
            }
        }

        private void OpenSelectedDialog()
        {
            if (_isWideLayout && DetailFrame != null && DetailPaneHost != null)
            {
                DetailPaneHost.Visibility = Visibility.Visible;
                SelectChatPromptText.Visibility = Visibility.Collapsed;
                DetailFrame.Visibility = Visibility.Visible;
                DetailFrame.Navigate(typeof(DialogDetailsView), DateTime.UtcNow.Ticks, new Windows.UI.Xaml.Media.Animation.SuppressNavigationTransitionInfo());
                return;
            }
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
        }

        private void OnPasscodeStateChanged(object sender, EventArgs e)
        {
            LockAppButton.Visibility = TelegramAppService.Instance.HasPasscode ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LockAppButton_Click(object sender, RoutedEventArgs e)
        {
            TelegramAppService.Instance.LockAppNow();
        }

        private void OnAccountSwitched(object sender, EventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (!svc.IsAuthorized) return;
            _lastAccountEpoch = svc.AccountEpoch;
            _loadedFromNetwork = false;
            _contactsLoaded = false;
            _newsFeedLoadedOnce = false;
            _activeFilterId = 0;
            _showingNewsFeed = false;
            _showingContacts = false;
            _viewingArchive = false;
            _lastFilterSignature = null;
            _dialogs.Clear();
            _dialogIndex.Clear();
            _contacts.Clear();
            _newsFeed.Clear();
            RebuildFolderTabs();
            SyncDialogsInPlace();
            RefreshAllSilentAsync();
        }

        private async void AccountsMenuButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var slots = svc.GetAccountSlots();
            var stack = new StackPanel();
            ContentDialog dlg = null;

            var fgBrush = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
            var subtleBrush = PeerUiHelper.GetThemeBrush("AppSubtleBrush", Color.FromArgb(255, 130, 130, 130));
            var accentBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));

            for (int i = 0; i < slots.Count; i++)
            {
                var info = slots[i];
                int targetSlot = info.Slot;
                var btn = new Button
                {
                    HorizontalAlignment = Windows.UI.Xaml.HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = Windows.UI.Xaml.HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderBrush = PeerUiHelper.GetThemeBrush("AppDividerBrush", Color.FromArgb(40, 128, 128, 128)),
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(4, 10, 4, 10)
                };
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var left = new StackPanel();
                left.Children.Add(new TextBlock
                {
                    Text = info.DisplayName,
                    FontSize = 15,
                    FontWeight = info.IsActive ? Windows.UI.Text.FontWeights.SemiBold : Windows.UI.Text.FontWeights.Normal,
                    Foreground = fgBrush
                });
                if (!string.IsNullOrEmpty(info.Username) || !string.IsNullOrEmpty(info.Phone))
                {
                    left.Children.Add(new TextBlock
                    {
                        Text = !string.IsNullOrEmpty(info.Username) ? ("@" + info.Username.TrimStart('@')) : ("+" + info.Phone.TrimStart('+')),
                        FontSize = 12,
                        Foreground = subtleBrush
                    });
                }
                Grid.SetColumn(left, 0);
                g.Children.Add(left);

                if (info.IsActive)
                {
                    var mark = new TextBlock
                    {
                        Text = "\uE73E",
                        FontFamily = new FontFamily("Segoe MDL2 Assets"),
                        FontSize = 15,
                        Foreground = accentBrush,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(mark, 1);
                    g.Children.Add(mark);
                }

                btn.Content = g;
                btn.Click += async (s, ev) =>
                {
                    try { dlg?.Hide(); } catch { }
                    if (targetSlot != TelegramAppService.Instance.ActiveAccountSlot)
                        await TelegramAppService.Instance.SwitchAccountAsync(targetSlot, allowBlankForNewLogin: false);
                };
                stack.Children.Add(btn);
            }

            int freeSlot = svc.FirstFreeAccountSlot();
            if (freeSlot >= 0)
            {
                var addBtn = new Button
                {
                    Content = "+ " + AppResources.Get("AddAccountBtn", "Add Account"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 12, 0, 0),
                    Foreground = accentBrush,
                    Background = new SolidColorBrush(Colors.Transparent),
                    BorderBrush = accentBrush,
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(12, 9, 12, 9)
                };
                addBtn.Click += async (s, ev) =>
                {
                    try { dlg?.Hide(); } catch { }
                    svc.PendingReturnAccountSlot = svc.ActiveAccountSlot;
                    await svc.SwitchAccountAsync(freeSlot, allowBlankForNewLogin: true);
                    MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SignInView));
                };
                stack.Children.Add(addBtn);
            }

            dlg = new ContentDialog
            {
                Title = AppResources.Get("AccountsHeader", "Accounts"),
                Content = stack,
                SecondaryButtonText = AppResources.Get("Close", "Close")
            };
            await UiDialogHelper.ShowSafeAsync(dlg);
        }

        private void AboutMenuButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(SettingsView), "about");
        }
    }
}
