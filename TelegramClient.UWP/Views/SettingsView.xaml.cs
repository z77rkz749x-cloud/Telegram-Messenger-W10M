using System;
using System.Globalization;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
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

            HeaderTitle.Text = AppResources.Get("Settings", "Settings").ToUpper();
            NotificationsSwitch.Header = AppResources.Get("Notifications", "Notifications");
            SoundsSwitch.Header = AppResources.Get("Sound", "Sound");
            ClearCacheButton.Content = AppResources.Get("ClearCache", "Clear Media Cache");
            DevicesLabel.Text = AppResources.Get("Devices", "Devices");
            LogOutButton.Content = AppResources.Get("LogOut", "Log Out").ToUpper();
            AboutVersionText.Text = "Version 3.6.1";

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
                ProfileNameText.Text = "Account";
                ProfileInitials.Text = "T";
            }

            DarkThemeSwitch.IsOn = RequestedTheme == ElementTheme.Dark
                                   || (RequestedTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);
            NotificationsSwitch.IsOn = svc.NotificationsEnabled;
            LiveTileSwitch.IsOn = svc.LiveTileEnabled;
            SoundsSwitch.IsOn = svc.SoundsEnabled;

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

        private async void RefreshCacheStatsAsync()
        {
            var (count, bytes) = await TelegramAppService.Instance.GetMediaCacheStatsAsync();
            CacheStatsText.Text = count > 0
                ? string.Format("{0} cached files ({1})", count, PeerUiHelper.FormatFileSize(bytes))
                : "Media cache is empty";
        }

        private async void SaveBioButton_Click(object sender, RoutedEventArgs e)
        {
            SaveBioButton.IsEnabled = false;
            try
            {
                await TelegramAppService.Instance.UpdateBioAsync(BioTextBox.Text);
                var dlg = new ContentDialog { Title = "Bio", Content = "Bio updated.", PrimaryButtonText = "OK" };
                await dlg.ShowAsync();
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = "Error", Content = ex.Message, PrimaryButtonText = "OK" };
                await dlg.ShowAsync();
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
                var auths = await TelegramAppService.Instance.RefreshAuthorizationsAsync();
                if (auths == null || auths.Count == 0)
                    auths = TelegramAppService.Instance.GetCachedAuthorizations();

                if (auths != null && auths.Count > 0)
                {
                    int unconfirmed = auths.Count(a => a.flags.HasFlag(Authorization.Flags.unconfirmed));
                    if (unconfirmed > 0)
                    {
                        DevicesSummaryText.Text = unconfirmed == 1
                            ? "1 new login needs confirmation"
                            : (unconfirmed + " new logins need confirmation");
                        DevicesSummaryText.Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 57, 53));
                    }
                    else
                    {
                        DevicesSummaryText.Text = string.Format("{0} connected device{1}", auths.Count, auths.Count == 1 ? "" : "s");
                        DevicesSummaryText.Foreground = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));
                    }
                }
            }
            catch { }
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
                Title = "Proxy",
                Content = "Proxy settings applied.",
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await dlg.ShowAsync();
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

            if (await dlg.ShowAsync() == ContentDialogResult.Primary)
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
