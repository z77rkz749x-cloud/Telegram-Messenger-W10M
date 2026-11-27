using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using TelegramClient.UWP.Resources;

namespace TelegramClient.UWP.Views
{
    public sealed partial class StartupView : Page
    {
        private static readonly SolidColorBrush ActiveDotBrush = new SolidColorBrush(Color.FromArgb(255, 44, 165, 224));
        private static readonly SolidColorBrush InactiveDotBrush = new SolidColorBrush(Color.FromArgb(70, 136, 136, 136));

        public StartupView()
        {
            InitializeComponent();
#if TELEGRAM_BETA
            if (string.IsNullOrEmpty(TelegramClient.UWP.Services.TelegramAppService.Instance.LanguageOverride))
            {
                TelegramClient.UWP.Services.TelegramAppService.Instance.LanguageOverride = "ru-RU";
                AppResources.SetLanguageOverride("ru-RU");
            }
            if (BetaShowcaseButton != null)
            {
                BetaShowcaseButton.Content = "Открыть обзор на русском языке";
                BetaShowcaseButton.Visibility = Visibility.Visible;
            }
#endif
            LoadStrings();
        }

        private void LoadStrings()
        {
            Slide1Title.Text = AppResources.Get("AppName", "Telegram");
            AppResources.SetFormattedText(Slide1Desc, AppResources.Get("Intro1Message", "Welcome to **Telegram** - the world's fastest messaging app. It is free and secure."));

            Slide2Title.Text = AppResources.Get("Fast", "Fast");
            AppResources.SetFormattedText(Slide2Desc, AppResources.Get("FastMessage", "**Telegram** delivers messages faster than any other application."));

            Slide3Title.Text = AppResources.Get("Free", "Free");
            AppResources.SetFormattedText(Slide3Desc, AppResources.Get("FreeMessage", "**Telegram** is free forever. No ads. No subscription fees."));

            Slide4Title.Text = AppResources.Get("Powerful", "Powerful");
            AppResources.SetFormattedText(Slide4Desc, AppResources.Get("PowerfulMessage", "**Telegram** has no limits on the size of your media and chats."));

            Slide5Title.Text = AppResources.Get("Secure", "Secure");
            AppResources.SetFormattedText(Slide5Desc, AppResources.Get("SecureMessage", "**Telegram** keeps your messages safe from hacker attacks."));

            Slide6Title.Text = AppResources.Get("CloudBased", "Cloud-Based");
            AppResources.SetFormattedText(Slide6Desc, AppResources.Get("CloudBasedMessage", "**Telegram** lets you access your messages from multiple devices."));

            StartMessagingButton.Content = AppResources.Get("StartMessaging", "Start messaging").ToUpper();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);
        }

        private void IntroFlipView_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (Dot0 == null) return;
            var idx = IntroFlipView.SelectedIndex;
            var dots = new[] { Dot0, Dot1, Dot2, Dot3, Dot4, Dot5 };
            for (int i = 0; i < dots.Length; i++)
            {
                if (dots[i] != null)
                {
                    dots[i].Fill = (i == idx) ? ActiveDotBrush : InactiveDotBrush;
                }
            }
        }

        private void StartMessagingButton_Click(object sender, RoutedEventArgs e)
        {
            Frame.Navigate(typeof(SignInView));
        }

        private void BetaShowcaseButton_Click(object sender, RoutedEventArgs e)
        {
#if TELEGRAM_BETA
            TelegramClient.UWP.Services.BetaShowcaseSeeder.ActivateAndNavigate(Frame);
#endif
        }
    }
}
