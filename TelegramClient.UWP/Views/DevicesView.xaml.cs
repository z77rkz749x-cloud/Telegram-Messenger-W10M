using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace TelegramClient.UWP.Views
{
    public sealed partial class DevicesView : Page
    {
        private readonly ObservableCollection<DeviceSessionItem> _pending = new ObservableCollection<DeviceSessionItem>();
        private readonly ObservableCollection<DeviceSessionItem> _others = new ObservableCollection<DeviceSessionItem>();

        public DevicesView()
        {
            InitializeComponent();
            PendingSessionsList.ItemsSource = _pending;
            OtherSessionsList.ItemsSource = _others;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);
            Loc.RefreshTree(this);
            TelegramAppService.Instance.AuthorizationsUpdated += OnAuthorizationsUpdated;
            PopulateFromCache();
            LoadAsync();
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            TelegramAppService.Instance.AuthorizationsUpdated -= OnAuthorizationsUpdated;
        }

        private void OnAuthorizationsUpdated(object sender, EventArgs e)
        {
            PopulateFromCache();
        }

        private async void LoadAsync()
        {
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.RefreshAuthorizationsAsync();
                PopulateFromCache();
            }
            catch (Exception ex)
            {
                Log.Write("DevicesView.LoadAsync error: " + ex.Message);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void PopulateFromCache()
        {
            var svc = TelegramAppService.Instance;
            var list = svc.GetCachedAuthorizations();
            var unconfirmedHashes = new System.Collections.Generic.HashSet<long>(svc.GetUnconfirmedAuthorizations().Select(x => x.hash));
            _pending.Clear();
            _others.Clear();

            Authorization current = null;
            foreach (var a in list)
            {
                if (a == null) continue;
                bool isCur = a.flags.HasFlag(Authorization.Flags.current);
                if (isCur)
                {
                    current = a;
                    continue;
                }

                bool unconfirmed = unconfirmedHashes.Contains(a.hash);
                var item = BuildItem(a, false, unconfirmed);
                if (unconfirmed) _pending.Add(item);
                _others.Add(item);
            }

            if (current != null)
            {
                CurrentDeviceTitle.Text = string.IsNullOrWhiteSpace(current.device_model) ? AppResources.Get("ThisDeviceLabel", "Это устройство") : current.device_model;
                CurrentAppText.Text = string.Format(CultureInfo.InvariantCulture, "{0} {1} • {2}",
                    current.app_name ?? "Telegram", current.app_version ?? "", current.system_version ?? current.platform ?? "").Trim(' ', '•');
                var loc = FormatLocation(current);
                string onlineStr = AppResources.Get("Online", "в сети");
                CurrentLocationText.Text = string.IsNullOrEmpty(loc) ? onlineStr : (loc + " • " + onlineStr);
            }

            PendingSection.Visibility = _pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            TerminateAllButton.Visibility = _others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            EmptyOtherText.Visibility = _others.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private static DeviceSessionItem BuildItem(Authorization a, bool isCurrent, bool isUnconfirmed)
        {
            string plat = (a.platform ?? string.Empty) + " " + (a.device_model ?? string.Empty);
            string glyph = "\uE7F8";
            if (plat.IndexOf("Android", StringComparison.OrdinalIgnoreCase) >= 0 ||
                plat.IndexOf("iOS", StringComparison.OrdinalIgnoreCase) >= 0 ||
                plat.IndexOf("iPhone", StringComparison.OrdinalIgnoreCase) >= 0 ||
                plat.IndexOf("Mobile", StringComparison.OrdinalIgnoreCase) >= 0 ||
                plat.IndexOf("Lumia", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                glyph = "\uE8EA";
            }
            else if (plat.IndexOf("Web", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     (a.app_name ?? "").IndexOf("Web", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                glyph = "\uE774";
            }

            string loc = FormatLocation(a);
            string when = FormatSessionTime(a.date_active != default(DateTime) ? a.date_active : a.date_created);
            string locLine = string.IsNullOrEmpty(loc) ? when : (loc + " • " + when);

            string platVer = string.Concat(a.platform ?? "", " ", a.system_version ?? "").Trim();
            string appVer = string.Concat(a.app_name ?? "Telegram", " ", a.app_version ?? "").Trim();

            return new DeviceSessionItem
            {
                Hash = a.hash,
                RawAuth = a,
                IsCurrent = isCurrent,
                IsUnconfirmed = isUnconfirmed,
                PlatformGlyph = glyph,
                DeviceTitle = string.IsNullOrWhiteSpace(a.device_model) ? (a.platform ?? AppResources.Get("DeviceFallbackLabel", "Устройство Telegram")) : a.device_model,
                AppSubtitle = string.IsNullOrEmpty(platVer) ? appVer : string.Format(CultureInfo.InvariantCulture, "{0} · {1}", appVer, platVer),
                LocationLine = locLine
            };
        }

        private static string FormatLocation(Authorization a)
        {
            var country = (a.country ?? string.Empty).Trim();
            var region = (a.region ?? string.Empty).Trim();
            var ip = (a.ip ?? string.Empty).Trim();
            var parts = new[] { country, region }.Where(x => !string.IsNullOrEmpty(x)).ToArray();
            var geo = string.Join(", ", parts);
            if (!string.IsNullOrEmpty(geo) && !string.IsNullOrEmpty(ip)) return geo + " · " + ip;
            return !string.IsNullOrEmpty(geo) ? geo : ip;
        }

        private static string FormatSessionTime(DateTime utc)
        {
            if (utc == default(DateTime)) return AppResources.Get("RecentlyLabel", "недавно");
            var dt = utc.Kind == DateTimeKind.Utc ? utc.ToLocalTime() : utc;
            var diff = DateTime.Now - dt;
            if (diff.TotalMinutes < 3) return AppResources.Get("JustNowLabel", "только что");
            if (dt.Date == DateTime.Now.Date) return AppResources.Format("TodayAtFmt", "сегодня в {0}", dt.ToString("HH:mm"));
            if (dt.Date == DateTime.Now.Date.AddDays(-1)) return AppResources.Format("YesterdayAtFmt", "вчера в {0}", dt.ToString("HH:mm"));
            return dt.ToString("dd.MM.yy HH:mm");
        }

        private async void ConfirmSessionButton_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as DeviceSessionItem;
            if (item == null) return;
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.ConfirmAuthorizationAsync(item.Hash);
                PopulateFromCache();
            }
            catch (Exception ex)
            {
                Log.Write("ConfirmAuthorization error: " + ex.Message);
                var dlg = new ContentDialog { Title = AppResources.Get("Devices", "Devices"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void TerminateSessionButton_Click(object sender, RoutedEventArgs e)
        {
            var item = (sender as FrameworkElement)?.DataContext as DeviceSessionItem;
            if (item == null) return;
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.TerminateAuthorizationAsync(item.Hash);
                PopulateFromCache();
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("Devices", "Devices"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void TerminateAllButton_Click(object sender, RoutedEventArgs e)
        {
            var confirm = new ContentDialog
            {
                Title = AppResources.Get("TerminateAllSessions", "Terminate all other sessions"),
                Content = AppResources.Get("TerminateAllConfirmMsg", "Are you sure you want to log out of all other devices?"),
                PrimaryButtonText = AppResources.Get("Terminate", "Terminate"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };
            if (await UiDialogHelper.ShowSafeAsync(confirm) != ContentDialogResult.Primary) return;

            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                await TelegramAppService.Instance.TerminateAllOtherAuthorizationsAsync();
                PopulateFromCache();
            }
            catch (Exception ex)
            {
                var dlg = new ContentDialog { Title = AppResources.Get("ErrorTitle", "Error"), Content = ex.Message, PrimaryButtonText = AppResources.Get("Ok", "OK") };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            finally
            {
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }

        private void BackButton_Click(object sender, RoutedEventArgs e)
        {
            if (Frame.CanGoBack) Frame.GoBack();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            LoadAsync();
        }
    }
}
