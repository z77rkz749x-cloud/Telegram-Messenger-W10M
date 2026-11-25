using System;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Navigation;
using Telegram.Api.TL;
using Telegram.Logs;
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
            App.ActivePageBackHandler = null;
            App.UpdateBackButtonVisibility(Frame);

            TitleText.Text = AppResources.Get("YourPassword", "Your password").ToUpper();
            DescriptionText.Text = AppResources.Get("PasswordMessage", "You have enabled Two-Step Verification, so your account is protected with an additional password.");
            PasswordLabel.Text = AppResources.Get("Password", "Password");
            NextButton.Content = AppResources.Get("Next", "Next").ToUpper();

            var pw = TelegramAppService.Instance.PendingPassword as TLPassword84;
            if (pw != null && !TLString.IsNullOrEmpty(pw.Hint))
            {
                HintLabel.Text = AppResources.Get("PasswordHint", "Hint") + ": " + pw.Hint;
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
                    var pw84 = svc.PendingPassword as TLPassword84;
                    var algo = pw84 != null ? pw84.CurrentAlgo as TLPasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow : null;
                    if (pw84 == null || algo == null)
                    {
                        svc.PendingPassword = await svc.GetPasswordAsync();
                        pw84 = svc.PendingPassword as TLPassword84;
                        algo = pw84 != null ? pw84.CurrentAlgo as TLPasswordKdfAlgoSHA256SHA256PBKDF2HMACSHA512iter100000SHA256ModPow : null;
                    }

                    if (pw84 == null || algo == null)
                    {
                        ErrorText.Text = "Unsupported 2FA password algorithm.";
                        ErrorText.Visibility = Visibility.Visible;
                        return;
                    }

                    var check = await Task.Run(() =>
                    {
                        var x = SRP.GetX(new TLString(pwdText), algo);
                        return SRP.GetCheck(x, pw84.SRPId, pw84.SRPB, algo);
                    });

                    try
                    {
                        var auth = await svc.CheckPasswordAsync(check);
                        svc.CompleteSignIn(auth);
                        Frame.Navigate(typeof(ShellView));
                        Frame.BackStack.Clear();
                        App.UpdateBackButtonVisibility(Frame);
                        return;
                    }
                    catch (RpcErrorException rpcEx) when (rpcEx.ErrorMessageText.Contains("SRP_ID_INVALID") && attempt == 0)
                    {
                        svc.PendingPassword = await svc.GetPasswordAsync();
                    }
                }
            }
            catch (RpcErrorException rpcEx)
            {
                var msg = rpcEx.ErrorMessageText;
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
                Log.Write("PasswordView error: " + rpcEx.Error);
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
