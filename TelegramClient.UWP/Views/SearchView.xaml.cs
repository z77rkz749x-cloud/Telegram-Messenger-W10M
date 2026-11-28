using System;
using System.Collections.ObjectModel;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public class SearchResultEntry : NotifyBase
    {
        public Peer Peer { get; set; }
        public IPeerInfo With { get; set; }
        public string FullName { get; set; }
        public string StatusText { get; set; }
        public string Initials { get; set; }
        public SolidColorBrush AvatarBrush { get; set; }
        public long PhotoId { get; set; }
        public int MessageId { get; set; }
        public bool IsChannel { get; set; }
        public bool IsGroup { get; set; }
        public bool IsVerified { get; set; }

        public Visibility ChannelIconVisibility => IsChannel ? Visibility.Visible : Visibility.Collapsed;
        public Visibility GroupIconVisibility => IsGroup ? Visibility.Visible : Visibility.Collapsed;
        public Visibility VerifiedVisibility => IsVerified ? Visibility.Visible : Visibility.Collapsed;

        private ImageSource _avatarImage;
        public ImageSource AvatarImage
        {
            get => _avatarImage;
            set
            {
                _avatarImage = value;
                RaisePropertyChanged();
                RaisePropertyChanged(nameof(InitialsVisibility));
            }
        }

        public Visibility InitialsVisibility => _avatarImage == null ? Visibility.Visible : Visibility.Collapsed;
    }

    public sealed partial class SearchView : Page
    {
        private readonly ObservableCollection<SearchResultEntry> _results = new ObservableCollection<SearchResultEntry>();
        private string _activeFilter = "chats";
        private int _searchSeq;
        private int _lastLocEpoch = -1;

        public SearchView()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            ResultsListView.ItemsSource = _results;
            QueryBox.PlaceholderText = AppResources.Get("SearchPlaceholderLong", "Search chats or @username");
            Loc.MarkTreeUpToDate(this);
            _lastLocEpoch = Loc.CurrentCultureEpoch;
            UpdateFilterChipStyles();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);
            if (SearchDictateButton != null)
                SearchDictateButton.Visibility = TelegramAppService.Instance.VoiceDictationEnabled ? Visibility.Visible : Visibility.Collapsed;
            if (_lastLocEpoch != Loc.CurrentCultureEpoch)
            {
                _lastLocEpoch = Loc.CurrentCultureEpoch;
                Loc.RefreshTree(this);
            }
            if (e.NavigationMode != NavigationMode.Back)
            {
                string saved = SettingsHelper.GetValue<string>("SearchLastFilter", "chats");
                _activeFilter = string.IsNullOrWhiteSpace(saved) ? "chats" : saved.Trim().ToLowerInvariant();
                UpdateFilterChipStyles();
                QueryBox.Text = string.Empty;
            }
            if (_activeFilter == "chats")
                PopulateLocal(QueryBox.Text);
            QueryBox.Focus(FocusState.Programmatic);
        }

        private async void SearchDictateButton_Click(object sender, RoutedEventArgs e)
        {
            var spoken = await VoiceDictationHelper.DictateTextAsync();
            if (string.IsNullOrWhiteSpace(spoken)) return;
            string cur = QueryBox.Text ?? string.Empty;
            QueryBox.Text = string.IsNullOrWhiteSpace(cur) ? spoken.Trim() : (cur.TrimEnd() + " " + spoken.Trim());
            QueryBox.SelectionStart = QueryBox.Text.Length;
            QueryBox.Focus(FocusState.Programmatic);
            if (_activeFilter != "chats")
                RunGlobalSearchAsync();
        }

        private void UpdateFilterChipStyles()
        {
            var blue = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Windows.UI.Color.FromArgb(255, 44, 165, 224));
            var chrome = PeerUiHelper.GetThemeBrush("AppChromeBrush", Windows.UI.Color.FromArgb(255, 34, 34, 34));
            var fg = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Windows.UI.Colors.White);
            var white = new SolidColorBrush(Windows.UI.Colors.White);

            Button[] buttons = { ChipChatsBtn, ChipMessagesBtn, ChipPhotosBtn, ChipVideosBtn, ChipFilesBtn, ChipLinksBtn, ChipMusicBtn };
            foreach (var btn in buttons)
            {
                if (btn == null) continue;
                bool active = string.Equals(btn.Tag as string, _activeFilter, StringComparison.OrdinalIgnoreCase);
                btn.Background = active ? blue : chrome;
                btn.Foreground = active ? white : fg;
            }
        }

        private void SearchChip_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button btn)) return;
            var tag = (btn.Tag as string ?? "chats").Trim().ToLowerInvariant();
            if (string.Equals(tag, _activeFilter, StringComparison.Ordinal)) return;

            _activeFilter = tag;
            SettingsHelper.SetValue("SearchLastFilter", _activeFilter);
            UpdateFilterChipStyles();

            if (_activeFilter == "chats")
            {
                PopulateLocal(QueryBox.Text);
                return;
            }
            if (_activeFilter == "messages")
            {
                if (string.IsNullOrWhiteSpace(QueryBox.Text))
                {
                    ++_searchSeq;
                    _results.Clear();
                }
                else
                {
                    RunGlobalSearchAsync();
                }
                return;
            }

            RunGlobalSearchAsync();
        }

        private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_activeFilter == "chats")
                PopulateLocal(QueryBox.Text);
            else if (_activeFilter != "messages" && string.IsNullOrWhiteSpace(QueryBox.Text))
                RunGlobalSearchAsync();
        }

        private void QueryBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                RunGlobalSearchAsync();
            }
        }

        private void PopulateLocal(string query)
        {
            var svc = TelegramAppService.Instance;
            var q = (query ?? string.Empty).Trim();
            var selfId = svc.CurrentUserId;

            _results.Clear();
            var dialogs = svc.GetCachedDialogs();
            if (dialogs != null)
            {
                foreach (var d in dialogs)
                {
                    if (d?.peer == null) continue;
                    var with = svc.GetPeerObject(d.peer);
                    if (with == null) continue;
                    var title = PeerUiHelper.GetTitle(with, selfId);
                    if (string.IsNullOrEmpty(q) || title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        var topMsg = svc.GetCachedMessage(d.peer, d.top_message);
                        var entry = new SearchResultEntry
                        {
                            Peer = d.peer,
                            With = with,
                            FullName = title,
                            StatusText = svc.FormatMessagePreviewResolved(topMsg),
                            Initials = PeerUiHelper.GetInitials(title, d.peer is PeerUser pu && pu.user_id == selfId),
                            AvatarBrush = PeerUiHelper.GetAvatarBrush(d.peer.ID, d.peer is PeerUser pu2 && pu2.user_id == selfId),
                            PhotoId = PeerUiHelper.GetPhotoId(with),
                            IsChannel = PeerUiHelper.IsBroadcastChannel(with),
                            IsGroup = PeerUiHelper.IsGroup(with),
                            IsVerified = PeerUiHelper.IsVerified(with)
                        };
                        _results.Add(entry);
                        LoadEntryAvatarAsync(entry);
                    }
                }
            }

            if (!string.IsNullOrEmpty(q))
            {
                var contacts = svc.GetCachedContacts();
                if (contacts != null)
                {
                    foreach (var u in contacts)
                    {
                        if (u == null || !u.IsActive || u.id == selfId) continue;
                        if (_results.Any(r => r.Peer is PeerUser && r.Peer.ID == u.id)) continue;
                        var title = PeerUiHelper.GetTitle(u, selfId);
                        var uname = u.MainUsername ?? string.Empty;
                        if (title.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0 && uname.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        var entry = new SearchResultEntry
                        {
                            Peer = new PeerUser { user_id = u.id },
                            With = u,
                            FullName = title,
                            StatusText = !string.IsNullOrEmpty(uname) ? "@" + uname : PeerUiHelper.FormatUserStatus(u),
                            Initials = PeerUiHelper.GetInitials(title),
                            AvatarBrush = PeerUiHelper.GetAvatarBrush(u.id),
                            PhotoId = PeerUiHelper.GetPhotoId(u),
                            IsVerified = PeerUiHelper.IsVerified(u)
                        };
                        _results.Add(entry);
                        LoadEntryAvatarAsync(entry);
                    }
                }
            }
        }

        private async void RunGlobalSearchAsync()
        {
            var q = (QueryBox.Text ?? string.Empty).Trim();
            if (_activeFilter == "chats" && q.Length < 3) return;
            if (_activeFilter == "messages" && string.IsNullOrWhiteSpace(q)) return;

            int seq = ++_searchSeq;
            SearchLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var svc = TelegramAppService.Instance;
                var selfId = svc.CurrentUserId;

                if (_activeFilter != "chats")
                {
                    _results.Clear();
                    var foundMsgs = await svc.SearchGlobalMessagesAsync(q, _activeFilter, 35);
                    if (seq != _searchSeq) return;
                    if (foundMsgs?.Messages != null)
                    {
                        foreach (var mb in foundMsgs.Messages)
                        {
                            if (!(mb is Message m) || m.Peer == null) continue;
                            var with = svc.GetPeerObject(m.Peer);
                            var title = with != null
                                ? PeerUiHelper.GetTitle(with, selfId)
                                : ("Chat " + m.Peer.ID.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            string preview = svc.FormatMessagePreviewResolved(m);
                            if (string.IsNullOrWhiteSpace(preview) && !string.IsNullOrWhiteSpace(m.message))
                                preview = m.message.Replace('\r', ' ').Replace('\n', ' ').Trim();

                            var entry = new SearchResultEntry
                            {
                                Peer = m.Peer,
                                With = with,
                                MessageId = m.id,
                                FullName = title,
                                StatusText = m.date.ToLocalTime().ToString("dd.MM HH:mm", System.Globalization.CultureInfo.InvariantCulture) + " · " + preview,
                                Initials = PeerUiHelper.GetInitials(title, m.Peer is PeerUser spu && spu.user_id == selfId),
                                AvatarBrush = PeerUiHelper.GetAvatarBrush(m.Peer.ID, m.Peer is PeerUser spu2 && spu2.user_id == selfId),
                                PhotoId = with != null ? PeerUiHelper.GetPhotoId(with) : 0,
                                IsChannel = with != null && PeerUiHelper.IsBroadcastChannel(with),
                                IsGroup = with != null && PeerUiHelper.IsGroup(with),
                                IsVerified = with != null && PeerUiHelper.IsVerified(with)
                            };
                            _results.Add(entry);
                            LoadEntryAvatarAsync(entry);
                        }
                    }
                    return;
                }

                var found = await svc.SearchGlobalAsync(q, 25);
                if (seq != _searchSeq) return;
                if (found != null)
                {
                    if (found.users != null)
                    {
                        foreach (var u in found.users.Values)
                        {
                            if (u == null) continue;
                            if (_results.Any(r => r.Peer is PeerUser && r.Peer.ID == u.id)) continue;
                            var title = PeerUiHelper.GetTitle(u, selfId);
                            var uname = u.MainUsername;
                            var entry = new SearchResultEntry
                            {
                                Peer = new PeerUser { user_id = u.id },
                                With = u,
                                FullName = title,
                                StatusText = !string.IsNullOrEmpty(uname) ? "@" + uname : PeerUiHelper.FormatUserStatus(u),
                                Initials = PeerUiHelper.GetInitials(title),
                                AvatarBrush = PeerUiHelper.GetAvatarBrush(u.id),
                                PhotoId = PeerUiHelper.GetPhotoId(u),
                                IsVerified = PeerUiHelper.IsVerified(u)
                            };
                            _results.Add(entry);
                            LoadEntryAvatarAsync(entry);
                        }
                    }
                    if (found.chats != null)
                    {
                        foreach (var c in found.chats.Values)
                        {
                            if (c == null) continue;
                            Peer p = c is Channel ch
                                ? (Peer)new PeerChannel { channel_id = ch.id }
                                : new PeerChat { chat_id = c.ID };
                            if (_results.Any(r => r.Peer != null && r.Peer.GetType() == p.GetType() && r.Peer.ID == p.ID)) continue;
                            var title = PeerUiHelper.GetTitle(c, selfId);
                            var uname = c.MainUsername;
                            var entry = new SearchResultEntry
                            {
                                Peer = p,
                                With = c,
                                FullName = title,
                                StatusText = !string.IsNullOrEmpty(uname) ? "@" + uname : (PeerUiHelper.IsBroadcastChannel(c) ? "Channel" : "Group"),
                                Initials = PeerUiHelper.GetInitials(title),
                                AvatarBrush = PeerUiHelper.GetAvatarBrush(c.ID),
                                PhotoId = PeerUiHelper.GetPhotoId(c),
                                IsChannel = PeerUiHelper.IsBroadcastChannel(c),
                                IsGroup = PeerUiHelper.IsGroup(c),
                                IsVerified = PeerUiHelper.IsVerified(c)
                            };
                            _results.Add(entry);
                            LoadEntryAvatarAsync(entry);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Write("SearchView global search error: " + ex);
            }
            finally
            {
                SearchLoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void LoadEntryAvatarAsync(SearchResultEntry entry)
        {
            if (entry.PhotoId == 0 || entry.With == null) return;
            var bmp = await TelegramAppService.Instance.LoadProfilePhotoAsync(entry.With, entry.PhotoId);
            if (bmp != null) entry.AvatarImage = bmp;
        }

        private void ResultsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var entry = e.ClickedItem as SearchResultEntry;
            if (entry == null || entry.Peer == null) return;
            var svc = TelegramAppService.Instance;
            svc.SelectedPeer = entry.Peer;
            svc.SelectedWith = entry.With ?? svc.GetPeerObject(entry.Peer);
            if (entry.MessageId > 0)
                svc.SetSavedScrollAnchor(entry.Peer, entry.MessageId);
            MetroAnimationHelper.NavigateTurnstile(Frame, typeof(DialogDetailsView));
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            MetroAnimationHelper.GoBackTurnstile(Frame);
        }
    }
}
