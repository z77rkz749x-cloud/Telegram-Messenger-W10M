using System;
using System.Reflection;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation.Metadata;
using Windows.Globalization;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;
using TelegramClient.UWP.Views;

namespace TelegramClient.UWP
{
    sealed partial class App : Application
    {
        public static Func<bool> ActivePageBackHandler { get; set; }
        public static event EventHandler VisibleBoundsUpdated;

        public App()
        {
            InitializeComponent();
            Suspending += OnSuspending;
            Resuming += OnResuming;
            UnhandledException += OnUnhandledException;

            try
            {
                var themePref = TelegramAppService.Instance.AppThemePreference;
                if (string.Equals(themePref, "Light", StringComparison.OrdinalIgnoreCase))
                {
                    RequestedTheme = ApplicationTheme.Light;
                }
                else if (string.Equals(themePref, "Dark", StringComparison.OrdinalIgnoreCase))
                {
                    RequestedTheme = ApplicationTheme.Dark;
                }
            }
            catch { }
        }

        protected override void OnLaunched(LaunchActivatedEventArgs e)
        {
            Execute.UIDispatcher = Window.Current.Dispatcher;
            Execute.IsForegroundApp = true;

            try
            {
                var lang = TelegramAppService.Instance.LanguageOverride;
                if (!string.IsNullOrEmpty(lang))
                {
                    ApplicationLanguages.PrimaryLanguageOverride = lang;
                }
            }
            catch { }

            ConfigureWindowAndChrome();

            TelegramAppService.Instance.EnsureStarted();

            Frame rootFrame = Window.Current.Content as Frame;
            if (rootFrame == null)
            {
                rootFrame = new Frame();
                rootFrame.NavigationFailed += OnNavigationFailed;
                Window.Current.Content = rootFrame;
            }

            if (e.PrelaunchActivated == false)
            {
                if (rootFrame.Content == null)
                {
                    if (TelegramAppService.Instance.IsAuthorized)
                    {
                        rootFrame.Navigate(typeof(ShellView));
                    }
                    else
                    {
                        rootFrame.Navigate(typeof(StartupView));
                    }
                }

                Window.Current.Activate();
            }

            UpdateBackButtonVisibility(rootFrame);
        }

        private void ConfigureWindowAndChrome()
        {
            try
            {
                var appView = ApplicationView.GetForCurrentView();
                // Critical for Windows 10 Mobile (Lumia 950): resizes root XAML frame cleanly when
                // the bottom software navigation bar is swiped up/down.
                appView.SetDesiredBoundsMode(ApplicationViewBoundsMode.UseVisible);
                appView.VisibleBoundsChanged += (s, args) => UpdateLayoutBounds();

                var telegramBlue = Color.FromArgb(255, 16, 132, 199);
                var telegramBlueDark = Color.FromArgb(255, 13, 108, 163);
                var titleBar = appView.TitleBar;
                if (titleBar != null)
                {
                    titleBar.BackgroundColor = telegramBlue;
                    titleBar.ForegroundColor = Colors.White;
                    titleBar.ButtonBackgroundColor = telegramBlue;
                    titleBar.ButtonForegroundColor = Colors.White;
                    titleBar.ButtonHoverBackgroundColor = telegramBlueDark;
                    titleBar.ButtonHoverForegroundColor = Colors.White;
                    titleBar.ButtonPressedBackgroundColor = telegramBlueDark;
                    titleBar.InactiveBackgroundColor = telegramBlue;
                    titleBar.InactiveForegroundColor = Color.FromArgb(220, 255, 255, 255);
                    titleBar.ButtonInactiveBackgroundColor = telegramBlue;
                    titleBar.ButtonInactiveForegroundColor = Color.FromArgb(220, 255, 255, 255);
                }

                StyleMobileStatusBar(telegramBlue, Colors.White);

                var navMgr = SystemNavigationManager.GetForCurrentView();
                navMgr.BackRequested -= OnBackRequested;
                navMgr.BackRequested += OnBackRequested;
            }
            catch (Exception ex)
            {
                Log.Write("ConfigureWindowAndChrome error: " + ex);
            }
        }

        private static void UpdateLayoutBounds()
        {
            try
            {
                var frame = Window.Current.Content as FrameworkElement;
                if (frame != null)
                {
                    frame.InvalidateMeasure();
                    frame.InvalidateArrange();
                    frame.UpdateLayout();
                }
                VisibleBoundsUpdated?.Invoke(null, EventArgs.Empty);
            }
            catch { }
        }

        private static void StyleMobileStatusBar(Color background, Color foreground)
        {
            try
            {
                if (!ApiInformation.IsTypePresent("Windows.UI.ViewManagement.StatusBar"))
                {
                    return;
                }

                var sbType = Type.GetType("Windows.UI.ViewManagement.StatusBar, Windows, ContentType=WindowsRuntime");
                if (sbType == null) return;

                var getMethod = sbType.GetRuntimeMethod("GetForCurrentView", new Type[0]);
                var sb = getMethod != null ? getMethod.Invoke(null, null) : null;
                if (sb == null) return;

                var bgProp = sbType.GetRuntimeProperty("BackgroundColor");
                if (bgProp != null) bgProp.SetValue(sb, background);

                var opProp = sbType.GetRuntimeProperty("BackgroundOpacity");
                if (opProp != null) opProp.SetValue(sb, 1.0);

                var fgProp = sbType.GetRuntimeProperty("ForegroundColor");
                if (fgProp != null) fgProp.SetValue(sb, foreground);
            }
            catch { }
        }

        public static void UpdateBackButtonVisibility(Frame frame)
        {
            try
            {
                var navMgr = SystemNavigationManager.GetForCurrentView();
                if (frame != null && frame.CanGoBack)
                {
                    navMgr.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Visible;
                }
                else
                {
                    navMgr.AppViewBackButtonVisibility = AppViewBackButtonVisibility.Collapsed;
                }
            }
            catch { }
        }

        private void OnBackRequested(object sender, BackRequestedEventArgs e)
        {
            var custom = ActivePageBackHandler;
            if (custom != null && custom())
            {
                e.Handled = true;
                return;
            }

            var rootFrame = Window.Current.Content as Frame;
            if (rootFrame != null && rootFrame.CanGoBack)
            {
                e.Handled = true;
                rootFrame.GoBack();
                UpdateBackButtonVisibility(rootFrame);
            }
        }

        private void OnNavigationFailed(object sender, NavigationFailedEventArgs e)
        {
            Log.Write("Navigation failed: " + e.SourcePageType.FullName + " -> " + e.Exception);
            e.Handled = true;
        }

        private void OnSuspending(object sender, SuspendingEventArgs e)
        {
            var deferral = e.SuspendingOperation.GetDeferral();
            try
            {
                Execute.IsForegroundApp = false;
                TelegramAppService.Instance.UpdateTileAndBadge();
                TelegramAppService.Instance.OnSuspending();
            }
            catch { }
            finally
            {
                deferral.Complete();
            }
        }

        private void OnResuming(object sender, object e)
        {
            Execute.IsForegroundApp = true;
            Execute.UIDispatcher = Window.Current.Dispatcher;
        }

        private void OnUnhandledException(object sender, Windows.UI.Xaml.UnhandledExceptionEventArgs e)
        {
            Log.Write("UNHANDLED EXCEPTION: " + e.Message + Environment.NewLine + e.Exception);
            e.Handled = true;
        }
    }
}
