using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using Windows.ApplicationModel.DataTransfer;
using Windows.Devices.Enumeration;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Pickers;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace TelegramClient.UWP.Views
{
    public sealed partial class DevicesView : Page
    {
        private readonly ObservableCollection<DeviceSessionItem> _pending = new ObservableCollection<DeviceSessionItem>();
        private readonly ObservableCollection<DeviceSessionItem> _others = new ObservableCollection<DeviceSessionItem>();
        private MediaCapture _qrCapture;
        private DispatcherTimer _qrScanTimer;
        private bool _qrFrameBusy;
        private bool _qrTokenBusy;
        private int _qrCaptureWidth = 640;
        private int _qrCaptureHeight = 480;
        private int _lastLocEpoch = -1;

        public DevicesView()
        {
            InitializeComponent();
            NavigationCacheMode = NavigationCacheMode.Enabled;
            PendingSessionsList.ItemsSource = _pending;
            OtherSessionsList.ItemsSource = _others;
            Loc.MarkTreeUpToDate(this);
            _lastLocEpoch = Loc.CurrentCultureEpoch;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = () =>
            {
                if (QrScannerOverlay != null && QrScannerOverlay.Visibility == Visibility.Visible)
                {
                    _ = CloseQrScannerAsync();
                    return true;
                }
                return false;
            };
            App.UpdateBackButtonVisibility(Frame);
            if (_lastLocEpoch != Loc.CurrentCultureEpoch)
            {
                _lastLocEpoch = Loc.CurrentCultureEpoch;
                Loc.RefreshTree(this);
            }
            TelegramAppService.Instance.AuthorizationsUpdated += OnAuthorizationsUpdated;
            PopulateFromCache();
            LoadAsync();
        }

        protected override async void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            App.ActivePageBackHandler = null;
            TelegramAppService.Instance.AuthorizationsUpdated -= OnAuthorizationsUpdated;
            await CloseQrScannerAsync();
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
            MetroAnimationHelper.GoBackTurnstile(Frame);
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            LoadAsync();
        }

        private async void LinkDesktopQrButton_Click(object sender, RoutedEventArgs e)
        {
            QrLinkInput.Text = string.Empty;
            QrStatusText.Text = AppResources.Get("ScanQrHint", "Point camera at the QR code on Telegram Desktop or Web");
            QrScannerOverlay.Visibility = Visibility.Visible;
            MetroAnimationHelper.PlaySwivelPopup(QrScannerOverlay);
            await StartQrCameraAsync();
        }

        private async void CloseQrScannerButton_Click(object sender, RoutedEventArgs e)
        {
            await CloseQrScannerAsync();
        }

        private async Task CloseQrScannerAsync()
        {
            QrScannerOverlay.Visibility = Visibility.Collapsed;
            if (_qrScanTimer != null)
            {
                try { _qrScanTimer.Stop(); } catch { }
                _qrScanTimer = null;
            }
            if (_qrCapture != null)
            {
                try { QrCapturePreview.Source = null; } catch { }
                try { await _qrCapture.StopPreviewAsync(); } catch { }
                try { _qrCapture.Dispose(); } catch { }
                _qrCapture = null;
            }
            _qrFrameBusy = false;
        }

        private async Task StartQrCameraAsync()
        {
            try
            {
                var cams = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
                if (cams == null || cams.Count == 0)
                {
                    QrStatusText.Text = AppResources.Get("QrCameraUnavailable", "Camera unavailable. Pick a screenshot or paste a tg://login link.");
                    return;
                }
                var backCam = cams.FirstOrDefault(c => c.EnclosureLocation?.Panel == Windows.Devices.Enumeration.Panel.Back) ?? cams[0];
                _qrCapture = new MediaCapture();
                await _qrCapture.InitializeAsync(new MediaCaptureInitializationSettings
                {
                    VideoDeviceId = backCam.Id,
                    StreamingCaptureMode = StreamingCaptureMode.Video,
                    PhotoCaptureSource = PhotoCaptureSource.VideoPreview
                });

                try
                {
                    var props = _qrCapture.VideoDeviceController.GetMediaStreamProperties(MediaStreamType.VideoPreview) as VideoEncodingProperties;
                    if (props != null && props.Width > 0 && props.Height > 0)
                    {
                        _qrCaptureWidth = (int)props.Width;
                        _qrCaptureHeight = (int)props.Height;
                    }
                }
                catch { }

                QrCapturePreview.Source = _qrCapture;
                await _qrCapture.StartPreviewAsync();

                _qrScanTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(380) };
                _qrScanTimer.Tick += QrScanTimer_Tick;
                _qrScanTimer.Start();
            }
            catch
            {
                QrStatusText.Text = AppResources.Get("QrCameraUnavailable", "Camera unavailable. Pick a screenshot or paste a tg://login link.");
            }
        }

        private async void QrScanTimer_Tick(object sender, object e)
        {
            if (_qrFrameBusy || _qrTokenBusy || _qrCapture == null || QrScannerOverlay.Visibility != Visibility.Visible) return;
            _qrFrameBusy = true;
            try
            {
                using (var frame = new VideoFrame(BitmapPixelFormat.Bgra8, Math.Max(320, _qrCaptureWidth), Math.Max(240, _qrCaptureHeight)))
                {
                    await _qrCapture.GetPreviewFrameAsync(frame);
                    var sb = frame.SoftwareBitmap;
                    if (sb == null) return;
                    int w = sb.PixelWidth;
                    int h = sb.PixelHeight;
                    var buf = new byte[w * h * 4];
                    sb.CopyToBuffer(buf.AsBuffer());
                    string decoded = await Task.Run(() => DecodeQrFromBgra32(buf, w, h));
                    if (!string.IsNullOrWhiteSpace(decoded) && decoded.IndexOf("tg://login", StringComparison.OrdinalIgnoreCase) >= 0)
                        await HandleDetectedQrTextAsync(decoded);
                }
            }
            catch { }
            finally
            {
                _qrFrameBusy = false;
            }
        }

        private static string DecodeQrFromBgra32(byte[] bgra, int width, int height)
        {
            try
            {
                var reader = new BarcodeReaderGeneric(new QRCodeReader(), null, null)
                {
                    AutoRotate = true,
                    Options = new DecodingOptions
                    {
                        TryHarder = true,
                        PossibleFormats = new List<BarcodeFormat> { BarcodeFormat.QR_CODE }
                    }
                };
                var res = reader.Decode(bgra, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
                return res?.Text;
            }
            catch
            {
                return null;
            }
        }

        private async void QrPickPhotoButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TelegramAppService.Instance.IsPickerOpen = true;
                var picker = new FileOpenPicker
                {
                    SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                    ViewMode = PickerViewMode.Thumbnail
                };
                picker.FileTypeFilter.Add(".png");
                picker.FileTypeFilter.Add(".jpg");
                picker.FileTypeFilter.Add(".jpeg");
                picker.FileTypeFilter.Add(".bmp");
                var file = await picker.PickSingleFileAsync();
                if (file == null) return;

                using (var stream = await file.OpenReadAsync())
                {
                    var dec = await BitmapDecoder.CreateAsync(stream);
                    var pixelData = await dec.GetPixelDataAsync(
                        BitmapPixelFormat.Bgra8,
                        BitmapAlphaMode.Straight,
                        new BitmapTransform(),
                        ExifOrientationMode.RespectExifOrientation,
                        ColorManagementMode.DoNotColorManage);
                    byte[] bytes = pixelData.DetachPixelData();
                    int w = (int)dec.PixelWidth;
                    int h = (int)dec.PixelHeight;
                    string decoded = await Task.Run(() => DecodeQrFromBgra32(bytes, w, h));
                    if (string.IsNullOrWhiteSpace(decoded))
                    {
                        QrStatusText.Text = AppResources.Get("QrNotFoundInImage", "No Telegram login QR code found in that photo.");
                        return;
                    }
                    await HandleDetectedQrTextAsync(decoded);
                }
            }
            catch (Exception ex)
            {
                QrStatusText.Text = ex.Message;
            }
            finally
            {
                TelegramAppService.Instance.IsPickerOpen = false;
            }
        }

        private async void QrPasteLinkButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dp = Clipboard.GetContent();
                if (dp.Contains(StandardDataFormats.Text))
                {
                    string txt = (await dp.GetTextAsync())?.Trim();
                    if (!string.IsNullOrEmpty(txt))
                    {
                        QrLinkInput.Text = txt;
                        if (txt.IndexOf("tg://login", StringComparison.OrdinalIgnoreCase) >= 0)
                            await HandleDetectedQrTextAsync(txt);
                    }
                }
            }
            catch { }
        }

        private async void QrConnectButton_Click(object sender, RoutedEventArgs e)
        {
            await HandleDetectedQrTextAsync(QrLinkInput.Text);
        }

        private async Task HandleDetectedQrTextAsync(string qrText)
        {
            if (_qrTokenBusy || string.IsNullOrWhiteSpace(qrText)) return;
            _qrTokenBusy = true;
            QrStatusText.Text = AppResources.Get("Connecting", "Connecting...");
            LoadingBar.Visibility = Visibility.Visible;
            try
            {
                var auth = await TelegramAppService.Instance.AcceptQrLoginUrlAsync(qrText);
                await CloseQrScannerAsync();
                PopulateFromCache();
                string devName = !string.IsNullOrWhiteSpace(auth?.device_model) ? auth.device_model : AppResources.Get("DeviceFallbackLabel", "Telegram device");
                var dlg = new ContentDialog
                {
                    Title = AppResources.Get("QrLinkedSuccessTitle", "Device connected"),
                    Content = AppResources.Format("QrLinkedSuccessFmt", "{0} is now signed in to your account.", devName),
                    PrimaryButtonText = AppResources.Get("Ok", "OK")
                };
                await UiDialogHelper.ShowSafeAsync(dlg);
            }
            catch (Exception ex)
            {
                QrStatusText.Text = ex.Message;
            }
            finally
            {
                _qrTokenBusy = false;
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }
    }
}
