using System;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using TL;
using Page = Windows.UI.Xaml.Controls.Page;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using TelegramClient.UWP.Utils;

namespace TelegramClient.UWP.Views
{
    public sealed partial class ConfirmView : Page
    {
        private DispatcherTimer _timer;
        private int _secondsRemaining;
        private bool _isSignUpMode;
        private bool _isBusy;

        public ConfirmView()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            var svc = TelegramAppService.Instance;
            PhoneTitleText.Text = svc.PendingPhoneNumberDisplay ?? ("+" + svc.PendingPhoneNumber);
            CodeLabel.Text = AppResources.Get("Code", "Code");
            ConfirmButton.Content = AppResources.Get("Next", "Next").ToUpper();
            ResendButton.Content = AppResources.Get("HaveNotReceivedCode", "Haven't received the code?");
            FirstNameBox.PlaceholderText = AppResources.Get("FirstName", "First Name");
            LastNameBox.PlaceholderText = AppResources.Get("LastName", "Last name");

            var subtitle = AppResources.Format("ConfirmMessage", "We have sent the activation code to **{0}**", svc.PendingPhoneNumberDisplay);
            AppResources.SetFormattedText(SubtitleText, subtitle);

            _secondsRemaining = (svc.PendingSentCode != null && svc.PendingSentCode.timeout > 0)
                ? svc.PendingSentCode.timeout
                : 60;

            StartCountdown();
            CodeBox.Focus(FocusState.Programmatic);
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            base.OnNavigatedFrom(e);
            if (_timer != null)
            {
                _timer.Stop();
            }
        }

        private void StartCountdown()
        {
            if (_timer == null)
            {
                _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _timer.Tick += (s, e) =>
                {
                    _secondsRemaining--;
                    if (_secondsRemaining <= 0)
                    {
                        _timer.Stop();
                        TimerText.Text = string.Empty;
                        ResendButton.Visibility = Visibility.Visible;
                    }
                    else
                    {
                        TimerText.Text = AppResources.Format("ResendAvailableIn", "Resend available in {0}:{1:00}", _secondsRemaining / 60, _secondsRemaining % 60);
                    }
                };
            }
            ResendButton.Visibility = Visibility.Collapsed;
            _timer.Start();
        }

        private void CodeBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                SubmitCode();
            }
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            SubmitCode();
        }

        private async void SubmitCode()
        {
            if (_isBusy) return;
            var code = (CodeBox.Text ?? string.Empty).Trim();
            if (code.Length < 3)
            {
                ErrorText.Text = AppResources.Get("PhoneCodeInvalidString", "Invalid code.");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            if (_isSignUpMode && string.IsNullOrWhiteSpace(FirstNameBox.Text))
            {
                ErrorText.Text = AppResources.Get("FirstName", "Please enter your first name.");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            _isBusy = true;
            ErrorText.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
            ConfirmButton.IsEnabled = false;

            var svc = TelegramAppService.Instance;
            try
            {
                var auth = _isSignUpMode
                    ? await svc.SignUpAsync(svc.PendingPhoneNumber, svc.PendingPhoneCodeHash, FirstNameBox.Text.Trim(), (LastNameBox.Text ?? string.Empty).Trim())
                    : await svc.SignInAsync(svc.PendingPhoneNumber, svc.PendingPhoneCodeHash, code);

                if (auth is Auth_AuthorizationSignUpRequired)
                {
                    _isSignUpMode = true;
                    SignUpPanel.Visibility = Visibility.Visible;
                    ErrorText.Text = AppResources.Get("SignUpMessage", "Enter your name to complete registration.");
                    ErrorText.Visibility = Visibility.Visible;
                    return;
                }

                svc.CompleteSignIn(auth);
                Frame.Navigate(typeof(ShellView));
                Frame.BackStack.Clear();
                App.UpdateBackButtonVisibility(Frame);
            }
            catch (RpcException rpcEx)
            {
                var msg = rpcEx.Message ?? ("RPC " + rpcEx.Code);
                if (msg.Contains("SESSION_PASSWORD_NEEDED"))
                {
                    try
                    {
                        var pw = await svc.GetPasswordAsync();
                        svc.PendingPassword = pw;
                        Frame.Navigate(typeof(PasswordView));
                        return;
                    }
                    catch (Exception pwEx)
                    {
                        ErrorText.Text = pwEx.Message;
                        ErrorText.Visibility = Visibility.Visible;
                    }
                }
                else if (msg.Contains("PHONE_NUMBER_UNOCCUPIED"))
                {
                    _isSignUpMode = true;
                    SignUpPanel.Visibility = Visibility.Visible;
                    ErrorText.Text = AppResources.Get("SignUpMessage", "Enter your name to complete registration.");
                    ErrorText.Visibility = Visibility.Visible;
                }
                else if (msg.Contains("PHONE_CODE_INVALID"))
                {
                    ErrorText.Text = AppResources.Get("PhoneCodeInvalidString", msg);
                    ErrorText.Visibility = Visibility.Visible;
                }
                else if (msg.Contains("PHONE_CODE_EXPIRED"))
                {
                    ErrorText.Text = AppResources.Get("PhoneCodeExpiredString", msg);
                    ErrorText.Visibility = Visibility.Visible;
                }
                else
                {
                    ErrorText.Text = msg;
                    ErrorText.Visibility = Visibility.Visible;
                }
                Log.Write("ConfirmView error: " + rpcEx.Code + " " + rpcEx.Message);
            }
            catch (Exception ex)
            {
                ErrorText.Text = ex.Message;
                ErrorText.Visibility = Visibility.Visible;
            }
            finally
            {
                _isBusy = false;
                ProgressPanel.Visibility = Visibility.Collapsed;
                ConfirmButton.IsEnabled = true;
            }
        }

        private async void ResendButton_Click(object sender, RoutedEventArgs e)
        {
            var svc = TelegramAppService.Instance;
            try
            {
                ResendButton.IsEnabled = false;
                var sentBase = await svc.ResendCodeAsync(svc.PendingPhoneNumber, svc.PendingPhoneCodeHash);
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
                    svc.PendingPhoneCodeHash = sent.phone_code_hash ?? svc.PendingPhoneCodeHash;
                    _secondsRemaining = sent.timeout > 0 ? sent.timeout : 60;
                }
                else
                {
                    _secondsRemaining = 60;
                }
                StartCountdown();
            }
            catch (Exception ex)
            {
                ErrorText.Text = ex.Message;
                ErrorText.Visibility = Visibility.Visible;
            }
            finally
            {
                ResendButton.IsEnabled = true;
            }
        }
    }
}
