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
    public sealed partial class PasswordView : Page
    {
        private bool _isBusy;

        public PasswordView()
        {
            InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            MetroAnimationHelper.PlayTurnstileEnter(this, e.NavigationMode == NavigationMode.Back);
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            TitleText.Text = AppResources.Get("YourPassword", "Your password").ToUpper();
            DescriptionText.Text = AppResources.Get("PasswordMessage", "You have enabled Two-Step Verification, so your account is protected with an additional password.");
            PasswordLabel.Text = AppResources.Get("Password", "Password");
            NextButton.Content = AppResources.Get("Next", "Next").ToUpper();

            var pw = TelegramAppService.Instance.PendingPassword;
            if (pw != null && !string.IsNullOrEmpty(pw.hint))
            {
                HintLabel.Text = AppResources.Get("PasswordHint", "Hint") + ": " + pw.hint;
                HintLabel.Visibility = Visibility.Visible;
            }
            CloudPasswordBox.Focus(FocusState.Programmatic);
        }

        private void CloudPasswordBox_KeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (e.Key == VirtualKey.Enter)
            {
                e.Handled = true;
                VerifyPassword();
            }
        }

        private void NextButton_Click(object sender, RoutedEventArgs e)
        {
            VerifyPassword();
        }

        private async void VerifyPassword()
        {
            if (_isBusy) return;
            var pwdText = CloudPasswordBox.Password;
            if (string.IsNullOrEmpty(pwdText))
            {
                ErrorText.Text = AppResources.Get("EnterPassword", "Enter your password");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            _isBusy = true;
            ErrorText.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
            NextButton.IsEnabled = false;

            var svc = TelegramAppService.Instance;
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var pw = svc.PendingPassword;
                    if (pw == null || pw.current_algo == null)
                    {
                        pw = await svc.GetPasswordAsync();
                        svc.PendingPassword = pw;
                    }

                    if (pw == null || pw.current_algo == null)
                    {
                        ErrorText.Text = AppResources.Get("TwoStepNotConfigured", "Two-step verification is not configured on this account.");
                        ErrorText.Visibility = Visibility.Visible;
                        return;
                    }

                    try
                    {
                        var auth = await svc.CheckPasswordAsync(pw, pwdText);
                        svc.CompleteSignIn(auth);
                        Frame.Navigate(typeof(ShellView));
                        Frame.BackStack.Clear();
                        App.UpdateBackButtonVisibility(Frame);
                        return;
                    }
                    catch (RpcException rpcEx) when (rpcEx.Message.Contains("SRP_ID_INVALID") && attempt == 0)
                    {
                        svc.PendingPassword = await svc.GetPasswordAsync();
                    }
                }
            }
            catch (RpcException rpcEx)
            {
                var msg = rpcEx.Message ?? ("RPC " + rpcEx.Code);
                if (msg.Contains("PASSWORD_HASH_INVALID"))
                {
                    msg = AppResources.Get("PasswordInvalidString", "Invalid password. Please try again.");
                }
                else if (msg.Contains("FLOOD_WAIT"))
                {
                    msg = AppResources.Get("FloodWaitString", msg) + " (" + msg + ")";
                }
                ErrorText.Text = msg;
                ErrorText.Visibility = Visibility.Visible;
                Log.Write("PasswordView error: " + rpcEx.Code + " " + rpcEx.Message);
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
                NextButton.IsEnabled = true;
            }
        }
    }
}
