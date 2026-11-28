using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using Windows.Foundation.Metadata;
using Windows.Networking.Connectivity;

namespace TelegramClient.UWP.Utils
{
    public sealed class NetworkQualityMonitor
    {
        public static NetworkQualityMonitor Instance { get; } = new NetworkQualityMonitor();

        private readonly object _sync = new object();
        private bool _started;
        private int _evaluating;
        private bool _isWeak;
        private bool _isDismissed;
        private string _badgeText = string.Empty;
        private string _messageText = string.Empty;
        private DateTime _lastVoiceWarnUtc = DateTime.MinValue;

        public event Action StateChanged;

        public bool IsWeak => _isWeak;
        public bool IsBannerVisible => _isWeak && !_isDismissed && TelegramAppService.Instance.WarnWeakNetworkEnabled;
        public string BadgeText => _badgeText;
        public string MessageText => _messageText;

        private NetworkQualityMonitor() { }

        public void Start()
        {
            lock (_sync)
            {
                if (_started) return;
                _started = true;
            }
            try { NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged; } catch { }
            ScheduleEvaluate();
        }

        public void DismissCurrentWarning()
        {
            _isDismissed = true;
            NotifyUi();
        }

        public void RefreshNow()
        {
            ScheduleEvaluate();
        }

        private void OnNetworkStatusChanged(object sender)
        {
            ScheduleEvaluate();
        }

        private void ScheduleEvaluate()
        {
            if (Interlocked.CompareExchange(ref _evaluating, 1, 0) != 0)
                return;
            _ = Task.Run(() =>
            {
                try { EvaluateWorker(); }
                finally { Interlocked.Exchange(ref _evaluating, 0); }
            });
        }

        private void EvaluateWorker()
        {
            bool wasWeak = _isWeak;
            bool nowWeak = false;
            string badge = string.Empty;
            string msg = string.Empty;

            try
            {
                var profile = NetworkInformation.GetInternetConnectionProfile();
                if (profile != null)
                {
                    bool isWlan = false;
                    bool isWwan = false;
                    try { isWlan = profile.IsWlanConnectionProfile; } catch { }
                    try { isWwan = profile.IsWwanConnectionProfile; } catch { }

                    if (isWwan && !isWlan)
                    {
                        string generation = DetectWwanGeneration(profile);
                        byte? bars = null;
                        try { bars = profile.GetSignalBars(); } catch { }
                        bool lowBars = bars.HasValue && bars.Value <= 1;

                        if (generation == "2G" || generation == "3G")
                        {
                            nowWeak = true;
                            badge = generation;
                            msg = string.Format(
                                CultureInfo.CurrentCulture,
                                AppResources.Get("WeakNetBannerFmt", "Weak mobile network {0}: slow connection detected"),
                                generation);
                        }
                        else if (lowBars)
                        {
                            nowWeak = true;
                            badge = "CELL";
                            msg = AppResources.Get("WeakNetLowSignal", "Weak mobile signal: slow network detected");
                        }
                    }
                }
            }
            catch { }

            if (!nowWeak)
                _isDismissed = false;
            else if (!wasWeak)
                _isDismissed = false;

            _isWeak = nowWeak;
            _badgeText = badge;
            _messageText = msg;
            TelegramAppService.Instance.IsWeakCellularActive = nowWeak;

            NotifyUi();

            if (nowWeak && !wasWeak
                && TelegramAppService.Instance.WarnWeakNetworkEnabled
                && TelegramAppService.Instance.VoiceWarnWeakNetworkEnabled)
            {
                var now = DateTime.UtcNow;
                if (now - _lastVoiceWarnUtc >= TimeSpan.FromMinutes(15))
                {
                    _lastVoiceWarnUtc = now;
                    string langOv = TelegramAppService.Instance.LanguageOverride;
                    string pref = !string.IsNullOrWhiteSpace(langOv)
                        ? langOv.Split('-')[0]
                        : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                    string tts = badge == "2G" || badge == "3G"
                        ? string.Format(
                            CultureInfo.CurrentCulture,
                            AppResources.Get("WeakNetVoiceFmt", "Attention. Weak mobile connection {0}."),
                            badge)
                        : AppResources.Get("WeakNetVoiceLow", "Attention. Weak mobile signal.");
                    try { App.SpeakWarningAsync(tts, pref).GetAwaiter().GetResult(); } catch { }
                }
            }
        }

        private static readonly bool HasWwanDetailsApi =
            ApiInformation.IsPropertyPresent("Windows.Networking.Connectivity.ConnectionProfile", "WwanConnectionProfileDetails");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static string DetectWwanGeneration(ConnectionProfile profile)
        {
            if (!HasWwanDetailsApi || profile == null) return string.Empty;
            try
            {
                var details = profile.WwanConnectionProfileDetails;
                if (details == null) return string.Empty;
                var dc = details.GetCurrentDataClass();
                switch (dc)
                {
                    case WwanDataClass.Gprs:
                    case WwanDataClass.Edge:
                    case WwanDataClass.Cdma1xRtt:
                        return "2G";

                    case WwanDataClass.Umts:
                    case WwanDataClass.Hsdpa:
                    case WwanDataClass.Hsupa:
                    case WwanDataClass.Cdma1xEvdo:
                    case WwanDataClass.Cdma1xEvdoRevA:
                    case WwanDataClass.Cdma1xEvdoRevB:
                    case WwanDataClass.Cdma1xEvdv:
                    case WwanDataClass.Cdma3xRtt:
                        return "3G";

                    default:
                        return string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private void NotifyUi()
        {
            Execute.BeginOnUIThread(() =>
            {
                try { StateChanged?.Invoke(); } catch { }
            });
        }
    }
}
