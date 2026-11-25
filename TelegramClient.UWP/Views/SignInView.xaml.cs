using System;
using System.Linq;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;

namespace TelegramClient.UWP.Views
{
    public sealed partial class SignInView : Page
    {
        private bool _updatingCode;
        private bool _isBusy;

        public SignInView()
        {
            InitializeComponent();
            LoadStrings();
        }

        private void LoadStrings()
        {
            TitleText.Text = AppResources.Get("YourPhone", "Your phone").ToUpper();
            CountryLabel.Text = AppResources.Get("Country", "Country");
            PhoneLabel.Text = AppResources.Get("PhoneNumber", "Phone number");
            HintText.Text = AppResources.Get("SignInMessage", "Please confirm your country code and enter your phone number.");
            NextButton.Content = AppResources.Get("Next", "Next").ToUpper();
            ProxyButton.Content = AppResources.Get("ChangeProxy", "proxy").ToLower();

            var country = Country.FindByIso(TelegramAppService.Instance.DetectedCountryCode) ?? Country.FindByIso("RU") ?? Country.All[0];
            ApplyCountry(country);
        }

        private void ApplyCountry(Country country)
        {
            if (country == null)
            {
                SelectedCountryText.Text = AppResources.Get("ChooseYourCountry", "Choose your country");
                return;
            }
            SelectedCountryText.Text = country.DisplayName;
            _updatingCode = true;
            CountryCodeBox.Text = "+" + country.PhoneCode;
            _updatingCode = false;
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);
            TelegramAppService.Instance.ConnectionStateChanged += OnConnectionStateChanged;
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            TelegramAppService.Instance.ConnectionStateChanged -= OnConnectionStateChanged;
        }

        private void OnConnectionStateChanged(object sender, string state)
        {
            if (!_isBusy && !string.IsNullOrEmpty(state))
            {
                StatusText.Text = state;
            }
        }

        private void CountryCodeBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingCode) return;
            var raw = (CountryCodeBox.Text ?? string.Empty).Trim().TrimStart('+');
            var match = Country.FindByPhoneCode(raw);
            SelectedCountryText.Text = match != null
                ? match.DisplayName
                : AppResources.Get("ChooseYourCountry", "Choose your country");
        }

        private async void CountryButton_Click(object sender, RoutedEventArgs e)
        {
            var searchBox = new TextBox
            {
                PlaceholderText = AppResources.Get("Search", "Search"),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var list = new ListView
            {
                Height = 320,
                ItemsSource = Country.All.ToList(),
                DisplayMemberPath = "DisplayName"
            };
            searchBox.TextChanged += (s, args) =>
            {
                var q = (searchBox.Text ?? string.Empty).Trim();
                list.ItemsSource = string.IsNullOrEmpty(q)
                    ? Country.All.ToList()
                    : Country.All.Where(c => c.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || c.PhoneCode.StartsWith(q.TrimStart('+'))).ToList();
            };

            var panel = new StackPanel();
            panel.Children.Add(searchBox);
            panel.Children.Add(list);

            var dialog = new ContentDialog
            {
                Title = AppResources.Get("ChooseYourCountry", "Choose your country"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Ok", "OK"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            list.ItemClick += (s, args) =>
            {
                list.SelectedItem = args.ClickedItem;
            };
            list.IsItemClickEnabled = false;

            var res = await dialog.ShowAsync();
            if (res == ContentDialogResult.Primary && list.SelectedItem is Country chosen)
            {
                ApplyCountry(chosen);
                PhoneNumberBox.Focus(FocusState.Programmatic);
            }
        }

        private void PhoneNumberBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                SubmitPhone();
            }
        }

        private void NextButton_Click(object sender, RoutedEventArgs e)
        {
            SubmitPhone();
        }

        private async void SubmitPhone()
        {
            if (_isBusy) return;

            var cc = new string((CountryCodeBox.Text ?? string.Empty).Where(char.IsDigit).ToArray());
            var num = new string((PhoneNumberBox.Text ?? string.Empty).Where(char.IsDigit).ToArray());
            var fullPhone = cc + num;
            if (fullPhone.Length < 4)
            {
                ErrorText.Text = AppResources.Get("PhoneNumberInvalidString", "Invalid phone number.");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            _isBusy = true;
            ErrorText.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
            StatusText.Text = AppResources.Get("Connecting", "Connecting...");
            NextButton.IsEnabled = false;
            PhoneNumberBox.IsEnabled = false;
            CountryCodeBox.IsEnabled = false;

            try
            {
                var svc = TelegramAppService.Instance;
                svc.PendingPhoneNumber = fullPhone;
                svc.PendingPhoneNumberDisplay = "+" + fullPhone;

                var sentBase = await svc.SendCodeAsync(fullPhone);
                if (sentBase is Auth_SentCodeSuccess success)
                {
                    svc.CompleteSignIn(success.authorization);
                    Frame.Navigate(typeof(ShellView));
                    Frame.BackStack.Clear();
                    App.UpdateBackButtonVisibility(Frame);
                    return;
                }
                if (sentBase is Auth_SentCode sent)
                {
                    svc.PendingSentCode = sent;
                    svc.PendingPhoneCodeHash = sent.phone_code_hash ?? string.Empty;
                }

                Frame.Navigate(typeof(ConfirmView));
            }
            catch (RpcException rpcEx)
            {
                var msg = rpcEx.Message ?? ("RPC " + rpcEx.Code);
                if (msg.Contains("PHONE_NUMBER_INVALID"))
                {
                    msg = AppResources.Get("PhoneNumberInvalidString", msg);
                }
                else if (msg.Contains("FLOOD_WAIT"))
                {
                    msg = AppResources.Get("FloodWaitString", msg) + " (" + msg + ")";
                }
                ErrorText.Text = msg;
                ErrorText.Visibility = Visibility.Visible;
                Log.Write("SignIn SendCode error: " + rpcEx.Code + " " + rpcEx.Message);
            }
            catch (Exception ex)
            {
                ErrorText.Text = ex.Message;
                ErrorText.Visibility = Visibility.Visible;
                Log.Write("SignIn SendCode exception: " + ex);
            }
            finally
            {
                _isBusy = false;
                ProgressPanel.Visibility = Visibility.Collapsed;
                NextButton.IsEnabled = true;
                PhoneNumberBox.IsEnabled = true;
                CountryCodeBox.IsEnabled = true;
            }
        }

        private async void ProxyButton_Click(object sender, RoutedEventArgs e)
        {
            var cur = TelegramAppService.Instance.GetSocks5Config();
            var hostBox = new TextBox { PlaceholderText = "Host / IP (SOCKS5)", Text = cur.host ?? string.Empty, Margin = new Thickness(0, 0, 0, 8) };
            var portBox = new TextBox { PlaceholderText = "Port (e.g. 1080)", Text = cur.port > 0 ? cur.port.ToString() : string.Empty, InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } }, Margin = new Thickness(0, 0, 0, 8) };
            var userBox = new TextBox { PlaceholderText = "Username (optional)", Text = cur.username ?? string.Empty, Margin = new Thickness(0, 0, 0, 8) };
            var passBox = new PasswordBox { PlaceholderText = "Password (optional)", Password = cur.password ?? string.Empty, Margin = new Thickness(0, 0, 0, 8) };
            var enableToggle = new CheckBox { Content = "Enable SOCKS5 Proxy", IsChecked = cur.enabled };

            var panel = new StackPanel();
            panel.Children.Add(enableToggle);
            panel.Children.Add(hostBox);
            panel.Children.Add(portBox);
            panel.Children.Add(userBox);
            panel.Children.Add(passBox);

            var dlg = new ContentDialog
            {
                Title = AppResources.Get("ChangeProxy", "Proxy"),
                Content = panel,
                PrimaryButtonText = AppResources.Get("Ok", "Save"),
                SecondaryButtonText = AppResources.Get("Cancel", "Cancel")
            };

            if (await dlg.ShowAsync() == ContentDialogResult.Primary)
            {
                int port;
                int.TryParse(portBox.Text, out port);
                TelegramAppService.Instance.SetSocks5Proxy(enableToggle.IsChecked == true, hostBox.Text, port, userBox.Text, passBox.Password);
            }
        }

        private async void LogButton_Click(object sender, RoutedEventArgs e)
        {
            var logs = string.Join("\n", Log.GetRecentLogs());
            if (string.IsNullOrEmpty(logs)) logs = "(no log entries yet)";
            var tb = new TextBox
            {
                Text = logs,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                AcceptsReturn = true,
                Height = 320,
                FontSize = 11
            };
            var dlg = new ContentDialog
            {
                Title = "MTProto Log",
                Content = tb,
                PrimaryButtonText = AppResources.Get("Ok", "OK")
            };
            await dlg.ShowAsync();
        }
    }
}
