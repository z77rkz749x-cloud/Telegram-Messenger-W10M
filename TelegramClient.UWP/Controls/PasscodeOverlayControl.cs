using System;
using TelegramClient.UWP.Models;
using TelegramClient.UWP.Resources;
using TelegramClient.UWP.Services;
using Windows.System;
using Windows.UI;
using Windows.UI.Core;
using Windows.UI.Text;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Media.Imaging;
using Windows.UI.Xaml.Shapes;

namespace TelegramClient.UWP.Controls
{
    public sealed class PasscodeOverlayControl : Grid
    {
        private readonly Ellipse[] _dots = new Ellipse[4];
        private readonly TextBlock _promptText;
        private readonly TextBlock _errorText;
        private readonly Button _helloButton;
        private string _entered = string.Empty;
        private bool _charHooked;
        private bool _helloPromptRunning;

        public PasscodeOverlayControl()
        {
            Visibility = Visibility.Collapsed;
            Background = PeerUiHelper.GetThemeBrush("AppBackgroundBrush", Color.FromArgb(255, 255, 255, 255));

            var centerStack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(24, 24, 24, 24),
                MaxWidth = 320
            };

            centerStack.Children.Add(new Image
            {
                Source = new BitmapImage(new Uri("ms-appx:///Assets/Images/Dialogs/passcode.close-WXGA.png")),
                Width = 42,
                Height = 42,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14)
            });

            _promptText = new TextBlock
            {
                Text = AppResources.Get("PasscodeEnterPrompt", "Enter your passcode"),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 0, 0, 18)
            };
            centerStack.Children.Add(_promptText);

            var dotsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            };
            var dividerBrush = PeerUiHelper.GetThemeBrush("AppDividerBrush", Color.FromArgb(90, 130, 130, 130));
            for (int i = 0; i < 4; i++)
            {
                var dot = new Ellipse
                {
                    Width = 14,
                    Height = 14,
                    Stroke = dividerBrush,
                    StrokeThickness = 2,
                    Fill = new SolidColorBrush(Colors.Transparent),
                    Margin = new Thickness(8, 0, 8, 0)
                };
                _dots[i] = dot;
                dotsPanel.Children.Add(dot);
            }
            centerStack.Children.Add(dotsPanel);

            _errorText = new TextBlock
            {
                Text = string.Empty,
                FontSize = 13,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 57, 53)),
                HorizontalAlignment = HorizontalAlignment.Center,
                Height = 20,
                Margin = new Thickness(0, 0, 0, 14)
            };
            centerStack.Children.Add(_errorText);

            // Numeric keypad 3x4
            var keypad = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
            for (int c = 0; c < 3; c++)
                keypad.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            for (int r = 0; r < 4; r++)
                keypad.RowDefinitions.Add(new RowDefinition { Height = new GridLength(74) });

            string[] keys = { "1", "2", "3", "4", "5", "6", "7", "8", "9", "\uE928", "0", "\uE750" };
            for (int idx = 0; idx < keys.Length; idx++)
            {
                string key = keys[idx];
                int r = idx / 3;
                int c = idx % 3;
                bool isHello = idx == 9;
                bool isBack = idx == 11;

                var btn = new Button
                {
                    Width = 66,
                    Height = 66,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = PeerUiHelper.GetThemeBrush("AppChromeBrush", Color.FromArgb(40, 128, 128, 128)),
                    BorderThickness = new Thickness(0),
                    Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black),
                    Content = new TextBlock
                    {
                        Text = key,
                        FontFamily = (isBack || isHello) ? new FontFamily("Segoe MDL2 Assets") : new FontFamily("Segoe UI"),
                        FontSize = (isBack || isHello) ? 20 : 24,
                        FontWeight = FontWeights.SemiBold
                    }
                };
                if (isHello)
                {
                    _helloButton = btn;
                    btn.Visibility = Visibility.Collapsed;
                }
                btn.Click += (s, e) =>
                {
                    if (isHello) _ = PromptWindowsHelloAsync();
                    else if (isBack) Backspace();
                    else AppendDigit(key[0]);
                };
                SetRow(btn, r);
                SetColumn(btn, c);
                keypad.Children.Add(btn);
            }

            centerStack.Children.Add(keypad);
            Children.Add(centerStack);

            TelegramAppService.Instance.PasscodeStateChanged += (s, e) => SyncVisibility();
            SyncVisibility();
        }

        public void SyncVisibility()
        {
            var svc = TelegramAppService.Instance;
            bool shouldShow = svc.IsAuthorized && svc.HasPasscode && svc.IsAppLocked;
            if (shouldShow)
            {
                bool wasVisible = Visibility == Visibility.Visible;
                Background = PeerUiHelper.GetThemeBrush("AppBackgroundBrush", Color.FromArgb(255, 255, 255, 255));
                _promptText.Text = AppResources.Get("PasscodeEnterPrompt", "Enter your passcode");
                _promptText.Foreground = PeerUiHelper.GetThemeBrush("AppForegroundBrush", Colors.Black);
                _entered = string.Empty;
                _errorText.Text = string.Empty;
                if (_helloButton != null)
                    _helloButton.Visibility = svc.WindowsHelloEnabled ? Visibility.Visible : Visibility.Collapsed;
                UpdateDots();
                Visibility = Visibility.Visible;
                HookKeyboard(true);
                if (!wasVisible && svc.WindowsHelloEnabled)
                    _ = PromptWindowsHelloAsync();
            }
            else
            {
                Visibility = Visibility.Collapsed;
                _entered = string.Empty;
                HookKeyboard(false);
            }
        }

        private async System.Threading.Tasks.Task PromptWindowsHelloAsync()
        {
            var svc = TelegramAppService.Instance;
            if (_helloPromptRunning || !svc.WindowsHelloEnabled || !svc.IsAppLocked || Visibility != Visibility.Visible)
                return;
            _helloPromptRunning = true;
            try
            {
                string prompt = AppResources.Get("WindowsHelloPrompt", "Unlock Telegram with Windows Hello");
                await svc.VerifyWindowsHelloAsync(prompt);
            }
            catch { }
            finally
            {
                _helloPromptRunning = false;
            }
        }

        private void HookKeyboard(bool attach)
        {
            try
            {
                var cw = Window.Current?.CoreWindow;
                if (cw == null) return;
                if (attach && !_charHooked)
                {
                    cw.CharacterReceived += OnCharacterReceived;
                    _charHooked = true;
                }
                else if (!attach && _charHooked)
                {
                    cw.CharacterReceived -= OnCharacterReceived;
                    _charHooked = false;
                }
            }
            catch { }
        }

        private void OnCharacterReceived(CoreWindow sender, CharacterReceivedEventArgs args)
        {
            if (Visibility != Visibility.Visible) return;
            char ch = (char)args.KeyCode;
            if (ch >= '0' && ch <= '9')
            {
                AppendDigit(ch);
                args.Handled = true;
            }
            else if (ch == '\b')
            {
                Backspace();
                args.Handled = true;
            }
        }

        private void AppendDigit(char digit)
        {
            if (_entered.Length >= 4) return;
            _errorText.Text = string.Empty;
            _entered += digit;
            UpdateDots();

            if (_entered.Length == 4)
            {
                var svc = TelegramAppService.Instance;
                if (svc.VerifyPasscode(_entered))
                {
                    _entered = string.Empty;
                    svc.IsAppLocked = false;
                }
                else
                {
                    _errorText.Text = AppResources.Get("PasscodeWrong", "Incorrect passcode.");
                    svc.VibrateNotification(180, ignoreCooldown: true);
                    _entered = string.Empty;
                    UpdateDots();
                }
            }
        }

        private void Backspace()
        {
            if (_entered.Length == 0) return;
            _entered = _entered.Substring(0, _entered.Length - 1);
            UpdateDots();
        }

        private void UpdateDots()
        {
            var filledBrush = PeerUiHelper.GetThemeBrush("TelegramBlueBrush", Color.FromArgb(255, 44, 165, 224));
            var emptyBrush = new SolidColorBrush(Colors.Transparent);
            for (int i = 0; i < 4; i++)
                _dots[i].Fill = i < _entered.Length ? filledBrush : emptyBrush;
        }
    }
}
