using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.Globalization;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class SettingsView : Page
    {
        private bool _initializing;
        private bool _privacyLoading;

        public SettingsView()
        {
            InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            _initializing = true;
            var svc = TelegramAppService.Instance;

            Loc.RefreshTree(this);
            AboutVersionText.Text = AppResources.Format("VersionFormat", "Version {0}", "3.8.0");
            RefreshProfileHeaderUi(svc);

            DarkThemeSwitch.IsOn = RequestedTheme == ElementTheme.Dark
                                   || (RequestedTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            NotificationsSwitch.IsOn = svc.NotificationsEnabled;
            LiveTileSwitch.IsOn = svc.LiveTileEnabled;
            SoundsSwitch.IsOn = svc.SoundsEnabled;
            PreviewSwitch.IsOn = svc.ShowNotificationPreview;
            SendByEnterSwitch.IsOn = svc.SendByEnter;
            AutoDownloadPhotosSwitch.IsOn = svc.AutoDownloadPhotos;

            int targetFont = (int)Math.Round(svc.MessageFontSize);
            foreach (ComboBoxItem item in FontSizeComboBox.Items)
            {
                if (string.Equals(item.Tag as string, targetFont.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    FontSizeComboBox.SelectedItem = item;
                    break;
                }
            }
            if (FontSizeComboBox.SelectedIndex < 0) FontSizeComboBox.SelectedIndex = 1;

            var lang = svc.LanguageOverride;
            foreach (ComboBoxItem item in LanguageComboBox.Items)
            {
                if (string.Equals(item.Tag as string ?? string.Empty, lang, StringComparison.OrdinalIgnoreCase))
                {
                    LanguageComboBox.SelectedItem = item;
                    break;
                }
            }
            if (LanguageComboBox.SelectedIndex < 0) LanguageComboBox.SelectedIndex = 0;

            MtProxyBox.Text = svc.MtProxyUrl ?? string.Empty;
            var s5 = svc.GetSocks5Config();
            Socks5Switch.IsOn = s5.enabled;
            ProxyHostBox.Text = s5.host ?? string.Empty;
            ProxyPortBox.Text = s5.port.ToString(CultureInfo.InvariantCulture);
            ProxyUserBox.Text = s5.username ?? string.Empty;
            ProxyPassBox.Password = s5.password ?? string.Empty;

            _initializing = false;

            RefreshCacheStatsAsync();
            RefreshDevicesSummaryAsync();
            LoadPrivacySettingsAsync();

            var me = svc.CurrentUser;
            if (me != null)
            {
                try
                {
                    var photoId = PeerUiHelper.GetPhotoId(me);
                    if (photoId != 0)
                    {
                        var bmp = await svc.LoadProfilePhotoAsync(me, photoId, big: true);
                        if (bmp != null)
                        {
                            ProfileAvatarBrush.ImageSource = bmp;
                            ProfileInitials.Visibility = Visibility.Collapsed;
                        }
                    }

                    var fullMe = await svc.GetFullUserAsync(me);
                    if (fullMe?.full_user != null && !string.IsNullOrEmpty(fullMe.full_user.about))
                        BioTextBox.Text = fullMe.full_user.about;
                }
                catch { }
            }
        }

        private void RefreshProfileHeaderUi(TelegramAppService svc)
        {
            ProfileAvatarBrush.ImageSource = null;
            ProfileInitials.Visibility = Visibility.Visible;

            var me = svc.CurrentUser;
            if (me != null)
            {
                var displayName = PeerUiHelper.GetTitle(me, -1);
                ProfileNameText.Text = displayName;
                ProfileInitials.Text = PeerUiHelper.GetInitials(displayName);
                var sub = !string.IsNullOrEmpty(me.phone) ? ("+" + me.phone) : string.Empty;
                var uname = me.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                    sub = string.IsNullOrEmpty(sub) ? ("@" + uname) : (sub + " • @" + uname);
                ProfileSubText.Text = sub;
            }
            else
            {
                ProfileNameText.Text = AppResources.Get("AccountDefault", "Account");
                ProfileInitials.Text = "T";
            }
        }

        private async void LoadPrivacySettingsAsync()
        {
            _privacyLoading = true;
            try
            {
                var svc = TelegramAppService.Instance;
                var lastSeen = await svc.GetPrivacyModeAsync(InputPrivacyKey.StatusTimestamp);
                SelectComboByTag(LastSeenComboBox, lastSeen);

                var photo = await svc.GetPrivacyModeAsync(InputPrivacyKey.ProfilePhoto);
                SelectComboByTag(ProfilePhotoComboBox, photo);
            }
            catch { }
            finally
            {
                _privacyLoading = false;
            }
        }

        private static void SelectComboByTag(ComboBox combo, string tag)
        {
            foreach (ComboBoxItem item in combo.Items)
            {
                if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
                {
                    combo.SelectedItem = item;
                    return;
                }
            }
        }

        private async void EditNameButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var me = svc.CurrentUser;
            var firstBox = new TextBox { Header = AppResources.Get("FirstNameLabel", "First name"), Text = me?.first_name ?? string.Empty, Margin = new Thickness(0, 0, 0, 10) };
            var lastBox = new TextBox { Header = AppResources.Get("LastNameLabel", "Last name"), Text = me?.last_name ?? string.Empty };
            var panel = new StackPanel();
            panel.Children.Add(firstBox);
            panel.Children.Add(lastBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("EditName", "Edit name"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            var fn = (firstBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(fn)) return;
            try
            {
                await svc.UpdateProfileNameAsync(fn, lastBox.Text);
                RefreshProfileHeaderUi(svc);
            }
            catch (Exception ex)
            {
                var err = new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(err);
            }
        }

        private async void EditUsernameButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var me = svc.CurrentUser;
            var box = new TextBox
            {
                Header = AppResources.Get("Username", "Username"),
                PlaceholderText = "username",
                Text = me?.MainUsername ?? string.Empty
            };

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("Username", "Username"),
                Content = box,
                PrimaryButtonText = AppResources.Get("Save", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(dlg) != ContentDialogResult.Primary) return;

            try
            {
                await svc.UpdateUsernameAsync(box.Text);
                RefreshProfileHeaderUi(svc);
            }
            catch (Exception ex)
            {
                var err = new ContentDialog { Title = AppResources.Get("Username", "Username"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(err);
            }
        }

        private async void RefreshCacheStatsAsync()
        {
            var (count, bytes) = await TelegramAppService.Instance.GetMediaCacheStatsAsync();
            CacheStatsText.Text = count > 0
                ? AppResources.Format("CachedFilesFmt", "{0} cached files · {1}", count, PeerUiHelper.FormatFileSize(bytes))
                : AppResources.Get("MediaCacheEmpty", "Media cache is empty");
        }

        private async void SaveBioButton_Click(object sender, RoutedEventArgs e)
        {
            SaveBioButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.UpdateBioAsync(BioTextBox.Text);
                var dlg = new ContentDialog { Title = AppResources.Get("Bio", "Bio"), Content = AppResources.Get("BioUpdated", "Bio updated."), PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                SaveBioButton.IsEnabled = true;
            }
        }

        private void SavedMessagesShortcutButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            if (svc.CurrentUserId == 0) return;
            svc.SelectedPeer = new PeerUser { user_id = svc.CurrentUserId };
            svc.SelectedWith = svc.CurrentUser;
            Frame.Navigate(typeof(DialogDetailsView));
        }

        private async void RefreshDevicesSummaryAsync()
        {
            try
            {
                var svc = TelegramAppService.Instance;
                var auths = await svc.RefreshAuthorizationsAsync();
                if (auths == null || auths.Count == 0)
                    auths = svc.GetCachedAuthorizations();

                var unconfirmed = svc.GetUnconfirmedAuthorizations().Count;
                if (unconfirmed > 0)
                {
                    DevicesSummaryText.Text = unconfirmed == 1
                        ? AppResources.Get("PendingLoginsOne", "1 new login needs confirmation")
                        : AppResources.Format("PendingLoginsMany", "{0} new logins need confirmation", unconfirmed);
                    DevicesSummaryText.Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 57, 53));
                }
                else if (auths != null && auths.Count > 0)
                {
                    DevicesSummaryText.Text = auths.Count == 1
                        ? AppResources.Get("ConnectedDeviceOne", "1 connected device")
                        : AppResources.Format("ConnectedDevicesFmt", "{0} connected devices", auths.Count);
                    DevicesSummaryText.Foreground = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));
                }
            }
            catch { }
        }

        private async void LastSeenComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            var tag = (LastSeenComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(tag)) return;
            try
            {
                await TelegramAppService.Instance.SetPrivacyModeAsync(InputPrivacyKey.StatusTimestamp, tag);
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("PrivacyTitle", "Privacy"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
        }

        private async void ProfilePhotoComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing || _privacyLoading) return;
            var tag = (ProfilePhotoComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (string.IsNullOrEmpty(tag)) return;
            try
            {
                await TelegramAppService.Instance.SetPrivacyModeAsync(InputPrivacyKey.ProfilePhoto, tag);
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("PrivacyTitle", "Privacy"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
        }

        private async void BlockedUsersButton_Click(object sender, RoutedEventArgs e)
        {
            BlockedUsersButton.IsEnabled = false;
            try
            {
                var svc = TelegramAppService.Instance;
                var blocked = await svc.GetBlockedPeersAsync();
                if (blocked == null || blocked.Count == 0)
                {
                    var emptyDlg = new ContentDialog { Title = AppResources.Get("BlockedUsers", "Blocked users"), Content = AppResources.Get("NoBlockedUsers", "No blocked users."), PrimaryButtonText = AppResources.Get("Ok", "OK") };
                    await UiDialogHelper.ShowSafeAsync(emptyDlg);
                    return;
                }

                var panel = new StackPanel();
                var list = new List<Button>();
                ContentDialog dlg = null;

                foreach (var pb in blocked)
                {
                    if (pb?.peer_id == null) continue;
                    var pObj = svc.GetPeerObject(pb.peer_id);
                    var title = pObj != null ? PeerUiHelper.GetTitle(pObj, svc.CurrentUserId) : ("Peer " + pb.peer_id.ID);

                    var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var nameTb = new TextBlock { Text = title, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
                    Grid.SetColumn(nameTb, 0);

                    var btn = new Button { Content = AppResources.Get("Unblock", "Unblock"), Padding = new Thickness(10, 4, 10, 4) };
                    var capturedPeer = pb.peer_id;
                    btn.Click += async (s, a) =>
                    {
                        btn.IsEnabled = false;
                        try
                        {
                            await svc.UnblockPeerAsync(capturedPeer);
                            btn.Content = AppResources.Get("Unblocked", "Unblocked");
                        }
                        catch
                        {
                            btn.IsEnabled = true;
                        }
                    };
                    Grid.SetColumn(btn, 1);

                    row.Children.Add(nameTb);
                    row.Children.Add(btn);
                    panel.Children.Add(row);
                    list.Add(btn);
                }

                var sv = new ScrollViewer { Content = panel, MaxHeight = 320 };
                dlg = new ContentDialog
                {
                    Title = AppResources.Get("BlockedUsers", "Blocked users"),
                    Content = sv,
                    PrimaryButtonText = AppResources.Get("Ok", "Close")
                };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("BlockedUsers", "Blocked users"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                BlockedUsersButton.IsEnabled = true;
            }
        }

        private async void ApplyProxyButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            svc.SetMtProxyUrl(MtProxyBox.Text);

            int port;
            if (!int.TryParse(ProxyPortBox.Text, out port) || port <= 0) port = 1080;
            svc.SetSocks5Proxy(Socks5Switch.IsOn, ProxyHostBox.Text, port, ProxyUserBox.Text, ProxyPassBox.Password);
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("ProxyTitle", "Proxy"),
                Content = AppResources.Get("ProxyApplied", "Proxy settings applied."),
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await UiDialogHelper.ShowSafeAsync(dlg);
        }

        private async void ClearCacheButton_Click(object sender, RoutedEventArgs e)
        {
            ClearCacheButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.ClearMediaCacheAsync();
                RefreshCacheStatsAsync();
            }
            finally
            {
                ClearCacheButton.IsEnabled = true;
            }
        }

        private void DarkThemeSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            var isDark = DarkThemeSwitch.IsOn;
            TelegramAppService.Instance.AppThemePreference = isDark ? "Dark" : "Light";
            if (Window.Current.Content is FrameworkElement root)
                root.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
        }

        private void NotificationsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.NotificationsEnabled = NotificationsSwitch.IsOn;
        }

        private void LiveTileSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.LiveTileEnabled = LiveTileSwitch.IsOn;
            if (LiveTileSwitch.IsOn)
                TelegramAppService.Instance.UpdateTileAndBadge();
        }

        private void SoundsSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.SoundsEnabled = SoundsSwitch.IsOn;
        }

        private void PreviewSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.ShowNotificationPreview = PreviewSwitch.IsOn;
        }

        private void SendByEnterSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.SendByEnter = SendByEnterSwitch.IsOn;
        }

        private void AutoDownloadPhotosSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            TelegramAppService.Instance.AutoDownloadPhotos = AutoDownloadPhotosSwitch.IsOn;
        }

        private void FontSizeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var tag = (FontSizeComboBox.SelectedItem as ComboBoxItem)?.Tag as string;
            if (double.TryParse(tag, NumberStyles.Any, CultureInfo.InvariantCulture, out double size))
                TelegramAppService.Instance.MessageFontSize = size;
        }

        private void LanguageComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializing) return;
            var item = LanguageComboBox.SelectedItem as ComboBoxItem;
            var tag = item != null ? (item.Tag as string ?? string.Empty) : string.Empty;
            TelegramAppService.Instance.LanguageOverride = tag;
            try
            {
                ApplicationLanguages.PrimaryLanguageOverride = tag;
                AppResources.Reset();
                Loc.RefreshTree(this);
                AboutVersionText.Text = AppResources.Format("VersionFormat", "Version {0}", "3.8.0");
                RefreshProfileHeaderUi(TelegramAppService.Instance);
                RefreshCacheStatsAsync();
                RefreshDevicesSummaryAsync();
            }
            catch { }
        }

        private void DevicesButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(DevicesView));
        }

        private async void LogOutButton_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new ContentDialog
            {
                Title = AppResources.Get("LogOut", "Log Out"),
                Content = AppResources.Get("LogOutConfirmation", "Are you sure you want to log out?"),
                PrimaryButtonText = AppResources.Get("LogOut", "Log Out"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await UiDialogHelper.ShowSafeAsync(dlg) == ContentDialogResult.Primary)
            {
                await TelegramAppService.Instance.LogOutAsync();
                Frame.Navigate(typeof(StartupView));
                Frame.BackStack.Clear();
                App.UpdateBackButtonVisibility(Frame);
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }
    }
}
