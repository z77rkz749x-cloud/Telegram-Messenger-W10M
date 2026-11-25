using System;
using System.Collections.ObjectModel;
using System.Linq;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using Telegram.Api.TL;
using Telegram.Logs;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;

namespace TelegramClient.UWP.Views
{
    public class SearchResultEntry
    {
        public TLPeerBase Peer { get; set; }
        public TLObject With { get; set; }
        public string FullName { get; set; }
        public string StatusText { get; set; }
        public string Initials { get; set; }
        public Windows.UI.Xaml.Media.SolidColorBrush AvatarBrush { get; set; }
    }

    public sealed partial class SearchView : Page
    {
        private readonly ObservableCollection<SearchResultEntry> _results = new ObservableCollection<SearchResultEntry>();

        public SearchView()
        {
            InitializeComponent();
            ResultsListView.ItemsSource = _results;
            QueryBox.PlaceholderText = AppResources.Get("SearchChatsOrMessages", "Search chats or @username");
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);
            PopulateLocal(string.Empty);
            QueryBox.Focus(FocusState.Programmatic);
        }

        private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            PopulateLocal(QueryBox.Text);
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
            if (svc.CacheService == null) return;
            var q = (query ?? string.Empty).Trim();
            var selfId = svc.CurrentUserId;

            _results.Clear();
            var dialogs = svc.CacheService.GetDialogs();
            if (dialogs != null)
            {
                foreach (var d in dialogs.OfType<TLDialog>())
                {
                    if (d.Peer == null || d.With == null) continue;
                    var title = PeerUiHelper.GetTitle(d.With, selfId);
                    if (string.IsNullOrEmpty(q) || title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        _results.Add(new SearchResultEntry
                        {
                            Peer = d.Peer,
                            With = d.With,
                            FullName = title,
                            StatusText = PeerUiHelper.FormatMessagePreview(d.TopMessage),
                            Initials = PeerUiHelper.GetInitials(title),
                            AvatarBrush = PeerUiHelper.GetAvatarBrush(d.Peer.Id.Value)
                        });
                    }
                }
            }
        }

        private async void RunGlobalSearchAsync()
        {
            var q = (QueryBox.Text ?? string.Empty).Trim();
            if (q.Length < 3) return;

            SearchLoadingBar.Visibility = Visibility.Visible;
            try
            {
                var found = await TelegramAppService.Instance.SearchGlobalAsync(q, 25);
                var f40 = found as TLContactsFound40;
                if (f40 != null)
                {
                    if (f40.Users != null)
                    {
                        foreach (var u in f40.Users)
                        {
                            if (u == null) continue;
                            if (_results.Any(r => r.Peer is TLPeerUser && r.Peer.Id.Value == u.Index)) continue;
                            _results.Add(new SearchResultEntry
                            {
                                Peer = new TLPeerUser { Id = u.Id },
                                With = u,
                                FullName = u.FullName,
                                StatusText = u is TLUser tu && tu.UserName != null ? "@" + tu.UserName : PeerUiHelper.FormatUserStatus(u),
                                Initials = PeerUiHelper.GetInitials(u.FullName),
                                AvatarBrush = PeerUiHelper.GetAvatarBrush(u.Index)
                            });
                        }
                    }
                    if (f40.Chats != null)
                    {
                        foreach (var c in f40.Chats)
                        {
                            if (c == null) continue;
                            TLPeerBase p = c is TLChannel ch
                                ? (TLPeerBase)new TLPeerChannel { Id = ch.Id }
                                : new TLPeerChat { Id = c.Id };
                            var title = PeerUiHelper.GetTitle(c, TelegramAppService.Instance.CurrentUserId);
                            _results.Add(new SearchResultEntry
                            {
                                Peer = p,
                                With = c,
                                FullName = title,
                                StatusText = c is TLChannel ch2 && ch2.UserName != null ? "@" + ch2.UserName : "Group / Channel",
                                Initials = PeerUiHelper.GetInitials(title),
                                AvatarBrush = PeerUiHelper.GetAvatarBrush(c.Index)
                            });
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

        private void ResultsListView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var entry = e.ClickedItem as SearchResultEntry;
            if (entry == null || entry.Peer == null) return;
            TelegramAppService.Instance.SelectedPeer = entry.Peer;
            TelegramAppService.Instance.SelectedWith = entry.With;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
