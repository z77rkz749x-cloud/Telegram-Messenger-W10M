using System;
using System.Linq;
using System.Text;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.DataTransfer;
using Windows.Globalization;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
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

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            _initializing = true;
            var svc = TelegramAppService.Instance;

            HeaderTitle.Text = AppResources.Get("Settings", "Settings").ToUpper();
            NotificationsSwitch.Header = AppResources.Get("Notifications", "Notifications");
            SoundsSwitch.Header = AppResources.Get("Sound", "Sound");
            SessionsButton.Content = AppResources.Get("Sessions", "Active Sessions");
            LogOutButton.Content = AppResources.Get("LogOut", "Log Out").ToUpper();

            var me = svc.CurrentUser;
            if (me != null)
            {
                var displayName = PeerUiHelper.GetTitle(me, -1);
                ProfileNameText.Text = displayName;
                ProfileInitials.Text = PeerUiHelper.GetInitials(displayName);
                var sub = !string.IsNullOrEmpty(me.phone) ? ("+" + me.phone) : string.Empty;
                var uname = me.MainUsername;
                if (!string.IsNullOrEmpty(uname))
                {
                    sub = string.IsNullOrEmpty(sub) ? ("@" + uname) : (sub + " • @" + uname);
                }
                ProfileSubText.Text = sub;
            }
            else
            {
                ProfileNameText.Text = "User " + svc.CurrentUserId;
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

            _initializing = false;
        }

        private void DarkThemeSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            if (_initializing) return;
            var isDark = DarkThemeSwitch.IsOn;
            TelegramAppService.Instance.AppThemePreference = isDark ? "Dark" : "Light";
            var root = Window.Current.Content as FrameworkElement;
            if (root != null)
            {
                root.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
            }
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
            {
                TelegramAppService.Instance.UpdateTileAndBadge();
            }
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

        private async void SessionsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var auths = await TelegramAppService.Instance.GetAuthorizationsAsync();
                var sb = new StringBuilder();
                if (auths != null && auths.authorizations != null)
                {
                    foreach (var a in auths.authorizations)
                    {
                        var appFull = string.Concat(a.app_name ?? "", " ", a.app_version ?? "").Trim();
                        var loc = string.Concat(a.country ?? "", string.IsNullOrEmpty(a.region) ? "" : ", " + a.region).Trim();
                        var dev = string.Concat(a.device_model ?? "", ", ", a.platform ?? "", " ", a.system_version ?? "").Trim();
                        var isCur = a.flags.HasFlag(Authorization.Flags.current);
                        sb.AppendLine(string.Format("{0} ({1})", appFull, isCur ? "Current" : loc));
                        sb.AppendLine("  " + dev);
                    }
                }
                if (sb.Length == 0) sb.AppendLine("No active sessions returned.");
                var dlg = new ContentDialog
                {
                    Title = AppResources.Get("Sessions", "Active Sessions"),
                    Content = new TextBox { Text = sb.ToString(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 260 },
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                };
                await dlg.ShowAsync();
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = "Error", Content = ex.Message, PrimaryButtonText = "OK" };
                await dlg.ShowAsync();
            }
        }

        private async void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            var sb = new StringBuilder();
            sb.AppendLine("Initialized: " + svc.IsInitialized);
            sb.AppendLine("Authorized: " + svc.IsAuthorized + " | UserId: " + svc.CurrentUserId);
            sb.AppendLine("Transport: " + svc.GetTransportInfo());
            sb.AppendLine("--- Recent Logs ---");
            foreach (var line in Log.GetRecentLogs().Skip(Math.Max(0, Log.GetRecentLogs().Count - 80)))
            {
                sb.AppendLine(line);
            }

            var dlg = new ContentDialog
            {
                Title = "Diagnostics",
                Content = new TextBox { Text = sb.ToString(), IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true, Height = 320, FontSize = 11 },
                PrimaryButtonText = AppResources.Get("Copy", "Copy"),
                SecondaryButtonText = AppResources.Get("Ok", "Close")
            };
            if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            {
                var pkg = new DataPackage();
                pkg.SetText(sb.ToString());
                Clipboard.SetContent(pkg);
            }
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
